using System.Diagnostics;
using System.IO;
using System.Windows;

namespace Inkstone;

public partial class MainWindow
{
    private string? exportedFile;

    private void BeginExportNotice(string format)
    {
        exportedFile = null;
        ExportNoticeTitle.Text = "正在导出 " + format.ToUpperInvariant() + "…";
        ExportNotice.Visibility = ExportProgress.Visibility = Visibility.Visible;
        ExportProgress.IsIndeterminate = true;
        ExportFolderButton.Visibility = ExportNoticeClose.Visibility = Visibility.Collapsed;
        UpdateExportStage("正在准备文档、图片、公式和流程图，请稍候…");
    }

    private void UpdateExportStage(string message)
    {
        ExportNoticeDetail.Text = message;
        ExportNoticeDetail.ToolTip = message;
        Status.Text = message;
    }

    private void EndExportNotice(string title, string detail, string? path = null)
    {
        ExportProgress.IsIndeterminate = false;
        ExportProgress.Visibility = Visibility.Collapsed;
        exportedFile = path;
        ExportNoticeTitle.Text = title;
        ExportNoticeDetail.Text = detail;
        ExportNoticeDetail.ToolTip = detail;
        ExportFolderButton.Visibility = path is null ? Visibility.Collapsed : Visibility.Visible;
        ExportNoticeClose.Visibility = Visibility.Visible;
    }

    private void CloseExportNotice_Click(object sender, RoutedEventArgs e) => ExportNotice.Visibility = Visibility.Collapsed;

    private void ExportFolder_Click(object sender, RoutedEventArgs e)
    {
        if (exportedFile is null) return;
        try { Process.Start(new ProcessStartInfo(Path.GetDirectoryName(exportedFile)!) { UseShellExecute = true }); }
        catch (Exception ex) { MessageBox.Show(this, "无法打开文件夹：" + ex.Message, "墨阅 Markdown", MessageBoxButton.OK, MessageBoxImage.Information); }
    }
}
