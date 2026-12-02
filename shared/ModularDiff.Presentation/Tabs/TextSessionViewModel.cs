namespace ModularDiff.Presentation.Tabs;

/// <summary>Captions of file pairs, made for a narrow tab: both names when they differ, the name
/// once when both sides carry the same file name (the tab tooltip holds the full paths).</summary>
public static class PairCaption
{
    public const string PairSeparator = " ↔ ";

    public static string Of(string leftPath, string rightPath)
    {
        string left = Path.GetFileName(leftPath), right = Path.GetFileName(rightPath);
        return string.Equals(left, right, StringComparison.OrdinalIgnoreCase) ? left : left + PairSeparator + right;
    }
}

/// <summary>
/// One open file-comparison tab: its pair of paths, the comparison of the pair, and its editing
/// state — the buffers, the latest buffer comparison and the aligned presentation live in the
/// Core <see cref="ComparisonSession"/> that is this tab's single source of truth. The strip that
/// lists the tabs binds to these; the window never keeps tab state of its own.
/// </summary>
public sealed partial class TextSessionViewModel(ComparisonSession state) : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayTitle))]
    private string _leftPath = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayTitle))]
    private string _rightPath = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayTitle))]
    [NotifyPropertyChangedFor(nameof(ToolTip))]
    private string _title = Lang.Get("tab_new_compare");

    /// <summary>The "new comparison" tab: both paths empty. It is adopted by the first pair
    /// compared while it is active (like a browser's new-tab page) and its title comes from the
    /// language pack.</summary>
    [ObservableProperty]
    private bool _isBlank;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayTitle))]
    private bool _isDirty;

    [ObservableProperty]
    private bool _isActive;

    public string DisplayTitle => IsDirty ? "● " + Title : Title;
    public string ToolTip => IsBlank ? Title : LeftPath + "\n" + RightPath;

    /// <summary>The editing state: buffers, buffer comparison and presentation, with a version that
    /// moves on every mutation.</summary>
    public ComparisonSession State { get; set; } = state;

    public IEditBuffer? LeftBuffer => State.Left;
    public IEditBuffer? RightBuffer => State.Right;
    public BufferComparison? BufferDiff => State.Comparison;
    public TextPresentation? Presentation => State.Presentation;

    public ComparisonResult? FileResult { get; set; }
    public FileComparison? TextFile { get; set; }

    /// <summary>The request the pair was compared with — the root comparison's algorithm and
    /// options; the buffer re-comparisons after an edit use it too.</summary>
    public ComparisonRequest? Request { get; set; }

    /// <summary>The folder row the pair was opened from, or null when it was typed into the path bar.</summary>
    public FolderNode? SourceNode { get; set; }
    public int CurrentHunk { get; set; } = -1;

    /// <summary>The comparison that keeps this tab; it runs the tab's commands. Set when the tab is listed.</summary>
    private ComparisonViewModel? _owner;
    public AsyncRelayCommand? CloseCommand { get; private set; }
    public AsyncRelayCommand? CloseOthersCommand { get; private set; }
    public AsyncRelayCommand? CloseAllCommand { get; private set; }

    internal void Attach(ComparisonViewModel owner)
    {
        _owner = owner;
        CloseCommand = new AsyncRelayCommand(() => owner.CloseTabAsync(this));
        CloseOthersCommand = new AsyncRelayCommand(() => owner.CloseOtherTabsAsync(this));
        CloseAllCommand = new AsyncRelayCommand(() => owner.CloseAllTabsAsync());
    }

    /// <summary>Takes what was loaded for its pair — the editing state, the comparison, the
    /// presentation — from a scratch tab; this tab is the one listed and switched to.</summary>
    public void TakeOver(TextSessionViewModel loaded)
    {
        State = loaded.State; FileResult = loaded.FileResult; TextFile = loaded.TextFile;
        Request = loaded.Request; SourceNode = loaded.SourceNode; Surface = loaded.Surface; CurrentHunk = loaded.CurrentHunk;
        IsDirty = HasDirtyBuffers;
    }

    public bool HasDirtyBuffers => LeftBuffer?.IsDirty == true || RightBuffer?.IsDirty == true;

    /// <summary>Where each pane was scrolled when the tab was left; the view restores it.</summary>
    public double LeftVOffset { get; set; }
    public double RightVOffset { get; set; }

    /// <summary>How the tab shows its pair: text, the empty state, a hex dump or a picture.</summary>
    public TextSurfaceMode Surface { get; set; } = TextSurfaceMode.Text;

    /// <summary>File titles above the panes belong to the tab: a blank tab shows none instead of
    /// the titles of whatever was on screen before.</summary>
    public string LeftTitle { get; set; } = "";
    public string RightTitle { get; set; } = "";
    public string LeftTitleTip { get; set; } = "";
    public string RightTitleTip { get; set; } = "";
}
