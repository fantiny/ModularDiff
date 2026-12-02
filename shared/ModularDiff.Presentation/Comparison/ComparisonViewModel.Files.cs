using System.IO;
using ModularDiff.Presentation.Abstractions;
using ModularDiff.Presentation.Folders;
using ModularDiff.Presentation.Menus;
using ModularDiff.Presentation.Tabs;

namespace ModularDiff.Presentation.Comparison;

public sealed partial class ComparisonViewModel
{
    /// <summary>Opens what the folder view asked for, as <see cref="FolderOpenPlan"/> decided: two
    /// files picked on the two sides are compared with each other, one file opens by its own path.
    /// A folder picked alone never comes here — the view model opens and closes it itself.</summary>
    public Task OpenFolderPlanAsync(FolderOpenPlan plan)
    {
        if (plan.Open == FolderOpen.Pair) return OpenFilePairAsync(plan.Left!, plan.Right!);
        if (plan.Open == FolderOpen.OneFile) return OpenNodeAsync(plan.Left!);
        return Task.CompletedTask;
    }

    /// <summary>Compares a file with the file of the same relative path on the other side.</summary>
    public async Task OpenNodeAsync(FolderNode node)
    {
        if (FolderResult is null) return;
        string left = Path.Combine(FolderResult.LeftPath, node.RelativePath);
        string right = Path.Combine(FolderResult.RightPath, node.RelativePath);
        await OpenFilePairAsync(node, node, left, right, pairedSamePath: true);
    }

    /// <summary>Compares two files picked on their own sides with each other.</summary>
    public async Task OpenFilePairAsync(FolderNode leftNode, FolderNode rightNode)
    {
        if (FolderResult is null) return;
        string left = Path.Combine(FolderResult.LeftPath, leftNode.RelativePath);
        string right = Path.Combine(FolderResult.RightPath, rightNode.RelativePath);
        await OpenFilePairAsync(leftNode, rightNode, left, right, pairedSamePath: false);
    }

    private async Task OpenFilePairAsync(FolderNode leftNode, FolderNode rightNode, string left, string right, bool pairedSamePath)
    {
        if (FolderResult is null || leftNode.IsDirectory || rightNode.IsDirectory) return;
        bool loaded = await LoadPairAsync(left, right,
            relativePath: pairedSamePath ? leftNode.RelativePath : leftNode.Name + PairCaption.PairSeparator + rightNode.Name,
            knownError: pairedSamePath ? leftNode.File : null, sourceNode: leftNode);
        if (!loaded || !pairedSamePath) return;
        // The status line stays on what it says: the selection did not move by hand.
        Folder.SelectionStatusSuspended = true;
        Folder.Left.Select(leftNode); Folder.Right.Select(leftNode);
        Folder.SelectionStatusSuspended = false;
    }

    /// <summary>Previous/next file among the rows the folder view lists, starting from the one on screen.</summary>
    public async Task NavigateFileAsync(int direction)
    {
        var files = Folder.Rows.Where(node => !node.IsDirectory).ToArray();
        if (files.Length == 0) return;
        int index = Array.IndexOf(files, Text.SourceNode);
        if (index < 0) index = direction > 0 ? -1 : 0;
        FolderNode node = files[(index + direction + files.Length) % files.Length];
        await OpenNodeAsync(node);
    }

    /// <summary>Opens two files typed into the path bar as a text tab while the folder comparison
    /// stays loaded. Returns false when the user cancelled or the load failed.</summary>
    private async Task<bool> OpenPathBarPairAsync(string left, string right)
    {
        string name = Path.GetFileName(left), other = Path.GetFileName(right);
        string caption = string.Equals(Path.GetDirectoryName(left), Path.GetDirectoryName(right), StringComparison.OrdinalIgnoreCase)
            ? name : name + PairCaption.PairSeparator + other;
        if (!await LoadPairAsync(left, right, caption, knownError: null, sourceNode: null)) return false;
        if (RootRequest is { } request) RootCompared?.Invoke(request with { LeftPath = left, RightPath = right });
        return true;
    }

    /// <summary>Compares one file pair and shows it as a text tab — reusing the tab already open
    /// for that pair, or the active blank tab. The folder comparison is left untouched, so a pair
    /// typed into the path bar never wipes the Folder tab. Returns false when the user cancelled the
    /// unsaved-edits prompt or the load failed; the tab shown before is then put back on screen.</summary>
    public async Task<bool> LoadPairAsync(string left, string right, string relativePath, FileComparison? knownError, FolderNode? sourceNode)
    {
        if (IsBusy || FolderResult is null || RootRequest is not { } request) return false;
        if (!await CanLeaveEditsAsync()) return false;
        var previous = Tabs.Active;
        // The tab being left keeps its own identity and content: the pair is loaded into a scratch tab
        // and handed to the tab it belongs to only once it is on screen.
        var scratch = new TextSessionViewModel(new ComparisonSession(_plugins)) { LeftPath = left, RightPath = right, Request = request, SourceNode = sourceNode };
        Text.DetachScreen();
        Text.Adopt(scratch);
        _detailCancellation?.Cancel(); _detailCancellation = new();
        var cancellation = _detailCancellation; var token = cancellation.Token;
        Text.ShowLoading();
        CanCancel = true; _status.Activity = Lang.Get("activity_loading_file");
        string? empty = null;
        bool loaded = false, superseded = false;
        try
        {
            bool leftMissing = !File.Exists(left);
            bool rightMissing = !File.Exists(right);
            if (leftMissing && rightMissing) throw new InvalidOperationException(Lang.Get("status_both_missing"));
            ComparisonResult result;
            if (knownError is { Status: FileStatus.Error })
                result = new(left, right, "files", request.AlgorithmId, [knownError], []);
            else
            {
                // A file missing on one side is compared against an empty one, and reported as one-sided.
                if (leftMissing || rightMissing) empty = Path.GetTempFileName();
                var fileRequest = request with
                {
                    LeftPath = leftMissing ? empty! : left,
                    RightPath = rightMissing ? empty! : right,
                };
                result = await Task.Run(() => _engine.CompareAsync(fileRequest, "files", cancellationToken: token), token);
                var file = result.Files.Single() with { RelativePath = relativePath };
                if (leftMissing) file = file with { Status = FileStatus.RightOnly };
                else if (rightMissing) file = file with { Status = FileStatus.LeftOnly };
                result = result with { LeftPath = left, RightPath = right, Files = [file] };
            }
            token.ThrowIfCancellationRequested();
            scratch.FileResult = result; scratch.TextFile = result.Files.Single();
            Text.RefreshHeaders();
            await Text.BuildPresentationAsync(token);
            await Text.AttachEditorsAsync(leftMissing ? empty! : left, rightMissing ? empty! : right, token);
            var session = Tabs.FindOrAdopt(left, right);
            session.TakeOver(scratch);
            Text.Adopt(session);
            LeftPath = left; RightPath = right;
            RememberCommitted(left, right);
            IsTextView = true; RefreshChrome();
            await ActivateSessionAsync(session);
            if (session.TextFile is { IsBinary: true }) BindBinaryView(session);
            CanExport = true; RefreshSummary(); FocusRequested?.Invoke(FocusTarget.LeftPane);
            loaded = true;
        }
        catch (OperationCanceledException)
        {
            if (ReferenceEquals(_detailCancellation, cancellation)) _status.EmptyMessage = Lang.Get("load_cancelled");
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
            {
                _status.EmptyMessage = Lang.Get("status_load_file_failed", Lang.Text(ex.Message));
                _status.Text = _status.EmptyMessage;
            }
        }
        finally
        {
            superseded = !ReferenceEquals(_detailCancellation, cancellation) && token.IsCancellationRequested;
            if (empty is not null) try { File.Delete(empty); } catch (IOException) { }
            if (ReferenceEquals(_detailCancellation, cancellation))
            {
                _detailCancellation = null; CanCancel = false; _status.Activity = Lang.Get("activity_ready");
            }
            cancellation.Dispose();
        }
        // A failed load must not leave the tab that was on screen blank: put its content back; the
        // reason stays in the status bar. (Not when a newer load superseded this one — that load
        // owns the panes now.)
        if (!loaded && !superseded && previous is not null && ReferenceEquals(previous, Tabs.Active))
        {
            string reason = _status.Text;
            await ShowSessionAsync(previous);
            _status.Text = reason;
        }
        return loaded;
    }

    public Task<bool> CanLeaveEditsAsync() => Editing.CanLeaveEditsAsync();

    // ── the folder view's context menu ──

    /// <summary>
    /// What a right-click on a file row offers: open the pair picked (or this file alone), copy the
    /// file to the other side, reveal it in the file manager — like Beyond Compare.
    /// </summary>
    private IReadOnlyList<MenuAction> BuildSingleFolderMenu(FolderNode node, bool fromLeft)
    {
        if (FolderResult is null) return [];
        var items = new List<MenuAction>();
        string leftPath = Path.Combine(FolderResult.LeftPath, node.RelativePath);
        string rightPath = Path.Combine(FolderResult.RightPath, node.RelativePath);
        string clicked = fromLeft ? leftPath : rightPath;
        if (!node.IsDirectory)
        {
            var other = (fromLeft ? Folder.Right : Folder.Left).Primary;
            bool cross = other is { IsDirectory: false }
                && !string.Equals(node.RelativePath, other.RelativePath, StringComparison.OrdinalIgnoreCase)
                && (fromLeft ? node.LeftExists && other.RightExists : other.LeftExists && node.RightExists);
            string crossTitle = fromLeft ? $"{node.Name} ↔ {other!.Name}" : $"{other!.Name} ↔ {node.Name}";
            items.Add(MenuAction.Command(cross ? Lang.Get("menu_open_compare_cross", crossTitle) : Lang.Get("menu_open_compare"), true,
                () => { Folder.RequestOpen(); return Task.CompletedTask; }));
            if (cross)
                items.Add(MenuAction.Command(Lang.Get("menu_open_paired_only"), true, () => OpenNodeAsync(node)));
            items.Add(MenuAction.Command(fromLeft ? Lang.Get("menu_copy_to_right") : Lang.Get("menu_copy_to_left"), File.Exists(clicked),
                () => CopyFolderFileAsync(node, fromLeft)));
        }
        items.Add(MenuAction.Command(fromLeft ? Lang.Get("menu_reveal_left") : Lang.Get("menu_reveal_right"), File.Exists(clicked) || Directory.Exists(clicked),
            () => { Shell.RevealInFileExplorer(clicked); return Task.CompletedTask; }));
        return items;
    }

    /// <summary>The menu of a right-click on several file rows: copy them all to the other side.</summary>
    public IReadOnlyList<MenuAction> BuildFolderCopyManyMenu(int count, bool fromLeft) =>
        [MenuAction.Command(Lang.Get("folder_copy_n", count, Lang.Get(fromLeft ? "side_right" : "side_left")), true, () => CopyFolderFilesAsync(fromLeft))];

    private FolderNode[]? _menuNodes;
    private bool _menuFromLeft;

    /// <summary>Remembers the rows a menu was built for, so that its action knows what to copy.</summary>
    public IReadOnlyList<MenuAction> BuildFolderMenu(FolderNode node, bool fromLeft, IReadOnlyList<FolderNode> selectedOnThatSide)
    {
        var files = selectedOnThatSide.Where(candidate => !candidate.IsDirectory).ToArray();
        if (files.Length > 1)
        {
            _menuNodes = files; _menuFromLeft = fromLeft;
            return BuildFolderCopyManyMenu(files.Length, fromLeft);
        }
        return BuildSingleFolderMenu(node, fromLeft);
    }

    /// <summary>Copies one file to the other side — asking before an overwrite — then compares the
    /// folders again so the row shows the result.</summary>
    public async Task CopyFolderFileAsync(FolderNode node, bool fromLeft)
    {
        if (FolderResult is null) return;
        string source = Path.Combine(FolderResult.LeftPath, node.RelativePath);
        string target = Path.Combine(FolderResult.RightPath, node.RelativePath);
        if (!fromLeft) (source, target) = (target, source);
        try
        {
            if (!File.Exists(source)) { _status.Text = Lang.Get("status_source_missing", source); return; }
            if (File.Exists(target)
                && _dialogs.Ask(Lang.Get("dlg_copy_overwrite", target), Lang.Get("dlg_copy_overwrite_title"), DialogButtons.YesNo, DialogIcon.Warning) != DialogAnswer.Yes) return;
            CopyFile(source, target);
            string reopen = Text.SourceNode?.RelativePath ?? node.RelativePath;
            await CompareAsync();   // refresh the folder comparison after the copy
            Reselect(reopen);
            _status.Text = Lang.Get("status_copied_to", target);
        }
        catch (Exception ex) { _status.Text = Lang.Get("status_copy_failed", Lang.Text(ex.Message)); }
    }

    private Task CopyFolderFilesAsync(bool fromLeft)
    {
        var nodes = _menuNodes ?? [];
        return CopyFolderFilesAsync(nodes, fromLeft);
    }

    /// <summary>Batch-copies multiple files to the other side; skips missing sources, keeps going on errors.</summary>
    public async Task CopyFolderFilesAsync(IReadOnlyList<FolderNode> nodes, bool fromLeft)
    {
        if (FolderResult is null) return;
        int copied = 0, failed = 0;
        foreach (var node in nodes)
        {
            try
            {
                string source = Path.Combine(FolderResult.LeftPath, node.RelativePath);
                string target = Path.Combine(FolderResult.RightPath, node.RelativePath);
                if (!fromLeft) (source, target) = (target, source);
                if (!File.Exists(source)) { failed++; continue; }
                CopyFile(source, target);
                copied++;
            }
            catch (Exception) { failed++; }
        }
        string reopen = Text.SourceNode?.RelativePath ?? nodes.FirstOrDefault()?.RelativePath ?? "";
        await CompareAsync();
        Reselect(reopen);
        _status.Text = Lang.Get("status_batch_copy_done", copied, failed > 0 ? Lang.Get("status_batch_copy_fail_suffix", failed) : "");
    }

    private static void CopyFile(string source, string target)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Copy(source, target, overwrite: true);
    }

    /// <summary>Puts both sides' pick back on the row that was on screen before the folders were compared again.</summary>
    private void Reselect(string relativePath)
    {
        var restored = Folder.Rows.FirstOrDefault(node => node.RelativePath == relativePath);
        if (restored is null) return;
        Folder.SelectionStatusSuspended = true;
        Folder.Left.Select(restored); Folder.Right.Select(restored);
        Folder.SelectionStatusSuspended = false;
    }

    /// <summary>After a sync changed files: the folders are compared again, and the folder view is shown.</summary>
    public async Task RefreshAfterSyncAsync()
    {
        if (RootRequest is not { } request) return;
        Text.DetachScreen();
        var result = await Task.Run(() => _engine.CompareAsync(request, "directories"));
        FolderResult = result; FolderResultFinal = true;
        Tree = await Task.Run(() => FolderTree.Build(result, CancellationToken.None));
        Folder.Show(Tree, keepState: true);
        SwitchToFolderView();
    }

    /// <summary>Go to a byte offset in the hex pane (a decimal or 0x-hex number).</summary>
    public void GoToHexOffset()
    {
        long length = Text.BinaryView?.HexLength ?? 0;
        if (length <= 0) return;
        string? input = _dialogs.Prompt(Lang.Get("dlg_goto_line_title"), Lang.Get("dlg_goto_line_hint", (int)Math.Min(length, int.MaxValue)), "1", "dlg_goto");
        if (input is null) return;
        if (input.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && long.TryParse(input[2..], System.Globalization.NumberStyles.HexNumber, null, out long hexOffset))
            Text.RequestHexOffset(hexOffset);
        else if (long.TryParse(input, out long decOffset))
            Text.RequestHexOffset(decOffset);
        else _status.Text = Lang.Get("status_bad_offset");
    }
}
