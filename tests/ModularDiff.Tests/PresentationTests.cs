using System.ComponentModel;
using System.Text.Json;
using ModularDiff.Contracts;
using ModularDiff.Core;
using ModularDiff.Presentation.Abstractions;
using ModularDiff.Presentation.Folders;
using ModularDiff.Presentation.Merge;
using ModularDiff.Presentation.Sessions;
using ModularDiff.Presentation.Shell;
using ModularDiff.Presentation.Tabs;
using ModularDiff.Presentation.Text;
using static ModularDiff.Contracts.FileStatus;
using Lang = ModularDiff.Presentation.Localization.Lang;

/// <summary>
/// The presentation layer without a window: the folder tree its folder view shows, the view model
/// that keeps the folder view's state, the rules of opening, and the language engine. The layer
/// references no UI framework, so these run wherever the core suite runs.
/// </summary>
internal static class PresentationTests
{
    public static async Task Run(ComparisonEngine engine, string temp, Func<string, Func<Task>, Task> test)
    {
        // Nothing is on disk under these roots: a size read fails the way it does for a file deleted since the scan.
        string left = Path.Combine(Path.GetTempPath(), "modulardiff-wpf-logic", "left"), right = Path.Combine(Path.GetTempPath(), "modulardiff-wpf-logic", "right");
        FolderNameFilter none = FolderNameFilter.Create("", regexMode: false);

        await test("FolderTree: a final result gives a tree without a pending node; folders roll their subtree up, one-side folders keep their side", () =>
        {
            FolderTree tree = Build(Result(left, right,
                Folder("alpha", Modified), Entry("alpha/same.txt", Equal), Entry("alpha/diff.txt", Modified),
                Folder("beta", Equal), Entry("beta/one.txt", Equal), Entry("beta/two.txt", Equal),
                Folder("gone", LeftOnly), Entry("gone/old.txt", LeftOnly),
                Entry("top.txt", RightOnly)));

            Check(tree.All.Count == 9, $"9 nodes expected, the tree holds {tree.All.Count}.");
            Check(tree.All.All(node => node.Status != Pending), "a tree of a final result still shows a pending node");
            Check(Paths(tree.Roots) == Seq("alpha", "beta", "gone", "top.txt"), "folders come first, in name order: " + Paths(tree.Roots));
            var expected = new (string Path, FileStatus Status, bool Directory)[]
            {
                ("alpha", Modified, true), (At("alpha", "diff.txt"), Modified, false), (At("alpha", "same.txt"), Equal, false),
                ("beta", Equal, true), (At("beta", "one.txt"), Equal, false), (At("beta", "two.txt"), Equal, false),
                ("gone", LeftOnly, true), (At("gone", "old.txt"), LeftOnly, false), ("top.txt", RightOnly, false),
            };
            foreach (var (path, status, directory) in expected)
            {
                FolderNode node = tree[path];
                Check(node.Status == status && node.IsDirectory == directory, $"'{path}' should be {status} (directory: {directory}), is {node.Status} (directory: {node.IsDirectory}).");
            }
            Check(tree["gone"].LeftExists && !tree["gone"].RightExists && !tree["top.txt"].LeftExists && tree["top.txt"].RightExists, "a one-side node exists on its side only");
            Check(Paths(tree["alpha"].Children) == Seq(At("alpha", "diff.txt"), At("alpha", "same.txt")) && tree["alpha"].Children.Count == 2, "a folder lists its children in name order");
            Check(ReferenceEquals(tree[At("alpha", "diff.txt")].Parent, tree["alpha"]) && tree["top.txt"].Parent is null, "a node knows its folder; a root has none");
            return Task.CompletedTask;
        });

        await test("FolderTree: a folder that could not be read is shown as an error, not as merely different", () =>
        {
            FolderTree tree = Build(Result(left, right,
                Folder("broken", Pending), Entry("broken/locked.txt", Error, "left: The process cannot access the file."),
                // The scan listed 'secret' on both sides, then could not open the left one. What replaces the folder in the
                // inventory is the error itself, and the right side's files are listed under it.
                Entry("secret", Error, "left: Access to the path is denied."), Entry("secret/keep.txt", RightOnly),
                Entry("vault", Error, "right: Access to the path is denied."), Entry("clean.txt", Equal)));

            FolderNode secret = tree["secret"];
            Check(secret.IsDirectory, "'secret' has a file under it, so its node is the folder");
            // "Different" suggests files that merely have to be copied; the truth is that one side could not be looked at.
            Check(secret.Status == Error && secret.StatusGlyph == "!" && secret.Color == "#B47A14",
                $"an unreadable folder must be an error row (is {secret.Status}, glyph '{secret.StatusGlyph}')");
            Check(tree["broken"].Status == Error, "a folder with an error inside is an error");
            FolderNode vault = tree["vault"];
            Check(!vault.IsDirectory && vault.Status == Error, "a folder nobody could list is known only by its error entry");
            Check(Paths(tree.Visible(1, none)) == Seq("broken", "secret", "vault"), "'different' must list the unreadable folders: " + Paths(tree.Visible(1, none)));
            tree["secret"].IsExpanded = true;
            Check(Paths(tree.Visible(1, none)) == Seq("broken", "secret", At("secret", "keep.txt"), "vault"), "and, once opened, what could be read under them: " + Paths(tree.Visible(1, none)));
            Check(Paths(tree.Visible(2, none)) == "clean.txt", "'same' must not list an unreadable folder: " + Paths(tree.Visible(2, none)));
            return Task.CompletedTask;
        });

        await test("FolderTree: the status line's numbers come from the tree, and for a finished comparison they are the result's", () =>
        {
            // While a scan runs the result the window was handed is the root wave alone: counted from it, the status line
            // stayed at the root's numbers until the scan ended. The tree is what the user sees, so it is what is counted.
            FileComparison[] entries =
            [
                Folder("broken", Error), Entry("broken/locked.txt", Error, "left: The process cannot access the file."),   // a folder with an error inside: its entry is a folder's
                Entry("secret", Error, "left: Access to the path is denied."), Entry("secret/keep.txt", RightOnly),   // an unreadable folder, known by its error entry
                Folder("gone", LeftOnly), Entry("gone/old.txt", LeftOnly), Entry("top.txt", RightOnly), Entry("clean.txt", Equal), Entry("diff.txt", Modified), Entry("wait.txt", Pending),
            ];
            FolderTree tree = Build(Result(left, right, entries));

            // 7 files and the unreadable folder's error; the one-side folder is a finding of its own and is not a file,
            // and 'broken' is not one more: it is the folder the locked file lies in.
            Check(tree.Summarize() == (8, 1, 4, 2, 1), $"8 files (the unreadable folder's error included): 1 same, 4 different, 2 errors, 1 pending (got {tree.Summarize()})");
            // Which is exactly what the window counted from the result before: a finished comparison reads the same either way.
            var files = entries.Where(f => !f.IsDirectory).ToArray();
            var fromResult = (files.Length, files.Count(f => f.Status == Equal), files.Count(f => f.Status is Modified or LeftOnly or RightOnly), files.Count(f => f.Status == Error), files.Count(f => f.Status == Pending));
            Check(tree.Summarize() == fromResult, $"for a finished comparison the tree and the result must count alike (tree {tree.Summarize()}, result {fromResult})");
            return Task.CompletedTask;
        });

        await test("FolderNode: a node announces what a row shows, so a row that keeps its node is redrawn when the node changes under it", () =>
        {
            FolderTree tree = Build(Result(left, right,
                Folder("alpha", Modified), Entry("alpha/same.txt", Equal), Entry("alpha/diff.txt", Modified),
                Folder("beta", Equal), Entry("beta/one.txt", Equal), Entry("top.txt", RightOnly)));
            FolderNode alpha = tree["alpha"], beta = tree["beta"], diff = tree[At("alpha", "diff.txt")];
            var raised = new List<string?>();
            // The pooled row lists keep a row's visuals and its data context while the node stays at that position. Without
            // an announcement the row goes on showing the old state: a folder's arrow that does not turn when it is
            // expanded, a file that is still '…' after it has been compared.
            alpha.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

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
            Change(() => alpha.Status = Error, "Status", "StatusGlyph", "StatusText", "Color", "Description");
            Change(() => alpha.Status = Error);
            Change(() => alpha.LeftExists = false, "LeftExists", "LeftName");
            Change(() => alpha.RightExists = false, "RightExists", "RightName");
            Change(() => alpha.File = Entry("alpha", Error, "left: Access to the path is denied."), "Description");
            Change(() => alpha.LeftSize = "1 KB", "LeftSize");
            Change(() => alpha.LeftModified = "2026-01-01 10:00", "LeftModified");
            Change(() => alpha.RightSize = "2 KB", "RightSize");
            Change(() => alpha.RightModified = "2026-01-02 10:00", "RightModified");

            // The same through the tree, the way the window patches it while a scan runs.
            beta.PropertyChanged += (_, e) => raised.Add("beta." + e.PropertyName);
            diff.PropertyChanged += (_, e) => raised.Add("diff." + e.PropertyName);
            raised.Clear();
            Check(tree.ApplyFileUpdate(Entry(At("alpha", "diff.txt"), Error, "left: locked"), left, right), "the file is in the tree");
            Check(raised.Contains("diff.Status") && raised.Contains("diff.StatusGlyph") && raised.Contains("Status") && !raised.Contains("beta.Status"),
                $"a resolved file and the folders above it are redrawn, others are left alone (told: {string.Join(", ", raised)})");
            raised.Clear();
            Check(tree.MergeAdded([Entry(At("beta", "extra.txt"), RightOnly)], left, right) == 1 && raised.Contains("beta.Status") && !raised.Contains("diff."),
                $"a file found under 'beta' makes 'beta' different; rows that did not change are left alone (told: {string.Join(", ", raised)})");
            return Task.CompletedTask;
        });

        await test("FolderTree: fed the scan reports the way the window feeds it, the tree ends where a tree of the final result does", async () =>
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
            Check(final.HasErrors && final.Files.Any(f => f.RelativePath == "locked" && f.Status == Error) == !OperatingSystem.IsWindows(),
                "the scenario must produce the errors it was made for");
            Check(recorder.RootWave is not null && recorder.RootWave.Files.Any(f => f.Status == Pending) && recorder.Added.Count > 0 && recorder.Updates.Count >= 6,
                $"the scan must have run in waves (root wave {recorder.RootWave?.Files.Count} entries, {recorder.Added.Count} announced later, {recorder.Updates.Count} resolved)");

            // As the window does: the root wave builds the tree, every later report is applied to it in arrival order.
            FolderTree replayed = null!;
            (int Files, int Equal, int Different, int Errors, int Pending) rootSummary = default;
            foreach (var report in recorder.Reports)
            {
                if (report.PartialResult is { } partial) { replayed = Build(partial); rootSummary = replayed.Summarize(); }
                if (report.Added is { } added) replayed.MergeAdded(added, l, r);
                if (report.FileUpdate is { } update) replayed.ApplyFileUpdate(update, l, r);
            }
            FolderTree built = Build(final);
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
            static bool Same(FolderNode a, FolderNode b) => a.Status == b.Status && a.IsDirectory == b.IsDirectory && a.LeftExists == b.LeftExists && a.RightExists == b.RightExists;
            static string Show(FolderNode node) => $"{node.Status} (folder: {node.IsDirectory}, left: {node.LeftExists}, right: {node.RightExists})";
        });

        await test("FolderTree: the rows come from the status filter, the name filter and the expand state, as the folder view promises", () =>
        {
            FolderTree tree = Build(Result(left, right,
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
            Check(ReferenceEquals(tree.Visible(0, none), tree.Visible(0, none)), "the row list is reused between keystrokes");
            return Task.CompletedTask;
        });

        await test("FolderOpenPlan: what opening the selection comes to follows from the two picks alone", () =>
        {
            // The rule used to be spelled out inside the window's OpenSelectedFiles, where only a smoke run on
            // Windows could reach it. It is a plain function now: the window does what it says, and the cases —
            // the same pair, one side, two folders, a file that is missing where it was picked — are read here.
            FolderTree tree = Build(Result(left, right,
                Folder("alpha", Modified), Entry("alpha/diff.txt", Modified), Entry("alpha/same.txt", Equal),
                Folder("beta", Equal), Entry("beta/one.txt", Equal),
                Folder("gone", LeftOnly), Entry("gone/old.txt", LeftOnly),
                Entry("top.txt", RightOnly)));
            string Show(FolderNode? node) => node?.RelativePath ?? "-";
            string Decide(FolderNode? l, FolderNode? r)
            {
                FolderOpenPlan plan = FolderOpenPlan.For(l, r);
                return $"{plan.Open}({Show(plan.Left)}, {Show(plan.Right)})";
            }
            FolderNode alpha = tree["alpha"], beta = tree["beta"], diff = tree[At("alpha", "diff.txt")], same = tree[At("alpha", "same.txt")], top = tree["top.txt"], old = tree[At("gone", "old.txt")];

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
            Check(FolderOpenPlan.IsCrossPair(diff, same) && FolderOpenPlan.IsCrossPair(old, top) && !FolderOpenPlan.IsCrossPair(diff, diff)
                && !FolderOpenPlan.IsCrossPair(alpha, diff) && !FolderOpenPlan.IsCrossPair(top, same) && !FolderOpenPlan.IsCrossPair(null, same),
                "IsCrossPair agrees with the plan on every case above.");
            return Task.CompletedTask;
        });

        await test("FolderViewModel: what the folder view shows, filters, opens and selects is kept in one object that needs no window", () =>
        {
            // This used to be the window's own: handlers that read the filter controls, a method that rebuilt the
            // rows and re-picked the selection, and the selection itself inside the two list controls. Only a
            // smoke run on Windows could reach any of it. It is one object now — the controls bind to it — and
            // these are its rules, read without a window.
            var view = new FolderViewModel();
            var files = new[]
            {
                Folder("alpha", Modified), Entry("alpha/diff.txt", Modified), Entry("alpha/same.txt", Equal),
                Folder("beta", Equal), Entry("beta/one.txt", Equal), Entry("beta/two.txt", Equal),
                Folder("gone", LeftOnly), Entry("gone/old.txt", LeftOnly),
                Entry("top.txt", RightOnly),
            };
            FolderTree tree = Build(Result(left, right, files));
            FolderNode N(string path) => tree[path];
            string Top = Seq("alpha", "beta", "gone", "top.txt");
            string AlphaOpen = Seq("alpha", At("alpha", "diff.txt"), At("alpha", "same.txt"), "beta", "gone", "top.txt");
            string SameClosed = Seq("alpha", "beta");   // the 'same' filter with every folder closed: the folders that lead to a same file

            Check(view.Tree is null && view.Rows.Count == 0 && view.Left.Primary is null, "a view with no tree shows nothing and selects nothing.");
            int rowsChanged = 0, filterChanged = 0;
            view.RowsChanged += (_, _) => rowsChanged++;
            view.FilterChanged += (_, _) => filterChanged++;
            var opened = new List<string>();
            view.OpenRequested += (_, plan) => opened.Add($"{plan.Open}({plan.Left?.RelativePath ?? "-"}, {plan.Right?.RelativePath ?? "-"})");

            view.Show(tree, keepState: false);
            Check(Paths(view.Rows) == Top && rowsChanged == 1, $"a tree just shown lists its top level, closed: {Paths(view.Rows)}");
            Check(Same(view.Left, "alpha") && Same(view.Right, "alpha") && view.Left.Changes == 0 && view.Right.Changes == 0,
                "each side starts on the first row — and nothing is announced for it: that is the rows' doing, not a selection made by hand.");

            // The selection of one side, by hand.
            view.Left.Select(N("top.txt"));
            Check(Same(view.Left, "top.txt") && WhereIs(view.Left.Anchor) == "top.txt" && view.Left.Changes == 1 && Same(view.Right, "alpha"),
                "a click selects the row on its own side, starts a range there, and is announced;");
            view.Left.Toggle(N("beta"));
            Check(Same(view.Left, "top.txt", "beta") && WhereIs(view.Left.Anchor) == "beta", $"Ctrl+click adds a row and moves the range start to it: {Paths(view.Left.Nodes)}");
            view.Left.Toggle(N("top.txt"));
            Check(Same(view.Left, "beta") && WhereIs(view.Left.Anchor) == "top.txt" && WhereIs(view.Left.Primary) == "beta", "Ctrl+click on a selected row lets it go; the row stays where a range starts.");
            view.Left.ExtendTo(N("gone"), view.Rows);
            Check(Same(view.Left, "gone", "top.txt") && WhereIs(view.Left.Anchor) == "top.txt", $"Shift+click takes the rows from the range start to the clicked one, in the order of the rows: {Paths(view.Left.Nodes)}");
            view.Left.Clear();
            view.Left.ExtendTo(N("beta"), view.Rows);
            Check(Same(view.Left, "beta") && WhereIs(view.Left.Anchor) == "beta", "with no range start, Shift+click is a plain click.");
            ((ICollection<FolderNode>)view.Left).Add(N("top.txt")); ((ICollection<FolderNode>)view.Left).Remove(N("beta"));
            Check(Same(view.Left, "top.txt"), "the selection can be edited as a collection, as the window's own code does.");

            // Filters. The rows follow, and the selection follows the rows — kept while still listed, else the
            // first row — without being announced: the status line is not to be redone on every keystroke.
            int changes = view.Left.Changes, filters = filterChanged, recomputed = rowsChanged;
            view.StatusFilter = 2;
            Check(Paths(view.Rows) == SameClosed && rowsChanged == recomputed + 1 && filterChanged == filters + 1, $"the status filter narrows the rows: {Paths(view.Rows)}");
            Check(Same(view.Left, "alpha") && Same(view.Right, "alpha") && view.Left.Changes == changes, "a selection that was filtered out falls back to the first row, silently.");
            view.Query = "two";
            Check(Paths(view.Rows) == Seq("beta", At("beta", "two.txt")), $"a name filter narrows the rows further: {Paths(view.Rows)}");
            view.Query = "("; view.RegexQuery = true;
            Check(view.FilterError is not null && view.Rows.Count == 0 && view.Left.Primary is null && view.Right.Primary is null, "a broken expression matches nothing, says why, and leaves nothing selected.");
            Check(filterChanged == filters + 4, "each change of the filter is announced once.");
            view.ClearFilterCommand.Execute(null);
            Check(view.Query == "" && view.RegexQuery && view.FilterError is null && Paths(view.Rows) == SameClosed,
                $"the clear command empties the name filter and leaves the rest of the filter as it is: '{view.Query}', regex {view.RegexQuery}");
            recomputed = rowsChanged; filters = filterChanged;
            view.Query = ""; view.StatusFilter = 2;
            Check(rowsChanged == recomputed && filterChanged == filters, "a filter set to the value it already has recomputes nothing.");
            view.RegexQuery = false; view.StatusFilter = 0;
            Check(Paths(view.Rows) == Top && view.FilterError is null, $"dropping the filters brings the rows back: {Paths(view.Rows)}");

            // Folders open and close here; none of it is a change of filter.
            filters = filterChanged;
            int kept = view.Left.Changes;   // the first row, alpha, is selected on the left and stays listed
            view.ExpandCommand.Execute(N("alpha"));
            Check(N("alpha").IsExpanded && Paths(view.Rows) == AlphaOpen && filterChanged == filters && view.Left.Changes == kept,
                $"→ opens the selected folder — new rows, the same selection, and nothing announced for it: {Paths(view.Rows)}");
            view.ExpandAllCommand.Execute(null);
            Check(view.Rows.Count == 9 && view.VisibleFiles == 6 && view.TotalFiles == 6, $"expand-all lists every node: {view.Rows.Count} rows, {view.VisibleFiles} of {view.TotalFiles} files");
            view.CollapseAllCommand.Execute(null);
            Check(Paths(view.Rows) == Top && view.VisibleFiles == 1 && view.TotalFiles == 6, $"collapse-all closes every folder: {Paths(view.Rows)}");
            recomputed = rowsChanged;
            view.CollapseCommand.Execute(N("alpha"));
            Check(!N("alpha").IsExpanded && rowsChanged == recomputed, "closing a folder that is closed recomputes nothing.");
            view.ActivateCommand.Execute(N("beta"));
            Check(N("beta").IsExpanded && opened.Count == 0, "a double-click on a folder opens it here — the window is not asked.");
            view.ActivateCommand.Execute(N("beta"));
            Check(!N("beta").IsExpanded, "and closes it again.");

            // Files: the view model asks for the selection to be opened, by FolderOpenPlan's rule.
            view.Left.Select(N(At("gone", "old.txt"))); view.Right.Select(N("top.txt"));
            view.RequestOpen();
            Check(opened.SequenceEqual([$"Pair({At("gone", "old.txt")}, top.txt)"]), $"opening asks for the pair of the two picks: {string.Join("; ", opened)}");
            view.ActivateCommand.Execute(N("top.txt"));
            Check(opened.Count == 2 && opened[1] == opened[0], "Enter or a double-click on a file asks the same.");
            view.Left.Select(N("alpha")); view.Right.Clear();
            view.RequestOpen();
            Check(opened.Count == 2 && N("alpha").IsExpanded, "a folder picked alone is opened here, not asked for.");
            view.Right.Select(N("beta"));
            view.RequestOpen();
            Check(opened.Count == 2, "two folders open nothing.");

            // Another tree of the same comparison — the finished result, or one after a sync: the open folders
            // and each side's own pick carry over by path. The window used to keep only the left side's.
            view.ToggleCommand.Execute(N("gone"));
            view.Left.Select(N(At("alpha", "diff.txt"))); view.Right.Select(N(At("gone", "old.txt")));
            FolderTree rebuilt = Build(Result(left, right, files));
            IReadOnlyList<FolderNode> rowsList = view.Rows;
            recomputed = rowsChanged; changes = view.Left.Changes + view.Right.Changes;
            view.Show(rebuilt, keepState: true);
            Check(rebuilt["alpha"].IsExpanded && rebuilt["gone"].IsExpanded && !rebuilt["beta"].IsExpanded && ReferenceEquals(rowsList, view.Rows) && rowsChanged == recomputed + 1,
                "the open folders carry over to the new tree, in the same row list");
            Check(view.Left.Primary is { } leftPick && !ReferenceEquals(leftPick, N(At("alpha", "diff.txt"))) && leftPick.RelativePath == At("alpha", "diff.txt")
                && WhereIs(view.Right.Primary) == At("gone", "old.txt") && view.Left.Changes + view.Right.Changes == changes,
                $"each side keeps its own pick, on the new tree's node for that path, silently: left {WhereIs(view.Left.Primary)}, right {WhereIs(view.Right.Primary)}");
            // The same tree, shown as a new comparison: nothing of its state before counts — folders it had
            // open close, and picks that are still listed (folders) are let go all the same.
            view.Left.Select(rebuilt["alpha"]); view.Right.Select(rebuilt["beta"]);
            view.Show(rebuilt, keepState: false);
            Check(!rebuilt["alpha"].IsExpanded && !rebuilt["gone"].IsExpanded && Same(view.Left, "alpha") && Same(view.Right, "alpha"),
                $"a tree shown as a new comparison starts closed, each side on the first row: left {WhereIs(view.Left.Primary)}, right {WhereIs(view.Right.Primary)}");
            view.Show(null, keepState: false);
            Check(view.Tree is null && view.Rows.Count == 0 && view.Left.Primary is null && view.Right.Primary is null && view.TotalFiles == 0,
                "no tree: nothing shown, nothing selected.");
            return Task.CompletedTask;
        });

        await test("MainViewModel: shell state, path browsing and window commands run without a window", () =>
        {
            var dialogs = new StubDialogService { FilePick = "/tmp/picked.txt", FolderPick = "/tmp/picked-dir" };
            var windows = new StubWindowService();
            using var vm = new MainViewModel(new FolderViewModel(), new TabsViewModel(), new TextViewModel(), new StatusBarViewModel(), new LanguageViewModel(), new SessionsViewModel(), dialogs, new ImmediateDispatcher(), windows);

            Check(vm.IsFolderView && !vm.IsTextView, "starts on folder view");
            var changed = new List<string?>();
            vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
            vm.IsTextView = true;
            Check(vm.IsTextView && !vm.IsFolderView && changed.Contains(nameof(MainViewModel.IsFolderView)), "IsTextView notifies IsFolderView");

            vm.BrowseLeftFileCommand.Execute(null);
            vm.BrowseRightFolderCommand.Execute(null);
            Check(vm.LeftPath == "/tmp/picked.txt" && vm.RightPath == "/tmp/picked-dir", "browse commands update path properties via IDialogService");

            vm.NewWindowCommand.Execute(null);
            vm.OpenMergeToolCommand.Execute(null);
            Check(windows.MainWindows == 1 && windows.MergeTools == 1, "window commands delegate to IWindowService");

            var statusProps = new List<string?>();
            vm.Status.PropertyChanged += (_, e) => statusProps.Add(e.PropertyName);
            vm.Status.Text = "ready";
            vm.Status.EditStatus = "modified";
            Check(statusProps.Contains(nameof(StatusBarViewModel.Text)) && statusProps.Contains(nameof(StatusBarViewModel.EditStatus)), "StatusBarViewModel raises change notifications");

            // TabsViewModel tracks open sessions, active flag, pair lookup, and dirty title marker without WPF.
            var tabA = new TextSessionViewModel { LeftPath = "a.txt", RightPath = "b.txt", Title = "a.txt" };
            var tabB = new TextSessionViewModel { LeftPath = "", RightPath = "", IsBlank = true };
            vm.Tabs.Add(tabA); vm.Tabs.Add(tabB);
            vm.Tabs.Active = tabA;
            Check(tabA.IsActive && !tabB.IsActive && ReferenceEquals(vm.Tabs.FindByPair("A.TXT", "B.TXT"), tabA), "TabsViewModel tracks active tab and case-insensitive pair lookup");
            tabA.IsDirty = true;
            Check(tabA.DisplayTitle == "* a.txt", "dirty tab prefixes title with asterisk");
            vm.Tabs.Active = tabB;
            Check(!tabA.IsActive && tabB.IsActive, "switching active tab updates IsActive on both");
            vm.Tabs.Remove(tabB);
            Check(vm.Tabs.Active is null && vm.Tabs.Sessions.Count == 1, "removing the active tab clears Active");

            // TextViewModel zoom commands clamp to [10, 24] and surface flags follow Surface.
            for (int i = 0; i < 20; i++) vm.Text.ZoomInCommand.Execute(null);
            Check(vm.Text.CodeFontSize == 24, "ZoomIn clamps at 24");
            for (int i = 0; i < 30; i++) vm.Text.ZoomOutCommand.Execute(null);
            Check(vm.Text.CodeFontSize == 10, "ZoomOut clamps at 10");
            vm.Text.Surface = TextSurfaceMode.Hex;
            Check(vm.Text.IsHexVisible && !vm.Text.IsPictureVisible && !vm.Text.IsEmptyVisible, "Surface drives visibility flags");

            // MergeViewModel delegates file picking to IDialogService without WPF.
            var mergeVm = new MergeViewModel(dialogs);
            mergeVm.BrowseBaseCommand.Execute(null);
            mergeVm.BrowseLeftCommand.Execute(null);
            mergeVm.BrowseRightCommand.Execute(null);
            Check(mergeVm.BasePath == "/tmp/picked.txt" && mergeVm.LeftPath == "/tmp/picked.txt" && mergeVm.RightPath == "/tmp/picked.txt", "MergeViewModel browse commands use IDialogService");

            // SessionsViewModel manages named and recent sessions against SessionStore.
            var storePath = Path.Combine(temp, "presentation-sessions.json");
            var sessionsVm = new SessionsViewModel(storePath);
            sessionsVm.SaveNamed(new SavedSession("demo", "L", "R", "myers", false, false, false, true, DateTime.UtcNow));
            Check(sessionsVm.Named.Count == 1 && sessionsVm.Named[0].Name == "demo", "SessionsViewModel saves and reloads named sessions");
            sessionsVm.DeleteNamed("demo");
            Check(sessionsVm.Named.Count == 0, "SessionsViewModel deletes named sessions");
            return Task.CompletedTask;
        });

        await test("Lang: the packs load with the same keys, and a message the active pack lacks is shown in English without English having been applied first", () =>
        {
            // Lang looks for its packs next to the application, where the test suite has none: load the sources instead.
            string sourceDirectory = Path.Combine(DesktopGuardTests.RepoRoot(), "windows", "ModularDiff.Gui");
            foreach (string pack in Directory.EnumerateFiles(Path.Combine(sourceDirectory, "languages"), "lang-*.json").Order(StringComparer.Ordinal))
                Lang.Load(pack);
            Lang.ValidateKeyParity();
            string Text(string source) => Lang.Text(source);
            string Summary(object[] args) => Lang.Get("status_summary", args);
            string Key(string key) => Lang.Get(key);
            void Apply(string name) => Lang.Apply(name);
            string[] Names() => [.. Lang.Available];
            string[] Diagnostics() => [.. Lang.LoadDiagnostics];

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
                Lang.Load(pack);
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

    private static FolderTree Build(ComparisonResult result) => FolderTree.Build(result, CancellationToken.None);

    private sealed class StubDialogService : IDialogService
    {
        public string? FilePick { get; set; }
        public string? FolderPick { get; set; }
        public DialogAnswer Ask(string message, string title, DialogButtons buttons = DialogButtons.YesNoCancel, DialogIcon icon = DialogIcon.Warning) => DialogAnswer.Yes;
        public void Inform(string message, string title) { }
        public string? PickFile(string title) => FilePick;
        public string? PickFolder(string title) => FolderPick;
        public string? PickSaveFile(string title, string filter, string defaultExtension, string fileName) => FilePick;
        public string? Prompt(string title, string hint, string initial, string confirmKey) => initial;
    }

    private sealed class StubWindowService : IWindowService
    {
        public int MainWindows { get; private set; }
        public int MergeTools { get; private set; }
        public void OpenMainWindow() => MainWindows++;
        public void OpenMergeTool() => MergeTools++;
    }

    private sealed class ImmediateDispatcher : IUiDispatcher
    {
        public Task InvokeAsync(Action action) { action(); return Task.CompletedTask; }
        public void Post(Action action) => action();
        public IDisposable Every(TimeSpan interval, Action tick) => new Noop();
        private sealed class Noop : IDisposable { public void Dispose() { } }
    }
    private static FileComparison Entry(string path, FileStatus status, string? note = null) => new(path, status, [], Note: note);
    private static FileComparison Folder(string path, FileStatus status) => new(path, status, [], IsDirectory: true);
    private static ComparisonResult Result(string left, string right, params FileComparison[] files) => new(left, right, "directories", "myers", files, []);
    private static string Paths(IEnumerable<FolderNode> nodes) => string.Join("\n", nodes.Select(node => node.RelativePath));
    /// <summary>Row lists and node lists are compared as text, one path per line.</summary>
    private static string Seq(params string[] parts) => string.Join("\n", parts);
    private static string At(params string[] parts) => Path.Combine(parts);
    private static string WhereIs(FolderNode? node) => node?.RelativePath ?? "-";
    private static bool Same(FolderSelection picks, params string[] paths) => Paths(picks.Nodes) == Seq(paths);

    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
