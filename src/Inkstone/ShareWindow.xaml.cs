using System.Diagnostics;
using System.Windows;

namespace Inkstone;

public partial class ShareWindow : Window
{
    internal int Days => Lifetime.SelectedIndex switch { 1 => 15, 2 => 30, 3 => TemporaryShare.Permanent, _ => 7 };
    internal string ApiKey => Secret.Password.Trim();

    internal ShareWindow(int count, string key)
    {
        InitializeComponent();
        Scope.Text = $"将 {count} 张不同的内嵌截图上传至 ImgBB，另存一份使用图片链接的 .md。正文和原稿留在本机，已有外链保持不变。";
        Secret.Password = key;
    }

    private void GetKey_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("https://api.imgbb.com/") { UseShellExecute = true }); }
        catch { MessageBox.Show(this, "请用浏览器访问 https://api.imgbb.com/ 获取密钥。"); }
    }

    private void Secret_Changed(object sender, RoutedEventArgs e) => Confirm.IsEnabled = ApiKey.Length > 0;
    private void Confirm_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
