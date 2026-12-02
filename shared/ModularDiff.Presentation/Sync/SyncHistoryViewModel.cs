using System.Collections.ObjectModel;
using ModularDiff.Presentation.Abstractions;

namespace ModularDiff.Presentation.Sync;

/// <summary>One past sync in the history list: when, how it ended, how many files, which roots.</summary>
public sealed partial class SyncOperationRowViewModel : ObservableObject
{
    public SyncOperationRowViewModel(SyncOperation operation) => Operation = operation;

    public SyncOperation Operation { get; }
    public string Time => Operation.CreatedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
    public int Count => Operation.Entries.Count;

    [ObservableProperty] private string _state = "";

    public void Relocalize() => State = Operation.State switch
    {
        "Running" => Lang.Get("sync_op_running"),
        "Completed" => Lang.Get("sync_op_completed"),
        "Partial" => Lang.Get("sync_op_partial"),
        "Cancelled" => Lang.Get("sync_op_cancelled"),
        "RecoveryPartial" => Lang.Get("sync_op_recovery_partial"),
        "Restored" => Lang.Get("sync_op_restored"),
        _ => Operation.State,
    };
}

/// <summary>One file of a past sync that could be put back as it was: restorable or not, and whether the user ticked it.</summary>
public sealed partial class RecoveryRowViewModel(RecoveryItem item) : ObservableObject
{
    public RecoveryItem Item { get; } = item;
    public string RelativePath => Item.RelativePath;
    public bool CanRestore => Item.CanRestore;

    [ObservableProperty] private bool _selected = item.CanRestore;
}

/// <summary>
/// The history of syncs and the recovery from one: the operations the journal lists, the files a
/// chosen operation would put back, the restore of the ticked ones with its outcome. The window
/// binds to it; a restore is cancellable, and while it runs the window must not close.
/// </summary>
public sealed partial class SyncHistoryViewModel : ObservableObject
{
    private readonly SyncSafetyContext _context;
    private readonly ISyncRecovery _recovery;
    private CancellationTokenSource? _cancellation;
    private int _version;

    public SyncHistoryViewModel(SyncSafetyContext context, ISyncRecovery recovery)
    {
        _context = context; _recovery = recovery;
    }

    /// <summary>Whether a restore was attempted while this history was open (the folders may have changed).</summary>
    public bool RecoveryAttempted { get; private set; }

    public ObservableCollection<SyncOperationRowViewModel> Operations { get; } = [];
    public ObservableCollection<RecoveryRowViewModel> Entries { get; } = [];

    [ObservableProperty] private string _status = "";
    [ObservableProperty] private string _statusToolTip = "";
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private string _storeLabel = "";
    [ObservableProperty] private string _storeToolTip = "";
    [ObservableProperty] private bool _canRestore;
    [ObservableProperty] private bool _canStop;
    [ObservableProperty] private bool _controlsEnabled = true;
    [ObservableProperty] private bool _isRunning;

    /// <summary>The user asked to close the history and nothing is running.</summary>
    public event Action? CloseRequested;

    public SyncHistoryViewModel Relocalize()
    {
        StoreLabel = _context.StoreRoot; StoreToolTip = Lang.Get("sync_hist_store_tip", _context.StoreRoot);
        foreach (SyncOperationRowViewModel operation in Operations) operation.Relocalize();
        return this;
    }

    /// <summary>Reads the journal again; the operation that was selected stays selected.</summary>
    public async Task ReloadAsync(string? selectedId = null)
    {
        try
        {
            var listing = await _context.Journal.ListAsync(_context.StoreRoot);
            var operations = listing.Operations.Select(operation => new SyncOperationRowViewModel(operation)).ToArray();
            string? keep = selectedId ?? SelectedOperation?.Operation.Id;
            Operations.Clear();
            foreach (SyncOperationRowViewModel operation in operations) { operation.Relocalize(); Operations.Add(operation); }
            Status = listing.Errors.Count == 0
                ? Lang.Get("sync_hist_count", operations.Length)
                : Lang.Get("sync_hist_count_errors", operations.Length, listing.Errors.Count);
            StatusToolTip = string.Join("\n", listing.Errors.Select(Lang.Text));
            SelectedOperation = Operations.FirstOrDefault(operation => operation.Operation.Id == keep) ?? Operations.FirstOrDefault();
        }
        catch (Exception ex) { Status = Lang.Get("sync_hist_read_failed", Lang.Text(ex.Message)); }
    }

    [ObservableProperty] private SyncOperationRowViewModel? _selectedOperation;
    partial void OnSelectedOperationChanged(SyncOperationRowViewModel? value) => _ = PreviewSelectedAsync();

    /// <summary>What restoring the chosen operation would do, file by file. A selection that changes
    /// again while this reads the journal leaves the earlier preview unanswered.</summary>
    public async Task PreviewSelectedAsync()
    {
        int version = ++_version; CanRestore = false; Entries.Clear();
        if (SelectedOperation is not { } selected) return;
        Summary = Lang.Get("sync_hist_validating");
        try
        {
            var plan = await Task.Run(() => _recovery.PreviewAsync(_context, selected.Operation.Id));
            if (version != _version) return;
            Entries.Clear();
            foreach (RecoveryItem item in plan.Items) Add(new RecoveryRowViewModel(item));
            Summary = Lang.Get("sync_hist_preview_summary", Entries.Count, Entries.Count(row => row.CanRestore), Entries.Count(row => !row.CanRestore));
            CanRestore = Entries.Any(row => row.CanRestore && row.Selected) && !IsRunning;
        }
        catch (Exception ex) { if (version == _version) Summary = Lang.Get("sync_hist_preview_failed", Lang.Text(ex.Message)); }
    }

    /// <summary>Puts the ticked files back as they were before the chosen sync.</summary>
    public async Task RestoreSelectedAsync()
    {
        if (IsRunning || SelectedOperation is not { } selected) return;
        var ids = Entries.Where(row => row.Selected && row.CanRestore).Select(row => row.Item.EntryId).ToArray();
        if (ids.Length == 0) return;
        IsRunning = true; RecoveryAttempted = true; _version++; _cancellation?.Dispose(); _cancellation = new();
        ControlsEnabled = false; CanRestore = false; CanStop = true;
        try
        {
            var result = await Task.Run(() => _recovery.RestoreAsync(_context, selected.Operation.Id, ids, cancellationToken: _cancellation.Token));
            Status = Lang.Get("sync_hist_restored", result.Restored, result.Conflicts, result.Failed)
                + (result.Cancelled ? Lang.Get("sync_hist_cancelled_suffix") : "");
        }
        catch (Exception ex) { Status = Lang.Get("sync_hist_restore_incomplete", Lang.Text(ex.Message)); }
        finally
        {
            IsRunning = false; ControlsEnabled = true; CanStop = false;
            string status = Status;
            await ReloadAsync(selected.Operation.Id);
            Status = status;
        }
    }

    private void Add(RecoveryRowViewModel row)
    {
        row.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(RecoveryRowViewModel.Selected)) RefreshRestoreOffer(); };
        Entries.Add(row);
    }

    /// <summary>Restoring is offered for the ticked, restorable files.</summary>
    partial void OnIsRunningChanged(bool value) => RefreshRestoreOffer();

    private void RefreshRestoreOffer() => CanRestore = !IsRunning && Entries.Any(row => row.CanRestore && row.Selected);

    [RelayCommand] private Task Reload() => ReloadAsync();
    [RelayCommand] private Task Restore() => RestoreSelectedAsync();
    [RelayCommand] private void Stop() => _cancellation?.Cancel();
    [RelayCommand] private void Close()
    {
        if (IsRunning) Stop();
        else CloseRequested?.Invoke();
    }

    /// <summary>The window is gone: a preview still reading the journal is not to answer any more.</summary>
    public void Closed() { _version++; _cancellation?.Cancel(); }
}
