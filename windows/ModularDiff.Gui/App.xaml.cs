using System.IO;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using ModularDiff.Core;
using ModularDiff.Gui.Services;

namespace ModularDiff.Gui;

public partial class App : Application
{
    /// <summary>Shared plugin catalog: loaded once at startup, used by all windows
    /// (MainWindow instances, MergeWindow) — no per-window duplicate loads.</summary>
    public static PluginCatalog Plugins { get; private set; } = null!;

    /// <summary>The composition root: views ask it for their view models and host services,
    /// keeping the presentation layer decoupled from WPF.</summary>
    public static IServiceProvider Services { get; private set; } = null!;
    private ServiceProvider? _serviceProvider;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            var args = e.Args;
            // Resolve the plugin root once: --plugins argument or the default beside the host.
            string? pluginArg = null;
            for (int i = 0; i < args.Length - 1; i++)
                if (args[i] == "--plugins") { pluginArg = args[i + 1]; break; }
            Plugins = PluginCatalog.Load(pluginArg ?? Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "plugins")));

            _serviceProvider = BuildServices(Plugins);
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
                var merge = new MergeWindow(args[1], args[2], args[3], gitOutputPath: args[4]);
                merge.GitMergeCompleted += resolved => { Shutdown(resolved ? 0 : 1); };
                merge.Show();
                return;
            }
            ActivatorUtilities.CreateInstance<MainWindow>(Services, new object[] { args }).Show();
        }
        catch (Exception ex) { MessageBox.Show(Lang.Text(ex.Message), Lang.Get("startup_error_title")); Shutdown(2); }
    }

    private static ServiceProvider BuildServices(PluginCatalog plugins)
    {
        var services = new ServiceCollection();
        services.AddSingleton(plugins);
        services.AddSingleton(new ComparisonEngine(plugins));
        services.AddSingleton<IDialogService, WpfDialogService>();
        services.AddSingleton<IUiDispatcher, WpfUiDispatcher>();
        services.AddSingleton<IWindowService, WpfWindowService>();
        services.AddTransient<FolderViewModel>();
        services.AddTransient<TabsViewModel>();
        services.AddTransient<TextViewModel>();
        services.AddTransient<StatusBarViewModel>();
        services.AddTransient<LanguageViewModel>();
        services.AddTransient(_ => new SessionsViewModel());
        services.AddTransient<MergeViewModel>();
        services.AddTransient<MainViewModel>();
        return services.BuildServiceProvider();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _serviceProvider?.Dispose();
        Plugins?.Dispose();
        base.OnExit(e);
    }
}
