using System.IO;
using System.Text;
using ModularDiff.Contracts;
using ModularDiff.Core;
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
using Lang = ModularDiff.Presentation.Localization.Lang;

/// <summary>
/// The presentation layer's own logic without a window: what the view models decide and do — the
/// options a comparison runs with, the editing of a pair, the path bar's commit and what a typed
/// pair opens as, reports, sessions, the scope of a sync, the explorer settings, a merge — with
/// real files and the real plugins, and stubs for the dialogs, the windows and the shell.
/// </summary>
internal static class ViewModelTests
{
    public static async Task Run(PluginCatalog plugins, string temp, Func<string, Func<Task>, Task> test)
    {
        await test("CompareOptionsViewModel: myers and the first plugins are the defaults; a request carries the flags and the unimportant rules; an invalid rule fails with its reason", () =>
        {
            var options = new CompareOptionsViewModel(plugins);
            Check(options.Algorithm?.Id == "myers", "the default algorithm is myers");
            Check(options.Presentation is not null && options.Formatter is not null && options.Storage is not null && options.BufferFactory is not null
                && options.BufferComparison is not null && options.BlockMerge is not null, "the first of each plugin kind is selected");
            Check(options.Module is { Id: null }, "the module is chosen automatically by default");
            Check(options.Modules.Count == plugins.GetAll<IComparisonModule>().Count() + 1, "the module list offers automatic and every module");

            try { options.BuildRequest(" ", "x"); Check(false, "no paths must fail"); }
            catch (InvalidOperationException ex) { Check(ex.Message == Lang.Get("status_fill_paths"), "the reason for a missing path"); }

            options.IgnoreCase = true; options.UnimportantRules = "\\$Id.*\\$\n\n  \\d{4}-\\d{2}-\\d{2}  ";
            ComparisonRequest request = options.BuildRequest(" left ", "right");
            Check(request.EffectiveOptions.IgnoreCase && request.EffectiveOptions.UnimportantPatterns is [@"\$Id.*\$", @"\d{4}-\d{2}-\d{2}"],
                "the rules are one per line, trimmed, blank lines dropped: " + string.Join("|", request.EffectiveOptions.UnimportantPatterns ?? []));
            Check(request.LeftPath == Path.GetFullPath(" left ") && request.RightPath == Path.GetFullPath("right"), "paths are made absolute");
            options.UnimportantRules = "[";
            try { options.BuildRequest("l", "r"); Check(false, "an invalid rule must fail"); }
            catch (InvalidOperationException ex) { Check(ex.Message.Contains("["), "the reason names the rule: " + ex.Message); }
            options.UnimportantRules = "";
            Check(options.BuildRequest("l", "r").EffectiveOptions.EffectiveUnimportantPatterns.Count == 0 && options.UnimportantPatterns() is null, "no rules");

            options.IgnoreWhitespace = true; options.Recursive = false;
            SavedSession saved = options.ToSaved("work", "L", "R");
            Check(saved.Name == "work" && saved.Algorithm == "myers" && saved.IgnoreCase && saved.IgnoreWhitespace && !saved.Recursive, "a session is the options by value");
            var other = new CompareOptionsViewModel(plugins);
            other.ApplySaved(saved);
            Check(other.IgnoreCase && other.IgnoreWhitespace && !other.Recursive && other.Algorithm?.Id == "myers", "a saved session restores the options");
            return Task.CompletedTask;
        });

        await test("Editing through the view models: an edit shows the draft and is compared again, history is one step per edit, blocks merge both ways, files save, and the leave guard asks", async () =>
        {
            var g = new Graph(plugins);
            string left = Path.Combine(temp, "edit-left.txt"), right = Path.Combine(temp, "edit-right.txt");
            await File.WriteAllTextAsync(left, "same\nleft1\nsame2\nleft2\n");
            await File.WriteAllTextAsync(right, "same\nright1\nsame2\nright2\n");
            var session = new TextSessionViewModel(new ComparisonSession(plugins)) { LeftPath = left, RightPath = right, Request = g.Options.BuildRequest(left, right) };
            var comparison = await new ComparisonEngine(plugins).CompareAsync(session.Request!, "files");
            session.FileResult = comparison; session.TextFile = comparison.Files.Single();
            g.Text.Adopt(session);
            await g.Text.BuildPresentationAsync();
            await g.Text.AttachEditorsAsync(left, right, CancellationToken.None);
            Check(session.LeftBuffer is not null && session.RightBuffer is not null && session.Presentation is { Hunks.Count: 2 }, "two buffers, two difference blocks");
            g.Comparison.IsTextView = true; g.Comparison.RefreshEditState();
            Check(g.Editing.CanSaveAll && g.Editing.CanSaveLeft && g.Editing.CanSaveRight && !g.Editing.CanUndo && !g.Editing.CanMergeHunk, "a fresh pair can be saved; nothing to undo; no block at the cursor");
            string rightOriginal = session.RightBuffer!.Text;

            int advances = 0; g.Text.HunkAdvanceRequested += () => advances++;
            int draftShown = 0; g.Text.RowsSet += (_, _) => draftShown++;
            g.Text.SelectRow(-1);
            await g.Text.NavigateHunkAsync(1);
            Check(g.Text.CurrentHunk == 0 && g.Editing.CanMergeHunk, "the first block is at the cursor");
            await g.Editing.CopyLeftToRightCommand.ExecuteAsync(null);
            Check(advances == 1 && g.Text.CurrentHunk == 0 && session.Presentation is { Hunks.Count: 1 } && session.RightBuffer.Text.Contains("left1") && g.Text.ActiveSide == EditSide.Right,
                "a block copy goes to the other side and moves on to the next difference: the one block that remains is the one at the cursor");
            await g.Editing.UndoCommand.ExecuteAsync(null);
            Check(session.RightBuffer.Text == rightOriginal && !session.RightBuffer.IsDirty, "one undo takes the block copy back");

            await g.Editing.CopyAllRightCommand.ExecuteAsync(null);
            Check(session.RightBuffer!.Text == session.LeftBuffer!.Text && !session.RightBuffer.Text.Contains("right"), "copy all: every block to the right in one pass");

            g.Text.ApplyEdit(EditSide.Left, new TextEdit(0, 0, "// typed\n", "Typing"));
            Check(g.Text.IsDraft && session.LeftBuffer!.IsDirty && g.Text.ActiveSide == EditSide.Left, "the edit lands at once, the draft shows until the comparison catches up");
            await g.Text.EditTask;
            Check(!g.Text.IsDraft && session.LeftBuffer.Text.StartsWith("// typed") && session.Presentation is { Hunks.Count: 1 }, "compared again after the edit: the typed line is the one block left (the sides were equalized)");
            g.Comparison.OnTextStateChanged();
            Check(g.Editing.CanUndo && g.Status.EditStatus == Lang.Get("edit_status_dirty") && g.Editing.CanSaveLeft, "dirty: undo and save are offered, the status says so");
            Check(await g.Editing.SaveBuffersAsync([session.LeftBuffer, session.RightBuffer]) && !g.Text.HasDirtyBuffers, "both sides saved");
            Check(await File.ReadAllTextAsync(right) == session.RightBuffer.Text && await File.ReadAllTextAsync(left) == session.LeftBuffer.Text, "the files hold what the buffers hold");
            Check(g.Status.Text == Lang.Get("status_saved_count", 2), "the status counts the saves");
            g.Comparison.OnTextStateChanged();
            await g.Editing.UndoCommand.ExecuteAsync(null);
            Check(g.Text.HasDirtyBuffers, "undo past the saved checkpoint makes the file dirty again");
            await g.Editing.RedoCommand.ExecuteAsync(null);
            Check(!g.Text.HasDirtyBuffers, "redo returns to the checkpoint");

            g.Text.ApplyEdit(EditSide.Right, new TextEdit(0, 0, "x", "Typing"));
            await g.Text.EditTask;
            g.Dialogs.Answer = DialogAnswer.Cancel;
            Check(!await g.Comparison.CanLeaveEditsAsync(), "cancel keeps the edits: nothing is left");
            g.Dialogs.Answer = DialogAnswer.No;
            Check(await g.Comparison.CanLeaveEditsAsync() && g.Text.HasDirtyBuffers, "no: the edits are dropped on purpose");
            g.Dialogs.Answer = DialogAnswer.Yes;
            Check(await g.Comparison.CanLeaveEditsAsync() && !g.Text.HasDirtyBuffers, "yes: they are saved first");
            Check(g.Dialogs.Asked.Count == 3 && g.Dialogs.Asked[0] == Lang.Get("dlg_unsaved_text"), "the question is asked once per attempt, with the unsaved-edits text");

            string beforeReplace = session.LeftBuffer.Text;
            g.Text.FindQuery = "left1"; g.Text.ReplaceText = "LEFT1";
            g.Text.ActiveSide = EditSide.Left; g.Text.ReportSelection(EditSide.Left, 0, 0, [1], 0);
            int carets = 0; g.Text.CaretSet += _ => carets++;
            await g.Text.ReplaceAsync(all: true);
            Check(!session.LeftBuffer.Text.Contains("left1") && session.LeftBuffer.Text.Contains("LEFT1"), "replace all");
            await g.Editing.UndoCommand.ExecuteAsync(null);
            Check(session.LeftBuffer.Text.Replace("LEFT1", "left1") == beforeReplace && session.LeftBuffer.Text.Contains("left1"), "one undo takes replace-all back in one step");
            await g.Text.ReplaceAsync(all: false);
            Check(session.LeftBuffer.Text.Replace("LEFT1", "left1") == beforeReplace && session.LeftBuffer.Text.Contains("LEFT1") && carets >= 2,
                "replace next: one occurrence from the caret, the selection placed on it");
            await g.Editing.UndoCommand.ExecuteAsync(null);
            Check(session.LeftBuffer.Text.Replace("LEFT1", "left1") == beforeReplace, "one undo takes replace-next back in one step");

            g.Text.FindQuery = "same2"; g.Text.SelectRow(-1);
            int revealed = -1; g.Text.RowSelectionRequested += row => revealed = row;
            await g.Text.FindNextCommand.ExecuteAsync(null);
            Check(reachedRow(session.Presentation!, "same2") == revealed && g.Status.Text == Lang.Get("status_found_query", "same2"), "find moves to the row that holds the text");
            g.Text.FindQuery = "nothing-like-this";
            await g.Text.FindNextCommand.ExecuteAsync(null);
            Check(g.Status.Text == Lang.Get("status_not_found_query", "nothing-like-this"), "find says when nothing matches");
            Check(draftShown > 0, "the panes were asked to show rows");
        });

        await test("Comparison: a folder pair typed into the path bar streams into the folder view and is recorded as recent; a file pair typed over it opens as a tab and leaves the folder comparison; an invalid pair is reported at its box and the committed pair restored", async () =>
        {
            string directory = Path.Combine(temp, "compare-" + Guid.NewGuid().ToString("N"));
            string leftRoot = Path.Combine(directory, "L"), rightRoot = Path.Combine(directory, "R");
            Directory.CreateDirectory(leftRoot); Directory.CreateDirectory(rightRoot);
            string leftA = Path.Combine(leftRoot, "a.txt"), rightA = Path.Combine(rightRoot, "a.txt"), rightB = Path.Combine(rightRoot, "b.txt");
            await File.WriteAllTextAsync(leftA, "a\n"); await File.WriteAllTextAsync(rightA, "b\n"); await File.WriteAllTextAsync(rightB, "b\n");
            await File.WriteAllTextAsync(Path.Combine(leftRoot, "same.txt"), "s\n"); await File.WriteAllTextAsync(Path.Combine(rightRoot, "same.txt"), "s\n");

            var g = new Graph(plugins, Path.Combine(directory, "sessions.json"));
            g.Comparison.LeftPath = leftRoot; g.Comparison.RightPath = rightRoot;
            await g.Comparison.CommitPathBarCommand.ExecuteAsync(null);
            Check(g.Comparison.FolderResult is not null && g.Comparison.FolderResultFinal && g.Comparison.IsFolderView && g.Comparison.Tree is { All.Count: 3 },
                $"a folder pair is the root comparison, shown in the folder view (result={g.Comparison.FolderResult is not null}, final={g.Comparison.FolderResultFinal}, folderView={g.Comparison.IsFolderView}, nodes={g.Comparison.Tree?.All.Count}, status='{g.Status.Text}')");
            Check(g.Comparison.CanExport && g.Comparison.CanOpenSelected && !g.Comparison.CanNavigateFiles && g.Comparison.CommittedLeft == leftRoot && g.Comparison.LeftPath == leftRoot,
                $"the folder view's toolbar; the pair is the committed one (export={g.Comparison.CanExport}, open={g.Comparison.CanOpenSelected}, navigate={g.Comparison.CanNavigateFiles}, committed='{g.Comparison.CommittedLeft}' vs '{leftRoot}', box='{g.Comparison.LeftPath}')");
            Check(g.Status.Text == Lang.Get("status_summary", 3, 1, 2, 0), "the status counts the tree: " + g.Status.Text);
            Check(g.Sessions.Recent.Count == 2 && g.Sessions.Recent[1].Session?.Left == leftRoot, "a finished comparison is recorded as recent");

            g.Comparison.LeftPath = leftA; g.Comparison.RightPath = rightA;
            await g.Comparison.CommitPathBarCommand.ExecuteAsync(null);
            Check(g.Comparison.IsTextView && g.Comparison.Tabs.Active is { IsBlank: false } && g.Comparison.Tabs.Active.LeftPath == leftA && g.Comparison.Tabs.Active.TextFile is { Status: FileStatus.Modified } && g.Comparison.Tabs.Active.LeftBuffer is not null,
                "a file pair typed over a folder comparison opens as a text tab, editable");
            Check(g.Comparison.FolderResult is not null && g.Comparison.Tree is { All.Count: 3 } && g.Comparison.CanNavigateFiles && !g.Comparison.CanOpenSelected && g.Comparison.CommittedLeft == leftA,
                "the folder comparison stays; the text view's toolbar; the tab's pair is the committed one");

            var errors = new List<(bool AtRight, string Reason)>();
            g.Comparison.PathErrorReported += (atRight, reason) => errors.Add((atRight, reason));
            g.Comparison.LeftPath = Path.Combine(directory, "__no_such_file__");
            await g.Comparison.CommitPathBarCommand.ExecuteAsync(null);
            Check(errors.Count == 1 && !errors[0].AtRight && errors[0].Reason.Length > 0, "an invalid left path is reported at the left box: " + string.Join(";", errors.Select(e => e.Reason)));
            Check(g.Comparison.LeftPath == leftA && g.Comparison.RightPath == rightA && ReferenceEquals(g.Comparison.Tabs.Active, g.Comparison.Tabs.Sessions[0]), "the committed pair is back in the boxes, the tab is as it was");

            g.Comparison.LeftPath = leftRoot; g.Comparison.RightPath = rightRoot;
            await g.Comparison.CommitPathBarCommand.ExecuteAsync(null);
            Check(g.Comparison.IsFolderView && g.Comparison.Tabs.Active is null && g.Comparison.Tabs.Sessions.Count == 1 && g.Comparison.LeftPath == leftRoot,
                "two folders again: the folder view, no active tab, the tab still listed");

            g.Comparison.DropFilesCommand.Execute(new FileDrop([rightB, leftA], true));
            Check(g.Comparison.LeftPath == rightB && g.Comparison.RightPath == leftA, "two dropped files fill both boxes");
            g.Comparison.DropFilesCommand.Execute(new FileDrop([leftA], false));
            Check(g.Comparison.RightPath == leftA && g.Comparison.LeftPath == rightB, "one dropped file fills the half it was dropped on");

            g.Comparison.SwapCommand.Execute(null);
            await g.Comparison.SwapCommand.ExecutionTask!;
            Check(g.Comparison.IsTextView && g.Comparison.LeftPath == leftA && g.Comparison.RightPath == rightB && g.Comparison.Tabs.Active is { } swapped && swapped.LeftPath == leftA && !ReferenceEquals(swapped, g.Comparison.Tabs.Sessions[0]),
                "a swap goes through the same commit: two files become another text tab");
        });

        await test("Comparison: a report is written by the chosen formatter, and never inside what it reports on", async () =>
        {
            string directory = Path.Combine(temp, "report-" + Guid.NewGuid().ToString("N"));
            string leftRoot = Path.Combine(directory, "L"), rightRoot = Path.Combine(directory, "R");
            Directory.CreateDirectory(leftRoot); Directory.CreateDirectory(rightRoot);
            await File.WriteAllTextAsync(Path.Combine(leftRoot, "a.txt"), "a\n"); await File.WriteAllTextAsync(Path.Combine(rightRoot, "a.txt"), "b\n");
            var g = new Graph(plugins, Path.Combine(directory, "sessions.json"));
            g.Comparison.LeftPath = leftRoot; g.Comparison.RightPath = rightRoot;
            await g.Comparison.CommitPathBarCommand.ExecuteAsync(null);
            string report = Path.Combine(directory, "report" + g.Options.Formatter!.FileExtension);
            g.Dialogs.SaveFile = report;
            await g.Comparison.ExportCommand.ExecuteAsync(null);
            Check(File.Exists(report) && new FileInfo(report).Length > 0 && g.Status.Text == Lang.Get("status_export_saved", report), "the report is written where the user asked");
            string inside = Path.Combine(leftRoot, "inside" + g.Options.Formatter.FileExtension);
            g.Dialogs.SaveFile = inside;
            await g.Comparison.ExportCommand.ExecuteAsync(null);
            Check(!File.Exists(inside) && g.Status.Text.Contains(Lang.Get("err_export_outside")), "a report inside a compared folder is refused: " + g.Status.Text);
            g.Dialogs.SaveFile = null;
            string before = g.Status.Text;
            await g.Comparison.ExportTextReportAsync("patch", "binary-patch.txt");
            Check(g.Status.Text == before, "a cancelled save changes nothing");
            g.Dialogs.SaveFile = report = Path.Combine(directory, "patch.txt");
            await g.Comparison.ExportTextReportAsync("patch", "binary-patch.txt");
            Check(await File.ReadAllTextAsync(report) == "patch", "the hex pane's report is written as given");
        });

        await test("Sessions: each list starts with its caption; choosing a session asks for it; reloading the lists keeps the choice without asking again", () =>
        {
            string store = Path.Combine(temp, "sessions-" + Guid.NewGuid().ToString("N") + ".json");
            var sessions = new SessionsViewModel(store);
            sessions.Reload();
            Check(sessions.Named.Count == 1 && sessions.Named[0].IsCaption && sessions.Recent.Count == 1 && sessions.Recent[0].IsCaption && sessions.SelectedNamed == sessions.Named[0],
                "nothing saved: the caption stands in, and it is what the box shows");
            int asked = 0; SavedSession? chosen = null;
            sessions.ApplyRequested += session => { asked++; chosen = session; };
            sessions.Save(new SavedSession("work", "L", "R", "myers", true, false, false, true, DateTime.Now));
            sessions.Save(new SavedSession("home", "H1", "H2", null, false, false, false, true, DateTime.Now));
            Check(sessions.Named.Count == 3 && sessions.Named.Skip(1).Select(entry => entry.Label).Order().SequenceEqual(["home", "work"]),
                $"two saved sessions behind the caption, the latest first: {string.Join(" | ", sessions.Named.Select(entry => entry.Label))}; exists={File.Exists(store)}");
            Check(asked == 0, "saving selects the saved entry without applying it");
            sessions.SelectedNamed = sessions.Named.First(entry => entry.Label == "work");
            Check(asked == 1 && chosen?.Name == "work", "choosing a session asks for it");
            sessions.RecordRecent(new ComparisonRequest("X", "Y", "myers", new(true, false, false, false)));
            Check(sessions.SelectedNamed?.Label == "work" && asked == 1, "a reload keeps the chosen session selected and does not apply it again");
            Check(sessions.Recent.Count == 2 && sessions.Recent[1].Session is { Left: "X", IgnoreCase: true, Recursive: false }, "the recent list records the comparison with its options");
            Check(sessions.TryGetNamedToDelete(out SavedSession toDelete, out _) && toDelete.Name == "work", "the session to delete is the chosen one");
            sessions.Delete("work");
            Check(sessions.Named.Count == 2 && sessions.Named[0].IsCaption && !sessions.TryGetNamedToDelete(out _, out string reason) && reason == Lang.Get("status_session_pick_delete"),
                "deleted: the caption is what remains selected, and deleting again says to pick one");
            return Task.CompletedTask;
        });

        await test("Sync: the scope of a sync is both sides' picks together, or the whole result under the filter", async () =>
        {
            var g = await FolderGraphAsync(plugins, temp);
            FolderNode a = g.Comparison.Tree!["a.txt"], b = g.Comparison.Tree!["b.txt"], same = g.Comparison.Tree!["same.txt"];
            g.Folder.Left.Select(a); g.Folder.Right.Select(b);
            Check(g.Sync.SyncPaths(batch: false).SequenceEqual(["a.txt", "b.txt"]), "the picks of both sides, once each: " + string.Join(",", g.Sync.SyncPaths(false)));
            g.Folder.Right.Clear();
            Check(g.Sync.SyncPaths(false).SequenceEqual(["a.txt"]), "one side's pick alone is a scope too");
            g.Folder.Right.Select(same);
            var all = g.Sync.SyncPaths(batch: true);
            Check(all.Count == 3 && all.Contains("same.txt"), "batch: every compared file, whatever the tree shows: " + string.Join(",", all));
            g.Folder.Query = "b.txt";
            Check(g.Folder.VisibleFiles == 1 && g.Sync.SyncPaths(true).SequenceEqual(["b.txt"]), "batch under the name filter");
            g.Folder.Query = ""; g.Folder.StatusFilter = 2;
            Check(g.Sync.SyncPaths(true).SequenceEqual(["same.txt"]), $"batch under the status filter: {string.Join(",", g.Sync.SyncPaths(true))} rows={g.Folder.Rows.Count} status={g.Folder.StatusFilter}");
            g.Folder.StatusFilter = 0;
            Check(g.Sync.HistoryRootOverride is null && g.Sync.SafetyContext.StoreRoot.EndsWith("ModularDiff" + Path.DirectorySeparatorChar + "SyncHistory", StringComparison.Ordinal)
                && ReferenceEquals(g.Sync.SafetyContext.Backup, g.Options.SyncBackup), "the safety context names where the history lives and which plugins keep it");
            g.Folder.Left.Select(a); g.Folder.Right.Select(same);
            await g.Sync.FolderSyncCommand.ExecuteAsync("selected-right");
            Check(g.Windows.Previews == 1 && g.Windows.LastScope == Lang.Get("sync_scope_selected") && g.Windows.LastPlan!.Items.Count == 2
                && !g.Comparison.IsBusy && g.Comparison.CanCompare && !g.Comparison.Editing.IsSyncActive,
                $"the plan of the picks' scope goes to the preview dialog; the window is released afterwards (previews={g.Windows.Previews}, scope='{g.Windows.LastScope}' vs '{Lang.Get("sync_scope_selected")}', items={g.Windows.LastPlan?.Items.Count}, busy={g.Comparison.IsBusy}, canCompare={g.Comparison.CanCompare}, held={g.Comparison.Editing.IsSyncActive}, status='{g.Status.Text}')");
            g.Folder.Query = ""; g.Folder.StatusFilter = 0;
            g.Folder.Left.Select(a); g.Folder.Right.Select(same);
            await g.Sync.FolderSyncCommand.ExecuteAsync("batch-both");
            Check(g.Windows.Previews == 2 && g.Windows.LastScope == Lang.Get("sync_scope_batch") && g.Windows.LastPlan!.Items.Count == 3, "a batch sync plans every compared file");
            await g.Sync.SyncHistoryCommand.ExecuteAsync(null);
            Check(g.Windows.Histories == 1 && !g.Comparison.Editing.IsSyncActive, "the history window is shown and the window released");
        });

        await test("Sync preview and history, as view models: the plan's files are listed with their actions and the user's choices, the sync runs with backups and a journal entry, and the history puts the files back", async () =>
        {
            string directory = Path.Combine(temp, "sync-" + Guid.NewGuid().ToString("N"));
            string leftRoot = Path.Combine(directory, "L"), rightRoot = Path.Combine(directory, "R");
            Directory.CreateDirectory(leftRoot); Directory.CreateDirectory(rightRoot);
            await File.WriteAllTextAsync(Path.Combine(leftRoot, "a.txt"), "a\n"); await File.WriteAllTextAsync(Path.Combine(rightRoot, "a.txt"), "b\n");
            await File.WriteAllTextAsync(Path.Combine(leftRoot, "only-left.txt"), "new\n");
            await File.WriteAllTextAsync(Path.Combine(leftRoot, "same.txt"), "s\n"); await File.WriteAllTextAsync(Path.Combine(rightRoot, "same.txt"), "s\n");
            var g = new Graph(plugins, Path.Combine(directory, "sessions.json"));
            g.Comparison.LeftPath = leftRoot; g.Comparison.RightPath = rightRoot;
            await g.Comparison.CommitPathBarCommand.ExecuteAsync(null);
            string store = Path.Combine(directory, "history");
            g.Sync.HistoryRootOverride = store;
            SyncSafetyContext safety = g.Sync.SafetyContext;
            Check(safety.StoreRoot == store, "the history lives where the window was told to keep it");
            SyncPlan plan = await g.Options.SyncPlanner!.PlanAsync(leftRoot, rightRoot, g.Sync.SyncPaths(true), SyncMode.LeftToRight, null, CancellationToken.None);
            var preview = new SyncPreviewViewModel(plan, g.Options.SyncPreview!, g.Options.SyncExecutor!, "the scope", safety);
            Check(preview.Rows.Count == 3 && preview.CanExecute && preview.Roots == Lang.Get("sync_roots", leftRoot, rightRoot) && preview.ScopeLine == "the scope",
                "a row per file of the plan, the roots, the scope; something to run");
            SyncPreviewRowViewModel overwrite = preview.Rows.Single(row => row.RelativePath == "a.txt");
            SyncPreviewRowViewModel added = preview.Rows.Single(row => row.RelativePath == "only-left.txt");
            SyncPreviewRowViewModel same = preview.Rows.Single(row => row.RelativePath == "same.txt");
            Check(overwrite.Action == SyncAction.LeftToRight && added.Action == SyncAction.LeftToRight && same.Action == SyncAction.Skip && !same.IsChosen, "a copy to the right for what differs or is missing, nothing for what is the same");
            Check(overwrite.Choices.Any(choice => choice.Action == SyncAction.Skip && choice.Label == Lang.Get("sync_choice_skip")), "the choices carry their captions in the interface language");
            int summaries = 0; preview.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(SyncPreviewViewModel.Summary)) summaries++; };
            overwrite.Action = SyncAction.Skip;
            Check(!overwrite.IsChosen && summaries > 0 && preview.Summary == Lang.Get("sync_summary", 3, 1, 0, 2), $"a choice is counted at once: {preview.Summary}");
            SyncAction before = same.Action;
            same.Action = SyncAction.LeftToRight;
            Check(same.Action == before, "an action the row does not offer is not taken");
            overwrite.Action = SyncAction.LeftToRight;
            double progress = -1; preview.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(SyncPreviewViewModel.Progress)) progress = preview.Progress; };
            await preview.RunAsync();
            Check(preview.Result is { Entries.Count: 3 } result && result.Entries.Count(entry => entry.Outcome == SyncOutcome.Copied) == 2
                && result.Entries.Count(entry => entry.Outcome == SyncOutcome.Skipped) == 1, "copied the two, skipped the one");
            Check(await File.ReadAllTextAsync(Path.Combine(rightRoot, "a.txt")) == "a\n" && await File.ReadAllTextAsync(Path.Combine(rightRoot, "only-left.txt")) == "new\n", "the files are on the right now");
            Check(!preview.IsRunning && !preview.CanExecute && !preview.CanStop && preview.Rows.All(row => !row.CanChoose) && progress >= 1, "after the run nothing is to choose or run");
            Check(preview.Summary == Lang.Get("sync_result_summary", 2, 0, 1, 0) && preview.ScopeLine == Lang.Get("sync_journal_ready", preview.Result!.OperationId ?? ""),
                $"the summary counts the outcome, the scope line names the journal entry: {preview.Summary}");
            await preview.RunAsync();
            Check(preview.Result!.Entries.Count == 3, "a preview runs once");

            var history = new SyncHistoryViewModel(safety, g.Options.SyncRecovery!);
            await history.ReloadAsync();
            Check(history.Operations.Count == 1 && history.SelectedOperation == history.Operations[0] && history.Status == Lang.Get("sync_hist_count", 1)
                && history.Operations[0].Count == 3 && history.Operations[0].State == Lang.Get("sync_op_completed"), "the journal lists the sync that ran");
            await history.PreviewSelectedAsync();
            Check(history.Entries.Count == 3 && history.Entries.Count(row => row.CanRestore) == 2 && history.CanRestore
                && history.Summary == Lang.Get("sync_hist_preview_summary", 3, 2, 1), "what the sync changed can be put back: " + history.Summary);
            foreach (RecoveryRowViewModel row in history.Entries) row.Selected = false;
            Check(!history.CanRestore, "with nothing ticked there is nothing to restore");
            foreach (RecoveryRowViewModel row in history.Entries.Where(row => row.CanRestore)) row.Selected = true;
            await history.RestoreSelectedAsync();
            Check(history.RecoveryAttempted && !history.IsRunning && !history.CanStop && history.ControlsEnabled, "the restore ran and the history is idle again");
            Check(await File.ReadAllTextAsync(Path.Combine(rightRoot, "a.txt")) == "b\n" && !File.Exists(Path.Combine(rightRoot, "only-left.txt")),
                "the overwritten file is back as it was, the added one is gone");
            Check(history.Status.StartsWith(Lang.Get("sync_hist_restored", 2, 0, 0), StringComparison.Ordinal), "the outcome is said: " + history.Status);
            Check(history.Operations.Count == 1 && history.SelectedOperation == history.Operations[0], "the list was read again, the operation still selected");
        });

        await test("Explorer settings: what the shell reports is worded from the language pack; the actions' outcomes are kept as keys and reworded with it", () =>
        {
            var shell = new FakeShell { Registration = new ExplorerRegistration(Any: true, Current: false), ClassicConfigured = false };
            var status = new StatusBarViewModel();
            var explorer = new ExplorerSettingsViewModel(shell, status);
            explorer.Refresh();
            Check(explorer.MenuStatus == Lang.Get("explorer_reg_other") && explorer.IsRegistered && explorer.CanUnregister && explorer.RegisterCaption == Lang.Get("explorer_reregister"),
                "registered, another build: re-register is offered");
            Check(explorer.ClassicStatus == Lang.Get("explorer_classic_off") && explorer.CanEnableClassic && !explorer.CanEnableModern, "Windows 11 with the modern menu: the classic one can be enabled");
            explorer.EnableClassicMenuCommand.Execute(null);
            Check(shell.ClassicConfigured && explorer.Feedback == Lang.Get("explorer_classic_set") && status.Text == explorer.Feedback && !explorer.CanEnableClassic && explorer.CanEnableModern,
                "enabling the classic menu: the shell is told, the outcome is reported, the offers follow");
            shell.Registration = new ExplorerRegistration(Any: false, Current: false);
            explorer.UnregisterCommand.Execute(null);
            Check(!explorer.IsRegistered && !explorer.CanUnregister && explorer.RegisterCaption == Lang.Get("register_menu"), "unregistered: register is offered again");
            shell.FailNext = new InvalidOperationException("denied");
            explorer.RegisterCommand.Execute(null);
            Check(explorer.Feedback.Contains("denied") && explorer.Feedback.StartsWith(Lang.Get("status_settings_failed", "").TrimEnd()), "a failure is reported with its reason: " + explorer.Feedback);
            shell.SupportsClassicMenu = false;
            explorer.Refresh();
            Check(explorer.ClassicStatus == Lang.Get("explorer_win11_only") && !explorer.CanEnableClassic && !explorer.CanEnableModern, "before Windows 11 there is no menu style to choose");
            return Task.CompletedTask;
        });

        await test("Merge: three files merge, the conflicts of the result are listed, a side is taken, the result is written", async () =>
        {
            string directory = Path.Combine(temp, "merge-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            string basePath = Path.Combine(directory, "base.txt"), leftPath = Path.Combine(directory, "left.txt"), rightPath = Path.Combine(directory, "right.txt"), output = Path.Combine(directory, "merged.txt");
            await File.WriteAllTextAsync(basePath, "common\nkeep\n"); await File.WriteAllTextAsync(leftPath, "common\nmine\n"); await File.WriteAllTextAsync(rightPath, "common\ntheirs\n");
            var dialogs = new StubDialogs();
            var merge = new MergeViewModel(plugins, dialogs);
            merge.BrowseBaseCommand.Execute(null);
            Check(merge.BasePath == "" && !merge.EverMerged && merge.StatusText == Lang.Get("merge_hint") && !merge.CanSave, "nothing merged yet: a hint, nothing to save");
            merge.BasePath = basePath; merge.LeftPath = leftPath; merge.RightPath = rightPath;
            await merge.MergeCommand.ExecuteAsync(null);
            Check(merge.EverMerged && merge.Conflicts.Count == 1 && merge.CurrentConflict == 0 && merge.CanTakeSide && merge.CanSave, "one conflict, the navigation on it");
            Check(merge.StatusText == Lang.Get("merge_conflicts_status", 1) && merge.ConflictLabel == Lang.Get("merge_conflict_index", 1, 1), "the status counts the conflicts");
            int renders = 0; merge.ResultChanged += () => renders++;
            Check(merge.TakeSide(left: true) && merge.Conflicts.Count == 0 && !merge.CanTakeSide && renders == 1, "taking the left side resolves it");
            Check(merge.Lines.SequenceEqual(["common", "mine"]) && merge.StatusText == Lang.Get("merge_all_resolved") && merge.ConflictLabel == Lang.Get("merge_no_conflicts"),
                "the result is the left side: " + string.Join("|", merge.Lines) + " text=" + merge.ResultText.Replace("\n", "|").Replace("\r", "r"));
            await merge.WriteResultToAsync(output);
            Check((await File.ReadAllTextAsync(output)).Replace("\r\n", "\n") == "common\nmine\n", "the result is written with the system's line endings");
            merge.Edit(["<<<<<<< left", "a", "=======", "b", ">>>>>>> right"]);
            Check(merge.Conflicts.Count == 1 && merge.Conflicts[0] == new ConflictRange(0, 2, 4) && merge.CanTakeSide, "an edit of the result is read again");
            await merge.MergeCommand.ExecuteAsync(null);
            Check(merge.TakeSide(left: false) && merge.Lines.SequenceEqual(["common", "theirs"]) && merge.CurrentConflict == -1, "merge again, take the right side");
            dialogs.SaveFile = output;
            await merge.SaveCommand.ExecuteAsync(null);
            Check(merge.StatusText == Lang.Get("merge_saved", output), "saved where the user asked");
            Check(!merge.TakeSide(left: true), "nothing to take when there is no conflict");
            merge.BasePath = Path.Combine(directory, "__missing__.txt");
            await merge.MergeCommand.ExecuteAsync(null);
            Check(merge.StatusText == Lang.Get("merge_need_three_files"), "three files are needed");
        });

        await test("Theme and main: the theme toggle says which is on; the parts of the window meet in the main view model — the folder view's open opens a tab, a saved session is applied", async () =>
        {
            var status = new StatusBarViewModel();
            var theme = new ThemeViewModel(status, false);
            theme.ToggleCommand.Execute(null);
            Check(theme.IsDark && theme.Icon == "\uE708" && status.Text == Lang.Get("status_dark_on"), "the toggle flips the theme and says so");
            theme.ToggleCommand.Execute(null);
            Check(!theme.IsDark && status.Text == Lang.Get("status_dark_off"), "and back");

            var g = await FolderGraphAsync(plugins, temp);
            Check(g.Comparison.IsFolderView && g.Status.PluginSummary == Lang.Get("plugins_loaded", plugins.GetAll<IPlugin>().Count), "the window starts on the folder view, the plugin count is shown");
            g.Folder.Left.Select(g.Comparison.Tree!["a.txt"]); g.Folder.Right.Select(g.Comparison.Tree!["a.txt"]);
            g.Folder.RequestOpenCommand.Execute(null);
            await UntilAsync(() => g.Comparison.Tabs.Active is not null);
            Check(g.Comparison.IsTextView && g.Comparison.Tabs.Active!.LeftPath == Path.Combine(g.Comparison.FolderResult!.LeftPath, "a.txt"), "what the folder view asks for is opened as a tab");
            g.Comparison.SwitchToFolderView();
            Check(g.Comparison.IsFolderView && g.Comparison.Tabs.Active is null, "the folder view again");

            g.Main.SaveSessionCommand.Execute(null);
            Check(g.Sessions.Named.Count == 2 && g.Sessions.SelectedNamed?.Label == "saved" && g.Status.Text == Lang.Get("status_session_saved", "saved"), "a session is saved under the name the user typed");
            g.Options.IgnoreCase = true; g.Options.Recursive = false;
            g.Sessions.SelectedNamed = g.Sessions.Named[0]; g.Sessions.SelectedNamed = g.Sessions.Named[1];
            Check(!g.Options.IgnoreCase && g.Options.Recursive, "a chosen session restores its options");
            await UntilAsync(() => g.Comparison.FolderResult is not null && !g.Comparison.IsBusy && ReferenceEquals(g.Comparison.Tabs.Active, null));
            Check(g.Comparison.LeftPath == g.Comparison.FolderResult!.LeftPath && g.Comparison.IsFolderView, "and is compared");
            Check(g.MainWindowOpens == 0, "no window was opened");
            g.Main.NewWindowCommand.Execute(null); g.Main.OpenMergeToolCommand.Execute(null);
            Check(g.Windows.MainWindows == 1 && g.Windows.MergeTools == 1, "the window commands go through the host");
            g.Main.DeleteSessionCommand.Execute(null);
            Check(g.Sessions.Named.Count == 1 && g.Status.Text == Lang.Get("status_session_deleted", "saved"), "the chosen session is deleted");
        });
    }

    /// <summary>A comparison of two folders — a.txt differs on the two sides, b.txt is on the right only, same.txt is the same — through the path bar.</summary>
    private static async Task<Graph> FolderGraphAsync(PluginCatalog plugins, string temp)
    {
        string directory = Path.Combine(temp, "folders-" + Guid.NewGuid().ToString("N"));
        string leftRoot = Path.Combine(directory, "L"), rightRoot = Path.Combine(directory, "R");
        Directory.CreateDirectory(leftRoot); Directory.CreateDirectory(rightRoot);
        await File.WriteAllTextAsync(Path.Combine(leftRoot, "a.txt"), "a\n"); await File.WriteAllTextAsync(Path.Combine(rightRoot, "a.txt"), "b\n");
        await File.WriteAllTextAsync(Path.Combine(rightRoot, "b.txt"), "b\n");
        await File.WriteAllTextAsync(Path.Combine(leftRoot, "same.txt"), "s\n"); await File.WriteAllTextAsync(Path.Combine(rightRoot, "same.txt"), "s\n");
        var g = new Graph(plugins, Path.Combine(directory, "sessions.json"));
        g.Comparison.LeftPath = leftRoot; g.Comparison.RightPath = rightRoot;
        await g.Comparison.CommitPathBarCommand.ExecuteAsync(null);
        Check(g.Comparison.FolderResult is not null, "the folder pair compared");
        return g;
    }

    private static int reachedRow(TextPresentation presentation, string text) =>
        presentation.Rows.ToList().FindIndex(row => row.Left?.Text.Contains(text) == true || row.Right?.Text.Contains(text) == true);

    private static async Task UntilAsync(Func<bool> condition)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            if (clock.Elapsed.TotalSeconds > 10) throw new TimeoutException("Gave up waiting for a fire-and-forget step of the view models.");
            await Task.Delay(10);
        }
    }

    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }

    // ── the graph of a window's view models, with stubs for the host ──

    private sealed class Graph
    {
        public readonly StubDialogs Dialogs = new();
        public readonly StubWindows Windows = new();
        public readonly ImmediateDispatcher Dispatcher = new();
        public readonly StatusBarViewModel Status = new();
        public readonly CompareOptionsViewModel Options;
        public readonly FolderViewModel Folder = new();
        public readonly TabsViewModel Tabs;
        public readonly TextViewModel Text;
        public readonly EditingViewModel Editing;
        public readonly ComparisonViewModel Comparison;
        public readonly SessionsViewModel Sessions;
        public readonly ExplorerSettingsViewModel Explorer;
        public readonly FolderSyncViewModel Sync;
        public readonly MainViewModel Main;
        public int MainWindowOpens => Windows.MainWindows;

        public Graph(PluginCatalog plugins, string? storePath = null)
        {
            Options = new CompareOptionsViewModel(plugins);
            Tabs = new TabsViewModel(plugins);
            Text = new TextViewModel(Status, Options, plugins, Dialogs);
            Editing = new EditingViewModel(Status, Text, Options, Dialogs);
            Comparison = new ComparisonViewModel(Folder, Options, Status, Editing, Text, Tabs, Dialogs, Dispatcher, plugins, new NoShell(), new NoClipboard(), new ComparisonEngine(plugins));
            Sessions = new SessionsViewModel(storePath);
            Explorer = new ExplorerSettingsViewModel(new FakeShell(), Status);
            Sync = new FolderSyncViewModel(Comparison, Windows);
            Main = new MainViewModel(Folder, Comparison, Status, new LanguageViewModel(), new ThemeViewModel(Status, false), Sessions, Explorer, Sync, Dialogs, Windows);
        }
    }

    private sealed class StubDialogs : IDialogService
    {
        public DialogAnswer Answer { get; set; } = DialogAnswer.Yes;
        public List<string> Asked { get; } = [];
        public string? FilePick { get; set; }
        public string? SaveFile { get; set; }
        public string PromptAnswer { get; set; } = "saved";

        public DialogAnswer Ask(string message, string title, DialogButtons buttons = DialogButtons.YesNoCancel, DialogIcon icon = DialogIcon.Warning) { Asked.Add(message); return Answer; }
        public void Inform(string message, string title, DialogIcon icon = DialogIcon.Information) { }
        public string? PickFile(string title) => FilePick;
        public string? PickFolder(string title) => null;
        public string? PickSaveFile(string title, string filter, string defaultExtension, string fileName) => SaveFile;
        public string? Prompt(string title, string hint, string initial, string confirmKey) => PromptAnswer;
    }

    private sealed class StubWindows : IWindowService
    {
        public int MainWindows { get; private set; }
        public int MergeTools { get; private set; }
        public SyncResult? PreviewResult { get; set; }
        public bool RecoveryAttempted { get; set; }
        public int Previews { get; private set; }
        public int Histories { get; private set; }
        public SyncPlan? LastPlan { get; private set; }
        public string? LastScope { get; private set; }
        public void OpenMainWindow() => MainWindows++;
        public void OpenMergeTool() => MergeTools++;
        public SyncResult? ShowSyncPreview(SyncPlan plan, ISyncPreview preview, ISyncExecutor executor, string scope, SyncSafetyContext? safety)
        {
            Previews++; LastPlan = plan; LastScope = scope;
            return PreviewResult;
        }
        public bool ShowSyncHistory(SyncSafetyContext context, ISyncRecovery recovery) { Histories++; return RecoveryAttempted; }
    }

    private sealed class NoShell : IShellService { public void RevealInFileExplorer(string path) { } }
    private sealed class NoClipboard : IClipboardService
    {
        public bool ContainsText() => false;
        public string GetText() => "";
        public bool TrySetText(string text) => true;
    }

    private sealed class ImmediateDispatcher : IUiDispatcher
    {
        public Task InvokeAsync(Action action) { action(); return Task.CompletedTask; }
        public void Post(Action action) => action();
        public IDisposable Every(TimeSpan interval, Action tick) => new Noop();
        private sealed class Noop : IDisposable { public void Dispose() { } }
    }

    private sealed class FakeShell : IExplorerIntegration
    {
        public ExplorerRegistration Registration { get; set; } = new(Any: false, Current: false);
        public bool SupportsClassicMenu { get; set; } = true;
        public bool ClassicConfigured { get; set; }
        public Exception? FailNext { get; set; }
        public ExplorerRegistration RegistrationStatus() => Registration;
        public bool IsClassicMenuConfigured() => ClassicConfigured;
        public void SetClassicMenu(bool classic) => Run(() => ClassicConfigured = classic);
        public void Install() => Run(() => Registration = new ExplorerRegistration(true, true));
        public void Uninstall() => Run(() => Registration = new ExplorerRegistration(false, false));
        private void Run(Action action)
        {
            if (FailNext is { } failure) { FailNext = null; throw failure; }
            action();
        }
    }
}
