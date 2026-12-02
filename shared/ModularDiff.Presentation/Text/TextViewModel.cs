using System.IO;
using ModularDiff.Presentation.Abstractions;
using ModularDiff.Presentation.Menus;
using ModularDiff.Presentation.Tabs;

namespace ModularDiff.Presentation.Text;

/// <summary>
/// The file tab on screen: what it shows (text, the empty state, a hex dump or a picture), its
/// titles and messages, the find and replace boxes, the view toggles — and everything one does to
/// the tab's text: edits, history, block merges, the re-comparison that follows an edit, find and
/// replace, line tools, manual alignment. The tab's own state lives in its
/// <see cref="TextSessionViewModel"/>; this is the state of showing one.
/// </summary>
public sealed partial class TextViewModel : ObservableObject
{
    private readonly StatusBarViewModel _status;
    private readonly CompareOptionsViewModel _options;
    private readonly PluginCatalog _plugins;
    private readonly IDialogService _dialogs;
    private readonly List<(int LeftLine, int RightLine)> _alignmentHints = [];
    private readonly HashSet<int> _isolatedLeft = [], _isolatedRight = [];
    private readonly Dictionary<int, (EditSide Side, int Line)> _bookmarks = [];
    private CancellationTokenSource? _recompareCancellation;

    public TextViewModel(StatusBarViewModel status, CompareOptionsViewModel options, PluginCatalog plugins, IDialogService dialogs)
    {
        _status = status; _options = options; _plugins = plugins; _dialogs = dialogs;
    }

    /// <summary>Set by the owner: whether a sync preview holds the window (no edit may start).</summary>
    public bool IsSyncActive { get; set; }

    /// <summary>The hex and picture panes of the view; null where there are none (a test).</summary>
    public IBinaryViewHost? BinaryView { get; set; }

    // ── what is on screen ──

    /// <summary>The tab whose content the panes show — the active tab, or the one being loaded.</summary>
    public TextSessionViewModel? Session { get; private set; }

    public ComparisonResult? FileResult => Session?.FileResult;
    public FileComparison? TextFile => Session?.TextFile;
    public TextPresentation? Presentation => Session?.Presentation;
    public IReadOnlyList<AlignedRow> Rows => Session?.Presentation?.Rows ?? [];
    public IEditBuffer? LeftBuffer => Session?.LeftBuffer;
    public IEditBuffer? RightBuffer => Session?.RightBuffer;
    public bool HasDirtyBuffers => LeftBuffer?.IsDirty == true || RightBuffer?.IsDirty == true;

    public int CurrentHunk { get => Session?.CurrentHunk ?? -1; set { if (Session is { } session) session.CurrentHunk = value; } }
    public FolderNode? SourceNode { get => Session?.SourceNode; set { if (Session is { } session) session.SourceNode = value; } }

    /// <summary>True between an edit and the comparison that follows it: the panes show the
    /// unaligned draft, so nothing may be exported of it.</summary>
    [ObservableProperty] private bool _isDraft;

    [ObservableProperty] private EditSide _activeSide = EditSide.Left;
    public IEditBuffer? ActiveBuffer => ActiveSide == EditSide.Left ? LeftBuffer : RightBuffer;

    /// <summary>The comparison an edit started, so that what waits for it can.</summary>
    public Task EditTask { get; private set; } = Task.CompletedTask;

    public void Adopt(TextSessionViewModel? session)
    {
        Session = session;
        _recompareCancellation?.Cancel();
    }

    // ── the selection, as the panes report it ──

    /// <summary>A pane's caret, its selection's anchor, the source lines the selection covers and
    /// the row it is on — the view reports these whenever they move.</summary>
    public sealed record PaneSelection(int Caret, int Anchor, IReadOnlyList<int> Lines, int Row);

    private static readonly PaneSelection NoSelection = new(0, 0, [], -1);
    private PaneSelection _leftSelection = NoSelection, _rightSelection = NoSelection;

    public PaneSelection Selection(EditSide side) => side == EditSide.Left ? _leftSelection : _rightSelection;
    public PaneSelection ActiveSelection => Selection(ActiveSide);
    public int SelectedRow => _leftSelection.Row;

    public void ReportSelection(EditSide side, int caret, int anchor, IReadOnlyList<int> lines, int row)
    {
        var selection = new PaneSelection(caret, anchor, lines, row);
        if (side == EditSide.Left) _leftSelection = selection; else _rightSelection = selection;
    }

    /// <summary>Reset the reported selections: the panes attached other buffers.</summary>
    public void ResetSelection() => _leftSelection = _rightSelection = NoSelection;

    /// <summary>The user selected a row (or the caret moved to another one): the hunk counter follows it.</summary>
    public void SelectRow(int row)
    {
        _leftSelection = _leftSelection with { Row = row };
        _rightSelection = _rightSelection with { Row = row };
        if (Presentation is { } presentation && row >= 0 && row < presentation.Rows.Count)
        {
            CurrentHunk = presentation.Rows[row].HunkId;
            _status.Hunk = CurrentHunk >= 0 ? Lang.Get("hunks_index", CurrentHunk + 1, presentation.Hunks.Count) : Lang.Get("hunks_count", presentation.Hunks.Count);
        }
        else CurrentHunk = -1;
        EditStateChanged?.Invoke();
    }

    /// <summary>Whether the buffers still match the comparison on screen, so that a block copy
    /// would copy what the user sees.</summary>
    public bool HasValidDiff =>
        Session?.State.Comparison is { } diff && LeftBuffer?.Version == diff.LeftVersion && RightBuffer?.Version == diff.RightVersion;

    /// <summary>A difference block may be copied to the other side; all of them may be copied at once.</summary>
    public bool CanMergeCurrentBlock => HasValidDiff && CurrentHunk >= 0 && _options.BlockMerge is not null;
    public bool CanMergeAllBlocks => HasValidDiff && Presentation is { Hunks.Count: > 0 } && _options.BlockMerge is not null;

    /// <summary>Set by the owner: the text view (a tab) is what the window shows.</summary>
    public bool IsOnScreen { get; set; }

    // ── bound state ──

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmptyVisible))]
    private TextSurfaceMode _surface = TextSurfaceMode.Text;

    public bool IsEmptyVisible => Surface == TextSurfaceMode.Empty;

    [ObservableProperty] private string _leftFileTitle = "";
    [ObservableProperty] private string _rightFileTitle = "";
    [ObservableProperty] private string _leftFileTitleTip = "";
    [ObservableProperty] private string _rightFileTitleTip = "";
    [ObservableProperty] private string _leftFileInfo = "";
    [ObservableProperty] private string _rightFileInfo = "";

    [ObservableProperty] private string _findQuery = "";
    [ObservableProperty] private string _replaceText = "";
    [ObservableProperty] private bool _isReplaceVisible;

    /// <summary>0 all rows, 1 differences only, 2 with a little context.</summary>
    [ObservableProperty] private int _filterIndex;
    partial void OnFilterIndexChanged(int value)
    {
        if (!_suspendFilterRebuild) _ = RebuildFromFilterAsync();
    }

    [ObservableProperty] private bool _lockHorizontal = true;
    [ObservableProperty] private bool _showEndings;
    [ObservableProperty] private bool _wordWrap;
    [ObservableProperty] private bool _autoRealign = true;
    [ObservableProperty] private bool _isOverUnder;
    [ObservableProperty] private double _codeFontSize = 14;
    [ObservableProperty] private bool _isAwaitingAlignTarget;

    /// <summary>While <see cref="IsAwaitingAlignTarget"/>, the side whose lines are to be aligned: the
    /// click that picks the target line is expected on the other side.</summary>
    public EditSide? AlignSourceSide { get; private set; }

    private Func<string, IReadOnlyList<SyntaxToken>>? _syntaxHighlighter;
    /// <summary>The highlighter of the file's language, for both panes.</summary>
    public Func<string, IReadOnlyList<SyntaxToken>>? SyntaxHighlighter { get => _syntaxHighlighter; private set { _syntaxHighlighter = value; OnPropertyChanged(); } }

    // ── what the view is asked to do ──

    /// <summary>The rows both panes show; the second argument scrolls them to the top.</summary>
    public event Action<IReadOnlyList<AlignedRow>, bool>? RowsSet;
    /// <summary>The overview shows the presentation of the session on screen.</summary>
    public event Action? PresentationSet;
    /// <summary>The panes attach the buffers of the session on screen.</summary>
    public event Action? BuffersAttached;
    /// <summary>Nothing is shown: no rows, no overview, no binary pane.</summary>
    public event Action? Cleared;
    public event Action<CaretRequest>? CaretSet;
    /// <summary>Both panes select a row and the left one takes the focus.</summary>
    public event Action<int>? RowRevealRequested;
    /// <summary>Both panes select a row.</summary>
    public event Action<int>? RowSelectionRequested;
    /// <summary>Both panes take the selected row of one pane.</summary>
    public event Action<EditSide>? RowSyncRequested;
    public event Action<FocusTarget>? FocusRequested;
    /// <summary>The panes scroll back to where the tab was left.</summary>
    public event Action<double, double>? OffsetsRestoreRequested;
    public event Action<EditSide, int, int>? ColumnSelectionRequested;
    /// <summary>Previous/next difference in the folder view: the lists move their selection.</summary>
    public event Action<int>? FolderNavigateRequested;
    public event Action? TabRevealRequested;
    /// <summary>The active pane keeps its selection over text that just changed length.</summary>
    public event Action<EditSide>? CaretPreserveRequested;
    /// <summary>The hex pane scrolls to a byte offset.</summary>
    public event Action<long>? HexOffsetRequested;

    public void RequestTabReveal() => TabRevealRequested?.Invoke();
    public void RequestHexOffset(long offset) => HexOffsetRequested?.Invoke(offset);

    /// <summary>The buffers, the comparison or the presentation changed: edit state, titles and the
    /// export flag are to be recomputed by the owner.</summary>
    public event Action? EditStateChanged;

    // ── commands ──

    [RelayCommand] private void ZoomIn() => CodeFontSize = Math.Min(24, CodeFontSize + 1);
    [RelayCommand] private void ZoomOut() => CodeFontSize = Math.Max(10, CodeFontSize - 1);
    [RelayCommand] private void ToggleLayout()
    {
        IsOverUnder = !IsOverUnder;
        _status.Text = Lang.Get(IsOverUnder ? "status_layout_vertical" : "status_layout_horizontal");
    }
    [RelayCommand] private void HideReplace() => IsReplaceVisible = false;
    [RelayCommand] private Task FindNextAsync() => FindNext();
    [RelayCommand] private Task ReplaceOneAsync() => ReplaceAsync(all: false);
    [RelayCommand] private Task ReplaceAllAsync() => ReplaceAsync(all: true);
    [RelayCommand] private Task NextHunkAsync() => NavigateHunkAsync(1);
    [RelayCommand] private Task PreviousHunkAsync() => NavigateHunkAsync(-1);
    /// <summary>Ctrl+L: the active side's cursor line goes to the other side.</summary>
    [RelayCommand] private Task CopyLineToOtherSideAsync() => CopyLineAsync(ActiveSide == EditSide.Left);
    [RelayCommand] private void ToggleWrap() => WordWrap = !WordWrap;

    // ── titles, messages, counters ──

    /// <summary>Path-bar entries: the file pair as typed paths. The line counts under the titles
    /// come from the file; recomputed when the language changes.</summary>
    public void RefreshHeaders()
    {
        if (TextFile is not { } file) { LeftFileInfo = ""; RightFileInfo = ""; return; }
        LeftFileInfo = file.Status == FileStatus.RightOnly ? Lang.Get("status_file_right_only") : Lang.Get("status_lines_left", file.Lines.Count(line => line.LeftLine is not null));
        RightFileInfo = file.Status == FileStatus.LeftOnly ? Lang.Get("status_file_right_only") : Lang.Get("status_lines_right", file.Lines.Count(line => line.RightLine is not null));
    }

    /// <summary>The titles above the panes: the buffers' paths with their unsaved marker once the
    /// files are editable, the pair's paths before that; a blank tab shows none.</summary>
    public void RefreshTitles()
    {
        if (Session is not { IsBlank: false }) { LeftFileTitle = RightFileTitle = LeftFileTitleTip = RightFileTitleTip = ""; return; }
        if (LeftBuffer is { } left && RightBuffer is { } right)
        {
            LeftFileTitle = (left.IsDirty ? "● " : "") + left.Path;
            RightFileTitle = (right.IsDirty ? "● " : "") + right.Path;
            LeftFileTitleTip = $"{left.Path}\n{left.Snapshot().Encoding.Name} · {Lang.Get(left.IsDirty ? "unsaved_label" : "saved_label")}";
            RightFileTitleTip = $"{right.Path}\n{right.Snapshot().Encoding.Name} · {Lang.Get(right.IsDirty ? "unsaved_label" : "saved_label")}";
        }
        else if (FileResult is { } result)
        {
            LeftFileTitle = LeftFileTitleTip = result.LeftPath;
            RightFileTitle = RightFileTitleTip = result.RightPath;
        }
        else { LeftFileTitle = RightFileTitle = LeftFileTitleTip = RightFileTitleTip = ""; }
        if (Session is { } session) session.IsDirty = HasDirtyBuffers;
    }

    /// <summary>Empty-state text and the hint line under the panes, both derived from the current
    /// file; plugin notes are routed through Lang.Text so they follow the UI language.</summary>
    public void RefreshFileMessages()
    {
        if (TextFile is not { } file) { _status.Detail = ""; _status.EmptyMessage = ""; return; }
        _status.EmptyMessage = file.Status == FileStatus.Error ? (file.Note is { } error ? Lang.Text(error) : Lang.Get("file_read_error"))
            : file.IsBinary ? Lang.Get("binary_no_text", file.Note is { } note ? Lang.Text(note) : "")
            : Lang.Get("empty_file");
        _status.Detail = (file.IsApproximate ? Lang.Get("approx_align_prefix") : "")
            + (file.Note is { } detail ? Lang.Text(detail) : Lang.Get("detail_nav_hint"));
    }

    /// <summary>The difference counter left of the status message, for text, hex and picture views alike.</summary>
    public void RefreshHunkLabel()
    {
        if (Presentation is { } presentation)
            _status.Hunk = CurrentHunk >= 0 && CurrentHunk < presentation.Hunks.Count
                ? Lang.Get("hunks_index", CurrentHunk + 1, presentation.Hunks.Count)
                : Lang.Get("hunks_count", presentation.Hunks.Count);
        else if (Surface == TextSurfaceMode.Picture && TextFile?.Note is { } pictureNote) _status.Hunk = Lang.Text(pictureNote);
        else if (Surface == TextSurfaceMode.Hex && TextFile?.BinaryDiffs is { } diffs) _status.Hunk = Lang.Get("byte_diffs", diffs.Count);
        else _status.Hunk = "";
    }

    /// <summary>Every text derived from the active language.</summary>
    public void Relocalize()
    {
        RefreshHeaders(); RefreshFileMessages(); RefreshHunkLabel(); RefreshTitles();
    }

    /// <summary>Routes the current file's extension to a syntax highlighter from the grammar and
    /// file-type plugins; null leaves the panes their built-in fallback.</summary>
    public void UpdateSyntaxHighlighter()
    {
        string? path = TextFile?.RelativePath is { } relative ? relative : Session?.LeftPath;
        if (string.IsNullOrWhiteSpace(path)) { SyntaxHighlighter = null; return; }
        string extension = Path.GetExtension(path);
        if (_options.Grammars.FirstOrDefault(grammar => grammar.Extensions.Contains(extension, StringComparer.OrdinalIgnoreCase)) is { } grammar)
            SyntaxHighlighter = line => grammar.Tokenize(line, extension) ?? [];
        else if (_options.FileTypes.FirstOrDefault(provider => provider.Extensions.Contains(extension, StringComparer.OrdinalIgnoreCase)) is { } provider)
            SyntaxHighlighter = line => provider.HighlightLine(line) ?? [];
        else SyntaxHighlighter = null;
    }

    public static readonly HashSet<string> PictureExtensions = new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".bmp", ".gif" };

    private IEditBuffer? Buffer(EditSide side) => side == EditSide.Left ? LeftBuffer : RightBuffer;
}
