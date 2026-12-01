namespace ModularDiff.Presentation.Text;

public enum TextSurfaceMode { Text, Empty, Hex, Picture }

/// <summary>
/// The text/hex/picture comparison view's state and commands, kept apart from the WPF controls.
/// </summary>
public sealed partial class TextViewModel : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmptyVisible))]
    [NotifyPropertyChangedFor(nameof(IsHexVisible))]
    [NotifyPropertyChangedFor(nameof(IsPictureVisible))]
    private TextSurfaceMode _surface = TextSurfaceMode.Text;

    public bool IsEmptyVisible => Surface == TextSurfaceMode.Empty;
    public bool IsHexVisible => Surface == TextSurfaceMode.Hex;
    public bool IsPictureVisible => Surface == TextSurfaceMode.Picture;

    [ObservableProperty] private string _leftFileTitle = "";
    [ObservableProperty] private string _rightFileTitle = "";
    [ObservableProperty] private string _leftFileTitleTip = "";
    [ObservableProperty] private string _rightFileTitleTip = "";
    [ObservableProperty] private string _leftFileInfo = "";
    [ObservableProperty] private string _rightFileInfo = "";

    [ObservableProperty] private string _findQuery = "";
    [ObservableProperty] private string _replaceText = "";
    [ObservableProperty] private bool _isReplaceVisible;

    [ObservableProperty] private int _textFilterIndex;
    [ObservableProperty] private bool _lockHorizontal = true;
    [ObservableProperty] private bool _showEol;
    [ObservableProperty] private bool _wordWrap;
    [ObservableProperty] private bool _autoRealign = true;

    [ObservableProperty] private double _codeFontSize = 14;

    [RelayCommand]
    private void ZoomIn() => CodeFontSize = Math.Min(24, CodeFontSize + 1);

    [RelayCommand]
    private void ZoomOut() => CodeFontSize = Math.Max(10, CodeFontSize - 1);
}
