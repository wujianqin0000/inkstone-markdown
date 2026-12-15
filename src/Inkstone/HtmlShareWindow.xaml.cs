using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;

namespace Inkstone;

public partial class HtmlShareWindow : Window
{
    private readonly Func<int,Action<string>,CancellationToken,Task<SharedPage>> publish;
    private readonly Action<string> copy;
    private CancellationTokenSource? pending;
    private int Days => Duration.SelectedIndex switch { 1 => 3, 2 => 1, _ => 7 };

    internal HtmlShareWindow(Func<int,Action<string>,CancellationToken,Task<SharedPage>> publish,
        Action<string>? copy = null)
    {
        this.publish = publish;
        this.copy = copy ?? Clipboard.SetText;
        InitializeComponent();
    }

    private async void Generate_Click(object sender, RoutedEventArgs e)
    {
        if (pending != null) return;
        if (Link.Text.Length > 0) { CopyLink(); return; }
        using var cancel = pending = new CancellationTokenSource();
        Settings.IsEnabled = Generate.IsEnabled = false;
        Activity.Visibility = Visibility.Visible;
        Activity.IsIndeterminate = true;
        try
        {
            var page = await publish(Days, message => Feedback.Text = message, cancel.Token);
            Settings.Visibility = Visibility.Collapsed;
            Result.Visibility = OpenPage.Visibility = Visibility.Visible;
            Dismiss.Content = "完成";
            Generate.Content = "复制链接";
            Heading.Text = "网页链接已生成";
            Link.Text = page.Url;
            Deadline.Text = page.ExpiresAt is { } expiry ? $"有效至 {expiry.ToLocalTime():yyyy-MM-dd HH:mm}（本地时间）" : "网页未设置到期时间";
            if (page.LifetimeMatches) CopyLink();
            else Feedback.Text = "平台返回的期限与选择不同。请核对上方实际期限，链接尚未复制。";
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        { Feedback.Text = "已取消。如果上传已发出，网页可能已生成。"; }
        catch (IOException ex) { Feedback.Text = ex.Message; }
        catch (Exception) { Feedback.Text = "未取得有效链接。请检查预览、网络和托管服务状态。若已发出上传请求，网页可能已生成。"; }
        finally
        {
            pending = null;
            Activity.IsIndeterminate = false;
            Activity.Visibility = Visibility.Collapsed;
            Settings.IsEnabled = Generate.IsEnabled = true;
        }
    }

    private void CopyLink()
    {
        try { copy(Link.Text); Feedback.Text = "链接已复制，可以直接粘贴给对方。"; }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            Link.Focus(); Link.SelectAll();
            Feedback.Text = "剪贴板被占用，请按 Ctrl+C 复制上方链接。";
        }
    }
    private void OnClosing(object sender, CancelEventArgs e)
    {
        if (pending == null) return;
        e.Cancel = true;
        pending.Cancel();
        Feedback.Text = "正在取消…";
    }
    private void Dismiss_Click(object sender, RoutedEventArgs e) => Close();
    private void OpenPage_Click(object sender, RoutedEventArgs e) => Browse(Link.Text);
    private void Browse(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch { Feedback.Text = "请用浏览器打开 " + url; }
    }
}
