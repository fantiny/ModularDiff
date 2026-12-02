namespace ModularDiff.Presentation.Menus;

/// <summary>
/// One entry of a context menu a view model offers: what it reads, whether it can be chosen, and
/// what happens when it is. The view builds its menu control from a list of these — it decides
/// nothing about the actions themselves.
/// </summary>
public sealed class MenuAction
{
    private MenuAction(string caption, bool isEnabled, Func<Task> execute, string? toolTip, bool isSeparator)
    {
        Caption = caption; IsEnabled = isEnabled; Execute = execute; ToolTip = toolTip; IsSeparator = isSeparator;
    }

    public string Caption { get; }
    public bool IsEnabled { get; }
    public string? ToolTip { get; }
    public bool IsSeparator { get; }
    public Func<Task> Execute { get; }

    public static MenuAction Separator { get; } = new("", true, () => Task.CompletedTask, null, true);

    public static MenuAction Command(string caption, bool isEnabled, Func<Task> execute, string? toolTip = null) =>
        new(caption, isEnabled, execute, toolTip, false);
}
