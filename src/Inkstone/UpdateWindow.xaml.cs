using System.Diagnostics;
using System.IO;
using System.Windows;

namespace Inkstone;
public partial class UpdateWindow : Window
{
    private readonly UpdateService service = new();
    private readonly Func<Task<bool>> confirmSaved;
    private readonly Action finish;
    private readonly Func<string?> currentDocument;
    private UpdateManifest? manifest;
    private CancellationTokenSource? cancellation;
    private bool active;
    public UpdateWindow(Func<Task<bool>> confirmSaved, Action finish, UpdateManifest? availableUpdate = null, Func<string?>? currentDocument = null)
    {
        this.confirmSaved = confirmSaved; this.finish = finish; this.currentDocument = currentDocument ?? (() => null); InitializeComponent();
        VersionLabel.Text = "当前版本 " + UpdateService.CurrentVersion.ToString(3);
        SourceText.Text = UpdateService.ReadSource(); Info.Text = "已内置墨阅 GitHub 更新源，也可修改为其他 HTTPS 更新清单地址。安装包下载完成后将核对 SHA-256。";
        if (availableUpdate is not null && UpdateService.IsNewer(availableUpdate)) { manifest = availableUpdate; ShowManifest(); SetActive(false); }
        SourceText.TextChanged += (_, _) => { manifest = null; InstallButton.IsEnabled = false; Info.Text = "地址已修改，请重新检查更新。"; };
        Closing += (_, e) => { if (active) { cancellation?.Cancel(); e.Cancel = true; Info.Text = "正在取消，请稍候…"; } };
        Closed += (_, _) => { cancellation?.Dispose(); service.Dispose(); };
    }
    private void ShowManifest() {
        var incremental = UpdateService.SelectIncremental(manifest!);
        Info.Text = UpdateService.IsNewer(manifest!) ? "发现新版本 " + manifest!.Version + "\n" + (incremental is null ? "此版本需要完整更新。" : $"可增量更新，约 {incremental.Bytes / 1024d / 1024d:F1} MB，完成后自动重启墨阅。") + "\n\n" + manifest.Notes : "当前已是最新版本（发布版本 " + manifest!.Version + "）。";
    }
    private void SetActive(bool value)
    {
        active = value; SaveButton.IsEnabled = CheckButton.IsEnabled = SourceText.IsEnabled = !value;
        InstallButton.IsEnabled = !value && manifest is not null && UpdateService.IsNewer(manifest); CancelButton.Content = value ? "取消" : "关闭";
        InstallButton.Content = manifest is not null && UpdateService.SelectIncremental(manifest) is not null ? "下载并重启更新" : "下载并安装新版";
    }
    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        try { await UpdateService.SaveSourceAsync(SourceText.Text); manifest = null; InstallButton.IsEnabled = false; Info.Text = "更新源已保存。"; }
        catch (Exception ex) { Info.Text = ex.Message; }
    }
    private async void Check_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(SourceText.Text)) { Info.Text = "尚未设置更新源。请先填写发布者提供的 HTTPS 更新清单地址。"; return; }
        manifest = null; cancellation?.Dispose(); cancellation = new(); SetActive(true); Info.Text = "正在检查更新…";
        try
        {
            await UpdateService.SaveSourceAsync(SourceText.Text);
            manifest = await service.CheckAsync(SourceText.Text.Trim(), cancellation.Token);
            ShowManifest();
        }
        catch (OperationCanceledException) { Info.Text = "检查已取消或超时。"; }
        catch (Exception ex) { Info.Text = "检查未完成：" + ex.Message; }
        finally { SetActive(false); }
    }
    private async void Install_Click(object sender, RoutedEventArgs e)
    {
        if (manifest is null) return;
        var package = UpdateService.SelectIncremental(manifest);
        var description = package is not null ? "增量更新包" : "新版安装包";
        cancellation?.Dispose(); cancellation = new(); SetActive(true); Info.Text = "正在下载" + description + "…";
        try
        {
            var progress = new Progress<double>(p => { Progress.IsIndeterminate = p < 0; if (p >= 0) { Progress.Value = p; Info.Text = $"正在下载{description}… {p:F0}%"; } });
            var installer = package is null ? await service.DownloadAsync(manifest, progress, cancellation.Token) : await service.DownloadIncrementalAsync(manifest, package, progress, cancellation.Token); Info.Text = "下载与校验完成。";
            var question = package is not null ? "更新包已通过校验。保存当前修改后更新并重启墨阅？" : "新版已下载并通过校验。保存当前修改后关闭墨阅并启动安装程序？";
            if (MessageBox.Show(this, question, "准备更新", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            if (!await confirmSaved()) { Info.Text = "更新尚未启动，当前文档已保留。"; return; }
            var start = package is not null ? await UpdateService.PrepareIncrementalAsync(manifest, package, installer, currentDocument()) : new ProcessStartInfo(installer) { UseShellExecute = true };
            if (package is null && File.Exists(Path.Combine(AppContext.BaseDirectory, ".inkstone-install"))) { start.ArgumentList.Add("--target"); start.ArgumentList.Add(AppContext.BaseDirectory); }
            Process.Start(start); active = false; Close(); finish();
        }
        catch (OperationCanceledException) { Info.Text = "下载已取消，未启动安装。"; }
        catch (Exception ex) { Info.Text = "更新未完成：" + ex.Message; }
        finally { if (IsLoaded) { Progress.IsIndeterminate = false; SetActive(false); } }
    }
    private void Cancel_Click(object sender, RoutedEventArgs e) { if (active) cancellation?.Cancel(); else Close(); }
}
