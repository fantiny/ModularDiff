using System.Windows;
namespace ModularDiff.Gui;
public partial class MainWindow
{
    private string? _explorerFeedbackKey;   // last outcome of a settings action, as a pack key
    private void ExplorerSettingsOpened(object sender, EventArgs e) => RefreshExplorerSettings();
    private void RefreshExplorerSettings()
    {
        try
        {
            var status = ExplorerIntegration.RegistrationStatus();
            ExplorerMenuStatus.Text = status.Current ? Lang.Get("explorer_reg_current") : status.Any ? Lang.Get("explorer_reg_other") : Lang.Get("explorer_reg_none");
            RegisterMenuButton.Content = status.Any ? Lang.Get("explorer_reregister") : Lang.Get("register_menu");
            UnregisterMenuButton.IsEnabled = status.Any;
            bool supported = ExplorerIntegration.SupportsClassicMenu;
            bool classic = supported && ExplorerIntegration.IsClassicMenuConfigured();
            ClassicMenuStatus.Text = !supported ? Lang.Get("explorer_win11_only") : classic ? Lang.Get("explorer_classic_on") : Lang.Get("explorer_classic_off");
            ClassicMenuButton.IsEnabled = supported && !classic;
            ModernMenuButton.IsEnabled = supported && classic;
            // Feedback is stored as a key, so it follows a language change instead of keeping the old wording.
            if (_explorerFeedbackKey is { } feedback) ExplorerSettingsFeedback.Text = Lang.Get(feedback);
        }
        catch (Exception ex) { ExplorerSettingsFeedback.Text = Lang.Get("explorer_read_failed", Lang.Text(ex.Message)); }
    }
    private void RunExplorerSetting(Action action, string messageKey)
    {
        try
        {
            action();
            _explorerFeedbackKey = messageKey;
            ExplorerSettingsFeedback.Text = StatusLabel.Text = Lang.Get(messageKey);
        }
        catch (Exception ex) { _explorerFeedbackKey = null; ExplorerSettingsFeedback.Text = StatusLabel.Text = Lang.Get("status_settings_failed", Lang.Text(ex.Message)); }
        RefreshExplorerSettings();
    }
    private void ClassicMenuClick(object sender, RoutedEventArgs e) => RunExplorerSetting(
        () => ExplorerIntegration.SetClassicMenu(true), "explorer_classic_set");
    private void ModernMenuClick(object sender, RoutedEventArgs e) => RunExplorerSetting(
        () => ExplorerIntegration.SetClassicMenu(false), "explorer_classic_cleared");
    private void InstallExplorerClick(object sender, RoutedEventArgs e) => RunExplorerSetting(ExplorerIntegration.Install, "explorer_installed");
    private void UninstallExplorerClick(object sender, RoutedEventArgs e) => RunExplorerSetting(ExplorerIntegration.Uninstall, "explorer_uninstalled");
}
