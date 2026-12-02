using System.IO;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using ModularDiff.Core;
using ModularDiff.Gui.Services;
using ModularDiff.Presentation.Abstractions;
using ModularDiff.Presentation.Comparison;
using ModularDiff.Presentation.Editing;
using ModularDiff.Presentation.Explorer;
using ModularDiff.Presentation.Folders;
using ModularDiff.Presentation.Merge;
using ModularDiff.Presentation.Options;
using ModularDiff.Presentation.Sessions;
using ModularDiff.Presentation.Shell;
using ModularDiff.Presentation.Sync;
using ModularDiff.Presentation.Tabs;
using ModularDiff.Presentation.Text;

namespace ModularDiff.Gui;

public partial class App : Application
{
    /// <summary>Shared plugin catalog: loaded once at startup, used by all windows
    /// (MainWindow instances, MergeWindow) — no per-window duplicate loads.</summary>
    public static PluginCatalog Plugins { get; private set; } = null!;

    /// <summary>The composition root: the one place that knows the view layer's services and the
    /// presentation layer's view models together. Views ask it for their view models, so that a view
    /// model never knows a view and a view never builds a view model's dependencies itself.</summary>
    public static IServiceProvider Services { get; private set; } = null!;
    private ServiceProvider? _serviceProvider;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            string[] args = e.Args;
            // Resolve the plugin root once: --plugins argument or the default beside the host.
            string? pluginArg = Arg(args, "--plugins");
            Plugins = PluginCatalog.Load(pluginArg ?? Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "plugins")));

            _serviceProvider = BuildServices(Plugins, Arg(args, "--sync-history-root"));
            Services = _serviceProvider;

            if (args.Length == 1 && args[0] is "--shell-install" or "--shell-uninstall")
            {
                if (args[0] == "--shell-install") ExplorerIntegration.Install(); else ExplorerIntegration.Uninstall();
                Shutdown(); return;
            }
            if (args.Length == 4 && args[0] == "--merge")
            {
                new MergeWindow(args[1], args[2], args[3]).Show();
                return;
            }
            if (args.Length == 5 && args[0] == "--git-merge")
            {
                // Git mergetool protocol: BASE LOCAL REMOTE MERGED — auto-save to MERGED, exit by conflict state.
                // MERGED 走构造函数:对象初始化器在构造之后执行,ctor 内据 init-only 属性订阅 Closing 是死接线。
                var merge = new MergeWindow(args[1], args[2], args[3], args[4]);
                merge.GitMergeCompleted += resolved => { Shutdown(resolved ? 0 : 1); };
                merge.Show();
                return;
            }
            OpenMainWindow(args).Show();
        }
        catch (Exception ex)
        {
            // The reason is kept on disk too: a start that fails says more than its first line.
            try { File.WriteAllText(Path.Combine(Path.GetTempPath(), "md-startup-error.log"), ex.ToString()); } catch { /* best effort */ }
            MessageBox.Show(Lang.Text(ex.Message), Lang.Get("startup_error_title"));
            Shutdown(2);
        }
    }

    /// <summary>A main window on its own view model graph.</summary>
    public static MainWindow OpenMainWindow(string[] args)
    {
        IServiceScope scope = OpenScope();
        try
        {
            var window = ActivatorUtilities.CreateInstance<MainWindow>(scope.ServiceProvider, new object[] { args });
            window.Owns(scope);
            return window;
        }
        catch { scope.Dispose(); throw; }
    }

    private static string? Arg(string[] args, string name)
    {
        int index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }

    /// <summary>
    /// The host's services (dialogs, the UI thread, windows, the clipboard, the shell) live for the
    /// application's life; the view models are scoped — one graph per window (<see cref="OpenScope"/>),
    /// so that every part of a window's view model is built from the same objects and two windows
    /// never share a comparison.
    /// </summary>
    private static ServiceProvider BuildServices(PluginCatalog plugins, string? syncHistoryRoot)
    {
        var services = new ServiceCollection();
        services.AddSingleton(plugins);
        services.AddSingleton(new ComparisonEngine(plugins));
        services.AddSingleton<IDialogService, WpfDialogService>();
        services.AddSingleton<IUiDispatcher, WpfUiDispatcher>();
        services.AddSingleton<IWindowService, WpfWindowService>();
        services.AddSingleton<IClipboardService, WpfClipboardService>();
        services.AddSingleton<IShellService, WpfShellService>();
        services.AddSingleton<IExplorerIntegration, WpfExplorerIntegration>();

        services.AddScoped<StatusBarViewModel>();
        services.AddScoped<LanguageViewModel>();
        services.AddScoped(provider => new ThemeViewModel(provider.GetRequiredService<StatusBarViewModel>(), Controls.Theme.CurrentName == "Dark"));
        services.AddScoped(_ => new CompareOptionsViewModel(plugins));
        services.AddScoped<FolderViewModel>();
        services.AddScoped(_ => new TabsViewModel(plugins));
        services.AddScoped<TextViewModel>();
        services.AddScoped<EditingViewModel>();
        services.AddScoped<ComparisonViewModel>();
        services.AddScoped<SessionsViewModel>();
        services.AddScoped<ExplorerSettingsViewModel>();
        services.AddScoped(provider => new FolderSyncViewModel(provider.GetRequiredService<ComparisonViewModel>(), provider.GetRequiredService<IWindowService>(), syncHistoryRoot));
        services.AddScoped<MainViewModel>();
        services.AddScoped<MergeViewModel>();
        return services.BuildServiceProvider();
    }

    /// <summary>A view model graph of one's own: what a window is made from. The window keeps the scope
    /// for its life; disposing it disposes the view models.</summary>
    public static IServiceScope OpenScope() => Services.GetRequiredService<IServiceScopeFactory>().CreateScope();

    /// <summary>The view model of a merge window, on a scope of its own.</summary>
    public static (MergeViewModel ViewModel, IServiceScope Scope) MergeScope()
    {
        IServiceScope scope = OpenScope();
        return (scope.ServiceProvider.GetRequiredService<MergeViewModel>(), scope);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _serviceProvider?.Dispose();
        Plugins?.Dispose();
        base.OnExit(e);
    }
}
