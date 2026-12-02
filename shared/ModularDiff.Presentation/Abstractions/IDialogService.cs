namespace ModularDiff.Presentation.Abstractions;

public enum DialogButtons { OK, YesNo, YesNoCancel }

public enum DialogIcon { None, Information, Warning, Error }

/// <summary>What the user answered. A dialog closed another way — ×, Esc — counts as Cancel:
/// the cautious choice, under which nothing is dropped.</summary>
public enum DialogAnswer { Cancel, Yes, No }

/// <summary>
/// What a view model may ask of the user or the desktop. A view model cannot open a dialog — it
/// does not know a UI framework — so it asks the one service the host provides; the WPF host
/// shows real dialogs, a test answers on the spot.
/// </summary>
public interface IDialogService
{
    /// <summary>A message with buttons: Yes for OK, Yes, or No; Cancel for Cancel or closed.</summary>
    DialogAnswer Ask(string message, string title, DialogButtons buttons = DialogButtons.YesNoCancel, DialogIcon icon = DialogIcon.Warning);

    /// <summary>A message with an OK button.</summary>
    void Inform(string message, string title, DialogIcon icon = DialogIcon.Information);

    /// <summary>An existing file, or null.</summary>
    string? PickFile(string title);

    /// <summary>An existing folder, or null.</summary>
    string? PickFolder(string title);

    /// <summary>Where to save a file: a path that need not exist yet, or null.</summary>
    string? PickSaveFile(string title, string filter, string defaultExtension, string fileName);

    /// <summary>One line of text from the user — a line number, a name — or null when cancelled.
    /// <paramref name="confirmKey"/> names the pack key of the confirming button's caption.</summary>
    string? Prompt(string title, string hint, string initial, string confirmKey);
}

/// <summary>
/// How a view model reaches the UI thread and its clock. Bindings listen to view models, and a
/// binding may only be told of a change on the UI thread; a view model that works in the
/// background reports through here. The host dispatches to its UI thread; a test runs everything
/// at once.
/// </summary>
public interface IUiDispatcher
{
    /// <summary>Runs <paramref name="action"/> on the UI thread and completes when it has.</summary>
    Task InvokeAsync(Action action);

    /// <summary>Queues <paramref name="action"/> on the UI thread and returns at once.</summary>
    void Post(Action action);

    /// <summary>Calls <paramref name="tick"/> on the UI thread every <paramref name="interval"/>
    /// until the returned handle is disposed.</summary>
    IDisposable Every(TimeSpan interval, Action tick);
}

/// <summary>What a view model may ask of the host's windows and of the desktop shell.</summary>
public interface IWindowService
{
    void OpenMainWindow();
    void OpenMergeTool();

    /// <summary>The folder-sync preview: what the user decided, or null when it was dismissed.</summary>
    SyncResult? ShowSyncPreview(SyncPlan plan, ISyncPreview preview, ISyncExecutor executor, string scope, SyncSafetyContext? safety);

    /// <summary>The sync history and recovery window; true when a recovery was attempted there.</summary>
    bool ShowSyncHistory(SyncSafetyContext context, ISyncRecovery recovery);
}

/// <summary>The system clipboard, as the editor's context menu needs it.</summary>
public interface IClipboardService
{
    bool ContainsText();
    string GetText();

    /// <summary>Sets the clipboard's text; false when another process holds the clipboard (never throws).</summary>
    bool TrySetText(string text);
}

/// <summary>Reveals files in the desktop's file manager.</summary>
public interface IShellService
{
    void RevealInFileExplorer(string path);
}

/// <summary>Whether the shell's context menu is registered: anything at all, and the build in use.</summary>
public sealed record ExplorerRegistration(bool Any, bool Current);

/// <summary>The desktop shell's context-menu registration, behind an interface so the settings
/// view model needs no Windows-specific type.</summary>
public interface IExplorerIntegration
{
    ExplorerRegistration RegistrationStatus();
    bool SupportsClassicMenu { get; }
    bool IsClassicMenuConfigured();
    void SetClassicMenu(bool classic);
    void Install();
    void Uninstall();
}

/// <summary>Where the view should put the keyboard focus when a view model asks for it.</summary>
public enum FocusTarget { Find, Replace, FolderSearch, LeftPane, RightPane, LeftPath, RightPath }
