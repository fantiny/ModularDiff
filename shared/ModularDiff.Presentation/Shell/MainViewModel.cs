using ModularDiff.Presentation.Folders;

namespace ModularDiff.Presentation.Shell;

/// <summary>
/// The state of the main window, kept apart from the window: which view is on screen, what is
/// being compared, the file tabs, what each command does to that. The window binds to it —
/// labels to its properties, buttons to its commands — and contributes what only a window can:
/// dialogs, focus, scrolling, the life of its controls.
/// </summary>
public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    public MainViewModel(FolderViewModel folder, StatusBarViewModel status, LanguageViewModel language, IWindowService windows)
    {
        Folder = folder;
        Status = status;
        Language = language;
        Windows = windows;
        Lang.Changed += OnLanguageChanged;
    }

    /// <summary>The folder view: its rows, filters, open folders and each side's selection.</summary>
    public FolderViewModel Folder { get; }

    /// <summary>Every line of text the window shows about its state.</summary>
    public StatusBarViewModel Status { get; }

    /// <summary>The interface language.</summary>
    public LanguageViewModel Language { get; }

    private IWindowService Windows { get; }

    /// <summary>Whether the text view (a file tab) is on screen rather than the folder view.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFolderView))]
    private bool _isTextView;

    public bool IsFolderView => !IsTextView;

    /// <summary>Texts derived from state, in the language now in use. Runs when the pack changes;
    /// each part of the view model that owns such texts adds to it.</summary>
    private void Relocalize() { }

    private void OnLanguageChanged() => Relocalize();

    public void Dispose() => Lang.Changed -= OnLanguageChanged;
}
