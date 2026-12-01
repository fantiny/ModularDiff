namespace ModularDiff.Presentation.Shell;

/// <summary>
/// The interface language: which packs exist and which is in use. Setting <see cref="Current"/>
/// switches the pack and remembers the choice for the next launch; every view model that derives
/// text from state listens to the pack's own change event and computes again.
/// </summary>
public sealed partial class LanguageViewModel : ObservableObject
{
    public LanguageViewModel()
    {
        Lang.Changed += OnLanguageChanged;
        OnPropertyChanged(nameof(Available));
    }

    public IReadOnlyList<string> Available => Lang.Available;

    /// <summary>The pack in use. Set it to switch.</summary>
    [ObservableProperty]
    private string _current = Lang.CurrentName;

    partial void OnCurrentChanged(string value)
    {
        if (value != Lang.CurrentName) Lang.Select(value);
    }

    private void OnLanguageChanged()
    {
        OnPropertyChanged(nameof(Available));
        if (Current != Lang.CurrentName) Current = Lang.CurrentName;   // the pack was switched from elsewhere
    }
}
