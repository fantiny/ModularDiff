using ModularDiff.Presentation.Folders;
using ModularDiff.Presentation.Tabs;
using ModularDiff.Presentation.Text;

namespace ModularDiff.Presentation.Shell;

/// <summary>
/// The state of the main window, kept apart from the window: which view is on screen, what is
/// being compared, the file tabs, what each command does to that. The window binds to it —
/// labels to its properties, buttons to its commands — and contributes what only a window can:
/// dialogs, focus, scrolling, the life of its controls.
/// </summary>
public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    public MainViewModel(FolderViewModel folder, TabsViewModel tabs, TextViewModel text, StatusBarViewModel status, LanguageViewModel language, IDialogService dialogs, IUiDispatcher dispatcher, IWindowService windows)
    {
        Folder = folder;
        Tabs = tabs;
        Text = text;
        Status = status;
        Language = language;
        Dialogs = dialogs;
        Dispatcher = dispatcher;
        Windows = windows;
        Lang.Changed += OnLanguageChanged;
    }

    /// <summary>The folder view: its rows, filters, open folders and each side's selection.</summary>
    public FolderViewModel Folder { get; }

    /// <summary>The open file-comparison tabs and the active tab.</summary>
    public TabsViewModel Tabs { get; }

    /// <summary>The text/hex/picture comparison view's state and commands.</summary>
    public TextViewModel Text { get; }

    /// <summary>Every line of text the window shows about its state.</summary>
    public StatusBarViewModel Status { get; }

    /// <summary>The interface language.</summary>
    public LanguageViewModel Language { get; }

    public IDialogService Dialogs { get; }
    public IUiDispatcher Dispatcher { get; }
    private IWindowService Windows { get; }

    // ── path bar ──
    [ObservableProperty] private string _leftPath = "";
    [ObservableProperty] private string _rightPath = "";

    [RelayCommand] private void BrowseLeftFile() { if (Dialogs.PickFile(Lang.Get("browse_compare_file")) is { } path) LeftPath = path; }
    [RelayCommand] private void BrowseLeftFolder() { if (Dialogs.PickFolder(Lang.Get("browse_compare_folder")) is { } path) LeftPath = path; }
    [RelayCommand] private void BrowseRightFile() { if (Dialogs.PickFile(Lang.Get("browse_compare_file")) is { } path) RightPath = path; }
    [RelayCommand] private void BrowseRightFolder() { if (Dialogs.PickFolder(Lang.Get("browse_compare_folder")) is { } path) RightPath = path; }

    /// <summary>Whether the text view (a file tab) is on screen rather than the folder view.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFolderView))]
    private bool _isTextView;

    public bool IsFolderView => !IsTextView;

    // ── shell action availability (bound to toolbar buttons and view chrome) ──
    [ObservableProperty] private bool _canCompare = true;
    [ObservableProperty] private bool _canCancel;
    [ObservableProperty] private bool _canExport;
    [ObservableProperty] private bool _canOpenSelected;
    [ObservableProperty] private bool _canNavigateFiles;
    [ObservableProperty] private bool _isTextViewEnabled = true;

    // ── edit toolbar availability ──
    [ObservableProperty] private bool _canSaveLeft;
    [ObservableProperty] private bool _canSaveRight;
    [ObservableProperty] private bool _canSaveAll;
    [ObservableProperty] private bool _canUndo;
    [ObservableProperty] private bool _canRedo;
    [ObservableProperty] private bool _canMergeHunk;
    [ObservableProperty] private bool _canCopyAllHunks;

    // ── explorer menu availability ──
    [ObservableProperty] private bool _canUnregisterMenu;
    [ObservableProperty] private bool _canEnableClassicMenu;
    [ObservableProperty] private bool _canEnableModernMenu;

    [RelayCommand] private void NewWindow() => Windows.OpenMainWindow();
    [RelayCommand] private void OpenMergeTool() => Windows.OpenMergeTool();

    /// <summary>Texts derived from state, in the language now in use. Runs when the pack changes;
    /// each part of the view model that owns such texts adds to it.</summary>
    private void Relocalize() => Tabs.Relocalize();

    private void OnLanguageChanged() => Relocalize();

    public void Dispose() => Lang.Changed -= OnLanguageChanged;
}
