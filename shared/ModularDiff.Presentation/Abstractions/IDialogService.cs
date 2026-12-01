namespace ModularDiff.Presentation.Abstractions;

public enum DialogButtons { OK, YesNo, YesNoCancel }

public enum DialogIcon { None, Information, Warning, Error }

/// <summary>
/// What a view model may ask of the user or the desktop. A view model cannot open a dialog — it
/// does not know a UI framework — so it asks the one service the host provides; the WPF host
/// shows real dialogs, a test answers on the spot.
/// </summary>
public interface IDialogService
{
    /// <summary>A message with buttons; the button pressed, or null when the dialog was closed
    /// another way (which callers treat like Cancel).</summary>
    bool? Ask(string message, string title, DialogButtons buttons = DialogButtons.YesNoCancel, DialogIcon icon = DialogIcon.Warning);

    /// <summary>A message with an OK button.</summary>
    void Inform(string message, string title);

    /// <summary>An existing file, or null.</summary>
    string? PickFile(string title);

    /// <summary>An existing folder, or null.</summary>
    string? PickFolder(string title);

    /// <summary>Where to save a file: a path that does not have to exist yet, or null.</summary>
    string? PickSaveFile(string title, string filter, string defaultExtension, string fileName);

    /// <summary>One line of text from the user — a line number, a name — or null when cancelled.</summary>
    string? Prompt(string title, string hint, string initial);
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
