using System.Collections.ObjectModel;

namespace ModularDiff.Presentation.Tabs;

/// <summary>
/// The open file tabs and which one is active, kept apart from the window's tab strip.
/// </summary>
public sealed partial class TabsViewModel : ObservableObject
{
    public ObservableCollection<TextSessionViewModel> Sessions { get; } = [];

    [ObservableProperty]
    private TextSessionViewModel? _active;

    partial void OnActiveChanged(TextSessionViewModel? oldValue, TextSessionViewModel? newValue)
    {
        if (oldValue is not null) oldValue.IsActive = false;
        if (newValue is not null) newValue.IsActive = true;
    }

    public TextSessionViewModel? FindByPair(string leftPath, string rightPath) =>
        Sessions.FirstOrDefault(s =>
            string.Equals(s.LeftPath, leftPath, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(s.RightPath, rightPath, StringComparison.OrdinalIgnoreCase));

    public void Add(TextSessionViewModel session) => Sessions.Add(session);

    public bool Remove(TextSessionViewModel session)
    {
        if (ReferenceEquals(Active, session)) Active = null;
        return Sessions.Remove(session);
    }

    public int IndexOf(TextSessionViewModel session) => Sessions.IndexOf(session);

    public void Relocalize()
    {
        foreach (TextSessionViewModel session in Sessions)
            if (session.IsBlank) session.Title = Lang.Get("tab_new_compare");
    }
}
