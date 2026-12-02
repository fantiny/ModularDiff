using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using ModularDiff.Gui.Controls;
using ModularDiff.Presentation.Menus;

namespace ModularDiff.Gui;

/// <summary>The context menus of the window. What a menu offers is the view model's — it answers
/// with a list of <see cref="MenuAction"/> for the row or pane that was clicked; the window only
/// builds the menu control and runs the action that was chosen.</summary>
public partial class MainWindow
{
    private void ShowMenu(IEnumerable<MenuAction> actions, UIElement target)
    {
        var menu = new ContextMenu();
        foreach (MenuAction action in actions)
        {
            if (action.IsSeparator) { menu.Items.Add(new Separator()); continue; }
            var chosen = action;
            var item = new MenuItem { Header = chosen.Caption, IsEnabled = chosen.IsEnabled, ToolTip = chosen.ToolTip };
            item.Click += (_, _) => _ = chosen.Execute();
            menu.Items.Add(item);
        }
        menu.PlacementTarget = target;
        menu.Placement = PlacementMode.MousePoint;
        menu.IsOpen = true;
    }

    /// <summary>Right-click in an editable pane: the edit actions and the line tools for the pane's selection and the row clicked.</summary>
    private void ShowEditorMenu(DiffPane pane, int rowIndex) =>
        ShowMenu(Text.BuildEditorMenu(Side(pane), rowIndex, ViewModel.Comparison.Clipboard), pane);

    /// <summary>Right-click on a folder row: open the pair, copy the file, reveal it in Explorer — like Beyond Compare.</summary>
    private void FolderMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (ViewModel.Comparison.FolderResult is null) return;
        var grid = (FolderList)sender;
        if (grid.SelectedItem is not FolderNode node) return;
        e.Handled = true;
        bool fromLeft = ReferenceEquals(sender, LeftFolders);
        var selected = grid.SelectedItems.Cast<FolderNode>().Where(candidate => !candidate.IsDirectory).ToArray();
        ShowMenu(ViewModel.Comparison.BuildFolderMenu(node, fromLeft, selected), grid);
    }

    /// <summary>Right-click in the hex pane: export a patch report, go to an offset.</summary>
    private void HexContextMenu(object sender, MouseButtonEventArgs e)
    {
        if (HexHost.Visibility != Visibility.Visible) return;
        var menu = new ContextMenu();
        var export = new MenuItem();
        Loc.SetKey(export, "hex_export_report"); Loc.SetTarget(export, LocTarget.Header);
        export.Click += async (_, _) => await ViewModel.Comparison.ExportTextReportAsync(Hex.ExportPatch(), "binary-patch.txt");
        menu.Items.Add(export);
        var goTo = new MenuItem();
        Loc.SetKey(goTo, "hex_goto_offset"); Loc.SetTarget(goTo, LocTarget.Header);
        goTo.Click += (_, _) => ViewModel.Comparison.GoToHexOffset();
        menu.Items.Add(goTo);
        menu.PlacementTarget = Hex;
        menu.Placement = PlacementMode.MousePoint;
        menu.IsOpen = true;
    }
}
