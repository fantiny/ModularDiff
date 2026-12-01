using System.Collections;
using System.ComponentModel;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using ModularDiff.Contracts;
using ModularDiff.Core;
using static ModularDiff.Contracts.FileStatus;

/// <summary>
/// The logic of the Windows (WPF) GUI that needs no window: the folder tree its folder view shows,
/// and its <c>Lang</c>. Both are loaded from the built GUI assembly, so they are tested wherever
/// that assembly can be built (with <c>EnableWindowsTargeting</c> also on macOS and Linux) and not
/// only by the smoke runs on Windows. The row lists themselves are WPF controls; only those runs
/// cover them.
/// </summary>
internal static class WpfLogicTests
{
    private static Type? _tree, _node, _lang, _plan;

    public static async Task Run(ComparisonEngine engine, string temp, Func<string, Func<Task>, Task> test)
    {
        string repo = DesktopGuardTests.RepoRoot();
        string sourceDirectory = Path.Combine(repo, "windows", "ModularDiff.Gui");
        var candidates = new List<string>();
        string published = Path.Combine(repo, "artifacts", "gui", "ModularDiff.Gui.dll");   // where build.ps1 puts it
        if (File.Exists(published)) candidates.Add(published);
        string bin = Path.Combine(sourceDirectory, "bin");                                   // where a project build puts it
        if (Directory.Exists(bin)) candidates.AddRange(Directory.EnumerateFiles(bin, "ModularDiff.Gui.dll", SearchOption.AllDirectories));
        if (candidates.Count == 0)
        {
            Console.WriteLine("SKIP  WPF GUI logic: the GUI is not built (dotnet build windows/ModularDiff.Gui/ModularDiff.Gui.csproj -p:EnableWindowsTargeting=true)");
            return;
        }
        string assembly = candidates.OrderByDescending(File.GetLastWriteTimeUtc).First();

        await test("WPF GUI logic: the built GUI assembly loads, and is not older than its sources", () =>
        {
            // An assembly from before the last edit would test code that no longer exists.
            string? newest = Directory.EnumerateFiles(sourceDirectory, "*.*", SearchOption.AllDirectories)
                .Where(f => Path.GetExtension(f) is ".cs" or ".xaml" && !InBinOrObj(f))
                .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
            Check(newest is not null && File.GetLastWriteTimeUtc(newest) <= File.GetLastWriteTimeUtc(assembly),
                $"The GUI assembly is older than {newest}: rebuild it before trusting these tests.");
            Assembly gui = Assembly.LoadFrom(assembly);
            _tree = gui.GetType("ModularDiff.Gui.FolderTree", throwOnError: true);
            _node = gui.GetType("ModularDiff.Gui.FolderNode", throwOnError: true);
            _lang = gui.GetType("ModularDiff.Gui.Controls.Lang", throwOnError: true);
            _plan = gui.GetType("ModularDiff.Gui.FolderOpenPlan", throwOnError: true);
            return Task.CompletedTask;
        });
        if (_tree is null || _node is null || _lang is null || _plan is null) return;

        await test("WPF Theme: the built-in fallbacks are the theme files, colour for colour", () =>
        {
            // The fallback is what a window shows when a theme file is missing — then nothing should look different.
            // 2026-11-30: the comment colour was changed in the theme files (contrast on tinted rows) and the fallback kept the old one.
            // Read from the source: the Theme class cannot be instantiated off Windows (its static constructor needs WPF brushes).
            string source = File.ReadAllText(Path.Combine(sourceDirectory, "Controls", "Theme.cs"));
            foreach (var (name, method) in new[] { ("light", "BuiltInLight"), ("dark", "BuiltInDark") })
            {
                int start = source.IndexOf($"Dictionary<string, string> {method}()", StringComparison.Ordinal);
                Check(start >= 0, $"Theme.cs has no {method} any more — this test reads it");
                string body = source[start..source.IndexOf("};", start, StringComparison.Ordinal)];
                var builtIn = Regex.Matches(body, @"\[""([A-Za-z]+)""\]\s*=\s*""(#[0-9A-Fa-f]{6})""").ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value, StringComparer.Ordinal);
                using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(sourceDirectory, "themes", $"theme-{name}.json")));
                var colors = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var property in doc.RootElement.GetProperty("colors").EnumerateObject()) colors[property.Name] = property.Value.GetString() ?? "";
                string[] differs = colors.Keys.Union(builtIn.Keys).Where(key => !string.Equals(colors.GetValueOrDefault(key), builtIn.GetValueOrDefault(key), StringComparison.OrdinalIgnoreCase)).ToArray();
                Check(differs.Length == 0, $"theme-{name}.json and {method} disagree on: {string.Join(", ", differs.Select(key => $"{key} ({colors.GetValueOrDefault(key)} vs {builtIn.GetValueOrDefault(key)})"))}");
            }
            return Task.CompletedTask;
        });
        await test("WPF DiffPane: syntax colours come from the theme, never from a literal", () =>
        {
            // The built-in regex highlighter painted comments, strings and keywords in three hard-coded light colours — in the dark theme too.
            string source = File.ReadAllText(Path.Combine(sourceDirectory, "Controls", "DiffPane.cs"));
            Check(!Regex.IsMatch(source, @"SetForegroundBrush\((?s)[^;]*Brush\(""#"), "DiffPane paints a token in a hard-coded colour; take it from Theme instead");
            return Task.CompletedTask;
        });

        // Nothing is on disk under these roots: a size read fails the way it does for a file deleted since the scan.
        string left = Path.Combine(Path.GetTempPath(), "modulardiff-wpf-logic", "left"), right = Path.Combine(Path.GetTempPath(), "modulardiff-wpf-logic", "right");
        FolderNameFilter none = FolderNameFilter.Create("", regexMode: false);

        await test("WPF FolderTree: a final result gives a tree without a pending node; folders roll their subtree up, one-side folders keep their side", () =>
        {
            Tree tree = Tree.Build(Result(left, right,
                Folder("alpha", Modified), Entry("alpha/same.txt", Equal), Entry("alpha/diff.txt", Modified),
                Folder("beta", Equal), Entry("beta/one.txt", Equal), Entry("beta/two.txt", Equal),
                Folder("gone", LeftOnly), Entry("gone/old.txt", LeftOnly),
                Entry("top.txt", RightOnly)));

            Check(tree.All.Count == 9, $"9 nodes expected, the tree holds {tree.All.Count}.");
            Check(tree.All.All(node => node.Status != FileStatus.Pending), "a tree of a final result still shows a pending node");
            Check(Paths(tree.Roots) == Seq("alpha", "beta", "gone", "top.txt"), "folders come first, in name order: " + Paths(tree.Roots));
            var expected = new (string Path, FileStatus Status, bool Directory)[]
            {
                ("alpha", Modified, true), (At("alpha", "diff.txt"), Modified, false), (At("alpha", "same.txt"), Equal, false),
                ("beta", Equal, true), (At("beta", "one.txt"), Equal, false), (At("beta", "two.txt"), Equal, false),
                ("gone", LeftOnly, true), (At("gone", "old.txt"), LeftOnly, false), ("top.txt", RightOnly, false),
            };
            foreach (var (path, status, directory) in expected)
            {
                Node node = tree[path];
                Check(node.Status == status && node.IsDirectory == directory, $"'{path}' should be {status} (directory: {directory}), is {node.Status} (directory: {node.IsDirectory}).");
            }
            Check(tree["gone"].LeftExists && !tree["gone"].RightExists && !tree["top.txt"].LeftExists && tree["top.txt"].RightExists, "a one-side node exists on its side only");
            Check(Paths(tree["alpha"].Children) == Seq(At("alpha", "diff.txt"), At("alpha", "same.txt")) && tree["alpha"].Children.Count == 2, "a folder lists its children in name order");
            Check(ReferenceEquals(tree[At("alpha", "diff.txt")].Parent?.Target, tree["alpha"].Target) && tree["top.txt"].Parent is null, "a node knows its folder; a root has none");
            return Task.CompletedTask;
        });

        await test("WPF FolderTree: a folder that could not be read is shown as an error, not as merely different", () =>
        {
            Tree tree = Tree.Build(Result(left, right,
                Folder("broken", Pending), Entry("broken/locked.txt", Error, "left: The process cannot access the file."),
                // The scan listed 'secret' on both sides, then could not open the left one. What replaces the folder in the
                // inventory is the error itself, and the right side's files are listed under it.
                Entry("secret", Error, "left: Access to the path is denied."), Entry("secret/keep.txt", RightOnly),
                Entry("vault", Error, "right: Access to the path is denied."), Entry("clean.txt", Equal)));

            Node secret = tree["secret"];
            Check(secret.IsDirectory, "'secret' has a file under it, so its node is the folder");
            // "Different" suggests files that merely have to be copied; the truth is that one side could not be looked at.
            Check(secret.Status == FileStatus.Error && secret.StatusGlyph == "!" && secret.Color == "#B47A14",
                $"an unreadable folder must be an error row (is {secret.Status}, glyph '{secret.StatusGlyph}')");
            Check(tree["broken"].Status == FileStatus.Error, "a folder with an error inside is an error");
            Node vault = tree["vault"];
            Check(!vault.IsDirectory && vault.Status == FileStatus.Error, "a folder nobody could list is known only by its error entry");
            Check(Paths(tree.Visible(1, none)) == Seq("broken", "secret", "vault"), "'different' must list the unreadable folders: " + Paths(tree.Visible(1, none)));
            tree["secret"].IsExpanded = true;
            Check(Paths(tree.Visible(1, none)) == Seq("broken", "secret", At("secret", "keep.txt"), "vault"), "and, once opened, what could be read under them: " + Paths(tree.Visible(1, none)));
            Check(Paths(tree.Visible(2, none)) == "clean.txt", "'same' must not list an unreadable folder: " + Paths(tree.Visible(2, none)));
            return Task.CompletedTask;
        });

        await test("WPF FolderTree: the status line's numbers come from the tree, and for a finished comparison they are the result's", () =>
        {
            // While a scan runs the result the window was handed is the root wave alone: counted from it, the status line
            // stayed at the root's numbers until the scan ended. The tree is what the user sees, so it is what is counted.
            FileComparison[] entries =
            [
                Folder("broken", Error), Entry("broken/locked.txt", Error, "left: The process cannot access the file."),   // a folder with an error inside: its entry is a folder's
                Entry("secret", Error, "left: Access to the path is denied."), Entry("secret/keep.txt", RightOnly),   // an unreadable folder, known by its error entry
                Folder("gone", LeftOnly), Entry("gone/old.txt", LeftOnly), Entry("top.txt", RightOnly), Entry("clean.txt", Equal), Entry("diff.txt", Modified), Entry("wait.txt", Pending),
            ];
            Tree tree = Tree.Build(Result(left, right, entries));

            // 7 files and the unreadable folder's error; the one-side folder is a finding of its own and is not a file,
            // and 'broken' is not one more: it is the folder the locked file lies in.
            Check(tree.Summarize() == (8, 1, 4, 2, 1), $"8 files (the unreadable folder's error included): 1 same, 4 different, 2 errors, 1 pending (got {tree.Summarize()})");
            // Which is exactly what the window counted from the result before: a finished comparison reads the same either way.
            var files = entries.Where(f => !f.IsDirectory).ToArray();
            var fromResult = (files.Length, files.Count(f => f.Status == Equal), files.Count(f => f.Status is Modified or LeftOnly or RightOnly), files.Count(f => f.Status == Error), files.Count(f => f.Status == Pending));
            Check(tree.Summarize() == fromResult, $"for a finished comparison the tree and the result must count alike (tree {tree.Summarize()}, result {fromResult})");
            return Task.CompletedTask;
        });

        await test("WPF FolderNode: a node announces what a row shows, so a row that keeps its node is redrawn when the node changes under it", () =>
        {
            Tree tree = Tree.Build(Result(left, right,
                Folder("alpha", Modified), Entry("alpha/same.txt", Equal), Entry("alpha/diff.txt", Modified),
                Folder("beta", Equal), Entry("beta/one.txt", Equal), Entry("top.txt", RightOnly)));
            Node alpha = tree["alpha"], beta = tree["beta"], diff = tree[At("alpha", "diff.txt")];
            var raised = new List<string?>();
            // The pooled row lists keep a row's visuals and its data context while the node stays at that position. Without
            // an announcement the row goes on showing the old state: a folder's arrow that does not turn when it is
            // expanded, a file that is still '…' after it has been compared.
            if (alpha.Target is not INotifyPropertyChanged observable)
                throw new Exception("FolderNode does not implement INotifyPropertyChanged.");
            observable.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
            INotifyPropertyChanged On(Node node) => (INotifyPropertyChanged)node.Target;

            // Exactly the names a row binds to that changed: none missing (the row would keep the old text), none extra
            // (each costs a redraw), and none when the value did not change.
            void Change(Action change, params string[] names)
            {
                raised.Clear();
                change();
                string[] unexpected = raised.Where(name => !names.Contains(name!)).ToArray()!;
                string[] missing = names.Where(name => !raised.Contains(name)).ToArray();
                Check(missing.Length == 0 && unexpected.Length == 0, $"expected exactly [{string.Join(", ", names)}] to be announced, got [{string.Join(", ", raised)}]");
            }

            Change(() => alpha.IsExpanded = true, "Symbol");
            Change(() => alpha.IsExpanded = true);                               // nothing changed: nothing to redraw
            Change(() => alpha.IsExpanded = false, "Symbol");
            Change(() => alpha.Status = FileStatus.Error, "Status", "StatusGlyph", "StatusText", "Color", "Description");
            Change(() => alpha.Status = FileStatus.Error);
            Change(() => alpha.LeftExists = false, "LeftExists", "LeftName");
            Change(() => alpha.RightExists = false, "RightExists", "RightName");
            Change(() => alpha.File = Entry("alpha", Error, "left: Access to the path is denied."), "Description");
            Change(() => alpha.LeftSize = "1 KB", "LeftSize");
            Change(() => alpha.LeftModified = "2026-01-01 10:00", "LeftModified");
            Change(() => alpha.RightSize = "2 KB", "RightSize");
            Change(() => alpha.RightModified = "2026-01-02 10:00", "RightModified");

            // The same through the tree, the way the window patches it while a scan runs.
            On(beta).PropertyChanged += (_, e) => raised.Add("beta." + e.PropertyName);
            On(diff).PropertyChanged += (_, e) => raised.Add("diff." + e.PropertyName);
            raised.Clear();
            Check(tree.ApplyFileUpdate(Entry(At("alpha", "diff.txt"), Error, "left: locked"), left, right), "the file is in the tree");
            Check(raised.Contains("diff.Status") && raised.Contains("diff.StatusGlyph") && raised.Contains("Status") && !raised.Contains("beta.Status"),
                $"a resolved file and the folders above it are redrawn, others are left alone (told: {string.Join(", ", raised)})");
            raised.Clear();
            Check(tree.MergeAdded([Entry(At("beta", "extra.txt"), RightOnly)], left, right) == 1 && raised.Contains("beta.Status") && !raised.Contains("diff."),
                $"a file found under 'beta' makes 'beta' different; rows that did not change are left alone (told: {string.Join(", ", raised)})");
            return Task.CompletedTask;
        });

        await test("WPF FolderTree: fed the scan reports the way the window feeds it, the tree ends where a tree of the final result does", async () =>
        {
            string root = Path.Combine(temp, "wpf-scan"), l = Path.Combine(root, "L"), r = Path.Combine(root, "R");
            void Put(string side, string relative, string text) { string path = Path.Combine(side, relative); Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, text); }
            Put(l, "same.txt", "a"); Put(r, "same.txt", "a");
            Put(l, "diff.txt", "x"); Put(r, "diff.txt", "y");
            Put(l, Path.Combine("clean", "x.txt"), "1"); Put(r, Path.Combine("clean", "x.txt"), "1");
            Put(l, Path.Combine("dirty", "y.txt"), "1"); Put(r, Path.Combine("dirty", "y.txt"), "2");
            Put(l, Path.Combine("onlyL", "z.txt"), "z"); Put(r, Path.Combine("onlyR", "w.txt"), "w");
            Put(l, Path.Combine("deep", "a", "b", "c", "n.txt"), "L"); Put(r, Path.Combine("deep", "a", "b", "c", "n.txt"), "R");
            Put(l, Path.Combine("broken", "locked.txt"), "1"); Put(r, Path.Combine("broken", "locked.txt"), "1");
            Directory.CreateDirectory(Path.Combine(l, "empty")); Directory.CreateDirectory(Path.Combine(r, "empty"));
            Directory.CreateDirectory(Path.Combine(l, "locked")); Put(r, Path.Combine("locked", "inside.txt"), "R");
            string lockedDirectory = Path.Combine(l, "locked");

            var recorder = new DirectoryScanTests.RecordingProgress();
            ComparisonResult final;
            try
            {
                SetMode(lockedDirectory, 0);   // the owner cannot list it either
                // The left copy of broken/locked.txt is held open exclusively: comparing it ends in an error entry (a sharing
                // violation on Windows, a lock .NET emulates on Unix).
                using (var held = new FileStream(Path.Combine(l, "broken", "locked.txt"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    final = await engine.CompareAsync(new(l, r, "myers"), progress: recorder);
            }
            finally { SetMode(lockedDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
            Check(final.HasErrors && final.Files.Any(f => f.RelativePath == "locked" && f.Status == FileStatus.Error) == !OperatingSystem.IsWindows(),
                "the scenario must produce the errors it was made for");
            Check(recorder.RootWave is not null && recorder.RootWave.Files.Any(f => f.Status == FileStatus.Pending) && recorder.Added.Count > 0 && recorder.Updates.Count >= 6,
                $"the scan must have run in waves (root wave {recorder.RootWave?.Files.Count} entries, {recorder.Added.Count} announced later, {recorder.Updates.Count} resolved)");

            // As MainWindow does: the root wave builds the tree, every later report is applied to it in arrival order.
            Tree replayed = null!;
            (int Files, int Equal, int Different, int Errors, int Pending) rootSummary = default;
            foreach (var report in recorder.Reports)
            {
                if (report.PartialResult is { } partial) { replayed = Tree.Build(partial); rootSummary = replayed.Summarize(); }
                if (report.Added is { } added) replayed.MergeAdded(added, l, r);
                if (report.FileUpdate is { } update) replayed.ApplyFileUpdate(update, l, r);
            }
            Tree built = Tree.Build(final);
            // The status line has to grow while the scan runs: at the root wave it holds the root's files, at the end everything.
            int rootFiles = recorder.RootWave!.Files.Count(f => !f.IsDirectory);
            Check(rootSummary.Files == rootFiles && built.Summarize().Files > rootSummary.Files && rootSummary.Pending > 0 && built.Summarize().Pending == 0,
                $"the root wave's tree counts its {rootFiles} files ({rootSummary}); the finished tree counts {built.Summarize().Files}, none pending");
            string[] paths = [.. replayed.All.Select(node => node.RelativePath).Union(built.All.Select(node => node.RelativePath)).Order(StringComparer.Ordinal)];
            string[] missing = paths.Where(path => replayed.Find(path) is null || built.Find(path) is null).ToArray();
            Check(missing.Length == 0, $"the replayed tree lists {replayed.All.Count} nodes, the final one {built.All.Count}; only on one side: {string.Join(", ", missing.Take(8))}");
            // The list each tree keeps is in the order its nodes were created (waves for one, the sorted inventory for the
            // other), so nodes are compared by path.
            string[] differences = paths.Where(path => !Same(replayed[path], built[path]))
                .Select(path => $"{path}: {Show(replayed[path])} during the scan, {Show(built[path])} at the end").ToArray();
            Check(differences.Length == 0, "the tree shown while the scan ran must be the tree of the final result:\n  " + string.Join("\n  ", differences.Take(10)));
            Check(replayed.Summarize() == built.Summarize(), $"a tree fed every report counts what the final tree counts (replayed {replayed.Summarize()}, final {built.Summarize()})");
            static void SetMode(string directory, UnixFileMode mode)
            {
                if (OperatingSystem.IsWindows() || !Directory.Exists(directory)) return;   // Windows guards a folder with ACLs, not modes
                new DirectoryInfo(directory).UnixFileMode = mode;
            }
            static bool Same(Node a, Node b) => a.Status == b.Status && a.IsDirectory == b.IsDirectory && a.LeftExists == b.LeftExists && a.RightExists == b.RightExists;
            static string Show(Node node) => $"{node.Status} (folder: {node.IsDirectory}, left: {node.LeftExists}, right: {node.RightExists})";
        });

        await test("WPF FolderTree: the rows come from the status filter, the name filter and the expand state, as the folder view promises", () =>
        {
            Tree tree = Tree.Build(Result(left, right,
                Folder("alpha", Modified), Entry("alpha/diff.txt", Modified), Entry("alpha/same.txt", Equal),
                Folder("beta", Equal), Entry("beta/one.txt", Equal), Entry("beta/two.txt", Equal),
                Folder("gone", LeftOnly), Entry("gone/old.txt", LeftOnly),
                Entry("top.txt", RightOnly)));
            string[] Rows(int filter, string query = "", bool regex = false) => Paths(tree.Visible(filter, FolderNameFilter.Create(query, regex))).Split('\n');
            string All() => Seq("alpha", At("alpha", "diff.txt"), At("alpha", "same.txt"), "beta", At("beta", "one.txt"), At("beta", "two.txt"), "gone", At("gone", "old.txt"), "top.txt");

            Check(Seq(Rows(0)) == Seq("alpha", "beta", "gone", "top.txt"), "collapsed folders list no children: " + Seq(Rows(0)));
            tree["alpha"].IsExpanded = true;
            Check(Seq(Rows(0)) == Seq("alpha", At("alpha", "diff.txt"), At("alpha", "same.txt"), "beta", "gone", "top.txt"), "an expanded folder lists its children after it");
            Check(Seq(Rows(2)) == Seq("alpha", At("alpha", "same.txt"), "beta"), "'same' lists the equal rows and the folders that lead to them: " + Seq(Rows(2)));
            Check(Seq(Rows(1)) == Seq("alpha", At("alpha", "diff.txt"), "gone", "top.txt"), "'different' lists the differing rows: " + Seq(Rows(1)));
            Check(Seq(Rows(3)) == "gone" && Seq(Rows(4)) == "top.txt", "a side filter lists what exists on that side only");
            tree["gone"].IsExpanded = true;
            Check(Seq(Rows(3)) == Seq("gone", At("gone", "old.txt")), "expanding a one-side folder lists its files: " + Seq(Rows(3)));
            Check(Seq(Rows(0, "same")) == Seq("alpha", At("alpha", "same.txt")), "a name filter opens every folder and keeps the way down to a match: " + Seq(Rows(0, "same")));
            Check(Seq(Rows(0, "TXT")) == All(), "a name filter ignores case: " + Seq(Rows(0, "TXT")));
            Check(Seq(Rows(0, "t?o.txt")) == Seq("beta", At("beta", "two.txt")), "globs: " + Seq(Rows(0, "t?o.txt")));
            Check(Seq(Rows(0, @"^beta/.*\.txt$", regex: true)) == Seq("beta", At("beta", "one.txt"), At("beta", "two.txt")), "regular expressions: " + Seq(Rows(0, @"^beta/.*\.txt$", regex: true)));
            Check(Seq(Rows(2, "txt")) == Seq("alpha", At("alpha", "same.txt"), "beta", At("beta", "one.txt"), At("beta", "two.txt")), "status and name filters combine: " + Seq(Rows(2, "txt")));
            Check(Rows(0, "nothing-here").Length == 1 && Rows(0, "nothing-here")[0] == "", "a name nothing matches lists nothing");
            Check(FolderNameFilter.Create("(", regexMode: true).Error is not null && tree.Visible(0, FolderNameFilter.Create("(", true)).Count == 0, "an invalid expression matches nothing and says why");
            Check(ReferenceEquals(tree.VisibleList(0, none), tree.VisibleList(0, none)), "the row list is reused between keystrokes");
            return Task.CompletedTask;
        });

        await test("WPF FolderOpenPlan: what opening the selection comes to follows from the two picks alone", () =>
        {
            // The rule used to be spelled out inside the window's OpenSelectedFiles, where only a smoke run on
            // Windows could reach it. It is a plain function now: the window does what it says, and the cases —
            // the same pair, one side, two folders, a file that is missing where it was picked — are read here.
            Tree tree = Tree.Build(Result(left, right,
                Folder("alpha", Modified), Entry("alpha/diff.txt", Modified), Entry("alpha/same.txt", Equal),
                Folder("beta", Equal), Entry("beta/one.txt", Equal),
                Folder("gone", LeftOnly), Entry("gone/old.txt", LeftOnly),
                Entry("top.txt", RightOnly)));
            Type plan = _plan ?? throw new Exception("FolderOpenPlan is not in the built GUI assembly.");
            MethodInfo open = plan.GetMethod("For") ?? throw new Exception("FolderOpenPlan has no For().");
            MethodInfo cross = plan.GetMethod("IsCrossPair") ?? throw new Exception("FolderOpenPlan has no IsCrossPair().");
            string Show(object? node) => node is null ? "-" : new Node(node).RelativePath;
            string Decide(Node? l, Node? r)
            {
                object decided = open.Invoke(null, [l?.Target, r?.Target])!;
                object? Get(string name) => decided.GetType().GetProperty(name)!.GetValue(decided);
                return $"{Get("Open")}({Show(Get("Left"))}, {Show(Get("Right"))})";
            }
            bool Cross(Node? l, Node? r) => (bool)cross.Invoke(null, [l?.Target, r?.Target])!;
            Node alpha = tree["alpha"], beta = tree["beta"], diff = tree[At("alpha", "diff.txt")], same = tree[At("alpha", "same.txt")], top = tree["top.txt"], old = tree[At("gone", "old.txt")];

            Check(Decide(alpha, null) == $"ToggleFolder(alpha, -)" && Decide(alpha, alpha) == $"ToggleFolder(alpha, -)",
                $"a folder picked alone — or on both sides, which is the one node — opens and closes: {Decide(alpha, null)}; {Decide(alpha, alpha)}");
            Check(Decide(alpha, beta) == "Nothing(-, -)" && Decide(null, null) == "Nothing(-, -)", $"two folders, or nothing, open nothing: {Decide(alpha, beta)}");
            Check(Decide(top, null) == $"OneFile(top.txt, -)" && Decide(null, top) == $"OneFile(top.txt, -)", $"one file picked opens by its own path, whichever side picked it: {Decide(top, null)}; {Decide(null, top)}");
            // The same row on both sides is not a pair: there is one file, opened left against right.
            Check(Decide(diff, diff) == $"OneFile({diff.RelativePath}, -)", $"the same file on both sides opens once, by path: {Decide(diff, diff)}");
            Check(Decide(diff, same) == $"Pair({diff.RelativePath}, {same.RelativePath})", $"two different files are compared with each other: {Decide(diff, same)}");
            // Each must exist where it was picked: a left-only file against a right-only one is the pair a user
            // picks to see what replaced what, but a file missing on its own side opens by path instead.
            Check(Decide(old, top) == $"Pair({old.RelativePath}, top.txt)", $"a left-only file and a right-only one are a pair: {Decide(old, top)}");
            Check(Decide(top, same) == "OneFile(top.txt, -)" && Decide(diff, old) == $"OneFile({diff.RelativePath}, -)",
                $"a file that is not where it was picked makes no pair: {Decide(top, same)}; {Decide(diff, old)}");
            Check(Decide(alpha, diff) == $"OneFile({diff.RelativePath}, -)", $"a folder and a file open the file: {Decide(alpha, diff)}");
            // The status line names the pair it will compare by the same rule, or it would promise what opening does not do.
            Check(Cross(diff, same) && Cross(old, top) && !Cross(diff, diff) && !Cross(alpha, diff) && !Cross(top, same) && !Cross(null, same),
                "IsCrossPair agrees with the plan on every case above.");
            return Task.CompletedTask;
        });

        await test("WPF Lang: the packs load with the same keys, and a message the active pack lacks is shown in English without English having been applied first", () =>
        {
            // Lang looked for its packs next to this executable, where there are none: load the sources instead.
            Type lang = _lang;
            MethodInfo load = lang.GetMethod("Load", BindingFlags.NonPublic | BindingFlags.Static) ?? throw new Exception("Lang.Load is gone.");
            MethodInfo validateParity = lang.GetMethod("ValidateKeyParity", BindingFlags.NonPublic | BindingFlags.Static) ?? throw new Exception("Lang.ValidateKeyParity is gone.");
            foreach (string pack in Directory.EnumerateFiles(Path.Combine(sourceDirectory, "languages"), "lang-*.json").Order(StringComparer.Ordinal))
                load.Invoke(null, [pack]);
            validateParity.Invoke(null, null);
            string Text(string source) => (string)lang.GetMethod("Text", [typeof(string)])!.Invoke(null, [source])!;
            string Summary(object[] args) => (string)lang.GetMethod("Get", [typeof(string), typeof(object[])])!.Invoke(null, ["status_summary", args])!;
            string Key(string key) => (string)lang.GetMethod("Get", [typeof(string)])!.Invoke(null, [key])!;
            void Apply(string name) => lang.GetMethod("Apply", [typeof(string)])!.Invoke(null, [name]);
            string[] Names() => ((IEnumerable)lang.GetProperty("Available")!.GetValue(null)!).Cast<string>().ToArray();
            string[] Diagnostics() => ((IEnumerable)lang.GetProperty("LoadDiagnostics")!.GetValue(null)!).Cast<string>().ToArray();

            string[] names = Names();
            Check(names.Length == 5, $"five packs expected, Lang knows {names.Length}: {string.Join(", ", names)}");
            Check(Diagnostics().Length == 0, "language pack diagnostics:\n  " + string.Join("\n  ", Diagnostics()));
            try
            {
                // As a session that never chose English: no Apply("English") may come before the fallback check below.
                Apply("中文");
                Check(Text("Choose two existing files or two existing directories.") == "请选择两个存在的文件或两个存在的目录。", $"Chinese must translate the engine's message (got '{Text("Choose two existing files or two existing directories.")}')");
                Apply("日本語");
                Check(Text("内容比较中…") == "内容を比較中…", $"Japanese must translate the plugin's note (got '{Text("内容比较中…")}')");

                // A pack that translates nothing of the engine's and plugins' messages, as a new language does at first.
                string pack = Path.Combine(temp, "lang-test-fallback.json");
                File.WriteAllText(pack, JsonSerializer.Serialize(new { name = "TestFallback", code = "xx-XX", strings = new Dictionary<string, string> { ["status_summary"] = "{0} files" }, messages = new Dictionary<string, string>() }));
                load.Invoke(null, [pack]);
                Apply("TestFallback");
                Check(Text("内容比较中…") == "Comparing content…",
                    $"a message this pack does not carry must be shown in English, not in the source language (got '{Text("内容比较中…")}')");
                Check(Key("folder_scan_root") == LangKey("English", "folder_scan_root"), "an interface text this pack does not carry must be shown in English");
                Check(Summary([7, 2, 5, 0]) == "7 files", "a text this pack does carry is its own");

                foreach (string name in names)
                {
                    Apply(name);
                    Check(!Summary([7, 2, 5, 0]).Contains("status_summary") && Summary([7, 2, 5, 0]).Contains("7"), $"{name}: 'status_summary' does not format");
                }
                Apply("English");
                Check(Text("内容比较中…") == "Comparing content…", $"English must translate the plugin's note (got '{Text("内容比较中…")}')");
            }
            finally { Apply("中文"); }
            return Task.CompletedTask;

            string LangKey(string pack, string key) { Apply(pack); string text = Key(key); Apply("TestFallback"); return text; }
        });
    }

    private static FileComparison Entry(string path, FileStatus status, string? note = null) => new(path, status, [], Note: note);
    private static FileComparison Folder(string path, FileStatus status) => new(path, status, [], IsDirectory: true);
    private static ComparisonResult Result(string left, string right, params FileComparison[] files) => new(left, right, "directories", "myers", files, []);
    private static string Paths(IEnumerable<Node> nodes) => string.Join("\n", nodes.Select(node => node.RelativePath));
    /// <summary>Row lists and node lists are compared as text, one path per line.</summary>
    private static string Seq(params string[] parts) => string.Join("\n", parts);
    private static string At(params string[] parts) => Path.Combine(parts);
    private static bool InBinOrObj(string path) => path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(part => part is "bin" or "obj");

    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }

    /// <summary>A <c>FolderNode</c> seen through reflection: the members a row binds to, and never <c>Indent</c>
    /// (a WPF <c>Thickness</c>), which is what keeps this runnable off Windows.</summary>
    private sealed class Node(object node)
    {
        private readonly Type _type = node.GetType();
        public object Target { get; } = node;
        private object? Get(string name) => _type.GetProperty(name)!.GetValue(Target);
        private void Set(string name, object? value) => _type.GetProperty(name)!.SetValue(Target, value);

        public string RelativePath => (string)Get("RelativePath")!;
        public bool IsDirectory { get => (bool)Get("IsDirectory")!; set => Set("IsDirectory", value); }
        public bool IsExpanded { get => (bool)Get("IsExpanded")!; set => Set("IsExpanded", value); }
        public bool LeftExists { get => (bool)Get("LeftExists")!; set => Set("LeftExists", value); }
        public bool RightExists { get => (bool)Get("RightExists")!; set => Set("RightExists", value); }
        public FileComparison? File { get => (FileComparison?)Get("File"); set => Set("File", value); }
        public FileStatus Status { get => (FileStatus)Get("Status")!; set => Set("Status", value); }
        public string StatusGlyph => (string)Get("StatusGlyph")!;
        public string Color => (string)Get("Color")!;
        public string LeftSize { get => (string)Get("LeftSize")!; set => Set("LeftSize", value); }
        public string RightSize { get => (string)Get("RightSize")!; set => Set("RightSize", value); }
        public string LeftModified { get => (string)Get("LeftModified")!; set => Set("LeftModified", value); }
        public string RightModified { get => (string)Get("RightModified")!; set => Set("RightModified", value); }
        public Node? Parent => Get("Parent") is { } parent ? new Node(parent) : null;
        public IReadOnlyList<Node> Children => ((IEnumerable)Get("Children")!).Cast<object>().Select(child => new Node(child)).ToArray();
    }

    private sealed class Tree(object tree)
    {
        private readonly Type _type = tree.GetType();
        public object Target { get; } = tree;
        private IReadOnlyList<Node> Nodes(string name) => ((IEnumerable)_type.GetProperty(name)!.GetValue(Target)!).Cast<object>().Select(node => new Node(node)).ToArray();

        public static Tree Build(ComparisonResult result) => new(_tree!.GetMethod("Build")!.Invoke(null, [result, CancellationToken.None])!);
        public IReadOnlyList<Node> Roots => Nodes("Roots");
        public IReadOnlyList<Node> All => Nodes("All");
        /// <summary>The node at <paramref name="path"/>, or null when the tree has none.</summary>
        public Node? Find(string path) => All.FirstOrDefault(node => node.RelativePath == path);
        public Node this[string path] => Find(path) ?? throw new Exception($"The tree has no node for '{path}'.");
        public int MergeAdded(IReadOnlyList<FileComparison> added, string leftRoot, string rightRoot) =>
            (int)_type.GetMethod("MergeAdded")!.Invoke(Target, [added, leftRoot, rightRoot, CancellationToken.None])!;
        public bool ApplyFileUpdate(FileComparison file, string leftRoot, string rightRoot) =>
            (bool)_type.GetMethod("ApplyFileUpdate")!.Invoke(Target, [file, leftRoot, rightRoot])!;
        public object VisibleList(int filter, FolderNameFilter nameFilter) => _type.GetMethod("Visible")!.Invoke(Target, [filter, nameFilter])!;
        /// <summary>The status line's numbers, as the window shows them for the folder view.</summary>
        public (int Files, int Equal, int Different, int Errors, int Pending) Summarize() =>
            _type.GetMethod("Summarize", Type.EmptyTypes)?.Invoke(Target, null) is { } summary
                ? (ValueTuple<int, int, int, int, int>)summary
                : throw new Exception("FolderTree has no Summarize(): the status line cannot be counted from the tree.");
        public IReadOnlyList<Node> Visible(int filter, FolderNameFilter nameFilter) =>
            ((IEnumerable)VisibleList(filter, nameFilter)!).Cast<object>().Select(node => new Node(node)).ToArray();
    }
}
