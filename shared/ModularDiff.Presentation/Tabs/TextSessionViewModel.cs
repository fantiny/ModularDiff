using ModularDiff.Presentation.Folders;

namespace ModularDiff.Presentation.Tabs;

/// <summary>
/// One open file-comparison tab's state, kept apart from the WPF tab button that displays it.
/// </summary>
public sealed partial class TextSessionViewModel : ObservableObject
{
    [ObservableProperty] private string _leftPath = "";
    [ObservableProperty] private string _rightPath = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayTitle))]
    private string _title = Lang.Get("tab_new_compare");

    [ObservableProperty] private string _fullTitle = "";
    [ObservableProperty] private bool _isBlank;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayTitle))]
    private bool _isDirty;

    [ObservableProperty] private bool _isActive;

    public string DisplayTitle => IsDirty ? "* " + Title : Title;

    /// <summary>File titles above the panes belong to the tab: a blank tab shows none instead of
    /// the titles of whatever was on screen before.</summary>
    public string LeftTitle { get; set; } = "";
    public string RightTitle { get; set; } = "";
    public string LeftTitleTip { get; set; } = "";
    public string RightTitleTip { get; set; } = "";

    public ComparisonResult? FileResult { get; set; }
    public TextPresentation? Presentation { get; set; }
    public FileComparison? TextFile { get; set; }
    public FolderNode? SourceNode { get; set; }
    public IEditBuffer? LeftBuffer { get; set; }
    public IEditBuffer? RightBuffer { get; set; }
    public BufferComparison? BufferDiff { get; set; }
    public int CurrentHunk { get; set; } = -1;
    public double LeftVOffset { get; set; }
    public double RightVOffset { get; set; }
}
