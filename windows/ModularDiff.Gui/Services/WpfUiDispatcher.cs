using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace ModularDiff.Gui.Services;

/// <summary>The main window's UI thread, as <see cref="IUiDispatcher"/>: view models report
/// through it and their bindings are told on the right thread.</summary>
public sealed class WpfUiDispatcher : IUiDispatcher
{
    private readonly Dispatcher _dispatcher = Application.Current.Dispatcher;

    public Task InvokeAsync(Action action) => _dispatcher.InvokeAsync(action).Task;

    public void Post(Action action) => _dispatcher.BeginInvoke(action);

    public IDisposable Every(TimeSpan interval, Action tick)
    {
        var timer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher) { Interval = interval };
        EventHandler handler = (_, _) => tick();
        timer.Tick += handler;
        timer.Start();
        return new TimerLifetime(timer, handler);
    }

    private sealed class TimerLifetime(DispatcherTimer timer, EventHandler handler) : IDisposable
    {
        public void Dispose()
        {
            timer.Stop();
            timer.Tick -= handler;
        }
    }
}
