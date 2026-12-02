using System.IO;
using ModularDiff.Presentation.Abstractions;
using ModularDiff.Presentation.Comparison;
using ModularDiff.Presentation.Options;

namespace ModularDiff.Presentation.Sync;

/// <summary>
/// Copying files from one side of the folder comparison to the other, safely: the scope (what is
/// selected, or the whole filtered result), the plan a sync plugin makes of it, the preview the
/// user decides in, and the history window with its recovery. A sync holds the window while it runs.
/// </summary>
public sealed partial class FolderSyncViewModel : ObservableObject
{
    private readonly ComparisonViewModel _comparison;
    private readonly IWindowService _windows;
    /// <summary>Where the sync history is kept, when not the default place.</summary>
    public string? HistoryRootOverride { get; set; }
    private CancellationTokenSource? _cancellation;

    public FolderSyncViewModel(ComparisonViewModel comparison, IWindowService windows, string? historyRootOverride = null)
    {
        _comparison = comparison; _windows = windows; HistoryRootOverride = historyRootOverride;
        comparison.AttachSync(this);
    }

    public void Cancel() => _cancellation?.Cancel();

    /// <summary>Where the backups and the journal of every sync are kept, and which plugins keep them.</summary>
    public SyncSafetyContext SafetyContext => new(
        HistoryRootOverride ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ModularDiff", "SyncHistory"),
        _comparison.Options.SyncBackup ?? throw new InvalidOperationException(Lang.Get("err_missing_backup_plugin")),
        _comparison.Options.SyncJournal ?? throw new InvalidOperationException(Lang.Get("err_missing_journal_plugin")));

    /// <summary>Five buttons share this: "selected-left", "selected-right", "batch-left", "batch-right", "batch-both".</summary>
    [RelayCommand] private async Task FolderSyncAsync(string? tag)
    {
        string mode = tag ?? "";
        bool batch = mode.StartsWith("batch", StringComparison.Ordinal);
        var direction = mode.EndsWith("left", StringComparison.Ordinal) ? SyncMode.RightToLeft
            : mode.EndsWith("right", StringComparison.Ordinal) ? SyncMode.LeftToRight : SyncMode.Bidirectional;
        await PreviewSyncAsync(batch, direction);
    }

    /// <summary>The files a sync would copy. Batch: the whole result under the filters, whatever the tree
    /// shows. Selected: the union of both sides' picks — 两侧选择各自独立,只点某一侧同样有效。</summary>
    public IReadOnlyList<string> SyncPaths(bool batch)
    {
        var result = _comparison.FolderResult;
        if (result is null) return [];
        var folder = _comparison.Folder;
        if (batch)
        {
            var nameFilter = folder.NameFilter; int filter = folder.StatusFilter;
            return result.Files.Where(file => !file.IsDirectory
                && (filter switch { 1 => file.Status != FileStatus.Equal, 2 => file.Status == FileStatus.Equal, 3 => file.Status == FileStatus.LeftOnly, 4 => file.Status == FileStatus.RightOnly, _ => true })
                && (nameFilter.IsEmpty || nameFilter.Matches(file.RelativePath, Path.GetFileName(file.RelativePath)))).Select(file => file.RelativePath).ToArray();
        }
        var nodes = folder.Left.Concat(folder.Right).Distinct().ToArray();
        return result.Files.Where(file => !file.IsDirectory && nodes.Any(node => node.IsDirectory
            ? file.RelativePath.StartsWith(node.RelativePath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            : string.Equals(file.RelativePath, node.RelativePath, StringComparison.OrdinalIgnoreCase))).Select(file => file.RelativePath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private async Task PreviewSyncAsync(bool batch, SyncMode mode)
    {
        if (_comparison.IsBusy || _comparison.FolderResult is null || _comparison.RootRequest is null
            || _comparison.Options.SyncPlanner is not { } planner || _comparison.Options.SyncPreview is not { } preview || _comparison.Options.SyncExecutor is not { } executor) return;
        var paths = SyncPaths(batch);
        if (paths.Count == 0) { _comparison.Status.Text = Lang.Get("status_no_sync_files"); return; }
        if (!await _comparison.CanLeaveEditsAsync()) return;
        _cancellation?.Dispose(); _cancellation = new();
        _comparison.BeginSyncHold(forPreview: true);   // no edit may start, nothing is saved meanwhile
        try
        {
            var result = _comparison.FolderResult;
            var progress = new Progress<SyncProgress>(report => _comparison.Status.Text = Lang.Get("status_sync_validate", report.Completed, report.Total, report.RelativePath));
            var plan = await Task.Run(() => planner.PlanAsync(result.LeftPath, result.RightPath, paths, mode, progress, _cancellation.Token));
            _cancellation.Token.ThrowIfCancellationRequested();
            string scope = Lang.Get(batch ? "sync_scope_batch" : "sync_scope_selected");
            _comparison.CanCancel = false; _comparison.Status.Activity = Lang.Get("activity_previewing");
            SyncResult? executed = _windows.ShowSyncPreview(plan, preview, executor, scope, SafetyContext);
            if (executed is not null)
            {
                await _comparison.RefreshAfterSyncAsync();
                _comparison.Status.Text = Lang.Get("status_sync_done", executed.Entries.Count(entry => entry.Outcome == SyncOutcome.Copied),
                    executed.Entries.Count(entry => entry.Outcome == SyncOutcome.Failed), executed.Entries.Count(entry => entry.Outcome == SyncOutcome.Cancelled));
            }
        }
        catch (OperationCanceledException) { _comparison.Status.Text = Lang.Get("status_sync_plan_cancelled"); }
        catch (Exception ex) { _comparison.Status.Text = Lang.Get("status_sync_failed", Lang.Text(ex.Message)); }
        finally { _comparison.EndSyncHold(forPreview: true); }
    }

    /// <summary>The history of syncs, with recovery from a sync that was interrupted.</summary>
    [RelayCommand] private async Task SyncHistoryAsync()
    {
        if (_comparison.IsBusy || _comparison.Options.SyncRecovery is not { } recovery
            || _comparison.Options.SyncBackup is null || _comparison.Options.SyncJournal is null) return;
        if (!await _comparison.CanLeaveEditsAsync()) return;
        _comparison.BeginSyncHold(forPreview: false);
        try
        {
            bool recoveryAttempted = _windows.ShowSyncHistory(SafetyContext, recovery);
            if (recoveryAttempted && _comparison.FolderResult is not null) await _comparison.RefreshAfterSyncAsync();
        }
        catch (Exception ex) { _comparison.Status.Text = Lang.Get("status_recovery_failed", Lang.Text(ex.Message)); }
        finally { _comparison.EndSyncHold(forPreview: false); }
    }
}
