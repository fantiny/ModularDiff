using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ModularDiff.Contracts;
using ModularDiff.Core;
using ModularDiff.Desktop;

/// <summary>目录页的树:目录是可折叠的节点(结果里没单列的中间目录从文件路径合成),默认折叠;与 WPF 的 FolderTree 同约定。
/// 此前 macOS 版是平铺的清单,两侧都有的目录不占行,深目录里的文件只能靠路径前缀分辨。</summary>
internal static class FolderTreeTests
{
    private static void Pump(Window window, int milliseconds = 150)
    {
        var end = DateTime.UtcNow.AddMilliseconds(milliseconds);
        while (DateTime.UtcNow < end) { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Thread.Sleep(10); }
    }

    private static MainWindow OpenFolder(string pluginsPath, string left, string right, Action<bool, string> check, string what)
    {
        var window = new MainWindow(["--plugins", pluginsPath, "--left", left, "--right", right, "--auto-compare"]);
        window.Show();
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!window.FolderCompareComplete && DateTime.UtcNow < deadline) Pump(window, 20);
        check(window.FolderCompareComplete, $"{what}: the folder compare did not finish (status: {window.StatusText})");
        Pump(window, 100);
        return window;
    }

    private static FileComparison Entry(string path, FileStatus status = FileStatus.Equal, bool directory = false, string? note = null) => new(path, status, [], IsDirectory: directory, Note: note);
    private static bool All(FileComparison entry) => true;
    private static string S => Path.DirectorySeparatorChar.ToString();
    private static string P(params string[] parts) => Path.Combine(parts);
    private static string Show(FileComparison row) => (row.IsDirectory ? "+" : "") + row.RelativePath;
    private static string Show(IReadOnlyList<FileComparison> rows) => string.Join("|", rows.Select(Show));
    private static bool Same(IReadOnlyList<FileComparison> a, IReadOnlyList<FileComparison> b) => a.Count == b.Count && a.Zip(b).All(pair =>
        pair.First.RelativePath == pair.Second.RelativePath && pair.First.Status == pair.Second.Status && pair.First.IsDirectory == pair.Second.IsDirectory && pair.First.Note == pair.Second.Note);

    /// <summary>The model on its own: what it promises, case by case, and then on random trees.</summary>
    private static void Model(Action<bool, string> check)
    {
        var sample = new List<FileComparison>
        {
            Entry("a.txt"), Entry(P("src", "b.cs"), FileStatus.Modified), Entry(P("src", "sub", "c.cs")), Entry(P("docs", "deep", "d.md"), FileStatus.LeftOnly), Entry(P("x", "y", "z.md"), FileStatus.RightOnly),
            Entry("ghost", directory: true), Entry("onlyL", FileStatus.LeftOnly, directory: true),
        };
        var tree = FolderTree.Build(sample);
        bool Never(string path) => false;
        bool Always(string path) => true;
        FileComparison Row(IReadOnlyList<FileComparison> rows, string path) => rows.Single(r => string.Equals(r.RelativePath, path, StringComparison.OrdinalIgnoreCase));

        check(tree.NodeCount == 13, $"13 nodes: 5 files and 8 directories, the ones in between included ({tree.NodeCount})");
        var collapsed = tree.Rows(All, Never);
        check(Show(collapsed) == $"+docs|+ghost|+onlyL|+src|+x|a.txt", $"collapsed: the root's directories by name, then its files ({Show(collapsed)})");
        check(Show(tree.Rows(All, path => path == "src")) == $"+docs|+ghost|+onlyL|+src|+{P("src", "sub")}|{P("src", "b.cs")}|+x|a.txt", "src opened: its directories first, then its files");
        var all = tree.Rows(All, Always);
        check(all.Count == 13 && Show(all) == $"+docs|+{P("docs", "deep")}|{P("docs", "deep", "d.md")}|+ghost|+onlyL|+src|+{P("src", "sub")}|{P("src", "sub", "c.cs")}|{P("src", "b.cs")}|+x|+{P("x", "y")}|{P("x", "y", "z.md")}|a.txt",
            $"everything opened, in tree order ({Show(all)})");
        check(tree.Directories().SequenceEqual([P("docs"), P("docs", "deep"), "ghost", "onlyL", "src", P("src", "sub"), "x", P("x", "y")]), $"the directories in tree order ({string.Join(",", tree.Directories())})");
        check(Row(all, "src").Status == FileStatus.Modified && Row(all, P("src", "sub")).Status == FileStatus.Equal && Row(all, "docs").Status == FileStatus.LeftOnly
            && Row(all, "x").Status == FileStatus.RightOnly && Row(all, "ghost").Status == FileStatus.Equal && Row(all, "onlyL").Status == FileStatus.LeftOnly,
            "a directory's status is rolled up from what it holds: modified, equal, left only, right only; an empty folder and a one-side-only one by their own entry");

        check(Show(tree.Rows(r => r.Status != FileStatus.Equal, Never)) == "+docs|+onlyL|+src|+x", "status filter 'differences', collapsed: the equal empty folder and the equal file are gone");
        check(Show(tree.Rows(r => r.Status == FileStatus.Equal, Never)) == "+ghost|+src|a.txt", "status filter 'equal', collapsed: src is shown although it is modified — it holds equal content");
        check(Show(tree.Rows(r => r.Status == FileStatus.Equal, path => path == "src")) == $"+ghost|+src|+{P("src", "sub")}|a.txt", "… opened: the equal content shows under it, the modified file does not");
        check(Show(tree.Rows(r => r.RelativePath.Contains("c.cs", StringComparison.OrdinalIgnoreCase), null, openEverything: true)) == $"+src|+{P("src", "sub")}|{P("src", "sub", "c.cs")}",
            "a name filter opens everything and shows the folders that lead to what matches");
        check(tree.Rows(All, Never).Count == 6, "a filtered run changes nothing about the tree");

        check(FolderTree.DepthOf("a.txt") == 0 && FolderTree.DepthOf(P("src", "b.cs")) == 1 && FolderTree.DepthOf(P("src", "sub", "c.cs")) == 2
            && FolderTree.DepthOf("src/sub/c.cs") == 2 && FolderTree.DepthOf("src\\sub\\c.cs") == 2 && FolderTree.DepthOf("") == 0, "the depth of a path, whichever separator");

        var mixed = FolderTree.Build([Entry("alpha"), Entry("Beta"), Entry(P("Zeta", "g.txt")), Entry(P("aDir", "f.txt")), Entry("bDir", FileStatus.Error, directory: true)]);
        var mixedRows = mixed.Rows(All, Never);
        check(Show(mixedRows) == "+aDir|+bDir|+Zeta|alpha|Beta", $"directories before files, names without regard to case ({Show(mixedRows)})");
        check(Row(mixedRows, "bDir").Status == FileStatus.Error && Row(mixedRows, "aDir").Status == FileStatus.Equal && Row(mixedRows, "Zeta").Status == FileStatus.Equal,
            "a folder's own error is its status; folders with equal content are equal");
        check(FolderTree.Build([]).Rows(All, Always).Count == 0, "nothing in, nothing shown");
        check(FolderTree.Build([Entry(""), Entry(S), Entry(P("src", "b.cs"))]).NodeCount == 2, $"an entry without a path is passed over; it is not a node named '' ({FolderTree.Build([Entry(""), Entry(S)]).NodeCount} nodes for '' and '{S}')");
        bool stopped = false;
        try { FolderTree.Build(sample, new CancellationToken(canceled: true)); }
        catch (OperationCanceledException) { stopped = true; }
        check(stopped, "a token that is already cancelled stops the build with OperationCanceledException");
        var waiting = FolderTree.Build([Entry(P("w", "p.txt"), FileStatus.Pending), Entry(P("w", "q.txt"), FileStatus.Error), Entry(P("v", "p.txt"), FileStatus.Pending)]);
        check(Row(waiting.Rows(All, Never), "w").Status == FileStatus.Error && Row(waiting.Rows(All, Never), "v").Status == FileStatus.Pending, "an error under a folder wins over pending; pending over equal");
        var listed = FolderTree.Build([Entry(P("mixed", "here.txt"), FileStatus.LeftOnly), Entry("mixed", FileStatus.Pending, directory: true, note: "扫描中")]);
        var listedRow = Row(listed.Rows(All, Never), "mixed");
        check(listedRow.Status == FileStatus.Modified && listedRow.IsDirectory && listedRow.Note == "扫描中", "a listed folder's row shows what it holds, not its entry's status; the entry's note stays");
        var scanning = FolderTree.Build([Entry(P("w", "p.txt"), FileStatus.Pending), Entry("w", FileStatus.Pending, directory: true)]);
        check(Row(scanning.Rows(All, Never), "w").Status == FileStatus.Pending, "a folder whose files are still being compared is pending");
        check(Row(FolderTree.Build([Entry("w", FileStatus.Pending, directory: true, note: "子目录扫描中…")]).Rows(All, Never), "w").Status == FileStatus.Pending,
            "a folder listed while nothing under it has arrived yet is pending — not equal");
        // 同一路径既作为文件、又作为目录出现在结果里(病态的输入):只有一个节点,是目录,显示的是目录那条;与条目的先后无关。
        // 状态看每一侧有东西没有(两条并起来):文件两侧都有,就是相同。
        foreach (var pair in new[] { new[] { Entry("both"), Entry("both", FileStatus.LeftOnly, directory: true, note: "单侧的目录") }, new[] { Entry("both", FileStatus.LeftOnly, directory: true, note: "单侧的目录"), Entry("both") } })
        {
            var conflict = FolderTree.Build(pair); var conflictRow = Row(conflict.Rows(All, Never), "both");
            check(conflict.NodeCount == 1 && conflictRow.IsDirectory && conflictRow.Note == "单侧的目录" && conflictRow.Status == FileStatus.Equal && conflict.Directories().SequenceEqual(["both"]),
                $"a path listed as a file and as a folder: one node, the folder wins whichever entry came first, its entry is the one shown ({Show(conflictRow)}, note '{conflictRow.Note}', status {conflictRow.Status})");
        }
        var oneSideFolderFirst = FolderTree.Build([Entry("d", FileStatus.LeftOnly, directory: true, note: "单侧的目录"), Entry(P("d", "x.txt"), FileStatus.LeftOnly)]);
        check(Row(oneSideFolderFirst.Rows(All, Never), "d").Status == FileStatus.LeftOnly && Row(oneSideFolderFirst.Rows(All, Never), "d").Note == "单侧的目录", "a folder on the left only, with a file under it: left only, its note kept");

        var first = tree.Rows(All, Never); var again = tree.Rows(All, Never);
        check(ReferenceEquals(Row(first, "src"), Row(again, "src")), "a synthesized folder row keeps its object from one run to the next (the list then has nothing to replace)");
        check(!ReferenceEquals(Row(first, "src"), Row(FolderTree.Build(sample).Rows(All, Never), "src")), "… and a new tree makes new ones (nothing is shared across compares)");
        check(ReferenceEquals(Row(listed.Rows(All, Never), "mixed"), Row(listed.Rows(All, Never), "mixed")), "… a folder the result lists keeps its object from one run to the next too");
        var changed = FolderTree.Build(sample.Concat([Entry(P("src", "e.cs"), FileStatus.Error)]).ToArray());
        check(Row(changed.Rows(All, Never), "src").Status == FileStatus.Error, "an error under src moves up to it");

        // ───────── 随机的树:不变量 ─────────
        var random = new Random(20261129);
        string[] names = ["a", "b", "c", "D", "e.txt", "f.md", "g", "h", "i.cs", "j"];
        List<string> RandomPath()
        {
            var parts = new List<string> { names[random.Next(names.Length)] + random.Next(1000) };
            while (random.Next(3) == 0) parts.Add(names[random.Next(names.Length)] + random.Next(1000));
            parts[^1] = parts[^1] + ".f";
            return parts;
        }
        bool Ancestor(string folder, string path) => path.StartsWith(folder + S, StringComparison.OrdinalIgnoreCase);
        List<string> FoldersAbove(string path)
        {
            var list = new List<string>();
            for (string? dir = Path.GetDirectoryName(path); !string.IsNullOrEmpty(dir); dir = Path.GetDirectoryName(dir)) list.Add(dir);
            return list;
        }
        int rounds = 0; string? failure = null;
        for (int round = 0; round < 3000 && failure is null; round++)
        {
            var entries = new List<FileComparison>();
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int count = random.Next(1, 25);
            for (int i = 0; i < count; i++)
            {
                var parts = RandomPath(); string path = P(parts.ToArray());
                if (!used.Add(path)) continue;
                entries.Add(Entry(path, (FileStatus)random.Next(0, 6)));
                if (random.Next(5) == 0 && parts.Count > 1)     // now and then a folder the result lists on its own
                {
                    string folder = P(parts.Take(parts.Count - 1).ToArray());
                    if (used.Add(folder)) entries.Add(Entry(folder, random.Next(2) == 0 ? FileStatus.LeftOnly : FileStatus.RightOnly, directory: true));
                }
            }
            var randomTree = FolderTree.Build(entries);
            var files = entries.Where(e => !e.IsDirectory).ToArray();
            var opened = randomTree.Rows(All, Always);
            void Require(bool ok, string what) { if (!ok) failure = $"round {round}: {what}"; }
            // 全开、不筛选:每个文件恰好一行;一个目录的子孙紧随其后;相邻两行深度至多差一层;没有重复行
            Require(opened.Count(e => !e.IsDirectory) == files.Length
                && opened.Where(e => !e.IsDirectory).Select(e => e.RelativePath).Order(StringComparer.OrdinalIgnoreCase).SequenceEqual(files.Select(f => f.RelativePath).Order(StringComparer.OrdinalIgnoreCase)), "opened up, every file is a row exactly once");
            for (int i = 0; i < opened.Count && failure is null; i++)
            {
                if (!opened[i].IsDirectory) continue;
                int j = i + 1;
                while (j < opened.Count && Ancestor(opened[i].RelativePath, opened[j].RelativePath)) j++;
                int depth = FolderTree.DepthOf(opened[i].RelativePath) + 1;
                Require(opened.Skip(i + 1).Take(j - i - 1).All(r => FolderTree.DepthOf(r.RelativePath) >= depth), "the rows after a folder are its descendants");
            }
            Require(opened.Select(r => FolderTree.DepthOf(r.RelativePath)).Zip(opened.Skip(1).Select(r => FolderTree.DepthOf(r.RelativePath))).All(pair => pair.Second <= pair.First + 1), "a row is at most one level deeper than the one before it");
            Require(opened.Select(r => r.RelativePath).Distinct(StringComparer.OrdinalIgnoreCase).Count() == opened.Count, "no row twice");
            var foldersShown = opened.Where(r => r.IsDirectory).Select(r => r.RelativePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            Require(files.SelectMany(f => FoldersAbove(f.RelativePath)).All(foldersShown.Contains), "every folder along the way to a file is a row");
            // 按状态筛选、全开:文件行当且仅当它过得去;目录行当且仅当它的汇总状态过得去、或者它通向一个过得去的行
            // (文件看自己的状态,目录看汇总出来的状态 —— 结果里单列的目录也不例外)。
            FileStatus wanted = (FileStatus)random.Next(0, 6);
            var filtered = randomTree.Rows(r => r.Status == wanted, Always);
            var passingPaths = files.Where(f => f.Status == wanted).Select(f => f.RelativePath)
                .Concat(randomTree.Directories().Where(d => Row(opened, d).Status == wanted)).ToArray();
            var abovePassing = passingPaths.SelectMany(FoldersAbove).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var expectedRows = passingPaths.Select(p => p.Replace('/', Path.DirectorySeparatorChar)).Concat(abovePassing).ToHashSet(StringComparer.OrdinalIgnoreCase);
            Require(filtered.Count(r => !r.IsDirectory) == files.Count(f => f.Status == wanted) && filtered.Where(r => !r.IsDirectory).All(r => r.Status == wanted), "a file is a row iff it passes");
            Require(filtered.Select(r => r.RelativePath).ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(expectedRows),
                $"the rows are exactly the nodes that pass and the folders above them (got {string.Join(", ", filtered.Select(Show))}; expected {string.Join(", ", expectedRows.Order())})");
            Require(filtered.Where(r => r.IsDirectory).All(r => r.Status == wanted || abovePassing.Contains(r.RelativePath)), "a folder is not a row unless it passes or leads to a passing row");
            // 到处折叠:文件行当且仅当它过得去、而且它上面的每一层目录都开着
            var openSet = randomTree.Directories().Where(d => random.Next(2) == 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var partly = randomTree.Rows(All, d => openSet.Contains(d));
            Require(partly.Where(r => !r.IsDirectory).Select(r => r.RelativePath).Order(StringComparer.OrdinalIgnoreCase).SequenceEqual(
                files.Where(f => FoldersAbove(f.RelativePath).All(openSet.Contains)).Select(f => f.RelativePath).Order(StringComparer.OrdinalIgnoreCase)), "collapsed here and there, a file shows iff every folder above it is open");
            // 没有筛选(passes 为 null)与"每一行都过得去"是同一个结果 —— 前者不必走遍折叠着的目录
            Require(Same(randomTree.Rows(null, d => openSet.Contains(d)), partly) && Same(randomTree.Rows(null, null, openEverything: true), opened)
                && Same(randomTree.Rows(null, Never), randomTree.Rows(All, Never)), "no filter (null) and everything-passes give the same rows");
            // 增量长出来的树 = 拿最终条目建出来的树:按随机次序一条条 Add,中间穿插 Update(等待中的解析成真正的状态;备注换了 —— 两侧有没有不变)
            var grown = FolderTree.Build([]);
            var latest = new Dictionary<string, FileComparison>(StringComparer.OrdinalIgnoreCase);
            FileComparison Resolve(FileComparison entry)
            {
                FileStatus status = entry.Status switch
                {
                    FileStatus.LeftOnly => FileStatus.LeftOnly,
                    FileStatus.RightOnly => FileStatus.RightOnly,
                    _ => random.Next(4) switch { 0 => FileStatus.Modified, 1 => FileStatus.Error, 2 => FileStatus.Pending, _ => FileStatus.Equal },
                };
                return random.Next(2) == 0 ? entry with { Status = status } : entry with { Status = status, Note = "resolved" };
            }
            foreach (var entry in entries.OrderBy(_ => random.Next()))
            {
                grown.Add(entry); latest[entry.RelativePath] = entry;
                if (random.Next(3) == 0) { var resolved = Resolve(entry); grown.Update(resolved); latest[entry.RelativePath] = resolved; }
            }
            for (int i = 0; i < 6; i++)
            {
                var pick = entries[random.Next(entries.Count)]; var resolved = Resolve(pick);
                grown.Update(resolved); latest[pick.RelativePath] = resolved;
            }
            var reference = FolderTree.Build(latest.Values.ToArray());
            Require(grown.NodeCount == reference.NodeCount, $"grown one entry at a time, the tree has the same number of nodes ({grown.NodeCount} vs {reference.NodeCount})");
            string Difference(IReadOnlyList<FileComparison> a, IReadOnlyList<FileComparison> b) => Same(a, b) ? "" : $"grown: {string.Join(", ", a.Select(Show))} | built: {string.Join(", ", b.Select(Show))}";
            Require(Same(grown.Rows(All, Always), reference.Rows(All, Always)), $"… and the same rows opened up ({Difference(grown.Rows(All, Always), reference.Rows(All, Always))})");
            Require(Same(grown.Rows(r => r.Status == wanted, d => openSet.Contains(d)), reference.Rows(r => r.Status == wanted, d => openSet.Contains(d))),
                $"… the same rows under the status filter, folded here and there ({Difference(grown.Rows(r => r.Status == wanted, d => openSet.Contains(d)), reference.Rows(r => r.Status == wanted, d => openSet.Contains(d)))})");
            Require(Same(grown.Rows(null, d => openSet.Contains(d)), grown.Rows(All, d => openSet.Contains(d))), "… and no filter means every row, for the grown tree too");
            Require(grown.Directories().SequenceEqual(reference.Directories()),
                $"… the same folders in the same order (grown {string.Join(", ", grown.Directories().Take(10))} | built {string.Join(", ", reference.Directories().Take(10))})");
            rounds++;
        }
        check(failure is null, failure ?? "(no failure)");
        check(rounds == 3000, $"the random rounds ran to the end ({rounds})");

        // ───────── 增量:逐条对照 ─────────
        var step = FolderTree.Build([]);
        step.Add(Entry(P("src", "b.cs"), FileStatus.Pending, note: "内容比较中…"));     // 扫描先给出等待中的占位
        check(Show(step.Rows(All, Always)) == $"+{P("src")}|{P("src", "b.cs")}" && Row(step.Rows(All, Always), "src").Status == FileStatus.Pending,
            $"a tree grows from nothing: the folder on the way is made, and it is pending while its file is ({Show(step.Rows(All, Always))})");
        step.Update(Entry(P("src", "b.cs"), FileStatus.Modified));
        check(Row(step.Rows(All, Always), "src").Status == FileStatus.Modified && Row(step.Rows(All, Always), P("src", "b.cs")).Note is null, "… and the folder follows when the placeholder resolves; the note is gone with it");
        var srcRow = Row(step.Rows(All, Always), "src");
        step.Add(Entry(P("src", "c.cs")));                                                // an equal file: the folder stays as it is
        check(ReferenceEquals(srcRow, Row(step.Rows(All, Always), "src")), "a folder whose status did not change keeps its row object (the list then has nothing to replace)");
        step.Add(Entry(P("src", "d.cs"), FileStatus.Error));
        check(!ReferenceEquals(srcRow, Row(step.Rows(All, Always), "src")) && Row(step.Rows(All, Always), "src").Status == FileStatus.Error,
            "… and gets a new one when its status changes, so the list replaces that row");
        step.Add(Entry("a.txt")); step.Add(Entry(P("docs", "deep", "d.md"), FileStatus.LeftOnly)); step.Add(Entry("x", FileStatus.RightOnly, directory: true));
        step.Update(Entry(P("src", "d.cs"), FileStatus.Equal));
        step.Update(Entry("later.txt"));                                                  // an update for a path not in yet: it is an add
        var stepAll = step.Rows(All, Always);
        var stepBuilt = FolderTree.Build([Entry(P("src", "b.cs"), FileStatus.Modified), Entry(P("src", "c.cs")), Entry(P("src", "d.cs"), FileStatus.Equal), Entry("a.txt"),
            Entry(P("docs", "deep", "d.md"), FileStatus.LeftOnly), Entry("x", FileStatus.RightOnly, directory: true), Entry("later.txt")]).Rows(All, Always);
        check(Same(stepAll, stepBuilt) && step.NodeCount == 10, $"grown one entry at a time, in any order, with updates between, is the tree built from the lot ({Show(stepAll)})");
        // 两侧有没有是并上去的、不会退回去(与 WPF 同):占位说两侧都有,解析却说只在左侧 —— 文件夹仍算两侧都有
        var sticky = FolderTree.Build([]); sticky.Add(Entry(P("k", "f.txt"), FileStatus.Pending)); sticky.Update(Entry(P("k", "f.txt"), FileStatus.LeftOnly));
        check(Row(sticky.Rows(All, Always), "k").Status == FileStatus.Modified, $"which side exists is only ever added to, as in WPF ({Row(sticky.Rows(All, Always), "k").Status})");
        // 同一路径又 Add 了一次:留着原来那条(窗口层也一样:迟到的占位绝不覆盖已解析的行)
        var twice = FolderTree.Build([]); twice.Add(Entry("dup", FileStatus.Modified, note: "第一条")); twice.Add(Entry("dup", FileStatus.Equal));
        check(Row(twice.Rows(All, Always), "dup").Status == FileStatus.Modified && Row(twice.Rows(All, Always), "dup").Note == "第一条", "an Add for a path that is already there leaves its entry: the first one stays");
        // 先当文件挂进去,后来同一个路径又成了目录:挪到目录那一段
        var moved = FolderTree.Build([]); moved.Add(Entry("z")); moved.Add(Entry("a.txt")); moved.Add(Entry("z", FileStatus.LeftOnly, directory: true, note: "后来才知道是目录"));
        check(Show(moved.Rows(All, Always)) == "+z|a.txt" && Row(moved.Rows(All, Always), "z").Note == "后来才知道是目录", $"a path that turns out to be a folder moves in among the folders ({Show(moved.Rows(All, Always))})");

        // ───────── 规模:三十万个文件一条条挂进长着的树(扫描期间每 120ms 一批,挂一条是微秒级的事);没有筛选时取行只碰看得见的 ─────────
        const int scaleFiles = 300_000;
        var many = new List<FileComparison>(scaleFiles); var seenMany = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (many.Count < scaleFiles)
        {
            string topFolder = names[random.Next(names.Length)] + random.Next(40);   // a few hundred folders at the top, the rest below
            string path = P([topFolder, .. RandomPath()]);
            if (seenMany.Add(path)) many.Add(Entry(path, (FileStatus)random.Next(0, 6)));
        }
        var scale = System.Diagnostics.Stopwatch.StartNew();
        var growing = FolderTree.Build([]);
        foreach (var entry in many) growing.Add(entry);
        long adding = scale.ElapsedMilliseconds;
        var manyBuilt = FolderTree.Build(many);
        long building = scale.ElapsedMilliseconds - adding;
        check(Same(growing.Rows(All, Always), manyBuilt.Rows(All, Always)) && growing.NodeCount == manyBuilt.NodeCount,
            $"three hundred thousand files added one by one give the tree built from the lot ({growing.NodeCount} nodes)");
        scale.Restart();
        var top = growing.Rows(null, Never);
        long topTime = scale.ElapsedMilliseconds;
        check(Same(top, manyBuilt.Rows(All, Never)) && top.Count < 1000, $"… and with everything folded and no filter, the rows are the root's own, found without walking the tree ({top.Count} rows)");
        check(adding < 2500 && topTime < 20, $"a tree grows in time for the scan's batches and its top comes at once: adding 300,000 entries {adding} ms (building {building} ms), the top rows {topTime} ms");
    }

    private static void Press(MainWindow window, Avalonia.Input.PhysicalKey key)
    {
        HeadlessWindowExtensions.KeyPressQwerty(window, key, Avalonia.Input.RawInputModifiers.None);
        HeadlessWindowExtensions.KeyReleaseQwerty(window, key, Avalonia.Input.RawInputModifiers.None);
        Pump(window, 150);
    }

    private static Button ById2(MainWindow window, string id) => window.GetVisualDescendants().OfType<Button>().Single(button => Avalonia.Automation.AutomationProperties.GetAutomationId(button) == id);

    private static Button ToggleFor(MainWindow window, FileComparison row) => window.FolderList.GetVisualDescendants().OfType<Button>()
        .Single(button => Avalonia.Automation.AutomationProperties.GetAutomationId(button) == "md_folder_expand_tip" && ReferenceEquals(button.DataContext, row));

    public static void Run(string pluginsPath, PluginCatalog plugins, Action<bool, string> check)
    {
        check(Dispatcher.UIThread.CheckAccess() && SynchronizationContext.Current is not null, "tree tests create windows: they need the UI thread and its synchronization context");
        Model(check);

        string root = Path.Combine(Path.GetTempPath(), "ModularDiff-tree-" + Guid.NewGuid().ToString("N"));
        string left = Path.Combine(root, "L"), right = Path.Combine(root, "R");
        void Put(string side, string relative, string text) { string path = Path.Combine(side, relative); Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, text); }
        Put(left, "readme.md", "same\n"); Put(right, "readme.md", "same\n");
        Put(left, "notes.md", "a\n"); Put(right, "notes.md", "b\n");
        Put(left, P("src", "a.cs"), "x\n"); Put(right, P("src", "a.cs"), "x\n");
        Put(left, P("src", "deep", "b.cs"), "y\n"); Put(right, P("src", "deep", "b.cs"), "y\n");
        Put(left, P("src", "c.txt"), "only here\n");                                   // a file on the left only
        Put(right, P("docs", "manual.md"), "right only\n");                             // a folder on the right only
        try
        {
            var tree = OpenFolder(pluginsPath, left, right, check, "tree");
            string[] Shown() => tree.FolderRows.Select(Show).ToArray();
            FileComparison Row(string path) => tree.FolderRows.Single(r => string.Equals(r.RelativePath, path, StringComparison.OrdinalIgnoreCase));
            void Click(Button button) { button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent)); Pump(tree, 120); }
            Button ById(string id) => tree.GetVisualDescendants().OfType<Button>().Single(button => Avalonia.Automation.AutomationProperties.GetAutomationId(button) == id);

            // ─--------- 默认折叠:根上的目录,然后根上的文件 ─---------
            check(Shown().SequenceEqual([$"+{P("docs")}", $"+{P("src")}", "notes.md", "readme.md"]), $"a fresh compare shows the top of the tree, folders closed: {string.Join(" | ", Shown())}");
            check(Row(P("docs")).Status == FileStatus.RightOnly && Row(P("src")).Status == FileStatus.Modified && Row("notes.md").Status == FileStatus.Modified && Row("readme.md").Status == FileStatus.Equal,
                "a folder's status is rolled up from what it holds: a folder on the right only, one with a left-only file inside");
            check(tree.FolderTotalFiles == 6 && tree.FolderVisibleCount == 4, $"6 files in all, 4 rows on the screen ({tree.FolderTotalFiles}, {tree.FolderVisibleCount})");
            check(tree.FolderCountText == Lang.Get("folder_visible_summary", 2, 6), $"the count names the files on the screen; folder rows are not files: '{tree.FolderCountText}'");
            check(tree.FolderRowDepth(Row(P("src"))) == 0 && FolderTree.DepthOf(P("src", "deep", "b.cs")) == 2, "the depth of a row: the root is 0, two levels down 2");


            // ─--------- 折叠钮:点一下展开,再点一下折叠;钮上的符号跟着变 ─---------
            var srcToggle = ToggleFor(tree, Row(P("src")));
            check(srcToggle.Content is "▸" && !tree.IsFolderExpanded(P("src")) && ToolTip.GetTip(srcToggle)?.ToString() == Lang.Get("md_folder_expand_tip"), $"a closed folder's button reads ▸ (shows '{srcToggle.Content}')");
            Click(srcToggle);
            check(tree.IsFolderExpanded(P("src")) && Shown().SequenceEqual([$"+{P("docs")}", $"+{P("src")}", $"+{P("src", "deep")}", P("src", "a.cs"), P("src", "c.txt"), "notes.md", "readme.md"]),
                $"opened: its folder first, then its files {string.Join(" | ", Shown())}");
            check(srcToggle.Content is "▾", $"the button of an open folder reads ▾ (shows '{srcToggle.Content}')");
            check(tree.FolderCountText == Lang.Get("folder_visible_summary", 4, 6), $"… and the count follows: 4 files on the screen now ('{tree.FolderCountText}')");
            Click(ToggleFor(tree, Row(P("src", "deep"))));
            check(Shown().Contains(P("src", "deep", "b.cs")) && tree.FolderRowDepth(Row(P("src", "deep", "b.cs"))) == 2, $"two levels down shows under the first {string.Join(" | ", Shown())}");
            Click(ToggleFor(tree, Row(P("src"))));
            check(!tree.IsFolderExpanded(P("src")) && Shown().SequenceEqual([$"+{P("docs")}", $"+{P("src")}", "notes.md", "readme.md"]) && srcToggle.Content is "▸",
                $"closed again: what was under it is gone from the list, folders inside stay open for next time {string.Join(" | ", Shown())}");
            Click(ToggleFor(tree, Row(P("src"))));
            check(tree.IsFolderExpanded(P("src", "deep")), "… and opening it again shows the inner folder as it was left, open");


            // ─--------- 缩进:文件行也缩,根上的文件不缩 ─---------
            double Gutter(FileComparison row)
            {
                tree.FolderList.ScrollIntoView(row); tree.UpdateLayout();
                var container = tree.FolderList.ContainerFromItem(row) as Control;
                return container?.GetVisualDescendants().OfType<Panel>().FirstOrDefault(panel => panel.Width > 0 && panel.Children.Count > 0)?.Width
                    ?? container?.GetVisualDescendants().OfType<Panel>().FirstOrDefault(panel => panel.Width > 0)?.Width ?? 0;
            }
            check(Gutter(Row(P("src", "deep", "b.cs"))) == 50 && Gutter(Row(P("src", "a.cs"))) == 34 && Gutter(Row("notes.md")) == 0, $"indentation by depth: 16 a level, plus 18 for a folder's button ({Gutter(Row(P("src", "deep", "b.cs")))} / {Gutter(Row(P("src", "a.cs")))} / {Gutter(Row("notes.md"))})");

            // ─--------- 名称筛选:树全开,通向匹配项的目录都显示;筛选撤了回到折叠 ─---------
            tree.CollapseAllFolders();
            tree.SetFolderFilter("*.cs", regexMode: false, statusFilter: 0); Pump(tree, 150);
            check(Shown().SequenceEqual([$"+{P("src")}", $"+{P("src", "deep")}", P("src", "deep", "b.cs"), P("src", "a.cs")]) && !tree.IsFolderExpanded(P("src")),
                $"a name filter opens everything and lists the folders that lead to the matches {string.Join(" | ", Shown())}");
            check(ToggleFor(tree, Row(P("src"))).Content is "▾", "their buttons read ▾ while the search is on");
            tree.SetFolderFilter("", regexMode: false, statusFilter: 0); Pump(tree, 150);
            check(Shown().SequenceEqual([$"+{P("docs")}", $"+{P("src")}", "notes.md", "readme.md"]) && ToggleFor(tree, Row(P("src"))).Content is "▸", "… and clearing it folds the tree back as it was");

            // ─--------- 全部展开 / 全部折叠 ─---------
            Click(ById("md_folder_expand_all_tip"));
            check(tree.FolderRows.Count == 9 && tree.FolderRows.Count(r => !r.IsDirectory) == 6 && tree.FolderRows.All(r => !r.IsDirectory || tree.IsFolderExpanded(r.RelativePath)),
                $"expand all: every file is a row, every folder open ({string.Join(" | ", Shown())})");
            Click(ById("md_folder_collapse_all_tip"));
            check(Shown().SequenceEqual([$"+{P("docs")}", $"+{P("src")}", "notes.md", "readme.md"]), $"collapse all: the top of the tree again {string.Join(" | ", Shown())}");

            // ─--------- 选中的目录行 = 它下面的全部文件 ─---------
            tree.FolderList.SelectedItems?.Add(Row(P("src")));
            check(tree.SyncTargetPaths().Order(StringComparer.OrdinalIgnoreCase).SequenceEqual([P("src", "a.cs"), P("src", "c.txt"), P("src", "deep", "b.cs")]),
                $"selecting a folder row — closed or not — means the files under it: {string.Join(", ", tree.SyncTargetPaths())}");
            tree.FolderList.SelectedItems?.Clear();

            // ─--------- 键盘(与 WPF 的目录页同):回车在目录行上展开 / 折叠,→ 展开,← 折叠;回车在文件行上打开这一对 ─---------
            // 焦点要落在那一行的容器上:列表本身不可聚焦(Focus() 返回 false),按键送到的是聚焦的元素
            void FocusRow(FileComparison row) { tree.UpdateLayout(); (tree.FolderList.ContainerFromItem(row) as Control)?.Focus(); Pump(tree, 60); }
            tree.FolderList.SelectedItems?.Add(Row(P("src"))); FocusRow(Row(P("src")));
            Press(tree, Avalonia.Input.PhysicalKey.Enter);
            check(tree.IsFolderExpanded(P("src")) && Shown().SequenceEqual([$"+{P("docs")}", $"+{P("src")}", $"+{P("src", "deep")}", P("src", "a.cs"), P("src", "c.txt"), "notes.md", "readme.md"]),
                $"Enter on a folder row opens it: {string.Join(" | ", Shown())}");
            check(tree.FolderList.SelectedItems?.Count == 1, $"… and the refresh that followed did not select the same row a second time ({tree.FolderList.SelectedItems?.Count} selected)");
            Press(tree, Avalonia.Input.PhysicalKey.Enter);
            check(!tree.IsFolderExpanded(P("src")) && Shown().SequenceEqual([$"+{P("docs")}", $"+{P("src")}", "notes.md", "readme.md"]), "… and closes it again");
            Press(tree, Avalonia.Input.PhysicalKey.ArrowRight);
            check(tree.IsFolderExpanded(P("src")), "→ opens the selected folder");
            Press(tree, Avalonia.Input.PhysicalKey.ArrowRight);
            check(tree.IsFolderExpanded(P("src")), "→ again leaves it open");
            Press(tree, Avalonia.Input.PhysicalKey.ArrowLeft);
            check(!tree.IsFolderExpanded(P("src")), "← closes it");
            tree.FolderList.SelectedItems?.Clear(); tree.FolderList.SelectedItems?.Add(Row("notes.md")); FocusRow(Row("notes.md"));
            Press(tree, Avalonia.Input.PhysicalKey.Enter);
            var openedBy = DateTime.UtcNow.AddSeconds(15);
            while (tree.SessionLeft is null && DateTime.UtcNow < openedBy) Pump(tree, 20);
            check(tree.SessionLeft == Path.Combine(left, "notes.md") && tree.SessionRight == Path.Combine(right, "notes.md"),
                $"Enter on a file row opens that pair ({tree.SessionLeft} ↔ {tree.SessionRight})");
            tree.FolderList.SelectedItems?.Clear();
            tree.GetVisualDescendants().OfType<TabControl>().Single().SelectedIndex = 2; Pump(tree, 150);   // 回到目录页,接着往下

            // ─--------- 新的一轮比较:树回到折叠(哪怕有目录留着展开;同一轮比较里,扫描期间展开的在最终结果里还开着) ─---------
            void Recompare(string leftPath, string rightPath, string what)
            {
                tree.SetPathBars(leftPath, rightPath); tree.CommitPathBars();
                check(!tree.FolderCompareComplete, $"{what}: the compare is under way");
                var until = DateTime.UtcNow.AddSeconds(15);
                while (!tree.FolderCompareComplete && DateTime.UtcNow < until) { Pump(tree, 20); }
                check(tree.FolderCompareComplete, $"{what}: it finished (status: {tree.StatusText})");
                Pump(tree, 100);
            }
            Click(ToggleFor(tree, Row(P("docs"))));
            check(Shown().SequenceEqual([$"+{P("docs")}", P("docs", "manual.md"), $"+{P("src")}", "notes.md", "readme.md"]) && tree.IsFolderExpanded(P("docs")),
                $"docs opened by hand just before: its one file shows under it {string.Join(" | ", Shown())}");
            Recompare(left, right, "the same pair again");
            check(Shown().SequenceEqual([$"+{P("docs")}", $"+{P("src")}", "notes.md", "readme.md"]) && !tree.IsFolderExpanded(P("docs")) && !tree.IsFolderExpanded(P("src")),
                $"a new compare starts with the tree folded, whatever was left open: {string.Join(" | ", Shown())}");
            Click(ToggleFor(tree, Row(P("docs"))));
            check(Shown().SequenceEqual([$"+{P("docs")}", P("docs", "manual.md"), $"+{P("src")}", "notes.md", "readme.md"]), $"… and it opens again afterwards {string.Join(" | ", Shown())}");

            // ─--------- 另一对目录:树按新的结果来(新目录出现),同样是折叠的 ─---------
            string right2 = Path.Combine(root, "R2");
            foreach (string file in Directory.EnumerateFiles(right, "*", SearchOption.AllDirectories))
            { string target = Path.Combine(right2, Path.GetRelativePath(right, file)); Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.Copy(file, target); }
            Put(right2, P("extra", "new.txt"), "new here\n");
            Click(ToggleFor(tree, Row(P("src"))));
            tree.FolderList.SelectedItems?.Add(Row("notes.md"));
            // 新的一轮比较一开始树就折叠,不等任何结果到达(小目录的比较比定时器一拍还快,根波增量会被最终结果作废)
            tree.SetPathBars(left, right2); tree.CommitPathBars();
            check(!tree.FolderCompareComplete && !tree.IsFolderExpanded(P("src"))
                && Shown().SequenceEqual([$"+{P("docs")}", $"+{P("src")}", "notes.md", "readme.md"]),
                $"the moment a new compare starts the tree is folded, before any result arrives: {string.Join(" | ", Shown())}");
            var until2 = DateTime.UtcNow.AddSeconds(15);
            while (!tree.FolderCompareComplete && DateTime.UtcNow < until2) { Pump(tree, 20); }
            check(tree.FolderCompareComplete, $"another pair: it finished (status: {tree.StatusText})");
            Pump(tree, 100);
            check(Shown().SequenceEqual([$"+{P("docs")}", $"+{P("extra")}", $"+{P("src")}", "notes.md", "readme.md"]) && !tree.IsFolderExpanded(P("src")) && Row(P("extra")).Status == FileStatus.RightOnly
                && tree.FolderTotalFiles == 7 && tree.FolderCountText == Lang.Get("folder_visible_summary", 2, 7),
                $"another pair: the tree is the new result's, folded: {string.Join(" | ", Shown())} ({tree.FolderCountText})");
            check(tree.FolderList.SelectedItems?.Count == 1 && (tree.FolderList.SelectedItems?[0] as FileComparison)?.RelativePath == "notes.md",
                $"a row that was selected before the final result is still selected after it, once ({tree.FolderList.SelectedItems?.Count} selected: {string.Join(", ", tree.FolderList.SelectedItems?.Cast<FileComparison>().Select(r => r.RelativePath) ?? [])})");
            tree.FolderList.SelectedItems?.Clear();
            Click(ToggleFor(tree, Row(P("extra"))));
            check(Shown().SequenceEqual([$"+{P("docs")}", $"+{P("extra")}", P("extra", "new.txt"), $"+{P("src")}", "notes.md", "readme.md"]), $"… and its folder opens like any other {string.Join(" | ", Shown())}");
            // ─--------- 语言:换语言时行模板重建,已经在屏幕上的折叠钮,提示跟着换。走真实的语言下拉框 —— 与用户同一条路 ─---------
            check(ToolTip.GetTip(ToggleFor(tree, Row(P("src"))))?.ToString() == "展开 / 折叠这个目录" && tree.FolderCountText == Lang.Get("folder_visible_summary", 3, 7),
                $"precondition, in Chinese: '{ToolTip.GetTip(ToggleFor(tree, Row(P("src"))))}' and '{tree.FolderCountText}'");
            var languageBox = tree.GetVisualDescendants().OfType<ComboBox>().Single(c => Avalonia.Automation.AutomationProperties.GetAutomationId(c) == "md_tip_lang");
            languageBox.SelectedItem = "English"; Pump(tree, 400);
            try
            {
                string? switched = ToolTip.GetTip(ToggleFor(tree, Row(P("src"))))?.ToString();
                check(switched == "Expand or collapse this folder" && tree.FolderCountText == Lang.Get("folder_visible_summary", 3, 7)
                    && Shown().SequenceEqual([$"+{P("docs")}", $"+{P("extra")}", P("extra", "new.txt"), $"+{P("src")}", "notes.md", "readme.md"]),
                    $"a language switch rebuilds the rows on the screen: the tip and the count are in English, the rows the same ('{switched}', '{tree.FolderCountText}'; {string.Join(" | ", Shown())})");
                var english = OpenFolder(pluginsPath, left, right, check, "tree in English");
                check(ToolTip.GetTip(ById2(english, "md_folder_expand_all_tip"))?.ToString() == Lang.Get("md_folder_expand_all_tip") && (Lang.Get("md_folder_expand_all_tip")).StartsWith("Expand all", StringComparison.Ordinal)
                    && ToolTip.GetTip(ById2(english, "md_folder_collapse_all_tip"))?.ToString() == Lang.Get("md_folder_collapse_all_tip") && ToolTip.GetTip(ToggleFor(english, english.FolderRows.First(r => r.IsDirectory)))?.ToString() == "Expand or collapse this folder",
                    $"the tips come from the pack ('{ToolTip.GetTip(ToggleFor(english, english.FolderRows.First(r => r.IsDirectory)))}')");
                english.Close();
            }
            finally { languageBox.SelectedItem = "中文"; Pump(tree, 400); Palette.SaveLanguage("中文"); Lang.Apply("中文"); tree.Close(); }
        }
        finally
        {
            try { Directory.Delete(root, true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Console.WriteLine("tree test files await process exit: " + root); }
        }
    }
}
