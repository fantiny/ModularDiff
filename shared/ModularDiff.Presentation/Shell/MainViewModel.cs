using System.IO;
using ModularDiff.Presentation.Abstractions;
using ModularDiff.Presentation.Comparison;
using ModularDiff.Presentation.Explorer;
using ModularDiff.Presentation.Folders;
using ModularDiff.Presentation.Sessions;
using ModularDiff.Presentation.Shell;
using ModularDiff.Presentation.Sync;
using ModularDiff.Presentation.Tabs;

namespace ModularDiff.Presentation.Shell;

/// <summary>
/// The main window's state and commands, kept apart from the window. It is the root the XAML binds
/// to: the folder view, the comparison (with its path bar, options, file tabs and editing), the
/// status line, the language, the theme, the sessions, the explorer settings and the syncs — and it
/// is where the parts meet that must not know each other: a pair asked for by the folder view is
/// opened by the comparison; a comparison that finished is recorded as recent; a session that was
/// chosen is applied to the options and compared.
/// </summary>
public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly IDialogService _dialogs;
    private readonly IWindowService _windows;

    public MainViewModel(
        FolderViewModel folder,
        ComparisonViewModel comparison,
        StatusBarViewModel status,
        LanguageViewModel language,
        ThemeViewModel theme,
        SessionsViewModel sessions,
        ExplorerSettingsViewModel explorer,
        FolderSyncViewModel sync,
        IDialogService dialogs,
        IWindowService windows)
    {
        Folder = folder; Comparison = comparison; Status = status; Language = language; Theme = theme;
        Sessions = sessions; Explorer = explorer; Sync = sync;
        _dialogs = dialogs; _windows = windows;

        Status.PluginSummary = Lang.Get("plugins_loaded", comparison.Options.PluginCount);
        if (comparison.Options.PluginDiagnostics.Count > 0)
        {
            Status.Text = Lang.Get("status_plugins_failed", string.Join(" | ", comparison.Options.PluginDiagnostics));
            Comparison.CanCompare = false;
        }

        Folder.OpenRequested += OpenFolderPlan;
        comparison.RootCompared += RecordRecent;
        Sessions.ApplyRequested += ApplySession;
        Folder.RowsChanged += RowsChanged;
        Folder.Left.Changed += SelectionChanged;
        Folder.Right.Changed += SelectionChanged;
        FolderRowsChanged();
        Lang.Changed += OnLanguageChanged;
    }

    public FolderViewModel Folder { get; }
    public ComparisonViewModel Comparison { get; }

    /// <summary>The file tab on screen, and what may be done to its text: parts of the comparison the
    /// XAML binds to directly.</summary>
    public TextViewModel Text => Comparison.Text;
    public EditingViewModel Editing => Comparison.Editing;
    public StatusBarViewModel Status { get; }
    public LanguageViewModel Language { get; }
    public ThemeViewModel Theme { get; }
    public SessionsViewModel Sessions { get; }
    public ExplorerSettingsViewModel Explorer { get; }
    public FolderSyncViewModel Sync { get; }

    public IDialogService Dialogs => _dialogs;

    /// <summary>Grammar and language-pack files that did not load, each with file, line and column —
    /// surfaced instead of silently skipping them. The theme's own are the view's to add.</summary>
    public IReadOnlyList<string> DeclarativeIssues =>
        [.. Comparison.Options.Grammars.SelectMany(grammar => grammar.LoadDiagnostics), .. Lang.LoadDiagnostics];

    // ── the settings pop-up ──

    /// <summary>The settings pop-up is open. Opening it reads the shell's state again.</summary>
    [ObservableProperty] private bool _isSettingsOpen;
    partial void OnIsSettingsOpenChanged(bool value)
    {
        if (value) Explorer.Refresh();
    }

    // ── what the view reports back ──

    /// <summary>Grammar, language or theme files did not load: the status line counts them (the view shows the list).</summary>
    public void ReportDeclarativeIssues(int count) => Status.Text = Lang.Get("status_declarative_failed", count);

    /// <summary>An automatic comparison at start failed: the reason is kept on disk and said in the status line.</summary>
    public void ReportAutoCompareFailure(Exception exception)
    {
        try { File.WriteAllText(Path.Combine(Path.GetTempPath(), "md-crash.log"), exception.ToString()); } catch { /* best effort */ }
        Status.Text = Lang.Get("status_auto_compare_failed", Lang.Text(exception.Message));
    }

    // ── commands ──

    [RelayCommand] private void NewWindow() => _windows.OpenMainWindow();
    [RelayCommand] private void OpenMergeTool() => _windows.OpenMergeTool();

    /// <summary>Saves the paths in the boxes and the options as a named session.</summary>
    [RelayCommand] private void SaveSession()
    {
        string left = Comparison.LeftPath, right = Comparison.RightPath;
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
        { Status.Text = Lang.Get("status_session_need_paths"); return; }
        string suggestion = Path.GetFileName(left.TrimEnd('\\', '/')) + PairCaption.PairSeparator + Path.GetFileName(right.TrimEnd('\\', '/'));
        string? name = _dialogs.Prompt(Lang.Get("dlg_session_title"), Lang.Get("dlg_session_name"), suggestion, "dlg_save");
        if (string.IsNullOrWhiteSpace(name)) return;
        Sessions.Save(Comparison.Options.ToSaved(name!, left, right));
        Status.Text = Lang.Get("status_session_saved", name);
    }

    [RelayCommand] private void DeleteSession()
    {
        if (!Sessions.TryGetNamedToDelete(out SavedSession session, out string reason))
        { Status.Text = reason; return; }
        Sessions.Delete(session.Name);
        Status.Text = Lang.Get("status_session_deleted", session.Name);
    }

    private async Task ApplySessionAsync(SavedSession session)
    {
        Comparison.Options.ApplySaved(session);
        Comparison.LeftPath = session.Left; Comparison.RightPath = session.Right;
        await Comparison.CompareAsync();
    }

    // ── the folder view's part of the status line ──

    private void FolderRowsChanged()
    {
        Status.FolderSummary = Folder.SummaryText;
        if (Folder.FilterError is { } error) Status.Text = Lang.Text(error);
    }

    private void FolderSelectionChanged()
    {
        // The status line belongs to the view on screen. Folder selection also changes while a text
        // tab is active (rows re-bound on a language switch, refreshes); that must not replace the
        // text tab's status with a folder row description.
        if (Comparison.IsFolderView && !Folder.SelectionStatusSuspended && Folder.SelectionStatus() is { } status) Status.Text = status;
    }

    private void Relocalize()
    {
        Status.PluginSummary = Lang.Get("plugins_loaded", Comparison.Options.PluginCount);
        Comparison.Options.Relocalize();
        Comparison.Tabs.Relocalize();
        Comparison.Relocalize();
        Sessions.Relocalize();
        Explorer.Refresh();
        FolderRowsChanged();
        if (Comparison.Tabs.Active is { IsBlank: true })
        {
            Status.EmptyMessage = Lang.Get("blank_tab_hint");
            Status.Text = Lang.Get("status_blank_tab");
        }
        else if (Comparison.Text.FileResult is null && Comparison.FolderResult is null && !Comparison.IsBusy) Status.Text = Lang.Get("status_initial");
    }

    private void OnLanguageChanged() => Relocalize();

    private void OpenFolderPlan(object? sender, FolderOpenPlan plan) => _ = Comparison.OpenFolderPlanAsync(plan);
    private void RecordRecent(ComparisonRequest request) => Sessions.RecordRecent(request);
    private void ApplySession(SavedSession session) => _ = ApplySessionAsync(session);
    private void RowsChanged(object? sender, EventArgs e) => FolderRowsChanged();
    private void SelectionChanged(object? sender, EventArgs e) => FolderSelectionChanged();

    public void Dispose()
    {
        Lang.Changed -= OnLanguageChanged;
        Folder.OpenRequested -= OpenFolderPlan;
        Comparison.RootCompared -= RecordRecent;
        Sessions.ApplyRequested -= ApplySession;
        Folder.RowsChanged -= RowsChanged;
        Folder.Left.Changed -= SelectionChanged;
        Folder.Right.Changed -= SelectionChanged;
        Comparison.Dispose();
    }
}
