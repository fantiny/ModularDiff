using System.Collections.ObjectModel;

namespace ModularDiff.Presentation.Sessions;

/// <summary>
/// Named and recent comparison sessions, kept apart from the WPF combo boxes that display them.
/// </summary>
public sealed partial class SessionsViewModel(string? storePath = null) : ObservableObject
{
    public ObservableCollection<SavedSession> Named { get; } = [];
    public ObservableCollection<SavedSession> Recent { get; } = [];

    public void Reload()
    {
        var file = SessionStore.Load(storePath);
        Named.Clear();
        foreach (SavedSession item in file.Named) Named.Add(item);
        Recent.Clear();
        foreach (SavedSession item in file.Recent) Recent.Add(item);
    }

    public void SaveNamed(SavedSession session)
    {
        var updated = SessionStore.Load(storePath).UpsertNamed(session);
        SessionStore.Save(updated, storePath);
        Reload();
    }

    public void DeleteNamed(string name)
    {
        var updated = SessionStore.Load(storePath).RemoveNamed(name);
        SessionStore.Save(updated, storePath);
        Reload();
    }
}
