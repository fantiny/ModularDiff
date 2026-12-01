using System.Reflection;
using System.Text.RegularExpressions;
using ModularDiff.Core;
using ModularDiff.Presentation.Folders;

/// <summary>
/// Guards for the layered architecture, so that the separation cannot quietly come back as one
/// reference: the presentation layer (view models and application services) references no UI
/// framework, the model does not know the presentation layer, and the WPF sources keep to their side.
/// </summary>
internal static class ArchitectureGuardTests
{
    private static readonly string[] UiFrameworks = ["PresentationFramework", "PresentationCore", "WindowsBase", "System.Xaml", "System.Drawing", "System.Windows.Forms", "Avalonia"];

    public static async Task Run(Func<string, Func<Task>, Task> test)
    {
        await test("Architecture: the presentation layer references no UI framework, and the model does not know the presentation layer", () =>
        {
            Assembly presentation = typeof(FolderViewModel).Assembly;
            var seen = new SortedSet<string>(StringComparer.Ordinal);
            var pending = new Stack<AssemblyName>(presentation.GetReferencedAssemblies());
            while (pending.TryPop(out AssemblyName? reference))
            {
                if (!seen.Add(reference.Name ?? "?")) continue;
                // Only assemblies of this solution and of packages are followed: the framework's own
                // (System.*, Microsoft.Bcl.*, netstandard) carry no UI framework.
                if ((reference.Name ?? "").StartsWith("System", StringComparison.Ordinal) || (reference.Name ?? "").StartsWith("Microsoft.Bcl", StringComparison.Ordinal) || reference.Name == "netstandard") continue;
                if (UiFrameworks.Any(name => reference.Name == name))
                    throw new Exception($"The presentation layer references {reference.Name} (among {string.Join(", ", seen)}); view models must not know a UI framework.");
                foreach (AssemblyName deeper in Assembly.Load(reference).GetReferencedAssemblies()) pending.Push(deeper);
            }

            Assembly model = typeof(ComparisonEngine).Assembly;
            string presentationName = presentation.GetName().Name ?? "?";
            Check(!model.GetReferencedAssemblies().Any(reference => reference.Name == presentationName), "the model must not reference the presentation layer");
            Check(!model.GetReferencedAssemblies().Any(reference => UiFrameworks.Any(name => reference.Name == name)), "the model must not reference a UI framework: " + string.Join(", ", model.GetReferencedAssemblies().Select(reference => reference.Name)));
            return Task.CompletedTask;
        });

        await test("Architecture: view model sources name no UI framework type", () =>
        {
            string root = Path.Combine(DesktopGuardTests.RepoRoot(), "shared", "ModularDiff.Presentation");
            var offenders = new List<string>();
            foreach (string file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
            {
                if (file.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(part => part is "obj" or "bin")) continue;
                string name = Path.GetRelativePath(root, file).Replace('\\', '/');
                string text = File.ReadAllText(file);
                if (Regex.IsMatch(text, @"^\s*(global\s+)?using\s+(System\.Windows|System\.Drawing|Avalonia)", RegexOptions.Multiline))
                    offenders.Add($"{name}: a using of a UI framework namespace");
                if (Regex.IsMatch(text, @"\b(Visibility|Thickness|Brush|UIElement|FrameworkElement|DependencyObject|RoutedEventArgs|MessageBox)\b"))
                    offenders.Add($"{name}: names a view type or member");
            }
            Check(offenders.Count == 0, string.Join("\n  ", offenders));
            return Task.CompletedTask;
        });

        await test("Architecture: MainWindow code-behind does not set control IsEnabled directly", () =>
        {
            string gui = Path.Combine(DesktopGuardTests.RepoRoot(), "windows", "ModularDiff.Gui");
            var offenders = new List<string>();
            foreach (string file in Directory.EnumerateFiles(gui, "MainWindow*.cs"))
            {
                string name = Path.GetFileName(file);
                if (name.Contains("Smoke", StringComparison.Ordinal)) continue;
                int lineNumber = 0;
                foreach (string line in File.ReadLines(file))
                {
                    lineNumber++;
                    if (line.Contains(".IsEnabled =", StringComparison.Ordinal))
                        offenders.Add($"{name}:{lineNumber}: {line.Trim()}");
                }
            }
            Check(offenders.Count == 0, "Bind IsEnabled to MainViewModel properties instead:\n  " + string.Join("\n  ", offenders));
            return Task.CompletedTask;
        });

        await test("Architecture: MainWindow.xaml buttons bind to ViewModel Commands instead of Click handlers", () =>
        {
            string xaml = File.ReadAllText(Path.Combine(DesktopGuardTests.RepoRoot(), "windows", "ModularDiff.Gui", "MainWindow.xaml"));
            var matches = Regex.Matches(xaml, @"<Button[^>]*\bClick=""[^""]+""");
            Check(matches.Count == 0, "Found <Button Click=...> in MainWindow.xaml:\n  " + string.Join("\n  ", matches.Select(m => m.Value)));
            return Task.CompletedTask;
        });
    }

    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
