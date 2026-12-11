using System.Windows;

namespace Inkstone;

public partial class MainWindow
{
    private readonly Func<bool> queryDefaultAssociation;
    private readonly Func<bool> makeDefaultAssociation;
    private readonly Action openAssociationSettings;
    private bool defaultAssociationChecking, defaultAssociationRecheck, defaultAssociationAction, defaultAssociationClosed;

    private async Task<bool> ReadDefaultAssociationAsync()
    {
        try { return await Task.Run(queryDefaultAssociation); }
        catch { return false; } // Unknown state keeps the user-operated settings entry available.
    }

    private async Task RefreshDefaultAssociationAsync()
    {
        if (defaultAssociationClosed) return;
        if (defaultAssociationChecking || defaultAssociationAction) { defaultAssociationRecheck = true; return; }
        defaultAssociationChecking = true;
        try
        {
            do
            {
                defaultAssociationRecheck = false;
                var selected = await ReadDefaultAssociationAsync();
                if (defaultAssociationClosed) return;
                DefaultAssociationButton.Visibility = selected ? Visibility.Collapsed : Visibility.Visible;
            } while (defaultAssociationRecheck && !defaultAssociationAction);
        }
        finally { defaultAssociationChecking = false; }
    }

    private async void DefaultAssociation_Click(object sender, RoutedEventArgs e) => await SetDefaultAssociationAsync();

    private async Task SetDefaultAssociationAsync()
    {
        if (busy || defaultAssociationAction || defaultAssociationClosed) return;
        defaultAssociationAction = true;
        DefaultAssociationButton.IsEnabled = false;
        try
        {
            Status.Text = "正在设置并检查 .md 默认打开方式…";
            try { await Task.Run(makeDefaultAssociation); }
            catch { /* Still query Windows and offer its confirmation UI. */ }
            var selected = await ReadDefaultAssociationAsync();
            if (defaultAssociationClosed) return;
            DefaultAssociationButton.Visibility = selected ? Visibility.Collapsed : Visibility.Visible;
            if (selected) Status.Text = "已确认 .md 默认使用墨阅打开。";
            else
            {
                Status.Text = "请在 Windows 默认应用设置中，将 .md 确认为墨阅。";
                try { openAssociationSettings(); }
                catch (Exception ex) { Status.Text = "无法打开默认应用设置：" + ex.Message; }
            }
        }
        finally
        {
            defaultAssociationAction = false;
            if (!defaultAssociationClosed)
            {
                DefaultAssociationButton.IsEnabled = !busy;
                await RefreshDefaultAssociationAsync();
            }
        }
    }
}
