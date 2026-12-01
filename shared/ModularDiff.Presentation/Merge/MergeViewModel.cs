namespace ModularDiff.Presentation.Merge;

/// <summary>
/// Three-way merge window state and commands, kept apart from WPF controls.
/// </summary>
public sealed partial class MergeViewModel(IDialogService dialogs) : ObservableObject
{
    [ObservableProperty] private string _basePath = "";
    [ObservableProperty] private string _leftPath = "";
    [ObservableProperty] private string _rightPath = "";
    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private int _conflictCount;
    [ObservableProperty] private bool _canSave;

    [RelayCommand] private void BrowseBase() { if (dialogs.PickFile(Lang.Get("merge_base")) is { } p) BasePath = p; }
    [RelayCommand] private void BrowseLeft() { if (dialogs.PickFile(Lang.Get("merge_left")) is { } p) LeftPath = p; }
    [RelayCommand] private void BrowseRight() { if (dialogs.PickFile(Lang.Get("merge_right")) is { } p) RightPath = p; }
}
