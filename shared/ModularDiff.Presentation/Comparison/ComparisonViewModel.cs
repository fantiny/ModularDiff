using System.Collections.Concurrent;
using System.IO;
using System.Text;
using ModularDiff.Presentation.Abstractions;
using ModularDiff.Presentation.Editing;
using ModularDiff.Presentation.Folders;
using ModularDiff.Presentation.Options;
using ModularDiff.Presentation.Text;
using ModularDiff.Presentation.Tabs;

namespace ModularDiff.Presentation.Comparison;

/// <summary>
/// The comparison the window shows: the pair of paths it was asked for, the folder comparison
/// and its tree as the scan streams in, the file tabs opened from it, and which of the two
/// views is on screen. The compare, cancel, swap, open, navigate and export commands are here;
/// the path bar, the toolbar's enablement and the status line bind to its properties.
/// </summary>
public sealed partial class ComparisonViewModel : ObservableObject, IDisposable
{
    private readonly ComparisonEngine _engine;
    private readonly FolderViewModel _folder;
    private readonly StatusBarViewModel _status;
    private readonly IDialogService _dialogs;
    private readonly IUiDispatcher _dispatcher;
    private readonly PluginCatalog _plugins;

    public ComparisonViewModel(
        FolderViewModel folder,
        CompareOptionsViewModel options,
        StatusBarViewModel status,
        EditingViewModel editing,
        TextViewModel text,
        TabsViewModel tabs,
        IDialogService dialogs,
        IUiDispatcher dispatcher,
        PluginCatalog plugins,
        IShellService shell,
        IClipboardService clipboard,
        ComparisonEngine engine)
    {
        _folder = folder; Options = options; _status = status; Editing = editing; Text = text; Tabs = tabs;
        _dialogs = dialogs; _dispatcher = dispatcher; _plugins = plugins; Shell = shell; Clipboard = clipboard; _engine = engine;
        Tabs.ActivationRequested += OnTabActivated;
        Tabs.Created += OnTabCreated;
        Text.EditStateChanged += OnTextStateChanged;
        Text.HunkAdvanceRequested += () => _ = Text.NavigateHunkAsync(1);   // like Beyond Compare: after a block copy, the next difference
    }

    public void Dispose()
    {
        Tabs.ActivationRequested -= OnTabActivated;
        Tabs.Created -= OnTabCreated;
        Text.EditStateChanged -= OnTextStateChanged;
    }

    private void OnTabCreated(TextSessionViewModel session) => session.Attach(this);

    /// <summary>The text on screen changed — an edit, a history step, a comparison of the buffers: what
    /// the toolbar offers follows it.</summary>
    internal void OnTextStateChanged()
    {
        RefreshEditState();
        if (IsTextView) CanExport = Text.FileResult is not null && !Text.IsDraft;
    }

    public CompareOptionsViewModel Options { get; }
    public EditingViewModel Editing { get; }
    public TextViewModel Text { get; }
    public TabsViewModel Tabs { get; }
    public FolderViewModel Folder => _folder;
    public StatusBarViewModel Status => _status;

    /// <summary>The desktop's file manager and the system clipboard, for the folder view's menu and the editor's.</summary>
    public IShellService Shell { get; }
    public IClipboardService Clipboard { get; }

    // ── the path bar ──

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LeftPathTip))]
    private string _leftPath = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RightPathTip))]
    private string _rightPath = "";

    /// <summary>The pair the boxes showed when a comparison was last committed to them: what the
    /// boxes fall back to when a typed pair is rejected.</summary>
    public string CommittedLeft { get; private set; } = "";
    public string CommittedRight { get; private set; } = "";

    // ── the results ──

    /// <summary>The root comparison's folder result, when both paths are folders.</summary>
    public ComparisonResult? FolderResult { get; private set; }

    /// <summary>Whether <see cref="FolderResult"/> is the whole comparison. While a scan runs — and after one was
    /// cancelled — it is the root wave alone, which is not what a report should be made of.</summary>
    public bool FolderResultFinal { get; private set; }

    /// <summary>The request the root comparison was run with; the file tabs compare their pairs with its options.</summary>
    public ComparisonRequest? RootRequest { get; private set; }

    /// <summary>The folder view's tree of the result so far.</summary>
    public FolderTree? Tree { get; private set; }

    /// <summary>The tab whose bytes the window-wide hex or picture pane holds, and whether that pane is the picture one.</summary>
    public TextSessionViewModel? BinarySession => _binarySession;
    public bool BinarySessionIsPicture => _binaryIsPicture;

    /// <summary>Shows a folder comparison that was not run — one a test made — as the root comparison.</summary>
    public void ShowSynthetic(ComparisonResult result, FolderTree tree, ComparisonRequest request)
    {
        FolderResult = result; FolderResultFinal = true; RootRequest = request; Tree = tree;
        Folder.Show(tree);
        CanOpenSelected = true;
    }

    // ── the chrome ──

    /// <summary>Whether the text view (a file tab) is on screen rather than the folder view.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFolderView))]
    private bool _isTextView;

    public bool IsFolderView => !IsTextView;

    partial void OnIsTextViewChanged(bool value) => Text.IsOnScreen = value;

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _canCompare = true;
    [ObservableProperty] private bool _canCancel;
    [ObservableProperty] private bool _canExport;
    [ObservableProperty] private bool _canOpenSelected;
    [ObservableProperty] private bool _canNavigateFiles;
    [ObservableProperty] private bool _isTextViewEnabled = true;

    /// <summary>A root comparison finished: the session lists record it as a recent one.</summary>
    public event Action<ComparisonRequest>? RootCompared;

    /// <summary>A typed pair was rejected: the reason is to be shown at the box that is at fault.</summary>
    public event Action<bool, string>? PathErrorReported;

    /// <summary>The keyboard focus is to move (the find box, a pane).</summary>
    public event Action<FocusTarget>? FocusRequested;

    // ── the folder scan's stream into the tree ──

    private CancellationTokenSource? _comparisonCancellation, _detailCancellation;
    private int _folderSnapshotVersion;
    private readonly ConcurrentQueue<FileComparison> _folderAdds = new();
    private readonly ConcurrentQueue<FileComparison> _folderUpdates = new();
    private string _folderProgressStatus = "";
    private string _folderProgressActivity = "";
    private volatile bool _folderUiDirty;
    private IDisposable? _folderUiTimer;

    /// <summary>Progress that never marshals to the UI thread's context — scan and compare callbacks
    /// stay on the thread pool so the dispatcher queue is not flooded.</summary>
    private sealed class ThreadPoolProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => ThreadPool.UnsafeQueueUserWorkItem(static state =>
        {
            var (action, item) = ((Action<T>, T))state!;
            try { action(item); }
            catch { /* progress must not tear down the compare */ }
        }, (handler, value));
    }

    /// <summary>
    /// Compares the pair in the path bar as the root comparison. A folder pair streams into the
    /// folder view (the root wave first, then what the scan finds); a file pair opens as a text
    /// tab. Nothing is kept of the comparison that was on screen before.
    /// </summary>
    public async Task CompareAsync()
    {
        if (IsBusy || !await CanLeaveEditsAsync()) return;
        Text.DetachScreen();
        _detailCancellation?.Cancel();
        _comparisonCancellation?.Dispose(); _comparisonCancellation = new();
        var token = _comparisonCancellation.Token;
        IsBusy = true; CanCompare = false; CanCancel = true; CanExport = false;
        _binarySession = null;   // the panes are about to show a new root comparison, not a tab's bytes
        FolderResult = null; FolderResultFinal = false; RootRequest = null; Tree = null;
        _folderSnapshotVersion++;
        DrainFolderQueues();
        _folderProgressStatus = ""; _folderProgressActivity = Lang.Get("activity_comparing"); _folderUiDirty = false;
        Folder.Show(null);   // no tree, no rows, no selection until the first one arrives
        IsTextView = false; RefreshChrome();
        _status.Activity = Lang.Get("activity_comparing");
        StartFolderUiTimer();
        try
        {
            ComparisonRequest request = Options.BuildRequest(LeftPath, RightPath);
            IProgress<ComparisonProgress> progress = new ThreadPoolProgress<ComparisonProgress>(report => OnDirectoryProgress(report, token));
            var result = await Task.Run(() => _engine.CompareAsync(request, Options.ModuleId, progress, token), token);
            RootRequest = request;
            // Drop progressive queues — final rebuild is authoritative and avoids a UI hitch
            // flushing hundreds of thousands of deferred adds/updates.
            DrainFolderQueues();
            if (Directory.Exists(request.LeftPath) && Directory.Exists(request.RightPath))
                await ApplyFinalFolderResultAsync(result, token);
            else
            {
                // A pair of files: loaded into a scratch tab; the tab open for the pair takes it over
                // (CompareAndTrackSession hands it to the tab it belongs to otherwise).
                var scratch = new TextSessionViewModel(new ComparisonSession(_plugins)) { LeftPath = request.LeftPath, RightPath = request.RightPath, Request = request };
                Text.Adopt(scratch);
                scratch.FileResult = result; scratch.TextFile = result.Files.Single();
                Text.RefreshHeaders();
                await Text.BuildPresentationAsync(token);
                await Text.AttachEditorsAsync(request.LeftPath, request.RightPath, token);
                if (Tabs.Active is { } active && Tabs.FindByPair(request.LeftPath, request.RightPath) is { } open && ReferenceEquals(open, active))
                {
                    active.TakeOver(scratch);
                    Text.Adopt(active);
                }
                IsTextView = true; RefreshChrome();
                FocusRequested?.Invoke(FocusTarget.LeftPane);
            }
            CanExport = true; RefreshSummary();
            RootCompared?.Invoke(request);
            RememberCommitted(request.LeftPath, request.RightPath);
            LeftPath = request.LeftPath; RightPath = request.RightPath;
        }
        catch (OperationCanceledException) { _status.Text = Lang.Get("status_cancelled"); }
        catch (Exception ex) { _status.Text = Lang.Get("status_compare_failed_msg", Lang.Text(ex.Message)); }
        finally
        {
            StopFolderUiTimer();
            IsBusy = false; CanCompare = Options.PluginDiagnostics.Count == 0; CanCancel = false; _status.Activity = Lang.Get("activity_ready");
        }
    }

    /// <summary>For use by tests and the refresh command: whether a root comparison finished well.</summary>
    public bool HasResult => FolderResult is not null || Text.FileResult is not null;

    /// <summary>Cancels what runs: the root comparison, a file load, a sync plan.</summary>
    [RelayCommand] private void Cancel()
    {
        _sync?.Cancel();
        _comparisonCancellation?.Cancel();
        _detailCancellation?.Cancel();
    }

    private FolderSyncViewModel? _sync;
    /// <summary>The sync commands cancel along with everything else.</summary>
    public void AttachSync(FolderSyncViewModel sync) => _sync = sync;

    /// <summary>Stops the file load under way, if any.</summary>
    public void CancelFileLoad() => _detailCancellation?.Cancel();

    /// <summary>A sync preview or the history window holds the window: the text view is disabled, no
    /// edit may start, nothing is compared or saved meanwhile.</summary>
    public void BeginSyncHold(bool forPreview)
    {
        CancelFileLoad();
        Editing.IsSyncActive = true; IsTextViewEnabled = false; IsBusy = true;
        if (forPreview) { CanCompare = false; CanCancel = true; _status.Activity = Lang.Get("activity_sync_preview"); }
        RefreshEditState();
    }

    public void EndSyncHold(bool forPreview)
    {
        Editing.IsSyncActive = false; IsTextViewEnabled = true; IsBusy = false;
        if (forPreview) { CanCompare = Options.PluginDiagnostics.Count == 0; CanCancel = false; _status.Activity = Lang.Get("activity_ready"); }
        RefreshEditState();
    }

    /// <summary>Every text derived from the active language: the file tab's titles and messages, the summary.</summary>
    public void Relocalize()
    {
        Text.Relocalize();
        RefreshSummary(); RefreshEditState();
    }

    /// <summary>Runs on a thread-pool thread. Only enqueues work — nothing here touches the UI thread's state but
    /// through the dispatcher.</summary>
    private void OnDirectoryProgress(ComparisonProgress progress, CancellationToken token)
    {
        if (!IsBusy || token.IsCancellationRequested) return;
        if (progress.PartialResult is { } partial && Directory.Exists(partial.LeftPath))
        {
            // Root (or rare full) snapshot: build tree off the UI thread, then show it.
            int version = Interlocked.Increment(ref _folderSnapshotVersion);
            try
            {
                var tree = FolderTree.Build(partial, token);
                if (token.IsCancellationRequested || version != _folderSnapshotVersion) return;
                _dispatcher.Post(() =>
                {
                    if (!IsBusy || version != _folderSnapshotVersion || FolderResultFinal) return;
                    // A snapshot that replaces one already shown (a rare full one, mid-comparison) keeps
                    // the open folders and the picks, as the finished result does.
                    Folder.Show(tree, keepState: Tree is not null);
                    Tree = tree;
                    FolderResult = partial; FolderResultFinal = false;
                    // Not export: the result handed over here is the root wave alone. A report of it
                    // would look complete and hold the top folder only. It is enabled with the final result.
                    CanOpenSelected = true;
                    RefreshSummary();
                });
            }
            catch (OperationCanceledException) { return; }
            catch (Exception) { /* ignore build races */ }
        }
        if (progress.Added is { Count: > 0 } added)
        {
            foreach (var item in added) _folderAdds.Enqueue(item);
            _folderUiDirty = true;
        }
        if (progress.FileUpdate is { } update)
        {
            _folderUpdates.Enqueue(update);
            _folderUiDirty = true;
        }
        if (progress.Path.StartsWith("scan:", StringComparison.Ordinal))
        {
            _folderProgressStatus = progress.Path == "scan:root"
                ? Lang.Get("folder_scan_root")
                : Lang.Get("folder_scan_progress", progress.Completed.ToString("N0"));
            _folderProgressActivity = Lang.Get("activity_scanning");
            _folderUiDirty = true;
        }
        else if (progress.Total > 0)
        {
            _folderProgressStatus = Lang.Get("folder_compare_progress", progress.Completed, progress.Total, progress.Path);
            _folderProgressActivity = Lang.Get("activity_comparing");
            _folderUiDirty = true;
        }
    }

    private void StartFolderUiTimer()
    {
        StopFolderUiTimer();
        _folderUiTimer = _dispatcher.Every(TimeSpan.FromMilliseconds(120), () => FlushFolderUi(force: false));
    }

    private void StopFolderUiTimer()
    {
        _folderUiTimer?.Dispose();
        _folderUiTimer = null;
    }

    private void DrainFolderQueues()
    {
        while (_folderAdds.TryDequeue(out _)) { }
        while (_folderUpdates.TryDequeue(out _)) { }
    }

    /// <summary>UI thread only: apply a budgeted batch of adds/updates so input stays responsive.</summary>
    public void FlushFolderUi(bool force)
    {
        if (!_folderUiDirty && !force && _folderAdds.IsEmpty && _folderUpdates.IsEmpty) return;
        if (_folderProgressStatus.Length > 0) _status.Text = _folderProgressStatus;
        if (_folderProgressActivity.Length > 0) _status.Activity = _folderProgressActivity;

        if (Tree is null || FolderResult is null)
        {
            // Root tree not bound yet — keep dirty so queued adds flush after the root snapshot is shown.
            _folderUiDirty = !_folderAdds.IsEmpty || !_folderUpdates.IsEmpty || _folderUiDirty;
            return;
        }
        _folderUiDirty = false;

        int budget = force ? int.MaxValue : 400;
        int changed = 0;
        var batch = new List<FileComparison>();
        while (budget > 0 && _folderAdds.TryDequeue(out var add))
        {
            batch.Add(add);
            budget--;
        }
        if (batch.Count > 0)
            changed += Tree.MergeAdded(batch, FolderResult.LeftPath, FolderResult.RightPath);
        while (budget > 0 && _folderUpdates.TryDequeue(out var update))
        {
            if (Tree.ApplyFileUpdate(update, FolderResult.LeftPath, FolderResult.RightPath)) changed++;
            budget--;
        }
        if (changed > 0 || force)
        {
            Folder.RefreshRows();
            RefreshSummary();
        }
        // More work pending — keep dirty so the next tick continues.
        if (!_folderAdds.IsEmpty || !_folderUpdates.IsEmpty) _folderUiDirty = true;
    }

    private async Task ApplyFinalFolderResultAsync(ComparisonResult result, CancellationToken token)
    {
        // A root snapshot still on its way here belongs to the comparison that just ended: its version no longer counts.
        _folderSnapshotVersion++;
        FolderResult = result; FolderResultFinal = true;
        CanOpenSelected = !IsTextView;   // the root wave may still have been on its way: the selection can be opened now
        // The finished comparison is another tree: the view model carries the open folders and each
        // side's selection over to it by path.
        var tree = await Task.Run(() => FolderTree.Build(result, token), token);
        Tree = tree;
        Folder.Show(tree, keepState: true);
    }

    // ── the status line and the toolbar ──

    /// <summary>Keeps shared chrome (path bar, toolbar enablement, status strip) aligned with
    /// the folder view and the text view. File tabs overwrite paths/hunks; returning to the folder
    /// tab restores directory roots and clears file-only indicators.</summary>
    public void RefreshChrome()
    {
        bool text = IsTextView;
        if (!text)
        {
            RestoreFolderPathBar();
            _status.Hunk = "";
            _status.FileStats = "";
        }
        CanOpenSelected = !text && FolderResult is not null;
        CanNavigateFiles = text && FolderResult is not null;
        // Only a whole comparison is exported: while a scan runs — and after one was cancelled — the folder
        // result is the root wave alone. A draft (text edited, not yet compared) is not exported either.
        CanExport = text ? Text.FileResult is not null && !Text.IsDraft : FolderResultFinal;
        RefreshSummary();
        RefreshEditState();
        if (!text && !_folder.SelectionStatusSuspended)
        {
            if (_folder.SelectionStatus() is { } status) _status.Text = status;
        }
    }

    public void RefreshSummary()
    {
        int files, equal, different, errors, pending;
        if (IsTextView)
        {
            if (Text.FileResult is not { } fileResult) return;
            files = fileResult.Files.Count(file => !file.IsDirectory);
            equal = fileResult.Files.Count(file => !file.IsDirectory && file.Status == FileStatus.Equal);
            different = fileResult.Files.Count(file => !file.IsDirectory && file.Status is FileStatus.Modified or FileStatus.LeftOnly or FileStatus.RightOnly);
            errors = fileResult.Files.Count(file => !file.IsDirectory && file.Status == FileStatus.Error);
            pending = fileResult.Files.Count(file => !file.IsDirectory && file.Status == FileStatus.Pending);
        }
        else if (Tree is { } tree)
        {
            // The folder view is counted from the tree. While a scan runs the result handed over so far is
            // the root wave alone: counted from it, the line sat at the root's numbers until the scan ended.
            (files, equal, different, errors, pending) = tree.Summarize();
        }
        else return;
        _status.Text = Lang.Get("status_summary", files, equal, different, errors)
            + (pending > 0 ? Lang.Get("status_pending_suffix", pending) : "");
    }

    public void RefreshEditState()
    {
        Editing.IsTextViewActive = IsTextView;
        bool dirtyTabs = Tabs.Sessions.Any(session => session.IsDirty || (ReferenceEquals(session, Tabs.Active) && Text.HasDirtyBuffers));
        Editing.RefreshState(dirtyTabs, Tabs.Active is { IsBlank: true });
    }

    // ── the path bar ──

    /// <summary>Enter in the path bar or the Compare button: validates both paths, then re-compares.
    /// Two files entered while a folder comparison is loaded open as a text tab, so the Folder tab
    /// keeps its comparison; anything else replaces the root comparison. An invalid path restores the
    /// last committed pair — the boxes always describe what is on screen, which sync and session
    /// bookkeeping rely on — and reports the reason at the box itself; with nothing committed yet
    /// (fresh window) the typed text is kept so it can be corrected.</summary>
    [RelayCommand] public async Task CommitPathBarAsync()
    {
        if (IsBusy) return;
        if (!PathBarCommit.TryResolve(LeftPath, RightPath, out string left, out string right, out string? error))
        {
            string reason = error is null ? Lang.Get("status_path_restored") : Lang.Text(error);
            bool atRight = PathAtFaultIsRight(LeftPath, RightPath);
            if (CommittedLeft.Length > 0 || CommittedRight.Length > 0) { LeftPath = CommittedLeft; RightPath = CommittedRight; }
            Status.Text = reason;
            PathErrorReported?.Invoke(atRight, reason);
            return;
        }
        if (FolderResult is not null && RootRequest is not null && File.Exists(left) && File.Exists(right))
        {
            LeftPath = left; RightPath = right;
            if (await OpenPathBarPairAsync(left, right)) RememberCommitted(left, right);
            else { LeftPath = CommittedLeft; RightPath = CommittedRight; }
            return;
        }
        if (!await CanLeaveEditsAsync())
        {
            LeftPath = CommittedLeft;
            RightPath = CommittedRight;
            return;
        }
        LeftPath = left;
        RightPath = right;
        await CompareAndTrackSessionAsync();
        if (RootRequest is not null
            && string.Equals(RootRequest.LeftPath, left, StringComparison.OrdinalIgnoreCase)
            && string.Equals(RootRequest.RightPath, right, StringComparison.OrdinalIgnoreCase))
            RememberCommitted(left, right);
        else
        {
            LeftPath = CommittedLeft;
            RightPath = CommittedRight;
        }
    }

    /// <summary>Which path box to flag after a rejected commit: the first side that does not resolve
    /// to an existing file or folder, or the right box when both exist (mixed kinds).</summary>
    private static bool PathAtFaultIsRight(string leftText, string rightText)
    {
        static bool Exists(string? text)
        {
            try { string full = Path.GetFullPath((text ?? "").Trim()); return File.Exists(full) || Directory.Exists(full); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
        }
        return Exists(leftText);
    }

    /// <summary>Swapped sides go through the same validated commit as Enter: two files become a text tab
    /// (the folder comparison survives), anything else re-compares as the root comparison.</summary>
    [RelayCommand] private async Task SwapAsync()
    {
        if (IsBusy) return;
        (LeftPath, RightPath) = (RightPath, LeftPath);
        if (!string.IsNullOrWhiteSpace(LeftPath) && !string.IsNullOrWhiteSpace(RightPath)
            && !string.Equals(LeftPath, RightPath, StringComparison.OrdinalIgnoreCase))
            await CommitPathBarAsync();
    }

    /// <summary>The tooltip of a path box leads with the full path (the boxes clip long paths), then the hint.</summary>
    public string LeftPathTip => PathTip(LeftPath);
    public string RightPathTip => PathTip(RightPath);
    private static string PathTip(string path) =>
        string.IsNullOrWhiteSpace(path) ? Lang.Get("path_tip") : path.Trim() + "\n" + Lang.Get("path_tip");

    /// <summary>Focus follows the view: the find box in a text tab, the folder filter otherwise.</summary>
    [RelayCommand] private void FocusSearch() => FocusRequested?.Invoke(IsTextView ? FocusTarget.Find : FocusTarget.FolderSearch);

    /// <summary>Ctrl+H: the replace row opens with the focus in its box.</summary>
    [RelayCommand] private void ShowReplace()
    {
        Text.IsReplaceVisible = true;
        FocusRequested?.Invoke(FocusTarget.Replace);
    }

    /// <summary>F5: the file tab on screen is compared again, or the root comparison when the folder view is up.</summary>
    [RelayCommand] private async Task RefreshAsync()
    {
        if (IsTextView && FolderResult is not null && Text.SourceNode is { } node) await OpenNodeAsync(node);
        else await CompareAsync();
    }

    /// <summary>Previous/next file among the rows the folder view lists.</summary>
    [RelayCommand] private Task NextFileAsync() => NavigateFileAsync(1);
    [RelayCommand] private Task PreviousFileAsync() => NavigateFileAsync(-1);

    /// <summary>Previous/next difference: in the folder view the lists move among the changed files,
    /// in a tab the panes move among the difference blocks.</summary>
    [RelayCommand] private Task NextHunkAsync() => Text.NavigateHunkAsync(1);
    [RelayCommand] private Task PreviousHunkAsync() => Text.NavigateHunkAsync(-1);

    // ── the browse buttons of the path bar ──

    [RelayCommand] private void BrowseLeftFile() { if (_dialogs.PickFile(Lang.Get("browse_compare_file")) is { } path) LeftPath = path; }
    [RelayCommand] private void BrowseLeftFolder() { if (_dialogs.PickFolder(Lang.Get("browse_compare_folder")) is { } path) LeftPath = path; }
    [RelayCommand] private void BrowseRightFile() { if (_dialogs.PickFile(Lang.Get("browse_compare_file")) is { } path) RightPath = path; }
    [RelayCommand] private void BrowseRightFolder() { if (_dialogs.PickFolder(Lang.Get("browse_compare_folder")) is { } path) RightPath = path; }

    /// <summary>Files dragged onto the window: two fill both boxes, one fills the half it was dropped on.</summary>
    [RelayCommand] private void DropFiles(FileDrop? drop)
    {
        if (drop is null) return;
        if (drop.Paths.Length > 1) { LeftPath = drop.Paths[0]; RightPath = drop.Paths[1]; }
        else if (drop.Paths.Length == 1) { if (drop.OnLeftHalf) LeftPath = drop.Paths[0]; else RightPath = drop.Paths[0]; }
    }

    /// <summary>Writes the comparison on screen — the folder comparison as a whole, or the file tab —
    /// in the chosen formatter's format. A report never lands inside what it reports on.</summary>
    [RelayCommand] private async Task ExportAsync()
    {
        ComparisonResult? result = IsTextView ? Text.FileResult : FolderResult;
        if (result is null || Options.Formatter is not { } formatter) return;
        string? picked = _dialogs.PickSaveFile(Lang.Get("export"), $"{Lang.Text(formatter.DisplayName)}|*{formatter.FileExtension}", formatter.FileExtension, "comparison" + formatter.FileExtension);
        if (picked is null) return;
        try
        {
            string output = Path.GetFullPath(picked);
            await WriteReportAsync(result, output, formatter);
            _status.Text = Lang.Get("status_export_saved", output);
        }
        catch (Exception ex) { _status.Text = Lang.Get("status_export_failed", Lang.Text(ex.Message)); }
    }

    private async Task WriteReportAsync(ComparisonResult result, string output, IResultFormatter formatter)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        foreach (string input in new[] { result.LeftPath, result.RightPath, RootRequest?.LeftPath, RootRequest?.RightPath }.OfType<string>())
            if (output.Equals(input, comparison) || (Directory.Exists(input) && output.StartsWith(Path.TrimEndingDirectorySeparator(input) + Path.DirectorySeparatorChar, comparison)))
                throw new InvalidOperationException(Lang.Get("err_export_outside"));
        await using var writer = new StreamWriter(output, false, new UTF8Encoding(false));
        await formatter.WriteAsync(result, writer);
    }

    /// <summary>Saves a text the view produced — the hex pane's patch report.</summary>
    public async Task ExportTextReportAsync(string report, string fileName)
    {
        string? picked = _dialogs.PickSaveFile(Lang.Get("hex_export_report"), "Text report|*.txt", ".txt", fileName);
        if (picked is null) return;
        try
        {
            await File.WriteAllTextAsync(picked, report);
            _status.Text = Lang.Get("status_report_saved", picked);
        }
        catch (Exception ex) { _status.Text = Lang.Get("status_export_failed", Lang.Text(ex.Message)); }
    }

    public void RememberCommitted(string left, string right)
    {
        CommittedLeft = left;
        CommittedRight = right;
    }
}
