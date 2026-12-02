using System.Diagnostics;
using System.Windows;
using ModularDiff.Contracts;
using ModularDiff.Presentation.Abstractions;
using ModularDiff.Presentation.Sync;

namespace ModularDiff.Gui.Services;

/// <summary>The main window's UI thread, as <see cref="IUiDispatcher"/>: view models report
/// through it and their bindings are told on the right thread.</summary>
public sealed class WpfUiDispatcher : IUiDispatcher
{
    private readonly System.Windows.Threading.Dispatcher _dispatcher = Application.Current.Dispatcher;

    public Task InvokeAsync(Action action) => _dispatcher.InvokeAsync(action).Task;

    public void Post(Action action) => _dispatcher.BeginInvoke(action);

    public IDisposable Every(TimeSpan interval, Action tick)
    {
        var timer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background, _dispatcher) { Interval = interval };
        EventHandler handler = (_, _) => tick();
        timer.Tick += handler;
        timer.Start();
        return new TimerLifetime(timer, handler);
    }

    private sealed class TimerLifetime(System.Windows.Threading.DispatcherTimer timer, EventHandler handler) : IDisposable
    {
        public void Dispose()
        {
            timer.Stop();
            timer.Tick -= handler;
        }
    }
}

/// <summary><see cref="IClipboardService"/> over the system clipboard. A clipboard held by another
/// process is reported, never thrown: an editor must not close over it.</summary>
public sealed class WpfClipboardService : IClipboardService
{
    public bool ContainsText() => Clipboard.ContainsText();

    public string GetText() => Clipboard.GetText();

    public bool TrySetText(string text)
    {
        try { Clipboard.SetText(text); return true; }
        catch (System.Runtime.InteropServices.ExternalException) { return false; }
    }
}

/// <summary><see cref="IShellService"/> for Windows: the file manager is Explorer.</summary>
public sealed class WpfShellService : IShellService
{
    public void RevealInFileExplorer(string path) => Process.Start("explorer.exe", "/select,\"" + path + "\"");
}

/// <summary><see cref="IExplorerIntegration"/> over the shell registration of this application.</summary>
public sealed class WpfExplorerIntegration : IExplorerIntegration
{
    public ExplorerRegistration RegistrationStatus()
    {
        (bool any, bool current) = ExplorerIntegration.RegistrationStatus();
        return new ExplorerRegistration(any, current);
    }

    public bool SupportsClassicMenu => ExplorerIntegration.SupportsClassicMenu;
    public bool IsClassicMenuConfigured() => ExplorerIntegration.IsClassicMenuConfigured();
    public void SetClassicMenu(bool classic) => ExplorerIntegration.SetClassicMenu(classic);
    public void Install() => ExplorerIntegration.Install();
    public void Uninstall() => ExplorerIntegration.Uninstall();
}

/// <summary><see cref="IWindowService"/> for the WPF host: opens the real windows — built by the
/// container so that each gets the view model it binds to — and shows the sync dialogs.</summary>
public sealed class WpfWindowService : IWindowService
{
    private Window Owner => Application.Current.Windows.OfType<Window>().FirstOrDefault(window => window.IsActive && window.OwnedWindows.Count == 0)
        ?? Application.Current.MainWindow;

    public void OpenMainWindow()
    {
        Window window = App.OpenMainWindow(Array.Empty<string>());
        window.Show();
    }

    public void OpenMergeTool()
    {
        new MergeWindow().Show();   // a merge window opens its own scope
    }

    public SyncResult? ShowSyncPreview(SyncPlan plan, ISyncPreview preview, ISyncExecutor executor, string scope, SyncSafetyContext? safety)
    {
        var dialog = new SyncPreviewWindow(new SyncPreviewViewModel(plan, preview, executor, scope, safety)) { Owner = Owner };
        dialog.ShowDialog();
        return dialog.ViewModel.Result;
    }

    public bool ShowSyncHistory(SyncSafetyContext context, ISyncRecovery recovery)
    {
        var window = new SyncHistoryWindow(new SyncHistoryViewModel(context, recovery)) { Owner = Owner };
        window.ShowDialog();
        return window.ViewModel.RecoveryAttempted;
    }
}
