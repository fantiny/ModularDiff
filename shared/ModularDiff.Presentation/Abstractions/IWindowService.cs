namespace ModularDiff.Presentation.Abstractions;

/// <summary>
/// Windows a view model can ask for without knowing a window type: a fresh main window, the
/// three-way merge tool. The WPF host opens the real windows.
/// </summary>
public interface IWindowService
{
    void OpenMainWindow();
    void OpenMergeTool();
}
