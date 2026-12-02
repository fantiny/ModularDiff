using System.Collections.ObjectModel;
using System.IO;

namespace ModularDiff.Presentation.Sessions;

/// <summary>An entry of a session list: a remembered comparison, or the caption that stands in for
/// "nothing saved yet" so the list is never blank.</summary>
public sealed class SessionEntryViewModel
{
    private SessionEntryViewModel(string label, SavedSession? session)
    {
        Label = label; Session = session;
    }

    public string Label { get; }
    /// <summary>The remembered comparison; null for the caption entry.</summary>
    public SavedSession? Session { get; }
    public bool IsCaption => Session is null;

    public static SessionEntryViewModel Caption(string label) => new(label, null);
    public static SessionEntryViewModel Named(SavedSession session) => new(session.Name, session);
    public static SessionEntryViewModel Recent(SavedSession session) =>
        new(Path.GetFileName(session.Left) + PairCaption.PairSeparator + Path.GetFileName(session.Right), session);
}

/// <summary>
/// Named sessions and recent comparisons, persisted through the shared <see cref="SessionStore"/>,
/// as two lists the boxes bind to. Choosing an entry asks for it to be applied
/// (<see cref="ApplyRequested"/>); what applying comes to — the options, the paths, the compare — is
/// the owner's.
/// </summary>
public sealed partial class SessionsViewModel(string? storePath = null) : ObservableObject
{
    public ObservableCollection<SessionEntryViewModel> Named { get; } = [];
    public ObservableCollection<SessionEntryViewModel> Recent { get; } = [];

    /// <summary>The entry chosen in a list, when it is a session: it is to be compared with its saved options.</summary>
    public event Action<SavedSession>? ApplyRequested;

    // Set while the lists are refilled and a selection put back: choosing a session loads and
    // compares it, and that must not happen because the lists were rebuilt.
    private bool _reloading;

    [ObservableProperty] private SessionEntryViewModel? _selectedNamed;
    partial void OnSelectedNamedChanged(SessionEntryViewModel? value)
    {
        if (!_reloading && value?.Session is { } session) ApplyRequested?.Invoke(session);
    }

    [ObservableProperty] private SessionEntryViewModel? _selectedRecent;
    partial void OnSelectedRecentChanged(SessionEntryViewModel? value)
    {
        if (!_reloading && value?.Session is { } session) ApplyRequested?.Invoke(session);
    }

    /// <summary>The named session chosen in the list, or null (the caption, or nothing).</summary>
    public SavedSession? SelectedNamedSession => SelectedNamed?.Session;

    /// <summary>Both lists, each behind its caption. With nothing to list the caption says so: an empty
    /// list reads as broken. Both lists show their caption afterwards — nothing is applied by that.</summary>
    public void Reload() => Reload(SelectedNamedSession?.Name);

    private void Reload(string? selectedName)
    {
        var saved = SessionStore.Load(storePath);
        _reloading = true;
        try
        {
            Named.Clear();
            foreach (SessionEntryViewModel entry in Entries(Lang.Get(saved.Named.Count == 0 ? "md_session_empty" : "sessions"), saved.Named, SessionEntryViewModel.Named)) Named.Add(entry);
            Recent.Clear();
            foreach (SessionEntryViewModel entry in Entries(Lang.Get(saved.Recent.Count == 0 ? "md_recent_empty" : "recent"), saved.Recent, SessionEntryViewModel.Recent)) Recent.Add(entry);
            // The selected session stays selected (the caption moved in front of it).
            SelectedNamed = Named.FirstOrDefault(entry => entry.Session?.Name == selectedName) ?? Named[0];
            SelectedRecent = Recent[0];
        }
        finally { _reloading = false; }
    }

    private static IEnumerable<SessionEntryViewModel> Entries(string caption, IReadOnlyList<SavedSession> sessions, Func<SavedSession, SessionEntryViewModel> of) =>
        [SessionEntryViewModel.Caption(caption), .. sessions.Select(of)];

    public SavedSession? FindNamed(string name) => SessionStore.Load(storePath).Named.FirstOrDefault(session => session.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    public void Save(SavedSession session)
    {
        SessionStore.Save(SessionStore.Load(storePath).UpsertNamed(session), storePath);
        Reload(session.Name);   // the saved entry is what the box shows afterwards — not a choice to apply it
    }

    /// <summary>The session to delete: the one chosen in the named list.</summary>
    public bool TryGetNamedToDelete(out SavedSession session, out string reason)
    {
        if (SelectedNamedSession is { } named) { session = named; reason = ""; return true; }
        session = null!; reason = Lang.Get("status_session_pick_delete");
        return false;
    }

    public void Delete(string name)
    {
        SessionStore.Save(SessionStore.Load(storePath).RemoveNamed(name), storePath);
        Reload();
    }

    /// <summary>Called after a successful comparison; failures never break comparing.</summary>
    public void RecordRecent(ComparisonRequest request)
    {
        try
        {
            var options = request.EffectiveOptions;
            SessionStore.Save(SessionStore.Load(storePath).RecordRecent(request.LeftPath, request.RightPath, request.AlgorithmId,
                options.IgnoreCase, options.IgnoreWhitespace, options.IgnoreLineEndings, options.Recursive, options.UnimportantPatterns), storePath);
            Reload();
        }
        catch (Exception) { /* session bookkeeping is best-effort */ }
    }

    /// <summary>The captions come from the language pack.</summary>
    public void Relocalize() => Reload();
}
