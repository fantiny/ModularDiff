namespace ModularDiff.Presentation.Shell;

/// <summary>
/// The dark or light theme, as a state the view applies: the toggle flips it and the status line
/// says which is on. The colours themselves are the view's.
/// </summary>
public sealed partial class ThemeViewModel : ObservableObject
{
    public ThemeViewModel(StatusBarViewModel status, bool isDark)
    {
        _status = status;
        _isDark = isDark;
    }

    private readonly StatusBarViewModel _status;

    [ObservableProperty] private bool _isDark;

    /// <summary>The toggle's icon follows the theme.</summary>
    public string Icon => IsDark ? "\uE708" : "\uE706";

    partial void OnIsDarkChanged(bool value) => _status.Text = Lang.Get(value ? "status_dark_on" : "status_dark_off");

    [RelayCommand] private void Toggle() => IsDark = !IsDark;
}
