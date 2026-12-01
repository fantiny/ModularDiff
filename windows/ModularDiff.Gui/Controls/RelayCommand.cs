using System.Windows.Input;

namespace ModularDiff.Gui.Controls;

/// <summary>
/// An <see cref="ICommand"/> around a delegate: what a view's gesture or button calls. The view
/// binds it in XAML and does not know what it does, so what it does can live with the state it
/// changes — in a class that needs no window and is tested without one.
/// </summary>
public sealed class RelayCommand(Action execute, Func<bool>? canExecute = null) : ICommand
{
    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }

    public bool CanExecute(object? parameter) => canExecute?.Invoke() ?? true;

    public void Execute(object? parameter) => execute();
}

/// <summary>
/// An <see cref="ICommand"/> around a delegate that takes the parameter the view passes — the row
/// a gesture was made on. A parameter that is not a <typeparamref name="T"/> is not executed.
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
