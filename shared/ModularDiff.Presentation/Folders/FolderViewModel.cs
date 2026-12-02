using System.ComponentModel;
namespace ModularDiff.Presentation.Folders;

/// <summary>
/// The state of the folder view, kept apart from any window: which tree it shows, what is
/// filtered out, which folders are open, what each side has selected, and what the view's
/// commands do to that. The view binds to it and forwards the gestures to its commands. What is
/// left for the window is what needs one — opening a file in a tab — and it is asked for that.
/// Nothing here needs a window, so all of it is tested without one.
/// </summary>
public sealed partial class FolderViewModel : ObservableObject
{
    private readonly List<FolderNode> _rows = [];
    private FolderTree? _tree;
    private FolderNameFilter _nameFilter = FolderNameFilter.Create("", regexMode: false);

    /// <summary>The row set was computed again: after a filter, a folder opened or closed, a scan
    /// found more, or another tree was shown. The selections may have followed it — silently, so
    /// this is also the moment to look at them again.</summary>
    public event EventHandler? RowsChanged;

    /// <summary>The user changed what is filtered out. A new result starts at the top.</summary>
    public event EventHandler? FilterChanged;

    /// <summary>The user asked to open the selection, and it is files: as <see cref="FolderOpenPlan"/>
    /// decides. A folder picked alone is opened here, not asked for.</summary>
    public event EventHandler<FolderOpenPlan>? OpenRequested;

    /// <summary>0 all, 1 different, 2 same, 3 left only, 4 right only — the order of the status box.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FilterError))]
    private int _statusFilter;

    /// <summary>What the rows' names and paths have to contain — or, as a glob or an expression, match.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FilterError))]
    private string _query = "";

    /// <summary>Whether <see cref="Query"/> is a regular expression rather than text or a glob.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FilterError))]
    private bool _regexQuery;

    /// <summary>The tree being shown; null while none is.</summary>
    public FolderTree? Tree => _tree;

    /// <summary>The rows on screen, in tree order. The same list all along: read it, do not keep it.</summary>
    public IReadOnlyList<FolderNode> Rows => _rows;

    /// <summary>The name filter in force — what the batch sync applies to the whole result.</summary>
    public FolderNameFilter NameFilter => _nameFilter;

    /// <summary>Why the name filter matches nothing, in the filter's own words; null while it is valid.</summary>
    public string? FilterError => _nameFilter.Error;

    /// <summary>What each side has selected. Independent: the left and the right may pick different files.</summary>
    public FolderSelection Left { get; } = new();
    public FolderSelection Right { get; } = new();

    /// <summary>The files among the rows, and among the whole tree: "N visible files / M files".</summary>
    public int VisibleFiles => _rows.Count(node => !node.IsDirectory);
    public int TotalFiles => _tree?.All.Count(node => !node.IsDirectory) ?? 0;

    /// <summary>"N visible files / M files", as the folder toolbar shows it at the right. Both counts
    /// come from the tree: the result the comparison was handed is the root wave alone while a scan
    /// runs, and it counts the folder entries too.</summary>
    public string SummaryText => Tree is null ? "" : Lang.Get("folder_visible_summary", VisibleFiles, TotalFiles);

    /// <summary>While set, a selection change does not reword the status line: the selection moved
    /// because a file was opened or the folders were compared again, not by hand.</summary>
    public bool SelectionStatusSuspended { get; set; }

    /// <summary>What the status line says about the two sides' picks: the pair they will be compared
    /// as, the row's description when one row is picked, nothing when none is.</summary>
    public string? SelectionStatus()
    {
        FolderNode? left = Left.Primary, right = Right.Primary;
        if (FolderOpenPlan.IsCrossPair(left, right)) return Lang.Get("status_will_compare", left!.Name, right!.Name);
        if (left is FolderNode node || right is FolderNode) return (left ?? right)!.Description;
        return null;
    }

    /// <summary>A row is to be scrolled into view in both lists (previous/next difference).</summary>
    public event Action<FolderNode>? RevealRequested;

    /// <summary>Previous/next changed file among the rows, starting from the left side's pick; the
    /// left side selects it and both lists scroll it into view.</summary>
    public void NavigateChanged(int direction)
    {
        var changed = Rows.Where(node => !node.IsDirectory && node.Status != FileStatus.Equal).ToArray();
        if (changed.Length == 0) return;
        int index = Array.IndexOf(changed, Left.Primary);
        if (index < 0) index = direction > 0 ? -1 : 0;
        FolderNode node = changed[(index + direction + changed.Length) % changed.Length];
        Left.Select(node);
        RevealRequested?.Invoke(node);
    }

    /// <summary>Shows another tree — or none. With <paramref name="keepState"/>, the open folders and
    /// each side's selection are carried over by path: for the tree rebuilt from a finished
    /// comparison, or after a sync. Without it, nothing is carried over: every folder closed,
    /// each side on the first row — a new comparison.</summary>
    public void Show(FolderTree? tree, bool keepState = false)
    {
        HashSet<string>? open = null;
        FolderNode? left = null, right = null;
        if (keepState && tree is not null && _tree is not null)
        {
            open = _tree.All.Where(node => node.IsDirectory && node.IsExpanded).Select(node => node.RelativePath)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            left = Find(tree, Left.Primary);
            right = Find(tree, Right.Primary);
        }
        else
        {
            // Nothing is carried over. Whatever state the tree is in — it may have been shown before —
            // every folder is closed, and nothing stays selected: the rows then select the first.
            if (tree is not null)
                foreach (var node in tree.All) node.IsExpanded = false;
            Left.Retain([], null);
            Right.Retain([], null);
        }
        _tree = tree;
        if (tree is not null && open is not null)
            foreach (var node in tree.All.Where(node => node.IsDirectory && open.Contains(node.RelativePath)))
                node.IsExpanded = true;
        Refilter(left, right);
    }

    /// <summary>Computes the rows again: the tree changed in place — the scan found more, a file resolved.</summary>
    public void RefreshRows() => Refilter();

    /// <summary>The Open button and Enter: open the selection, as <see cref="FolderOpenPlan"/> decides.</summary>
    [RelayCommand] public void RequestOpen()
    {
        FolderOpenPlan plan = FolderOpenPlan.For(Left.Primary, Right.Primary);
        if (plan.Open == FolderOpen.ToggleFolder) Toggle(plan.Left!);
        else if (plan.Open != FolderOpen.Nothing) OpenRequested?.Invoke(this, plan);
    }

    /// <summary>A double-click, Enter, or a click on a folder's arrow: a folder opens and closes, a
    /// file asks for the selection to be opened.</summary>
    [RelayCommand]
    private void Activate(FolderNode node)
    {
        if (node.IsDirectory) Toggle(node);
        else RequestOpen();
    }

    [RelayCommand] private void Toggle(FolderNode node) => SetExpanded(node, !node.IsExpanded);
    [RelayCommand] private void Expand(FolderNode node) => SetExpanded(node, true);
    [RelayCommand] private void Collapse(FolderNode node) => SetExpanded(node, false);
    [RelayCommand] private void ExpandAll() => SetAllExpanded(true);
    [RelayCommand] private void CollapseAll() => SetAllExpanded(false);
    [RelayCommand] private void ClearFilter() => Query = "";

    partial void OnStatusFilterChanged(int value) => Filter();
    partial void OnQueryChanged(string value) => Filter();
    partial void OnRegexQueryChanged(bool value) => Filter();

    private void Filter()
    {
        Refilter();
        FilterChanged?.Invoke(this, EventArgs.Empty);
    }

    private void SetExpanded(FolderNode node, bool expanded)
    {
        if (!node.IsDirectory || node.IsExpanded == expanded) return;
        node.IsExpanded = expanded;
        RefreshRows();
    }

    private void SetAllExpanded(bool expanded)
    {
        if (_tree is null) return;
        foreach (var node in _tree.All) node.IsExpanded = expanded;
        RefreshRows();
    }

    private void Refilter(FolderNode? leftFallback = null, FolderNode? rightFallback = null)
    {
        _nameFilter = FolderNameFilter.Create(Query, RegexQuery);
        _rows.Clear();
        if (_tree is not null) _rows.AddRange(_tree.Visible(StatusFilter, _nameFilter));
        Left.Retain(_rows, leftFallback);
        Right.Retain(_rows, rightFallback);
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(FilterError)));
        RowsChanged?.Invoke(this, EventArgs.Empty);
    }

    private static FolderNode? Find(FolderTree tree, FolderNode? node) => node is null ? null : tree.Find(node.RelativePath);
}
