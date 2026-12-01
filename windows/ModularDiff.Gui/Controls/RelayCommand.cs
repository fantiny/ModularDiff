using System.Windows.Input;

namespace ModularDiff.Gui.Controls;

/// <summary>
/// An <see cref="ICommand"/> around a delegate: what a view's gesture calls. The view binds it in
/// XAML and does not know what it does, so what it does can be a method of the window — or, for
/// the logic that is moved out of it, of a class that needs no window and is tested without one.
/// </summary>
public sealed class RelayCommand<T>(Action<T> execute, Func<T, bool>? canExecute = null) : ICommand
{
    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }

    public bool CanExecute(object? parameter) => parameter is T argument && (canExecute?.Invoke(argument) ?? true);

    public void Execute(object? parameter)
    {
        if (parameter is T argument) execute(argument);
    }
}
