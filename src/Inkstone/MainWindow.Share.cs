using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Inkstone;

public partial class MainWindow
{
    private readonly DispatcherTimer shareTimer = new() { Interval = TimeSpan.FromMinutes(1) };
    private CancellationTokenSource? shareCancellation;

    private void UpdateShareBanner(string source)
    {
        if (ShareBanner is null) return;
        if (!TemporaryShare.IsShare(source))
        {
            shareTimer.Stop();
            ShareBanner.Visibility = Visibility.Collapsed;
            return;
        }
        ShareBanner.Visibility = Visibility.Visible;
        if (TemporaryShare.Expiry(source) is not { } expiry)
        {
            shareTimer.Stop();
            ShareExpiry.Text = "永久分享 · 图片不自动删除。离线阅读或长期保存，请转存为本地文档。";
            return;
        }
        var remaining = expiry - DateTimeOffset.UtcNow;
        var when = expiry.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
        if (remaining <= TimeSpan.Zero)
        {
            shareTimer.Stop();
            ShareExpiry.Text = $"临时图片已于 {when} 到期。如无法转存，请联系发送者重新分享。";
            return;
        }
        if (!shareTimer.IsEnabled) shareTimer.Start();
        var left = remaining.TotalHours >= 24 ? $"{remaining.Days} 天 {remaining.Hours} 小时" :
            remaining.TotalHours >= 1 ? $"{remaining.Hours} 小时 {remaining.Minutes} 分钟" : $"{Math.Ceiling(remaining.TotalMinutes)} 分钟";
        ShareExpiry.Text = $"临时图片还剩 {left}，预计 {when} 到期。请及时转存，已有外链不受影响。";
    }


    private async void Share_Click(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        if (string.IsNullOrWhiteSpace(editorText)) throw new IOException("文档为空，请先添加内容。");
        var dialog = new HtmlShareWindow(PublishPageAsync) { Owner = this };
        dialog.ShowDialog();
        if (renderedText != editorText) await RefreshPreviewAsync();
    });

    private async Task<SharedPage> PublishPageAsync(int days, Action<string> report, CancellationToken ct)
    {
        report("正在生成 HTML，嵌入图片、公式和流程图…");
        await Dispatcher.Yield(DispatcherPriority.Background);
        if (refreshTask is not null) await refreshTask;
        ct.ThrowIfCancellationRequested();
        var source = editorText;
        var page = await preview!.RenderAsync(source, baseDirectory);
        ct.ThrowIfCancellationRequested();
        if (source != editorText) throw new IOException("文档内容已改变，请重新生成链接。");
        Outline.ItemsSource = page.Headings;
        previewRevision = page.Revision; previewWarnings = page.Warnings; renderedText = source;
        var html = await Task.Run(() => HtmlShare.Build(exporter!, page), ct);
        report("正在连接 DropHTML，生成网页链接…");
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
            { Timeout = TimeSpan.FromSeconds(90), MaxResponseContentBufferSize = 128 * 1024 };
        return await Task.Run(() => HtmlShare.PublishAsync(http, html, days, ct), ct);
    }

    private async void KeepShare_Click(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        if (!TemporaryShare.IsShare(editorText)) throw new IOException("请先打开墨阅生成的分享版。");
        var source = preview!.Screenshots.Expand(editorText);
        const string title = "转存为本地文档";
        var name = Path.GetFileNameWithoutExtension(filePath ?? "文档.md");
        var dialog = new SaveFileDialog {
            Title = title + " · 选择新文件", DefaultExt = ".md", Filter = "Markdown 文档 (*.md)|*.md",
            FileName = name + "（本地）.md", OverwritePrompt = false
        };
        if (dialog.ShowDialog(this) != true) return;
        var path = dialog.FileName;
        if (File.Exists(path) || !string.Equals(Path.GetExtension(path), ".md", StringComparison.OrdinalIgnoreCase))
            throw new IOException("请为副本选择未使用的 .md 文件名，避免覆盖原稿或其他文档。");
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
            { Timeout = TimeSpan.FromSeconds(90), MaxResponseContentBufferSize = ClipboardImages.MaxBytes };
        using var cancel = shareCancellation = new CancellationTokenSource();
        BeginExportNotice("Markdown");
        ExportNoticeTitle.Text = title;
        CancelShare.Visibility = Visibility.Visible;
        var progress = new Progress<string>(message => { if (shareCancellation == cancel) UpdateExportStage(message); });
        try
        {
            var content = await Task.Run(() => TemporaryShare.RestoreAsync(http, source, ((IProgress<string>)progress).Report, cancel.Token));
            await TemporaryShare.SaveCopyAsync(path, content, cancel.Token);
            const string summary = "已转存分享图片 · 原有外链保持不变";
            EndExportNotice(summary, path, path);
            Status.Text = summary;
        }
        catch (Exception ex)
        {
            var reason = cancel.IsCancellationRequested ? "操作已取消" : ex switch {
                HttpRequestException or TaskCanceledException => "连接图床失败或超时，请检查网络后重试。",
                _ => ex.Message
            };
            Status.Text = title + "未完成";
            EndExportNotice(Status.Text, reason + " 原文档已保留。");
        }
        finally { shareCancellation = null; CancelShare.Visibility = Visibility.Collapsed; }
    });

    private void CancelShare_Click(object sender, RoutedEventArgs e) => shareCancellation?.Cancel();
}
