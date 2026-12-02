using System.Collections.ObjectModel;
using System.ComponentModel;
using ModularDiff.Presentation.Abstractions;

namespace ModularDiff.Presentation.Sync;

/// <summary>One action a sync may take on a file, with its caption in the interface language.</summary>
public sealed record SyncActionChoice(SyncAction Action, string Label);

/// <summary>
/// One file of a sync preview: what the sync plugin says about it on each side, the actions to
/// choose among, the one chosen, and — once the sync ran — how it ended. The user chooses until the
/// sync runs (<see cref="Freeze"/>); then the row tells the outcome.
/// </summary>
public sealed partial class SyncPreviewRowViewModel(SyncPreviewItem item) : ObservableObject
{
    private SyncAction _action = item.SuggestedAction;

    public string RelativePath => item.RelativePath;
    public IReadOnlyList<SyncActionChoice> Choices { get; private set; } = [];

    /// <summary>The action chosen for this file; one of <see cref="Choices"/>, or it is not taken.</summary>
    public SyncAction Action
    {
        get => _action;
        set
        {
            if (!Choices.Any(choice => choice.Action == value) || value == _action) return;
            _action = value; OnPropertyChanged(); OnPropertyChanged(nameof(IsChosen));
        }
    }

    public bool IsChosen => Action != SyncAction.Skip;

    [ObservableProperty] private string _leftInfo = "";
    [ObservableProperty] private string _rightInfo = "";
    [ObservableProperty] private string _state = "";
    [ObservableProperty] private bool _canChoose = true;

    /// <summary>Wording from the plugin, through the language engine: a state's key is looked up, a
    /// message is translated.</summary>
    private static string LocalizeInfo(string info) => info == "sync_stamp_missing" ? Lang.Get("sync_stamp_missing") : Lang.Text(info);
    private static string LocalizeState(string state) =>
        state.StartsWith("sync_", StringComparison.Ordinal) || state.StartsWith("file_status_", StringComparison.Ordinal)
            ? Lang.Get(state)
            : Lang.Text(state);   // a problem's text comes from Core or a plugin: translated as the states set after the run are

    public void Relocalize()
    {
        Choices = item.Choices.Select(choice => new SyncActionChoice(choice.Action, Lang.Get(choice.Label))).ToArray();
        LeftInfo = LocalizeInfo(item.LeftInfo); RightInfo = LocalizeInfo(item.RightInfo);
        State = LocalizeState(item.State);
        OnPropertyChanged(nameof(Action));
    }

    /// <summary>The sync is running or has run: the choice is no longer the user's to change.</summary>
    public void Freeze() => CanChoose = false;
}

/// <summary>
/// The preview of a sync: the plan's files with the action each would take, the choice to change
/// them, the execution with its progress and outcome. The window binds to it; running is
/// cancellable, and while it runs the window must not close.
/// </summary>
public sealed partial class SyncPreviewViewModel : ObservableObject, IDisposable
{
    private readonly SyncPlan _plan;
    private readonly ISyncExecutor _executor;
    private readonly SyncSafetyContext? _safety;
    private readonly Dictionary<string, SyncItem> _items;
    private readonly string _scope;
    private CancellationTokenSource _cancellation = new();
    private bool _executed;

    public SyncPreviewViewModel(SyncPlan plan, ISyncPreview preview, ISyncExecutor executor, string scope, SyncSafetyContext? safety)
    {
        _plan = plan; _executor = executor; _safety = safety; _scope = scope;
        _items = plan.Items.ToDictionary(item => item.RelativePath);
        Rows = [.. preview.Describe(plan).Select(item => new SyncPreviewRowViewModel(item))];
        foreach (SyncPreviewRowViewModel row in Rows) row.PropertyChanged += RowChanged;
        Relocalize();
    }

    public ObservableCollection<SyncPreviewRowViewModel> Rows { get; }

    /// <summary>What the sync came to; null while it has not run or was dismissed.</summary>
    public SyncResult? Result { get; private set; }

    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private string _summaryToolTip = "";
    [ObservableProperty] private string _roots = "";
    [ObservableProperty] private string _scopeLine = "";
    [ObservableProperty] private string _scopeToolTip = "";
    [ObservableProperty] private bool _canExecute;
    [ObservableProperty] private bool _canStop;
    [ObservableProperty] private bool _rowsEnabled = true;
    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private double _progress;
    [ObservableProperty] private double _progressMaximum = 1;

    /// <summary>The user asked to close the preview and it is not running.</summary>
    public event Action? CloseRequested;

    private void RowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SyncPreviewRowViewModel.Action)) UpdateSummary();
    }

    public void Relocalize()
    {
        Roots = Lang.Get("sync_roots", _plan.LeftRoot, _plan.RightRoot);
        ScopeLine = _scope; ScopeToolTip = _scope + "\n" + Lang.Get("sync_scope_tip_suffix");
        foreach (SyncPreviewRowViewModel row in Rows) row.Relocalize();
        UpdateSummary();
    }

    /// <summary>The counts above the list: files, copies, overwrites, skips.</summary>
    private void UpdateSummary()
    {
        int copies = Rows.Count(row => row.Action != SyncAction.Skip);
        int overwrite = Rows.Count(row => row.Action != SyncAction.Skip && (row.Action == SyncAction.LeftToRight ? _items[row.RelativePath].Right.Exists : _items[row.RelativePath].Left.Exists));
        Summary = Lang.Get("sync_summary", Rows.Count, copies - overwrite, overwrite, Rows.Count - copies);
        CanExecute = copies > 0 && !IsRunning && !_executed;
    }

    /// <summary>Runs the sync with the chosen actions, with backups and a journal entry when the host
    /// provides them. The outcome is written into the rows and the summary.</summary>
    public async Task RunAsync()
    {
        if (IsRunning || _executed || !Rows.Any(row => row.Action != SyncAction.Skip)) return;
        IsRunning = _executed = true; RowsEnabled = false; CanExecute = false; CanStop = true;
        ProgressMaximum = Math.Max(1, Rows.Count);
        foreach (SyncPreviewRowViewModel row in Rows) row.Freeze();
        var progress = new Progress<SyncProgress>(report => Progress = report.Completed);
        var decisions = Rows.Select(row => new SyncDecision(row.RelativePath, row.Action)).ToArray();
        try
        {
            Result = await Task.Run(() => _safety is null
                ? _executor.ExecuteAsync(_plan, decisions, progress, _cancellation.Token)
                : _executor.ExecuteAsync(_plan, decisions, _safety, progress, _cancellation.Token));
            ScopeLine = Lang.Get("sync_journal_ready", Result.OperationId ?? "");
            var rowsByPath = Rows.ToDictionary(row => row.RelativePath);
            foreach (var entry in Result.Entries) if (rowsByPath.TryGetValue(entry.RelativePath, out var row)) row.State = Lang.Text(entry.Message);
            // List every failed or cancelled entry; plugin messages go through Lang.Text. (The filter used
            // to match a Chinese message fragment: neither language-neutral nor stable.)
            SummaryToolTip = string.Join("\n", Result.Entries.Where(entry => entry.Outcome is SyncOutcome.Failed or SyncOutcome.Cancelled).Select(entry => entry.RelativePath + ": " + Lang.Text(entry.Message)));
            Summary = Lang.Get("sync_result_summary",
                Result.Entries.Count(entry => entry.Outcome == SyncOutcome.Copied),
                Result.Entries.Count(entry => entry.Outcome == SyncOutcome.Failed),
                Result.Entries.Count(entry => entry.Outcome == SyncOutcome.Skipped),
                Result.Entries.Count(entry => entry.Outcome == SyncOutcome.Cancelled));
        }
        catch (Exception ex)
        {
            Summary = Lang.Get("sync_incomplete", Lang.Text(ex.Message));
            Result = new SyncResult([], _cancellation.IsCancellationRequested);
        }
        finally { IsRunning = false; CanStop = false; RowsEnabled = true; }
    }

    [RelayCommand] private Task ExecuteAsync() => RunAsync();

    /// <summary>Stops a running sync; the files copied so far stay copied.</summary>
    [RelayCommand] private void Stop() => _cancellation.Cancel();

    /// <summary>Close: while running, that means stop first — the window stays until the sync ended.</summary>
    [RelayCommand] private void Close()
    {
        if (IsRunning) Stop();
        else CloseRequested?.Invoke();
    }

    public void Dispose() => _cancellation.Dispose();
}
