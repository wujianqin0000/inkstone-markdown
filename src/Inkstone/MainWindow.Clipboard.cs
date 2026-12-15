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
    private async Task PasteImageAsync(IDataObject data, Func<Task<bool>>? saveUnsaved = null)
    {
        var start = Editor.SelectionStart; var length = Editor.SelectionLength;
        var bitmap = ClipboardImages.Read(data);
        var png = await Task.Run(() => ClipboardImages.Encode(bitmap));
        if (filePath is null)
        {
            Status.Text = "请先保存 Markdown，图片将保存在文档旁的附件文件夹。";
            if (!await (saveUnsaved?.Invoke() ?? SaveAsync(false))) return;
            if (filePath is null) throw new System.IO.IOException("请先选择 Markdown 的保存位置。");
        }
        var image = await ClipboardImages.WriteAsync(filePath, png);
        try
        {
            var before = Editor.Text[..start]; var after = Editor.Text[(start + length)..];
            var prefix = before.Length == 0 || before.EndsWith("\n\n", StringComparison.Ordinal) ? "" : before.EndsWith('\n') ? "\n" : "\n\n";
            var suffix = after.StartsWith("\n\n", StringComparison.Ordinal) ? "" : after.StartsWith('\n') ? "\n" : "\n\n";
            var insertion = prefix + "![截图](<" + image.Url + ">)" + suffix;
            var wasReadOnly = Editor.IsReadOnly;
            Editor.IsReadOnly = false;
            Editor.LockCurrentUndoUnit();
            Editor.BeginChange();
            try { Editor.Select(start, length); Editor.SelectedText = insertion; Editor.CaretIndex = start + insertion.Length; }
            finally { Editor.EndChange(); Editor.LockCurrentUndoUnit(); Editor.IsReadOnly = wasReadOnly; }
        }
        catch { ClipboardImages.TryDelete(image.Path); throw; }
        await RefreshPreviewAsync();
        Status.Text = "已粘贴图片 · " + image.Path;
    }
}
