using System.Collections.ObjectModel;

namespace ModularDiff.Presentation.Tabs;

/// <summary>
/// The open file tabs and which one is active, kept apart from the strip that lists them. Setting
/// <see cref="Active"/> is what switching to a tab comes to; the owner of the tabs is told and
/// puts the tab on screen.
/// </summary>
public sealed partial class TabsViewModel(PluginCatalog plugins) : ObservableObject
{
    public ObservableCollection<TextSessionViewModel> Sessions { get; } = [];

    /// <summary>Called for every tab the list creates — the owner gives the tab its commands.</summary>
    public Action<TextSessionViewModel>? Created { get; set; }

    /// <summary>Raised when <see cref="Active"/> changed to a tab: that tab is to be put on screen.
    /// Not raised when there is no active tab (the folder view) — nothing of a tab is on screen then.</summary>
    public event Action<TextSessionViewModel>? ActivationRequested;

    [ObservableProperty]
    private TextSessionViewModel? _active;

    partial void OnActiveChanged(TextSessionViewModel? oldValue, TextSessionViewModel? newValue)
    {
        if (oldValue is not null) oldValue.IsActive = false;
        if (newValue is not null) newValue.IsActive = true;
        if (newValue is not null) ActivationRequested?.Invoke(newValue);
    }

    /// <summary>The tab showing this pair — or null. A blank tab has no identity of its own (it adopts
    /// whatever pair is compared while it is active), so it never matches by path.</summary>
    public TextSessionViewModel? FindByPair(string leftPath, string rightPath) =>
        Sessions.FirstOrDefault(session => !session.IsBlank
            && string.Equals(session.LeftPath, leftPath, StringComparison.OrdinalIgnoreCase)
            && string.Equals(session.RightPath, rightPath, StringComparison.OrdinalIgnoreCase));

    /// <summary>The tab for a pair: the one already open for it; else the active blank tab, adopted for
    /// the pair; else a new tab.</summary>
    public TextSessionViewModel FindOrAdopt(string left, string right)
    {
        if (FindByPair(left, right) is { } open) return open;
        if (Active is { IsBlank: true } blank)
        {
            blank.IsBlank = false;
            blank.LeftPath = left; blank.RightPath = right;
            blank.Title = PairCaption.Of(left, right);
            return blank;
        }
        var created = new TextSessionViewModel(new ComparisonSession(plugins)) { LeftPath = left, RightPath = right, Title = PairCaption.Of(left, right) };
        Sessions.Add(created);
        Created?.Invoke(created);
        return created;
    }

    /// <summary>A new tab for a pair — never an existing one. Blank when both paths are empty.</summary>
    public TextSessionViewModel Create(string left, string right)
    {
        bool blank = string.IsNullOrWhiteSpace(left) && string.IsNullOrWhiteSpace(right);
        var session = new TextSessionViewModel(new ComparisonSession(plugins)) { LeftPath = left, RightPath = right, IsBlank = blank };
        session.Title = blank ? Lang.Get("tab_new_compare") : PairCaption.Of(left, right);
        Sessions.Add(session);
        Created?.Invoke(session);
        return session;
    }

    public void Remove(TextSessionViewModel session) => Sessions.Remove(session);

    /// <summary>Language change: blank-tab titles come from the pack.</summary>
    public void Relocalize()
    {
        foreach (TextSessionViewModel session in Sessions)
            if (session.IsBlank) session.Title = Lang.Get("tab_new_compare");
    }
}
