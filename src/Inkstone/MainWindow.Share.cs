using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Inkstone;

public partial class MainWindow
{
    private readonly DispatcherTimer shareTimer = new() { Interval = TimeSpan.FromMinutes(1) };
    private string shareKey = "";
    private CancellationTokenSource? shareCancellation;

    private void UpdateShareBanner()
    {
        if (ShareBanner is null) return;
        if (!TemporaryShare.IsShare(editorText))
        {
            shareTimer.Stop();
            ShareBanner.Visibility = Visibility.Collapsed;
            return;
        }
        ShareBanner.Visibility = Visibility.Visible;
        if (TemporaryShare.Expiry(editorText) is not { } expiry)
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
        if (TemporaryShare.IsShare(editorText)) throw new IOException("请从本地原稿重新分享，或先转存为本地文档。");
        if (filePath == null || Dirty)
        {
            if (MessageBox.Show(this, "分享前需要先保存本地原稿。现在保存吗？", "在线分享", MessageBoxButton.OKCancel) != MessageBoxResult.OK ||
                !await SaveAsync(false)) return;
        }
        if (!File.Exists(filePath) || File.GetLastWriteTimeUtc(filePath) != loadedWriteTimeUtc)
            throw new IOException("原稿已在外部更改或移动，请重新打开后分享。");
        await RefreshPreviewAsync();
        if (renderedText != editorText) throw new IOException("预览未完成，请稍后重试。");
        var sources = JsonSerializer.Deserialize<string[]>(await Preview.ExecuteScriptAsync("window.ink.shareSources()"))
            ?? throw new IOException("预览中有无法读取的图片，请修复后再分享。");
        var screenshots = preview!.Screenshots;
        var source = editorText;
        var images = TemporaryShare.Collect(source, screenshots, sources);
        var dialog = new ShareWindow(images.Values.Distinct().Count(), shareKey) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        shareKey = dialog.ApiKey;
        var days = dialog.Days;
        await WriteShareAsync(days, async (http, report, ct) =>
        {
            var content = await TemporaryShare.CreateAsync(http, shareKey, days, source, images, report, ct);
            return screenshots.Expand(content);
        });
    });

    private async void KeepShare_Click(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        if (!TemporaryShare.IsShare(editorText)) throw new IOException("请先打开墨阅生成的分享版。");
        var source = preview!.Screenshots.Expand(editorText);
        await WriteShareAsync(null, (http, report, ct) => TemporaryShare.RestoreAsync(http, source, report, ct));
    });

    private void CancelShare_Click(object sender, RoutedEventArgs e) => shareCancellation?.Cancel();

    private async Task WriteShareAsync(int? days, Func<HttpClient,Action<string>,CancellationToken,Task<string>> transform)
    {
        var upload = days.HasValue;
        var title = days switch { null => "转存为本地文档", TemporaryShare.Permanent => "永久分享", _ => "临时分享" };
        var name = Path.GetFileNameWithoutExtension(filePath ?? "文档.md");
        var dialog = new SaveFileDialog {
            Title = title + " · 选择新文件", DefaultExt = ".md", Filter = "Markdown 文档 (*.md)|*.md",
            FileName = name + (upload ? $"（{title}）" : "（本地）") + ".md", OverwritePrompt = false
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
            var content = await Task.Run(() => transform(http, ((IProgress<string>)progress).Report, cancel.Token));
            await TemporaryShare.SaveCopyAsync(path, content, cancel.Token);
            var summary = days switch
            {
                null => "已转存分享图片 · 原有外链保持不变",
                TemporaryShare.Permanent => "永久分享版已生成 · 图片不自动删除，请保留本地原稿",
                _ => $"分享版已生成 · 图片预计 {TemporaryShare.Expiry(content)?.ToLocalTime():yyyy-MM-dd HH:mm} 到期"
            };
            EndExportNotice(summary, path, path);
            Status.Text = summary;
        }
        catch (Exception ex)
        {
            var reason = cancel.IsCancellationRequested ? "操作已取消" : ex switch {
                HttpRequestException or TaskCanceledException => "连接图床失败或超时，请检查网络后重试。",
                JsonException or KeyNotFoundException or InvalidOperationException => "图床响应异常，请检查密钥和上传记录。",
                _ => ex.Message
            };
            Status.Text = title + "未完成";
            EndExportNotice(Status.Text, reason + " 原文档已保留。" + (upload ? "如已有图片上传，请在 ImgBB 核对记录并手动删除不需要的图片。" : ""));
        }
        finally { shareCancellation = null; CancelShare.Visibility = Visibility.Collapsed; }
    }
}
