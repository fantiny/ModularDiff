using System.IO;
using ModularDiff.Presentation.Abstractions;

namespace ModularDiff.Presentation.Merge;

/// <summary>A conflict of the merge result: the lines from the <see cref="Start"/> marker to the <see cref="End"/>
/// marker, with the <see cref="Middle"/> marker between the two sides.</summary>
public sealed record ConflictRange(int Start, int Middle, int End);

/// <summary>
/// Three-way merge of base, left and right into one result: the three files, the merge itself, the
/// conflicts of the result (git-style markers) and navigation among them, taking either side of a
/// conflict, and saving. The result is lines of text; the view shows them, colours them by
/// <see cref="Conflicts"/>, and reports the user's edits back through <see cref="Edit"/>.
/// </summary>
public sealed partial class MergeViewModel : ObservableObject
{
    private readonly PluginCatalog _plugins;
    private readonly IDialogService _dialogs;

    public MergeViewModel(PluginCatalog plugins, IDialogService dialogs)
    {
        _plugins = plugins; _dialogs = dialogs;
        StatusText = Lang.Get("merge_hint");
    }

    [ObservableProperty] private string _basePath = "";
    [ObservableProperty] private string _leftPath = "";
    [ObservableProperty] private string _rightPath = "";
    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private string _conflictLabel = "";
    [ObservableProperty] private bool _canTakeSide;
    [ObservableProperty] private bool _canSave;

    /// <summary>The conflict the navigation is on, as an index into <see cref="Conflicts"/>.</summary>
    [ObservableProperty] private int _currentConflict = -1;

    /// <summary>The result, one entry per line.</summary>
    public IReadOnlyList<string> Lines { get; private set; } = [];

    /// <summary>The conflicts of the result, by line index.</summary>
    public IReadOnlyList<ConflictRange> Conflicts { get; private set; } = [];

    public bool EverMerged { get; private set; }

    /// <summary>The result is to be shown again: a merge replaced it, a side was taken, or it was edited.</summary>
    public event Action? ResultChanged;

    public string ResultText => string.Join(Environment.NewLine, Lines) + (Lines.Count > 0 ? Environment.NewLine : "");

    [RelayCommand] private void BrowseBase() { if (_dialogs.PickFile(Lang.Get("merge_browse_base")) is { } path) BasePath = path; }
    [RelayCommand] private void BrowseLeft() { if (_dialogs.PickFile(Lang.Get("merge_browse_left")) is { } path) LeftPath = path; }
    [RelayCommand] private void BrowseRight() { if (_dialogs.PickFile(Lang.Get("merge_browse_right")) is { } path) RightPath = path; }

    /// <summary>The user edited the result: its conflicts are read again from the text.</summary>
    public void Edit(IReadOnlyList<string> lines)
    {
        Lines = lines;
        ReadConflicts();
    }

    /// <summary>测试/程序化入口:与 ▶ 按钮同一合并入口。</summary>
    public Task RunMergeAsync() => MergeAsync();

    [RelayCommand] private async Task MergeAsync()
    {
        try
        {
            if (!File.Exists(BasePath) || !File.Exists(LeftPath) || !File.Exists(RightPath))
            { StatusText = Lang.Get("merge_need_three_files"); return; }
            StatusText = Lang.Get("merge_working");
            string baseText = await File.ReadAllTextAsync(BasePath);
            string leftText = await File.ReadAllTextAsync(LeftPath);
            string rightText = await File.ReadAllTextAsync(RightPath);
            var merged = await Task.Run(() => ThreeWayMerger.Merge(LinesOf(baseText), LinesOf(leftText), LinesOf(rightText), "myers", _plugins));
            string newLine = leftText.Contains("\r\n") ? "\r\n" : "\n";
            string composed = merged.Compose(Path.GetFileName(LeftPath), Path.GetFileName(RightPath), newLine);
            Lines = LinesOf(composed);
            EverMerged = true;
            ReadConflicts();
            StatusText = merged.Clean ? Lang.Get("merge_clean_status") : Lang.Get("merge_conflicts_status", merged.Conflicts);
            ResultChanged?.Invoke();
        }
        catch (Exception ex) { StatusText = Lang.Get("merge_failed", Lang.Text(ex.Message)); }
    }

    /// <summary>The lines of a file: one per newline, without the empty entry that follows the final one.</summary>
    private static string[] LinesOf(string text)
    {
        string[] lines = text.Split(["\r\n", "\n", "\r"], StringSplitOptions.None);
        return lines.Length > 0 && lines[^1].Length == 0 ? lines[..^1] : lines;
    }

    /// <summary>Re-reads the conflict markers of the result and refreshes what may be done with them.</summary>
    private void ReadConflicts()
    {
        var conflicts = new List<ConflictRange>();
        int state = 0, start = -1, middle = -1;   // 0 none, 1 in left part, 2 in right part
        for (int i = 0; i < Lines.Count; i++)
        {
            string text = Lines[i];
            if (text.StartsWith("<<<<<<<", StringComparison.Ordinal)) { state = 1; start = i; }
            else if (text.StartsWith("=======", StringComparison.Ordinal) && state == 1) { state = 2; middle = i; }
            else if (text.StartsWith(">>>>>>>", StringComparison.Ordinal) && state == 2) { conflicts.Add(new(start, middle, i)); state = 0; }
        }
        Conflicts = conflicts;
        if (CurrentConflict >= conflicts.Count) CurrentConflict = conflicts.Count - 1;
        if (CurrentConflict < 0 && conflicts.Count > 0) CurrentConflict = 0;
        RefreshNavigation();
    }

    private void RefreshNavigation()
    {
        bool any = Conflicts.Count > 0;
        CanTakeSide = any;
        CanSave = Lines.Count > 0;
        ConflictLabel = any ? Lang.Get("merge_conflict_index", CurrentConflict + 1, Conflicts.Count) : Lang.Get(EverMerged ? "merge_no_conflicts" : "merge_not_merged");
    }

    public void Relocalize()
    {
        if (!EverMerged) StatusText = Lang.Get("merge_hint");
        RefreshNavigation();
    }

    [RelayCommand] private void PreviousConflict() => Navigate(-1);
    [RelayCommand] private void NextConflict() => Navigate(1);

    private void Navigate(int delta)
    {
        if (Conflicts.Count == 0) return;
        CurrentConflict = (CurrentConflict + delta + Conflicts.Count) % Conflicts.Count;
        RefreshNavigation();
    }

    [RelayCommand] private void TakeLeft() => TakeSide(left: true);
    [RelayCommand] private void TakeRight() => TakeSide(left: false);

    /// <summary>Resolves the current conflict by replacing the marked block with one side's lines.
    /// Public as the test/programmatic entry (same path as the ⇐/⇒ buttons).</summary>
    public bool TakeSide(bool left)
    {
        if (CurrentConflict < 0 || CurrentConflict >= Conflicts.Count) return false;
        ConflictRange range = Conflicts[CurrentConflict];
        int from = left ? range.Start + 1 : range.Middle + 1;
        int to = left ? range.Middle : range.End;
        var lines = Lines.ToList();
        for (int i = range.End; i >= range.Start; i--)
        {
            if (i >= from && i < to) continue;   // keep the chosen side's lines
            lines.RemoveAt(i);
        }
        Lines = lines;
        CurrentConflict = Math.Min(CurrentConflict, Conflicts.Count - 2);
        ReadConflicts();
        StatusText = Conflicts.Count == 0 ? Lang.Get("merge_all_resolved") : Lang.Get("merge_took_side", Lang.Get(left ? "side_left" : "side_right"), Conflicts.Count);
        ResultChanged?.Invoke();
        return true;
    }

    [RelayCommand] private async Task SaveAsync()
    {
        string fileName = string.IsNullOrWhiteSpace(LeftPath) ? "merged.txt" : Path.GetFileName(LeftPath);
        string? picked = _dialogs.PickSaveFile(Lang.Get("merge_save_dialog_title"), "", "", fileName);
        if (picked is null) return;
        try
        {
            await WriteResultToAsync(picked);
            StatusText = Lang.Get("merge_saved", picked);
        }
        catch (Exception ex) { StatusText = Lang.Get("merge_save_failed", Lang.Text(ex.Message)); }
    }

    /// <summary>Writes the result with the system's line endings (the git mergetool's MERGED file, or a save).</summary>
    public Task WriteResultToAsync(string path) => Task.Run(() => AtomicFile.WriteAllText(path, ResultText));
}
