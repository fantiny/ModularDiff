namespace ModularDiff.Presentation.Shell;

/// <summary>
/// Every line of text the window shows about its state: the status line, the activity, the edit
/// state, the difference counter, the file facts. The view binds its labels to these; whoever
/// knows what happened sets them, and on a language change the view models that derive a line
/// from state compute it again.
/// </summary>
public sealed partial class StatusBarViewModel : ObservableObject
{
    /// <summary>The status line: what was done, what went wrong, what the selection will do.</summary>
    [ObservableProperty]
    private string _text = "";

    /// <summary>What is running: comparing, loading a file, saving.</summary>
    [ObservableProperty]
    private string _activity = "";

    /// <summary>Whether the text on screen can be edited, and whether edits are unsaved.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EditStatusToolTip))]
    private string _editStatus = "";

    [ObservableProperty]
    private string _editStatusToolTip = "";

    /// <summary>"N plugins loaded".</summary>
    [ObservableProperty]
    private string _pluginSummary = "";

    /// <summary>"N visible files / M files" of the folder view.</summary>
    [ObservableProperty]
    private string _folderSummary = "";

    [ObservableProperty]
    private string _folderSummaryToolTip = "";

    /// <summary>The difference counter, for text, hex and picture views alike.</summary>
    [ObservableProperty]
    private string _hunk = "";

    /// <summary>Line counts, encoding and line-ending style of the text on screen.</summary>
    [ObservableProperty]
    private string _fileStats = "";

    /// <summary>The hint line under the text panes.</summary>
    [ObservableProperty]
    private string _detail = "";

    /// <summary>What the text view says when it has nothing to show.</summary>
    [ObservableProperty]
    private string _emptyMessage = "";
}
