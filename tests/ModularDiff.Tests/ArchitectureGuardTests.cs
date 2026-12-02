using System.Reflection;
using System.Text.RegularExpressions;
using ModularDiff.Core;
using ModularDiff.Presentation.Folders;

/// <summary>
/// Guards for the layered architecture, so that the separation cannot quietly come back as one
/// reference or one handler: the presentation layer (view models and application services) references
/// no UI framework, the model does not know the presentation layer, a view model never takes a
/// delegate from the view, the view's XAML declares no event handlers, and the view's code-behind
/// keeps to what needs a window.
/// </summary>
internal static class ArchitectureGuardTests
{
    private static readonly string[] UiFrameworks = ["PresentationFramework", "PresentationCore", "WindowsBase", "System.Xaml", "System.Drawing", "System.Windows.Forms", "Avalonia"];

    /// <summary>The engine and model types a view has no business naming: it goes through the view models.</summary>
    private static readonly string[] ModelTypes =
    [
        "ComparisonEngine", "ComparisonRequest", "ComparisonResult", "PluginCatalog", "ComparisonSession", "PathBarCommit", "SessionStore", "ThreeWayMerger",
        "FolderTree", "IEditBuffer", "ITextStorage", "IBlockMerge", "IBufferComparison", "IDiffAlgorithm", "IResultFormatter", "ISyncPlanner", "ITextPresentation",
        "FileComparison", "SyncPlanner", "SyncExecutor", "SyncBackup", "SyncJournal",
    ];

    /// <summary>What only a view model decides, said by writing a control's property from the code-behind.</summary>
    private static readonly string[] ControlWrites =
    [
        @"\.IsEnabled\s*=\s*(true|false)", @"\bStatus\.\w+\s*=[^=]", @"\b(Hunk|Text|Activity|EmptyMessage|Detail|FileStats|FolderSummary)\s*=\s*(""|Lang)",
        @"\b(FolderView|TextView|TextEmptyState|ReplaceBox|ReplaceOneButton|ReplaceAllButton|LeftFileTitle|RightFileTitle|LeftFileInfo|RightFileInfo|ExplorerMenuStatus|ClassicMenuStatus|ExplorerSettingsFeedback|FolderSummary|PluginSummary|EditStatusLabel|StatusLabel|HunkLabel|FileStatsLabel|ActivityLabel|DetailLabel|TextEmptyMessage|LangBox|SessionBox|RecentBox|RegisterMenuButton)\.(Visibility|Text|ItemsSource|SelectedItem|Content|IsChecked)\s*=[^=]",
    ];

    public static async Task Run(Func<string, Func<Task>, Task> test)
    {
        string repo = DesktopGuardTests.RepoRoot();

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

        await test("Architecture: view model sources name no UI framework type, and take no delegate from the view", () =>
        {
            string root = Path.Combine(repo, "shared", "ModularDiff.Presentation");
            var offenders = new List<string>();
            foreach (string file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
            {
                if (file.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(part => part is "obj" or "bin")) continue;
                string name = Path.GetRelativePath(root, file).Replace('\\', '/');
                string text = File.ReadAllText(file);
                if (Regex.IsMatch(text, @"^\s*(global\s+)?using\s+(System\.Windows|System\.Drawing|Avalonia)", RegexOptions.Multiline))
                    offenders.Add($"{name}: a using of a UI framework namespace");
                if (Regex.IsMatch(text, @"\b(Visibility|Thickness|Brush|UIElement|FrameworkElement|DependencyObject|RoutedEventArgs|MessageBox|Dispatcher)\b"))
                    offenders.Add($"{name}: names a view type or member");
                // A view model that takes a delegate the view fills in is the window's logic under another name.
                if (Regex.IsMatch(text, @"public\s+(event\s+)?(Func<|Action<|Action\b)[^;=(]*\{\s*get;\s*set;", RegexOptions.Multiline) && !Regex.IsMatch(text, @"public\s+event\s+(Func<|Action)"))
                    offenders.Add($"{name}: a settable delegate property — a view would supply the logic");
                foreach (Match match in Regex.Matches(text, @"public\s+(?!event\b)(?:Func<[^>]*(?:<[^>]*>)?[^>]*>|Action(?:<[^>]*>)?)\??\s+(\w+)\s*\{\s*get;\s*set;"))
                    offenders.Add($"{name}: settable delegate property {match.Groups[1].Value}");
            }
            Check(offenders.Count == 0, string.Join("\n  ", offenders));
            return Task.CompletedTask;
        });

        await test("Architecture: the view's XAML declares no event handler — every control binds to a command or a property", () =>
        {
            string gui = Path.Combine(repo, "windows", "ModularDiff.Gui");
            var offenders = new List<string>();
            // Every method of the view's code-behind that has an event handler's shape, smoke runs included:
            // a XAML attribute naming one of them is a handler, whatever the attribute is called.
            var handlers = new HashSet<string>(StringComparer.Ordinal);
            foreach (string file in Directory.EnumerateFiles(gui, "*.cs", SearchOption.AllDirectories))
            {
                if (file.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(part => part is "obj" or "bin")) continue;
                foreach (Match match in Regex.Matches(File.ReadAllText(file), @"(?<!\w)(\w+)\s*\(\s*object\s+sender\s*,\s*\w+(\.\w+)*\s+\w+\s*\)"))
                    handlers.Add(match.Groups[1].Value);
            }
            var classic = new HashSet<string> { "Click", "SelectionChanged", "Checked", "Unchecked", "TextChanged", "KeyDown", "KeyUp", "PreviewKeyDown", "PreviewKeyUp", "MouseDown", "MouseUp", "MouseLeftButtonDown", "MouseLeftButtonUp", "MouseRightButtonDown", "MouseRightButtonUp", "PreviewMouseWheel", "PreviewMouseDown", "PreviewMouseUp", "Drop", "DragEnter", "DragOver", "DragLeave", "Loaded", "Unloaded", "Closing", "Closed", "Opened", "ContextMenuOpening", "ScrollChanged", "SizeChanged", "GotFocus", "LostFocus", "GotKeyboardFocus", "LostKeyboardFocus", "ValueChanged", "RequestBringIntoView" };
            foreach (string file in Directory.EnumerateFiles(gui, "*.xaml", SearchOption.AllDirectories))
            {
                if (file.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(part => part is "obj" or "bin")) continue;
                string name = Path.GetRelativePath(gui, file).Replace('\\', '/');
                string text = File.ReadAllText(file);
                foreach (Match match in Regex.Matches(text, @"\b([A-Za-z][\w:.]*)=""([A-Za-z_]\w*)"""))
                {
                    string attribute = match.Groups[1].Value.Split(':')[^1], value = match.Groups[2].Value;
                    if (handlers.Contains(value) || classic.Contains(attribute)) offenders.Add($"{name}: {attribute}=\"{value}\"");
                }
            }
            Check(offenders.Count == 0, string.Join("\n  ", offenders));
            return Task.CompletedTask;
        });

        await test("Architecture: the window's code-behind is view glue — it names no engine or model type, opens no dialog, writes no control state the view model owns", () =>
        {
            string gui = Path.Combine(repo, "windows", "ModularDiff.Gui");
            var offenders = new List<string>();
            string[] windows = ["MainWindow*", "MergeWindow*", "SyncPreviewWindow*", "SyncHistoryWindow*"];
            foreach (string file in windows.SelectMany(pattern => Directory.EnumerateFiles(gui, pattern + ".cs", SearchOption.TopDirectoryOnly)))
            {
                string name = Path.GetFileName(file);
                if (name.Contains("Smoke", StringComparison.Ordinal)) continue;   // the smoke runs drive the view models and look at the controls
                int lineNumber = 0;
                foreach (string line in File.ReadLines(file))
                {
                    lineNumber++;
                    string code = line.Split("//")[0];
                    if (Regex.IsMatch(code, @"^\s*using\s+ModularDiff\.(Core|Contracts)\s*;"))
                        offenders.Add($"{name}:{lineNumber}: a using of the model's namespaces");
                    foreach (string type in ModelTypes)
                        if (Regex.IsMatch(code, $@"\b{type}\b")) offenders.Add($"{name}:{lineNumber}: names {type}: {line.Trim()}");
                    if (Regex.IsMatch(code, @"\b(MessageBox\.Show|OpenFileDialog|SaveFileDialog|OpenFolderDialog|new\s+MainWindow\s*\(|new\s+MergeWindow\s*\()"))
                        offenders.Add($"{name}:{lineNumber}: a dialog or a window opened from the code-behind: {line.Trim()}");
                    foreach (string pattern in ControlWrites)
                        if (Regex.IsMatch(code, pattern)) offenders.Add($"{name}:{lineNumber}: writes state the view model owns: {line.Trim()}");
                }
            }
            Check(offenders.Count == 0, string.Join("\n  ", offenders));
            return Task.CompletedTask;
        });
    }

    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
