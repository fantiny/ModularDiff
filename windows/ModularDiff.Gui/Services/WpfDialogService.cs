using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace ModularDiff.Gui.Services;

/// <summary>
/// The dialogs of <see cref="IDialogService"/>: real message boxes and file dialogs, owned by the
/// window that is active so they open where the user is looking.
/// </summary>
public sealed class WpfDialogService : IDialogService
{
    private static Window Owner =>
        Application.Current.Windows.Cast<Window>().FirstOrDefault(window => window.IsActive && window.OwnedWindows.Count == 0)
        ?? Application.Current.MainWindow;

    public DialogAnswer Ask(string message, string title, DialogButtons buttons = DialogButtons.YesNoCancel, DialogIcon icon = DialogIcon.Warning)
    {
        MessageBoxButton kinds = buttons switch
        {
            DialogButtons.OK => MessageBoxButton.OK,
            DialogButtons.YesNo => MessageBoxButton.YesNo,
            _ => MessageBoxButton.YesNoCancel,
        };
        MessageBoxImage image = icon switch
        {
            DialogIcon.None => MessageBoxImage.None,
            DialogIcon.Information => MessageBoxImage.Information,
            DialogIcon.Error => MessageBoxImage.Error,
            _ => MessageBoxImage.Warning,
        };
        MessageBoxResult answer = MessageBox.Show(Owner, message, title, kinds, image, MessageBoxResult.Cancel);
        return answer switch
        {
            MessageBoxResult.OK or MessageBoxResult.Yes => DialogAnswer.Yes,
            MessageBoxResult.No => DialogAnswer.No,
            _ => DialogAnswer.Cancel,
        };
    }

    public void Inform(string message, string title, DialogIcon icon = DialogIcon.Information) =>
        MessageBox.Show(Owner, message, title, MessageBoxButton.OK, icon switch
        {
            DialogIcon.Error => MessageBoxImage.Error,
            DialogIcon.Warning => MessageBoxImage.Warning,
            DialogIcon.None => MessageBoxImage.None,
            _ => MessageBoxImage.Information,
        });

    public string? PickFile(string title)
    {
        var dialog = new OpenFileDialog { Title = title };
        return dialog.ShowDialog(Owner) == true ? dialog.FileName : null;
    }

    public string? PickFolder(string title)
    {
        var dialog = new OpenFolderDialog { Title = title };
        return dialog.ShowDialog(Owner) == true ? dialog.FolderName : null;
    }

    public string? PickSaveFile(string title, string filter, string defaultExtension, string fileName)
    {
        var dialog = new SaveFileDialog { Title = title, Filter = filter, DefaultExt = defaultExtension, FileName = fileName };
        return dialog.ShowDialog(Owner) == true ? dialog.FileName : null;
    }

    public string? Prompt(string title, string hint, string initial, string confirmKey)
    {
        var dialog = new Window
        {
            Title = title, Width = 320, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = Owner, ResizeMode = ResizeMode.NoResize,
        };
        var box = new TextBox { Text = initial, Margin = new Thickness(12, 4, 12, 8) };
        var confirm = new Button { Content = Lang.Get(confirmKey), Width = 80, IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = Lang.Get("dlg_cancel"), Width = 60, IsCancel = true };
        string? result = null;
        confirm.Click += (_, _) => { result = box.Text.Trim(); dialog.Close(); };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(12) };
        buttons.Children.Add(confirm); buttons.Children.Add(cancel);
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = hint, Margin = new Thickness(12, 12, 12, 0) });
        panel.Children.Add(box); panel.Children.Add(buttons);
        dialog.Content = panel;
        box.SelectAll();
        box.Loaded += (_, _) => box.Focus();
        dialog.ShowDialog();
        return result;
    }
}
