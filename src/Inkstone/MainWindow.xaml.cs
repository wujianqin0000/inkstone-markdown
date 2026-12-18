using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Inkstone;

public partial class MainWindow : Window
{
    private readonly string[] args;
    private readonly DispatcherTimer debounce = new() { Interval = TimeSpan.FromMilliseconds(230) };
    private readonly DispatcherTimer scrollSync = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(32) };
    private PreviewController? preview;
    private ExportService? exporter;
    private RenderSnapshot? snapshot;
    private string cachedText = "", renderedText = "";
    private TextChange? pendingChange;
    private bool textPending, statusQueued;
    // File commands and preview requests can read the latest text before the next UI tick.
    private string editorText
    {
        get
        {
            if (!textPending) return cachedText;
            var previousLength = cachedText.Length;
            cachedText = Editor.Text;
            textPending = false;
            UpdateLineStarts(previousLength, pendingChange);
            pendingChange = null;
            return cachedText;
        }
    }
    private string[] previewWarnings = [];
    private int[] lineStarts = [0];
    private int previewRevision;
    private bool refreshRequested, applyingPreviewScroll, aligningModeScroll;
    private Task? refreshTask;
    private string? filePath;
    private string baseDirectory = Path.Combine(AppContext.BaseDirectory, "Samples");
    private string savedText = "", newline = "\n";
    private Encoding encoding = new UTF8Encoding(false);
    private bool initialized, busy, closingApproved;
    private bool editing, changingMode;
    private GridLength editColumnWidth = new(1, GridUnitType.Star);
    private double zoom = 1;
    private readonly CancellationTokenSource startupCancellation = new();
    private UpdateManifest? startupUpdate;
    private bool pdfLandscape;

    public MainWindow(string[] args):this(args,
        () => InkstoneSetup.FileAssociations.IsDefault(Path.Combine(AppContext.BaseDirectory,"Inkstone.exe")),
        () => InkstoneSetup.FileAssociations.TryMakeDefault(Path.Combine(AppContext.BaseDirectory,"Inkstone.exe")),
        InkstoneSetup.FileAssociations.OpenSettings){}
    internal MainWindow(string[] args,Func<bool> queryDefault,Func<bool> makeDefault,Action openDefaultSettings)
    {
        queryDefaultAssociation=queryDefault;makeDefaultAssociation=makeDefault;openAssociationSettings=openDefaultSettings;
        this.args = args; InitializeComponent(); SetEditingMode(false, false);
        Activated += async (_, _) => await RefreshDefaultAssociationAsync();
        Closed += (_, _) => defaultAssociationClosed=true;
        if (args.Contains("--verify") || args.Contains("--verify-modes") || args.Contains("--verify-editor")) ShowActivated = false;
        if (args.Contains("--update-probe")) { ShowActivated = false; ShowInTaskbar = false; Opacity = 0; }
        debounce.Tick += async (_, _) => { debounce.Stop(); if (!busy) await RefreshPreviewAsync(); };
        scrollSync.Tick += (_, _) => { scrollSync.Stop(); SyncSourceScroll(); };
        Editor.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(Editor_ScrollChanged));
        Editor.PreviewMouseWheel += (_, _) => CancelPreviewScroll();
        Editor.PreviewMouseDown += (_, _) => CancelPreviewScroll();
        Editor.PreviewKeyDown += (_, _) => CancelPreviewScroll();
        Editor.SizeChanged += (_, _) => { PositionSourceHighlight(); ScheduleScrollSync(); };
        CommandManager.AddPreviewCanExecuteHandler(Editor, Editor_CanPaste);
        CommandManager.AddPreviewExecutedHandler(Editor, Editor_Paste);
        DataObject.AddCopyingHandler(Editor, Editor_Copying);
        DataObject.AddPastingHandler(Editor, Editor_PastingText);
        PreviewKeyDown += HandleShortcuts;
        shareTimer.Tick += (_, _) => UpdateShareBanner(editorText);
    }
    private bool Dirty => editorText != savedText;
    private void ShowStart()
    {
        Workspace.Visibility = DocumentBar.Visibility = Visibility.Collapsed;
        StartPanel.Visibility = Visibility.Visible;
        Status.Text = "就绪";
        CursorStatus.Text = "";
        StartOpen.Focus();
    }
    private void SetEditingMode(bool value, bool focus = true)
    {
        if (changingMode || SourcePane is null || Editor is null) return;
        StartPanel.Visibility = Visibility.Collapsed;
        Workspace.Visibility = DocumentBar.Visibility = Visibility.Visible;
        var enteringEdit = value && !editing;
        aligningModeScroll = enteringEdit && initialized && previewRevision > 0 && renderedText == editorText;
        changingMode = true;
        try
        {
            if (editing && !value) editColumnWidth = SourceColumn.Width;
            ClearSourceHighlight();
            editing = value;
            SourcePane.Visibility = SourceSplitter.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            SourceColumn.MinWidth = value ? 250 : 0;
            SourceColumn.Width = value ? editColumnWidth : new GridLength(0);
            SplitColumn.Width = new GridLength(value ? 7 : 0);
            Editor.IsReadOnly = !value || busy;
            UndoMenu.IsEnabled = RedoMenu.IsEnabled = value && !busy;
            ReadModeButton.IsChecked = !value; EditModeButton.IsChecked = value;
            PreviewModeLabel.Text = value ? "实时预览" : "正文";
            SaveButton.Visibility = value || Dirty ? Visibility.Visible : Visibility.Collapsed;
            PreviewHint.Text = value ? "点击正文定位源码" : "按 F2 编辑";
            UpdateCursor();
            if (focus && initialized) { if (value) Editor.Focus(); else Preview.Focus(); }
            if (aligningModeScroll) { scrollSync.Stop(); preview?.RequestScrollPosition(); }
            else if (value && initialized) ScheduleScrollSync();
            if (!value && initialized) preview?.ClearScrollAnchor();
        }
        finally { changingMode = false; }
    }
    private void Mode_Checked(object sender, RoutedEventArgs e)
    {
        if (!busy) SetEditingMode(ReferenceEquals(sender, EditModeButton));
    }
    private void ToggleMode_Click(object sender, RoutedEventArgs e) { if (!busy) SetEditingMode(!editing); }
    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            preview = new(Preview); preview.LinkClicked += OpenLink; preview.Scrolled += Preview_Scrolled;
            preview.SourceClicked += HighlightSource;
            await preview.InitializeAsync(); exporter = new(); initialized = true;
            if (args.Contains("--update-probe")) {
                await preview.RenderPreviewAsync("# 更新启动检查\n\n中文与 $E=mc^2$。\n\n```mermaid\nflowchart TD\n A --> B\n```", baseDirectory);
                closingApproved = true; Application.Current.Shutdown(0); return;
            }
            if (args.Contains("--verify")) { await VerifyAsync(); return; }
            if (args.Contains("--verify-modes")) { await VerifyModesAsync(); return; }
            if (args.Contains("--verify-editor")) { await VerifyEditorAsync(); return; }
            var input = args.FirstOrDefault(s => !s.StartsWith("--"));
            if (input is not null && File.Exists(input)) await LoadFileAsync(Path.GetFullPath(input));
            else ShowStart();
            _ = CheckStartupUpdateAsync();
        }
        catch (Exception ex)
        {
            Status.Text = "初始化未完成";
            if (args.Contains("--update-probe")) { File.AppendAllText(Path.Combine(Paths.UserData, "update-probe.log"), ex + "\n"); closingApproved = true; Application.Current.Shutdown(1); }
            else if (args.Contains("--verify") || args.Contains("--verify-modes") || args.Contains("--verify-editor")) { WriteVerificationError(ex); closingApproved = true; Application.Current.Shutdown(1); }
            else MessageBox.Show(this, "无法准备阅读环境：" + ex.Message + "\n\n请确认已安装 Microsoft Edge WebView2 Runtime，或重新运行安装程序。", "墨阅 Markdown", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
    private async Task LoadWelcomeAsync()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Samples", "欢迎使用.md");
        preview!.Screenshots = new();
        filePath = null; baseDirectory = Path.GetDirectoryName(path)!; encoding = new UTF8Encoding(false); newline = "\n";
        Editor.Text = File.Exists(path) ? await File.ReadAllTextAsync(path) : "# 欢迎使用墨阅\n\n打开或拖入一个 Markdown 文件，开始阅读与编辑。";
        savedText = Editor.Text; Editor.IsUndoEnabled = false; Editor.IsUndoEnabled = true; loadedWriteTimeUtc = default; SetEditingMode(false); UpdateTitle(); await RefreshPreviewAsync();
    }
    private async Task LoadFileAsync(string path)
    {
        var info = new FileInfo(path); if (info.Length > EmbeddedScreenshots.DocumentLimit) throw new IOException("文档超过 32 MB，请拆分后打开。");
        var doc = await DocumentFiles.ReadAsync(path);
        var images = new EmbeddedScreenshots();
        var compact = await Task.Run(() => images.Compact(doc.Text));
        preview!.Screenshots = images;
        filePath = path; baseDirectory = Path.GetDirectoryName(path)!; encoding = doc.Encoding; newline = doc.Text.Contains("\r\n") ? "\r\n" : "\n";
        Editor.Text = compact; savedText = Editor.Text; Editor.IsUndoEnabled = false; Editor.IsUndoEnabled = true; loadedWriteTimeUtc = File.GetLastWriteTimeUtc(path); SetEditingMode(false); UpdateTitle(); await RefreshPreviewAsync();
    }
    private void UpdateTitle()
    {
        var name = filePath is null ? "未命名文档.md" : Path.GetFileName(filePath);
        var dirty = Dirty;
        SaveButton.Visibility = editing || dirty ? Visibility.Visible : Visibility.Collapsed;
        var title = (dirty ? "● " : "") + name + " — 墨阅 Markdown";
        if (Title != title) Title = title;
        FileLabel.Text = name + (dirty ? " · 未保存" : "");
        FileLabel.ToolTip = filePath ?? "保存时选择位置";
    }
    private Task RefreshPreviewAsync()
    {
        if (!initialized || preview is null) return Task.CompletedTask;
        debounce.Stop();
        refreshRequested = true;
        // One active render and one latest request; never accumulate old document copies.
        return refreshTask ??= RefreshPreviewLoopAsync();
    }
    private async Task RefreshPreviewLoopAsync()
    {
        await Task.Yield();
        try {
            while (refreshRequested) {
                refreshRequested = false;
                var source = editorText; var directory = baseDirectory;
                try {
                    if (previewRevision == 0) Status.Text = "正在打开文档…";
                    var result = await preview!.RenderPreviewAsync(source, directory);
                    if (source != editorText || directory != baseDirectory) continue;
                    renderedText = source; previewRevision = result.Revision; previewWarnings = result.Warnings;
                    aligningModeScroll = false;
                    if (Outline.ItemsSource is not Heading[] headings || !headings.SequenceEqual(result.Headings)) Outline.ItemsSource = result.Headings;
                    Status.Text = result.Warnings.Length == 0 ? "本地文档 · 预览已更新" : $"预览含 {result.Warnings.Length} 项提示 · 帮助 → 查看当前文档提示";
                    ScheduleScrollSync();
                }
                catch (OperationCanceledException) { /* Superseded by a newer edit. */ }
                catch (Exception ex) { Status.Text = "预览未完成：" + ex.Message; }
            }
        }
        finally { refreshTask = null; }
    }
    private void Editor_TextChanged(object sender, TextChangedEventArgs e)
    {
        ClearSourceHighlight();
        // WPF materializes the whole TextBox string on read. Coalesce input bursts.
        pendingChange = !textPending && e.Changes.Count == 1 ? e.Changes.First() : null;
        textPending = true;
        if (initialized) preview?.InvalidateRender();
        if (initialized && !busy) { debounce.Stop(); debounce.Start(); }
        if (statusQueued) return;
        statusQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => {
            statusQueued = false;
            UpdateShareBanner(editorText);
            UpdateTitle();
            UpdateCursor();
        }));
    }
    private void Editor_SelectionChanged(object sender, RoutedEventArgs e) { if (!textPending) UpdateCursor(); }
    private void UpdateCursor()
    {
        if (CursorStatus is null || StartPanel.Visibility == Visibility.Visible) return;
        if (!editing) { CursorStatus.Text = $"{editorText.Length:N0} 字符   阅读模式   {encoding.WebName.ToUpperInvariant()}   {zoom:P0}"; return; }
        var length = editorText.Length;
        var line = LogicalLine(Editor.CaretIndex);
        CursorStatus.Text = $"{length:N0} 字符   行 {line + 1} : {Editor.CaretIndex - lineStarts[line] + 1}   {encoding.WebName.ToUpperInvariant()}   {zoom:P0}";
    }
    private async Task<bool> ConfirmUnsavedAsync()
    {
        if (!Dirty) return true;
        var choice = MessageBox.Show(this, "当前文档有未保存的修改，要保存后继续吗？", "保存修改", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        return choice == MessageBoxResult.No || (choice == MessageBoxResult.Yes && await SaveAsync(false));
    }
    private async Task<bool> SaveAsync(bool saveAs)
    {
        var path = filePath;
        if (path is null || saveAs)
        {
            var dialog = new SaveFileDialog { Title = "保存 Markdown", Filter = "Markdown 文档 (*.md)|*.md|所有文件 (*.*)|*.*", FileName = path is null ? "未命名文档.md" : Path.GetFileName(path), DefaultExt = ".md", AddExtension = true };
            if (dialog.ShowDialog(this) != true) return false; path = dialog.FileName;
        }
        if (filePath == path && File.Exists(path) && !saveAs && File.GetLastWriteTimeUtc(path) > loadedWriteTimeUtc && loadedWriteTimeUtc != default)
            if (MessageBox.Show(this, "此文件已被其他程序修改。仍要用当前内容覆盖吗？", "文件已更新", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return false;
        await SaveToPathAsync(path);
        return true;
    }
    private async Task SaveToPathAsync(string path)
    {
        using var images = await ClipboardImages.PrepareSaveAsync(Editor.Text, baseDirectory, path);
        var screenshots = preview!.Screenshots;
        var text = await Task.Run(() => screenshots.Serialize(images.Text, encoding, newline));
        await DocumentFiles.WriteAtomicAsync(path, text, encoding);
        images.Committed = true;
        if (Editor.Text != images.Text)
        {
            var caret = Editor.CaretIndex;
            Editor.BeginChange();
            try { Editor.Select(0, Editor.Text.Length); Editor.SelectedText = images.Text; Editor.CaretIndex = Math.Min(caret, Editor.Text.Length); }
            finally { Editor.EndChange(); }
        }
        filePath = path; baseDirectory = Path.GetDirectoryName(path)!; loadedWriteTimeUtc = File.GetLastWriteTimeUtc(path);
        savedText = Editor.Text; UpdateTitle(); Status.Text = "已保存 · " + path; await RefreshPreviewAsync();
    }
    private DateTime loadedWriteTimeUtc;
    private async Task RunAsync(Func<Task> action)
    {
        if (busy || !initialized) return;
        busy = true; debounce.Stop(); ExportButtons.IsEnabled = ModeControls.IsEnabled = DefaultAssociationButton.IsEnabled = false; UndoMenu.IsEnabled = RedoMenu.IsEnabled = false; Editor.IsReadOnly = true;
        try { await action(); }
        catch (Exception ex) { Status.Text = "操作未完成"; MessageBox.Show(this, ex.Message, "操作未完成", MessageBoxButton.OK, MessageBoxImage.Error); }
        finally { busy = false; ExportButtons.IsEnabled = ModeControls.IsEnabled = true; DefaultAssociationButton.IsEnabled=!defaultAssociationAction; Editor.IsReadOnly = !editing; UndoMenu.IsEnabled = RedoMenu.IsEnabled = editing; UpdateCursor(); if (renderedText != editorText && refreshTask is null) debounce.Start(); }
    }
    private async void Open_Click(object sender, RoutedEventArgs e)
    {
        await RunAsync(async () => {
            var dialog = new OpenFileDialog { Title = "打开 Markdown", Filter = "Markdown 文档 (*.md;*.markdown)|*.md;*.markdown|文本文件 (*.txt)|*.txt|所有文件 (*.*)|*.*" };
            if (dialog.ShowDialog(this) == true && await ConfirmUnsavedAsync()) { await LoadFileAsync(dialog.FileName); loadedWriteTimeUtc = File.GetLastWriteTimeUtc(dialog.FileName); }
        });
    }
    private async void New_Click(object sender, RoutedEventArgs e) => await RunAsync(NewDocumentAsync);
    private async Task NewDocumentAsync()
    {
        if (!await ConfirmUnsavedAsync()) return;
        preview!.Screenshots = new();
        filePath = null; baseDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments); encoding = new UTF8Encoding(false); newline = "\n"; loadedWriteTimeUtc = default;
        Editor.Text = ""; savedText = ""; Editor.IsUndoEnabled = false; Editor.IsUndoEnabled = true; SetEditingMode(true); UpdateTitle(); await RefreshPreviewAsync(); Editor.Focus();
    }
    private async void Save_Click(object sender, RoutedEventArgs e) => await RunAsync(async () => { await SaveAsync(false); });
    private async void SaveAs_Click(object sender, RoutedEventArgs e) => await RunAsync(async () => { await SaveAsync(true); });
    private async void Help_Click(object sender, RoutedEventArgs e) => await RunAsync(async () => { if (await ConfirmUnsavedAsync()) await LoadWelcomeAsync(); });
    private void Exit_Click(object sender, RoutedEventArgs e) => Close();
    private async void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (closingApproved) return;
        e.Cancel = true;
        if (busy) { Status.Text = "请等待当前操作完成后再关闭。"; return; }
        await RunAsync(async () => { if (await ConfirmUnsavedAsync()) { closingApproved = true; _ = Dispatcher.BeginInvoke(new Action(Close)); } });
    }
    protected override void OnClosed(EventArgs e) { startupCancellation.Cancel(); debounce.Stop(); scrollSync.Stop(); shareTimer.Stop(); preview?.Dispose(); base.OnClosed(e); }
    private async Task CheckStartupUpdateAsync()
    {
        await Task.Run(UpdateService.CleanupInstalledPackages);
        using var service = new UpdateService();
        var available = await new StartupUpdateChecker(service).CheckOnceAsync(startupCancellation.Token);
        if (available is not null && !startupCancellation.IsCancellationRequested && IsLoaded) ShowStartupUpdate(available);
    }
    private void ShowStartupUpdate(UpdateManifest available)
    {
        startupUpdate = available;
        UpdateNotice.Text = "发现新版本 " + available.Version + "，可下载更新。";
        UpdateBanner.Visibility = Visibility.Visible;
    }
    private void DismissUpdate_Click(object sender, RoutedEventArgs e) => UpdateBanner.Visibility = Visibility.Collapsed;
    private void Window_DragOver(object sender, DragEventArgs e) { e.Effects = !busy && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; }
    private async void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths && paths.Length > 0)
            await RunAsync(async () => { if (await ConfirmUnsavedAsync()) { await LoadFileAsync(paths[0]); loadedWriteTimeUtc = File.GetLastWriteTimeUtc(paths[0]); } });
    }
    private async void OpenLink(string href)
    {
        if (Uri.TryCreate(href, UriKind.Absolute, out var uri) && (uri.Scheme == "http" || uri.Scheme == "https"))
        {
            try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); } catch (Exception ex) { Status.Text = ex.Message; } return;
        }
        await RunAsync(async () => {
            var path = Path.GetFullPath(Uri.UnescapeDataString(href.Split('#')[0]), baseDirectory);
            if (Path.GetExtension(path).Equals(".md", StringComparison.OrdinalIgnoreCase) || Path.GetExtension(path).Equals(".markdown", StringComparison.OrdinalIgnoreCase))
            { if (await ConfirmUnsavedAsync()) { await LoadFileAsync(path); loadedWriteTimeUtc = File.GetLastWriteTimeUtc(path); } }
            else Status.Text = "支持打开网页链接和 Markdown 文档链接。";
        });
    }
    private async void Outline_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Outline.SelectedItem is not Heading item || preview is null) return;
        await preview.ScrollToAsync(item.Id);
        if (!editing) return;
        // Source lines are logical lines, independent of the editor's visual wrapping.
        if (renderedText != editorText) return;
        var index = lineStarts[Math.Clamp(item.Line - 1, 0, lineStarts.Length - 1)];
        Editor.CaretIndex = index; var visualLine = Editor.GetLineIndexFromCharacterIndex(index); if (visualLine >= 0) Editor.ScrollToLine(visualLine);
    }
    private void Find_Click(object sender, RoutedEventArgs e) { FindPanel.Visibility = Visibility.Visible; FindText.Focus(); FindText.SelectAll(); }
    private void CloseFind_Click(object sender, RoutedEventArgs e) { FindPanel.Visibility = Visibility.Collapsed; if (editing) Editor.Focus(); else Preview.Focus(); }
    private void FindText_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) FindNext_Click(sender, e); if (e.Key == Key.Escape) CloseFind_Click(sender, e); }
    private async void FindNext_Click(object sender, RoutedEventArgs e)
    {
        var query = FindText.Text; if (query.Length == 0) return;
        if (!editing && preview is not null)
        {
            var found = await preview.FindAsync(query); Status.Text = found ? "已定位：“" + query + "”" : "未找到：“" + query + "”"; return;
        }
        var start = Math.Min(Editor.SelectionStart + Editor.SelectionLength, Editor.Text.Length);
        var index = Editor.Text.IndexOf(query, start, StringComparison.CurrentCultureIgnoreCase); if (index < 0) index = Editor.Text.IndexOf(query, StringComparison.CurrentCultureIgnoreCase);
        if (index < 0) { Status.Text = "未找到：“" + query + "”"; return; }
        Editor.Focus(); Editor.Select(index, query.Length); var line = Editor.GetLineIndexFromCharacterIndex(index); if (line >= 0) Editor.ScrollToLine(line); Status.Text = "已定位：“" + query + "”";
    }
    private void SetZoom(double value) { zoom = Math.Clamp(value, 0.6, 2); Editor.FontSize = 14 * zoom; if (Preview.CoreWebView2 is not null) Preview.ZoomFactor = zoom; UpdateCursor(); }
    private void ZoomIn_Click(object sender, RoutedEventArgs e) => SetZoom(zoom + .1);
    private void ZoomOut_Click(object sender, RoutedEventArgs e) => SetZoom(zoom - .1);
    private void ZoomReset_Click(object sender, RoutedEventArgs e) => SetZoom(1);
    private void Warnings_Click(object sender, RoutedEventArgs e) => MessageBox.Show(this, previewWarnings.Length > 0 ? string.Join("\n\n", previewWarnings) : "当前预览没有发现转换提示。", "文档提示", MessageBoxButton.OK, previewWarnings.Length > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
    private void About_Click(object sender, RoutedEventArgs e) => MessageBox.Show(this, "墨阅 Markdown " + UpdateService.CurrentVersion.ToString(3) + "\n\n本地阅读、编辑与导出。\nHTML · PDF · Word\n\n使用文件菜单或 Ctrl+O 打开文档。\n第三方组件许可见安装目录 THIRD-PARTY-NOTICES.txt。", "关于墨阅");
    private void Update_Click(object sender, RoutedEventArgs e)
    {
        if (busy || !initialized) return;
        new UpdateWindow(ConfirmUnsavedAsync, () => { closingApproved = true; Close(); }, startupUpdate, () => filePath) { Owner = this }.ShowDialog();
        startupUpdate = null; UpdateBanner.Visibility = Visibility.Collapsed;
    }
    private void HandleShortcuts(object sender, KeyEventArgs e)
    {
        if (!initialized) return;
        if (StartPanel.Visibility == Visibility.Visible && e.Key is not (Key.O or Key.N)) return;
        if (!busy && e.Key == Key.F2 && Keyboard.Modifiers == ModifierKeys.None) { SetEditingMode(!editing); e.Handled = true; return; }
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0 || busy) return;
        if (e.Key == Key.N) New_Click(sender, e);
        else if (e.Key == Key.O) Open_Click(sender, e);
        else if (e.Key == Key.S) { if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) SaveAs_Click(sender, e); else Save_Click(sender, e); }
        else if (e.Key == Key.F) Find_Click(sender, e);
        else if (e.Key is Key.OemPlus or Key.Add) SetZoom(zoom + .1);
        else if (e.Key is Key.OemMinus or Key.Subtract) SetZoom(zoom - .1);
        else if (e.Key == Key.D0) SetZoom(1);
        else return; e.Handled = true;
    }
    private void ShowExports_Click(object sender, RoutedEventArgs e)
    {
        ExportButton.ContextMenu.PlacementTarget = ExportButton;
        ExportButton.ContextMenu.IsOpen = true;
    }
    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        var format = (string)((MenuItem)sender).Tag;
        await RunAsync(async () => {
            if (format == "pdf")
            {
                var options = new PdfExportWindow(pdfLandscape) { Owner = this };
                if (options.ShowDialog() != true) return;
                pdfLandscape = options.Landscape;
            }
            var dialog = new SaveFileDialog { Title = "导出 " + format.ToUpperInvariant(), Filter = $"{format.ToUpperInvariant()} 文件 (*.{format})|*.{format}", DefaultExt = "." + format, AddExtension = true, FileName = Path.GetFileNameWithoutExtension(filePath ?? "文档.md") + "." + format };
            if (dialog.ShowDialog(this) != true) return;
            BeginExportNotice(format);
            try
            {
                // Paint the notice before preparing a potentially large document.
                await Dispatcher.Yield(DispatcherPriority.Background);
                if (refreshTask is not null) await refreshTask;
                var source = Editor.Text; snapshot = await preview!.RenderAsync(source, baseDirectory); Outline.ItemsSource = snapshot.Headings;
                previewRevision = snapshot.Revision; previewWarnings = snapshot.Warnings; renderedText = source;
                if (snapshot.Warnings.Length > 0 && MessageBox.Show(this, string.Join("\n\n", snapshot.Warnings.Take(8)) + "\n\n输出可能不完整。仍然继续导出吗？", "发现文档问题", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                {
                    EndExportNotice("已取消导出", "文档存在提示，本次未写入导出文件。");
                    Status.Text = "已取消导出，请先处理文档提示。"; return;
                }
                UpdateExportStage("正在生成 " + format.ToUpperInvariant() + " 文件，请稍候…");
                await Dispatcher.Yield(DispatcherPriority.Background);
                var warnings = snapshot.Warnings;
                if (format == "html") await exporter!.SaveHtmlAsync(dialog.FileName, snapshot, Path.GetFileNameWithoutExtension(filePath ?? "文档"));
                else if (format == "pdf") await preview.SavePdfAsync(dialog.FileName, pdfLandscape);
                else warnings = (await exporter!.SaveWordAsync(dialog.FileName, source, snapshot, new Progress<string>(UpdateExportStage))).Warnings;
                EndExportNotice(warnings.Length == 0 ? format.ToUpperInvariant() + " 导出完成" : $"{format.ToUpperInvariant()} 已导出，含 {warnings.Length} 项提示", dialog.FileName, dialog.FileName);
                Status.Text = warnings.Length == 0 ? "已导出 · " + dialog.FileName : $"已导出（含 {warnings.Length} 项提示，请检查）· {dialog.FileName}";
                if (warnings.Length > 0) MessageBox.Show(this, "文件已生成，但含以下问题：\n\n" + string.Join("\n\n", warnings), "导出含提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            catch (Exception ex)
            {
                EndExportNotice("导出未完成", ex.Message);
                throw;
            }
        });
    }
    private string VerificationOutput => args.SkipWhile(s => s != "--out").Skip(1).FirstOrDefault() ?? Path.Combine(AppContext.BaseDirectory, "Verification");
    private async Task VerifyAsync()
    {
        busy = true; debounce.Stop(); Editor.IsReadOnly = true;
        var input = args.SkipWhile(s => s != "--verify").Skip(1).FirstOrDefault() ?? throw new IOException("缺少验收文档路径。");
        var output = Path.GetFullPath(VerificationOutput); Directory.CreateDirectory(output);
        var doc = await DocumentFiles.ReadAsync(input); Editor.Text = doc.Text; savedText = Editor.Text; filePath = Path.GetFullPath(input); baseDirectory = Path.GetDirectoryName(filePath)!; UpdateTitle();
        snapshot = await preview!.RenderAsync(doc.Text, baseDirectory); Outline.ItemsSource = snapshot.Headings;
        await exporter!.SaveHtmlAsync(Path.Combine(output, "document.html"), snapshot, "墨阅导出验收");
        await preview.SavePdfAsync(Path.Combine(output, "document.pdf"), false);
        await preview.SavePdfAsync(Path.Combine(output, "document-landscape.pdf"), true);
        var word = await exporter.SaveWordAsync(Path.Combine(output, "document.docx"), doc.Text, snapshot);
        await preview.CaptureAsync(Path.Combine(output, "preview.png"));
        // Exercise the real file service with non-ASCII paths and a save/read cycle.
        var roundtrip = Path.Combine(output, "中文 保存往返.md"); await DocumentFiles.WriteAtomicAsync(roundtrip, doc.Text, doc.Encoding); var reopened = await DocumentFiles.ReadAsync(roundtrip);
        if (reopened.Text != doc.Text) throw new IOException("保存后重读的内容不一致。");
        var report = new { status = word.Warnings.Length == 0 ? "passed" : "warnings", input, imageCount = snapshot.Images.Length, diagramCount = snapshot.Diagrams.Count(d => d.Png is not null), headingCount = snapshot.Headings.Length, warnings = word.Warnings, roundtrip = true };
        await File.WriteAllTextAsync(Path.Combine(output, "report.json"), JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
        closingApproved = true; Application.Current.Shutdown(word.Warnings.Length == 0 ? 0 : 2);
    }
    private async Task VerifyModesAsync()
    {
        var output = Path.GetFullPath(VerificationOutput); Directory.CreateDirectory(output);
        var checks = new List<string>();
        void Check(bool value, string label) { if (!value) throw new IOException(label); checks.Add(label); }
        ShowStart(); UpdateLayout();
        Check(StartOpen.IsVisible && !Workspace.IsVisible && !Dirty && previewRevision == 0, "start screen offers open without rendering a sample document");
        var content = (FrameworkElement)Content;
        var startImage = new System.Windows.Media.Imaging.RenderTargetBitmap((int)content.ActualWidth, (int)content.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        startImage.Render(content);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(startImage));
        using (var file = File.Create(Path.Combine(output, "start.png"))) encoder.Save(file);
        await RunAsync(NewDocumentAsync); UpdateLayout();
        Check(editing && Editor.Text.Length == 0 && !Dirty && SaveButton.IsVisible && !OutlinePanel.IsVisible && previewRevision > 0, "new opens an empty editor without sample text or sidebar");
        await LoadWelcomeAsync(); UpdateLayout();
        Check(!StartPanel.IsVisible && OutlinePanel.IsVisible && !SaveButton.IsVisible, "guide opens with outline and no unnecessary save action");
        ShowExports_Click(this, new RoutedEventArgs());
        Check(ExportButton.ContextMenu.IsOpen && ExportButton.ContextMenu.Items.Cast<MenuItem>().Select(i => (string)i.Tag).SequenceEqual(["html", "pdf", "docx"]), "one export menu offers all three formats");
        ExportButton.ContextMenu.IsOpen = false;
        Check(!editing && ReadModeButton.IsChecked == true && SourcePane.Visibility == Visibility.Collapsed && Editor.IsReadOnly && SourceColumn.ActualWidth == 0, "guide defaults to full-width read-only mode");
        Check(await preview!.FindAsync("快捷键"), "reading-mode find locates rendered text");
        EditModeButton.IsChecked = true; DocumentLayout.UpdateLayout();
        Check(editing && SaveButton.IsVisible && SourcePane.IsVisible && SourceColumn.ActualWidth >= 250 && !Editor.IsReadOnly, "edit selector reveals editable source and preview");
        Width = MinWidth; UpdateLayout();
        Check(ExportButtons.ActualWidth >= ExportButtons.DesiredSize.Width && ExportButton.TranslatePoint(new Point(ExportButton.ActualWidth, 0), DocumentBar).X < DocumentBar.ActualWidth, "toolbar fits at minimum window width");
        var original = Editor.Text; Editor.AppendText("\n模式切换保留修改测试");
        Check(Dirty, "editing marks the document as modified");
        ReadModeButton.IsChecked = true;
        Check(!editing && SaveButton.IsVisible && Editor.IsReadOnly && Editor.Text.EndsWith("模式切换保留修改测试") && Dirty, "returning to reading preserves unsaved edits");
        await RefreshPreviewAsync();
        Check(await preview.FindAsync("模式切换保留修改测试"), "reading displays the current unsaved content");
        EditModeButton.IsChecked = true; Editor.Undo();
        Check(Editor.Text == original && !Dirty, "undo history survives mode switches");
        await LoadFileAsync(Path.Combine(AppContext.BaseDirectory, "Samples", "综合验收.md"));
        Check(!editing && Editor.IsReadOnly, "opening a document resets to reading mode");
        await RunAsync(() => Task.CompletedTask);
        Check(!editing && Editor.IsReadOnly && ModeControls.IsEnabled, "finishing file operations preserves read-only mode");
        Check(UpdateBanner.Visibility == Visibility.Collapsed, "update notice stays hidden until a newer version is found");
        var update = new UpdateManifest($"{UpdateService.CurrentVersion.Major}.{UpdateService.CurrentVersion.Minor}.{UpdateService.CurrentVersion.Build + 1}", "https://example.com/setup.exe", new string('a', 64), "启动更新通知验证");
        ShowStartupUpdate(update);
        Check(UpdateBanner.Visibility == Visibility.Visible && UpdateNotice.Text.Contains(update.Version) && !editing && !Dirty, "startup update notice leaves document and reading mode intact");
        {
            var updateWindow = new UpdateWindow(ConfirmUnsavedAsync, () => { }, update);
            Check(updateWindow.InstallButton.IsEnabled && updateWindow.Info.Text.Contains(update.Version), "startup notice opens update details ready for an explicit download");
            updateWindow.SourceText.Text = "https://example.com/other.json";
            Check(!updateWindow.InstallButton.IsEnabled, "changing update source invalidates the offered package");
            updateWindow.Close();
        }
        DismissUpdate_Click(this, new RoutedEventArgs());
        Check(UpdateBanner.Visibility == Visibility.Collapsed && !editing, "dismissing update notice keeps reading uninterrupted");
        await preview.CaptureAsync(Path.Combine(output, "reading-preview.png"));
        await File.WriteAllTextAsync(Path.Combine(output, "mode-report.json"), JsonSerializer.Serialize(new { status = "passed", checks }, new JsonSerializerOptions { WriteIndented = true }));
        closingApproved = true; Application.Current.Shutdown(0);
    }
    private void WriteVerificationError(Exception ex)
    {
        Directory.CreateDirectory(VerificationOutput); File.WriteAllText(Path.Combine(VerificationOutput, "error.txt"), ex.ToString());
    }
}
