using System.Windows;
using Microsoft.Extensions.DependencyInjection;

namespace ModularDiff.Gui.Services;

/// <summary><see cref="IWindowService"/> for the WPF host: opens the real windows, built by the
/// container so that each gets the view model it binds to.</summary>
public sealed class WpfWindowService(IServiceProvider services) : IWindowService
{
    public void OpenMainWindow()
    {
        Window window = ActivatorUtilities.CreateInstance<MainWindow>(services, new object[] { Array.Empty<string>() });
        window.Show();
    }

    public void OpenMergeTool() => new MergeWindow().Show();
}
