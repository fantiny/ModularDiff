using ModularDiff.Presentation.Abstractions;

namespace ModularDiff.Presentation.Explorer;

/// <summary>
/// The desktop shell's context-menu registration for this application: what is registered, which
/// menu style Windows 11 uses, and the actions that change it. Every text is kept as a pack key so
/// that it follows a language change instead of keeping the old wording.
/// </summary>
public sealed partial class ExplorerSettingsViewModel : ObservableObject
{
    private readonly IExplorerIntegration _explorer;
    private readonly StatusBarViewModel _status;
    private string? _feedbackKey;

    public ExplorerSettingsViewModel(IExplorerIntegration explorer, StatusBarViewModel status)
    {
        _explorer = explorer; _status = status;
    }

    [ObservableProperty] private string _menuStatus = "";
    [ObservableProperty] private string _classicStatus = "";
    [ObservableProperty] private string _feedback = "";
    [ObservableProperty] private bool _isRegistered;
    [ObservableProperty] private bool _canUnregister;
    [ObservableProperty] private bool _canEnableClassic;
    [ObservableProperty] private bool _canEnableModern;

    /// <summary>"Register" the first time, "register again" once something is registered.</summary>
    public string RegisterCaption => Lang.Get(IsRegistered ? "explorer_reregister" : "register_menu");

    /// <summary>Reads the shell's state again and re-words everything from it.</summary>
    public void Refresh()
    {
        try
        {
            ExplorerRegistration status = _explorer.RegistrationStatus();
            MenuStatus = status.Current ? Lang.Get("explorer_reg_current") : status.Any ? Lang.Get("explorer_reg_other") : Lang.Get("explorer_reg_none");
            IsRegistered = status.Any;
            CanUnregister = status.Any;
            bool supported = _explorer.SupportsClassicMenu;
            bool classic = supported && _explorer.IsClassicMenuConfigured();
            ClassicStatus = !supported ? Lang.Get("explorer_win11_only") : classic ? Lang.Get("explorer_classic_on") : Lang.Get("explorer_classic_off");
            CanEnableClassic = supported && !classic;
            CanEnableModern = supported && classic;
            if (_feedbackKey is { } feedback) Feedback = Lang.Get(feedback);
        }
        catch (Exception ex) { Feedback = Lang.Get("explorer_read_failed", Lang.Text(ex.Message)); }
    }

    private void Run(Action action, string messageKey)
    {
        try
        {
            action();
            _feedbackKey = messageKey;
            Feedback = _status.Text = Lang.Get(messageKey);
        }
        catch (Exception ex) { _feedbackKey = null; Feedback = _status.Text = Lang.Get("status_settings_failed", Lang.Text(ex.Message)); }
        Refresh();
    }

    [RelayCommand] private void EnableClassicMenu() => Run(() => _explorer.SetClassicMenu(true), "explorer_classic_set");
    [RelayCommand] private void EnableModernMenu() => Run(() => _explorer.SetClassicMenu(false), "explorer_classic_cleared");
    [RelayCommand] private void Register() => Run(_explorer.Install, "explorer_installed");
    [RelayCommand] private void Unregister() => Run(_explorer.Uninstall, "explorer_uninstalled");
}
