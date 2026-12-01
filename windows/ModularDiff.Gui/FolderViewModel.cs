using System.ComponentModel;
using System.Windows.Input;
using ModularDiff.Core;
using ModularDiff.Gui.Controls;

namespace ModularDiff.Gui;

/// <summary>
/// The state of the folder view, kept apart from the window: which tree it shows, what is filtered
/// out, which folders are open, what each side has selected, and what the view's commands do to
/// that. The view binds to it and forwards the gestures to its commands. What is left for the
/// window is what needs one — opening a file in a tab — and it is asked for that. Nothing here
/// needs a window, so all of it is tested without one (WpfLogicTests).
/// </summary>
public sealed class FolderViewModel : INotifyPropertyChanged
{
    private readonly List<FolderNode> _rows = [];
    private FolderTree? _tree;
    private FolderNameFilter _nameFilter = FolderNameFilter.Create("", regexMode: false);
    private int _statusFilter;
    private string _query = "";
    private bool _regexQuery;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>The row set was computed again: after a filter, a folder opened or closed, a scan
    /// found more, or another tree was shown. The selections may have followed it — silently, so
    /// this is also the moment to look at them again.</summary>
    public event EventHandler? RowsChanged;

    /// <summary>The user changed what is filtered out. A new result starts at the top.</summary>
    public event EventHandler? FilterChanged;

    /// <summary>The user asked to open the selection, and it is files: as <see cref="FolderOpenPlan"/>
    /// decides. A folder picked alone is opened here, not asked for.</summary>
    public event EventHandler<FolderOpenPlan>? OpenRequested;

    public FolderViewModel()
    {
        ActivateCommand = new RelayCommand<FolderNode>(Activate);
        ExpandCommand = new RelayCommand<FolderNode>(Expand);
        CollapseCommand = new RelayCommand<FolderNode>(Collapse);
        ExpandAllCommand = new RelayCommand(ExpandAll);
        CollapseAllCommand = new RelayCommand(CollapseAll);
        ClearFilterCommand = new RelayCommand(() => Query = "");
    }

    /// <summary>A double-click, Enter, or a click on a folder's arrow: a folder opens and closes, a
    /// file asks for the selection to be opened.</summary>
    public ICommand ActivateCommand { get; }
    /// <summary>The → key on a folder's row.</summary>
    public ICommand ExpandCommand { get; }
    /// <summary>The ← key on a folder's row.</summary>
    public ICommand CollapseCommand { get; }
    public ICommand ExpandAllCommand { get; }
    public ICommand CollapseAllCommand { get; }
    /// <summary>Empties the name filter.</summary>
    public ICommand ClearFilterCommand { get; }

    /// <summary>The tree being shown; null while none is.</summary>
    public FolderTree? Tree => _tree;

    /// <summary>The rows on screen, in tree order. The same list all along: read it, do not keep it.</summary>
    public IReadOnlyList<FolderNode> Rows => _rows;

    /// <summary>The name filter in force — what the batch sync applies to the whole result.</summary>
    public FolderNameFilter NameFilter => _nameFilter;

    /// <summary>Why the name filter matches nothing, in the filter's own words; null while it is valid.</summary>
    public string? FilterError => _nameFilter.Error;

    /// <summary>0 all, 1 different, 2 same, 3 left only, 4 right only — the order of the status box.</summary>
    public int StatusFilter
    {
        get => _statusFilter;
        set { if (value == _statusFilter) return; _statusFilter = value; Announce(nameof(StatusFilter)); Refilter(); FilterChanged?.Invoke(this, EventArgs.Empty); }
    }

    /// <summary>What the rows' names and paths have to contain — or, as a glob or an expression, match.</summary>
    public string Query
    {
        get => _query;
        set { if (string.Equals(value, _query, StringComparison.Ordinal)) return; _query = value; Announce(nameof(Query)); Refilter(); FilterChanged?.Invoke(this, EventArgs.Empty); }
    }

    /// <summary>Whether <see cref="Query"/> is a regular expression rather than text or a glob.</summary>
    public bool RegexQuery
    {
        get => _regexQuery;
        set { if (value == _regexQuery) return; _regexQuery = value; Announce(nameof(RegexQuery)); Refilter(); FilterChanged?.Invoke(this, EventArgs.Empty); }
    }

    /// <summary>What each side has selected. Independent: the left and the right may pick different files.</summary>
    public FolderSelection Left { get; } = new();
    public FolderSelection Right { get; } = new();

    /// <summary>The files among the rows, and among the whole tree: "N visible files / M files".</summary>
    public int VisibleFiles => _rows.Count(node => !node.IsDirectory);
    public int TotalFiles => _tree?.All.Count(node => !node.IsDirectory) ?? 0;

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

    /// <summary>A row the user asked to open: a folder opens and closes here; a file is the
    /// selection's business.</summary>
    public void Activate(FolderNode node)
    {
        if (node.IsDirectory) Toggle(node);
        else RequestOpen();
    }

    /// <summary>Asks for the selection to be opened, as <see cref="FolderOpenPlan"/> decides.</summary>
    public void RequestOpen()
    {
        FolderOpenPlan plan = FolderOpenPlan.For(Left.Primary, Right.Primary);
        if (plan.Open == FolderOpen.ToggleFolder) Toggle(plan.Left!);
        else if (plan.Open != FolderOpen.Nothing) OpenRequested?.Invoke(this, plan);
    }

    public void Toggle(FolderNode node) => SetExpanded(node, !node.IsExpanded);

    public void Expand(FolderNode node) => SetExpanded(node, true);

    public void Collapse(FolderNode node) => SetExpanded(node, false);

    private void SetExpanded(FolderNode node, bool expanded)
    {
        if (!node.IsDirectory || node.IsExpanded == expanded) return;
        node.IsExpanded = expanded;
        RefreshRows();
    }

    public void ExpandAll() => SetAllExpanded(true);

    public void CollapseAll() => SetAllExpanded(false);

    private void SetAllExpanded(bool expanded)
    {
        if (_tree is null) return;
        foreach (var node in _tree.All) node.IsExpanded = expanded;
        RefreshRows();
    }

    private void Refilter(FolderNode? leftFallback = null, FolderNode? rightFallback = null)
    {
        _nameFilter = FolderNameFilter.Create(_query, _regexQuery);
        _rows.Clear();
        if (_tree is not null) _rows.AddRange(_tree.Visible(_statusFilter, _nameFilter));
        Left.Retain(_rows, leftFallback);
        Right.Retain(_rows, rightFallback);
        Announce(nameof(FilterError));
        RowsChanged?.Invoke(this, EventArgs.Empty);
    }

    private static FolderNode? Find(FolderTree tree, FolderNode? node) =>
        node is null ? null : tree.All.FirstOrDefault(other => string.Equals(other.RelativePath, node.RelativePath, StringComparison.OrdinalIgnoreCase));

    private void Announce(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
