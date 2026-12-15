using System.Windows;
using System.Windows.Input;

namespace Inkstone;

public partial class MainWindow
{
    private Func<IDataObject?> readClipboard = Clipboard.GetDataObject;
    private void Editor_CanPaste(object sender, CanExecuteRoutedEventArgs e)
    {
        if (e.Command != ApplicationCommands.Paste) return;
        if (!editing || busy || !initialized || Editor.IsReadOnly) { e.CanExecute = false; e.Handled = true; return; }
        try { if (!ClipboardImages.ContainsImage(readClipboard())) return; }
        catch (System.Runtime.InteropServices.ExternalException) { /* Let execution display a useful retry message. */ }
        e.CanExecute = true; e.Handled = true;
    }
    private async void Editor_Paste(object sender, ExecutedRoutedEventArgs e)
    {
        if (e.Command != ApplicationCommands.Paste || !editing || busy || !initialized || Editor.IsReadOnly) return;
        IDataObject? data;
        try { data = readClipboard(); if (!ClipboardImages.ContainsImage(data)) return; }
        catch (Exception ex) { e.Handled = true; Status.Text = "无法读取剪贴板，请重新复制后粘贴：" + ex.Message; return; }
        e.Handled = true;
        await RunAsync(async () =>
        {
            try { await PasteImageAsync(data!); }
            catch (Exception ex) { Status.Text = "粘贴图片未完成：" + ex.Message; }
        });
        Editor.Focus();
    }
    private void Editor_Copying(object sender, DataObjectCopyingEventArgs e)
    {
        if (preview is null || !Editor.SelectedText.Contains("inkstone-png-", StringComparison.Ordinal)) return;
        try
        {
            var expanded = preview.Screenshots.Expand(Editor.SelectedText);
            e.DataObject.SetData(DataFormats.UnicodeText, expanded);
            e.DataObject.SetData(DataFormats.Text, expanded);
        }
        catch (Exception ex) { e.CancelCommand(); Status.Text = "复制未完成：" + ex.Message; }
    }

    private void Editor_PastingText(object sender, DataObjectPastingEventArgs e)
    {
        if (preview is null || e.IsDragDrop || e.FormatToApply != DataFormats.UnicodeText) return;
        if (e.DataObject.GetData(DataFormats.UnicodeText) is not string text || !text.Contains("(<data:image/png;base64,", StringComparison.Ordinal)) return;
        var compact = preview.Screenshots.Compact(text);
        if (compact == text) return;
        e.DataObject = new DataObject(DataFormats.UnicodeText, compact);
        e.FormatToApply = DataFormats.UnicodeText;
    }

    private async Task PasteImageAsync(IDataObject data)
    {
        var start = Editor.SelectionStart; var length = Editor.SelectionLength;
        var bitmap = ClipboardImages.Read(data);
        var png = await Task.Run(() => EmbeddedScreenshots.ToDataUrl(ClipboardImages.Encode(bitmap)));
        var images = preview!.Screenshots;
        var key = images.Add(png);
        try
        {
            var before = Editor.Text[..start]; var after = Editor.Text[(start + length)..];
            var prefix = before.Length == 0 || before.EndsWith("\n\n", StringComparison.Ordinal) ? "" : before.EndsWith('\n') ? "\n" : "\n\n";
            var suffix = after.StartsWith("\n\n", StringComparison.Ordinal) ? "" : after.StartsWith('\n') ? "\n" : "\n\n";
            var insertion = prefix + "![截图](<" + key + ">)" + suffix;
            var wasReadOnly = Editor.IsReadOnly;
            Editor.IsReadOnly = false;
            Editor.LockCurrentUndoUnit();
            Editor.BeginChange();
            try { Editor.Select(start, length); Editor.SelectedText = insertion; Editor.CaretIndex = start + insertion.Length; }
            finally { Editor.EndChange(); Editor.LockCurrentUndoUnit(); Editor.IsReadOnly = wasReadOnly; }
        }
        catch { images.Remove(key); throw; }
        await RefreshPreviewAsync();
        Status.Text = "已粘贴截图 · 保存时将嵌入 Markdown 文件";
    }
}
