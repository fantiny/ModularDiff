using ModularDiff.Presentation.Folders;
using ModularDiff.Presentation.Sessions;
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
    public MainViewModel(FolderViewModel folder, TabsViewModel tabs, TextViewModel text, StatusBarViewModel status, LanguageViewModel language, SessionsViewModel sessions, IDialogService dialogs, IUiDispatcher dispatcher, IWindowService windows)
    {
        Folder = folder;
        Tabs = tabs;
        Text = text;
        Status = status;
        Language = language;
        Sessions = sessions;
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

    /// <summary>Named and recent comparison sessions.</summary>
    public SessionsViewModel Sessions { get; }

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

    // ── host-dispatched toolbar commands (bound in XAML; eliminates Click="..." code-behind) ──
    public Func<Task>? OnCompare { get; set; }
    public Action? OnCancel { get; set; }
    public Func<Task>? OnSwap { get; set; }
    public Action? OnExport { get; set; }
    public Action? OnOpenSelected { get; set; }
    public Func<Task>? OnPreviousFile { get; set; }
    public Func<Task>? OnNextFile { get; set; }
    public Action? OnPreviousDiff { get; set; }
    public Action? OnNextDiff { get; set; }
    public Func<Task>? OnSaveLeft { get; set; }
    public Func<Task>? OnSaveRight { get; set; }
    public Func<Task>? OnSaveAll { get; set; }
    public Action? OnUndo { get; set; }
    public Action? OnRedo { get; set; }
    public Func<Task>? OnCopyLeftToRight { get; set; }
    public Func<Task>? OnCopyRightToLeft { get; set; }
    public Func<Task>? OnCopyAllLeft { get; set; }
    public Func<Task>? OnCopyAllRight { get; set; }
    public Action? OnFormatSide { get; set; }
    public Func<Task>? OnRealign { get; set; }
    public Action? OnToggleLayout { get; set; }
    public Func<Task>? OnFindNext { get; set; }
    public Func<Task>? OnReplaceOne { get; set; }
    public Func<Task>? OnReplaceAll { get; set; }
    public Action? OnSyncHistory { get; set; }
    public Func<string, Task>? OnFolderSync { get; set; }
    public Action? OnSaveSession { get; set; }
    public Action? OnDeleteSession { get; set; }
    public Action? OnRegisterExplorer { get; set; }
    public Action? OnUnregisterExplorer { get; set; }
    public Action? OnEnableClassicMenu { get; set; }
    public Action? OnEnableModernMenu { get; set; }

    [RelayCommand] private Task CompareAsync() => OnCompare?.Invoke() ?? Task.CompletedTask;
    [RelayCommand] private void Cancel() => OnCancel?.Invoke();
    [RelayCommand] private Task SwapAsync() => OnSwap?.Invoke() ?? Task.CompletedTask;
    [RelayCommand] private void Export() => OnExport?.Invoke();
    [RelayCommand] private void OpenSelected() => OnOpenSelected?.Invoke();
    [RelayCommand] private Task PreviousFileAsync() => OnPreviousFile?.Invoke() ?? Task.CompletedTask;
    [RelayCommand] private Task NextFileAsync() => OnNextFile?.Invoke() ?? Task.CompletedTask;
    [RelayCommand] private void PreviousDiff() => OnPreviousDiff?.Invoke();
    [RelayCommand] private void NextDiff() => OnNextDiff?.Invoke();
    [RelayCommand] private Task SaveLeftAsync() => OnSaveLeft?.Invoke() ?? Task.CompletedTask;
    [RelayCommand] private Task SaveRightAsync() => OnSaveRight?.Invoke() ?? Task.CompletedTask;
    [RelayCommand] private Task SaveAllAsync() => OnSaveAll?.Invoke() ?? Task.CompletedTask;
    [RelayCommand] private void Undo() => OnUndo?.Invoke();
    [RelayCommand] private void Redo() => OnRedo?.Invoke();
    [RelayCommand] private Task CopyLeftToRightAsync() => OnCopyLeftToRight?.Invoke() ?? Task.CompletedTask;
    [RelayCommand] private Task CopyRightToLeftAsync() => OnCopyRightToLeft?.Invoke() ?? Task.CompletedTask;
    [RelayCommand] private Task CopyAllLeftAsync() => OnCopyAllLeft?.Invoke() ?? Task.CompletedTask;
    [RelayCommand] private Task CopyAllRightAsync() => OnCopyAllRight?.Invoke() ?? Task.CompletedTask;
    [RelayCommand] private void FormatSide() => OnFormatSide?.Invoke();
    [RelayCommand] private Task RealignAsync() => OnRealign?.Invoke() ?? Task.CompletedTask;
    [RelayCommand] private void ToggleLayout() => OnToggleLayout?.Invoke();
    [RelayCommand] private Task FindNextAsync() => OnFindNext?.Invoke() ?? Task.CompletedTask;
    [RelayCommand] private Task ReplaceOneAsync() => OnReplaceOne?.Invoke() ?? Task.CompletedTask;
    [RelayCommand] private Task ReplaceAllAsync() => OnReplaceAll?.Invoke() ?? Task.CompletedTask;
    [RelayCommand] private void SyncHistory() => OnSyncHistory?.Invoke();
    [RelayCommand] private Task FolderSyncAsync(string? mode) => mode is not null && OnFolderSync is not null ? OnFolderSync(mode) : Task.CompletedTask;
    [RelayCommand] private void SaveSession() => OnSaveSession?.Invoke();
    [RelayCommand] private void DeleteSession() => OnDeleteSession?.Invoke();
    [RelayCommand] private void RegisterExplorer() => OnRegisterExplorer?.Invoke();
    [RelayCommand] private void UnregisterExplorer() => OnUnregisterExplorer?.Invoke();
    [RelayCommand] private void EnableClassicMenu() => OnEnableClassicMenu?.Invoke();
    [RelayCommand] private void EnableModernMenu() => OnEnableModernMenu?.Invoke();

    /// <summary>Texts derived from state, in the language now in use. Runs when the pack changes;
    /// each part of the view model that owns such texts adds to it.</summary>
    private void Relocalize() => Tabs.Relocalize();

    private void OnLanguageChanged() => Relocalize();

    public void Dispose() => Lang.Changed -= OnLanguageChanged;
}
