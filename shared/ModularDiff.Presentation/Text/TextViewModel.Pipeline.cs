using System.IO;
using ModularDiff.Presentation.Abstractions;
using ModularDiff.Presentation.Tabs;

namespace ModularDiff.Presentation.Text;

public sealed partial class TextViewModel
{
    // ── putting a tab on screen ──

    /// <summary>Nothing of a tab is on screen any more: no rows, no overview, no binary pane. The
    /// tab that was on screen keeps everything of its own.</summary>
    public void DetachScreen()
    {
        Adopt(null);
        IsDraft = false;
        Cleared?.Invoke();
        EditStateChanged?.Invoke();
    }

    /// <summary>Drops the editing state of the tab being loaded (a failed load leaves nothing).</summary>
    public void ResetSession()
    {
        Session?.State.Clear();
        BuffersAttached?.Invoke();
        EditStateChanged?.Invoke();
    }

    /// <summary>The screen is about to take another pair: no rows, the empty state with "loading".</summary>
    public void ShowLoading()
    {
        Cleared?.Invoke();
        Surface = TextSurfaceMode.Empty;
        _status.EmptyMessage = Lang.Get("text_loading");
    }

    /// <summary>Puts a tab back on screen: its panes, titles and indicators. The hex and picture
    /// panes are window-wide, so a tab shows only its own view — a binary tab brings its pane back
    /// (reloaded, unless the pane still holds this tab's bytes, which is how unsaved hex edits
    /// survive a tab switch), a text tab hides both. A blank tab is blank on every side.</summary>
    public async Task ShowSessionAsync(TextSessionViewModel session, bool binaryPaneHoldsSession, bool binaryPaneIsPicture, CancellationToken token = default)
    {
        Adopt(session);
        BuffersAttached?.Invoke();
        RowsSet?.Invoke(Rows, true);
        OffsetsRestoreRequested?.Invoke(session.LeftVOffset, session.RightVOffset);
        PresentationSet?.Invoke();
        RefreshHeaders();
        bool binary = TextFile is { IsBinary: true } && FileResult is not null;
        if (!binary) { BinaryView?.HideBinary(); Surface = TextSurfaceMode.Text; }
        else if (binaryPaneHoldsSession)
        {
            BinaryView?.ShowBinaryPane(binaryPaneIsPicture);
            Surface = binaryPaneIsPicture ? TextSurfaceMode.Picture : TextSurfaceMode.Hex;
        }
        else await ShowBinaryAsync(token);
        RefreshTitles(); RefreshFileMessages(); RefreshHunkLabel();
        if (session.IsBlank || (!binary && Presentation is not null && Presentation.Rows.Count == 0 && LeftBuffer is null)) Surface = TextSurfaceMode.Empty;
        if (session.IsBlank) _status.EmptyMessage = Lang.Get("blank_tab_hint");
        EditStateChanged?.Invoke();
        if (session.IsBlank) { _status.Text = Lang.Get("status_blank_tab"); _status.Hunk = ""; }
    }

    /// <summary>A binary pair as a hex dump with the differing bytes marked, or as two pictures.</summary>
    public async Task ShowBinaryAsync(CancellationToken token = default)
    {
        if (Session is not { TextFile: { } file, FileResult: { } result }) return;
        if (PictureExtensions.Contains(Path.GetExtension(result.LeftPath)))
        {
            try
            {
                if (BinaryView is { } view) await view.ShowPictureAsync(result.LeftPath, result.RightPath, file.Status != FileStatus.Equal);
                Surface = TextSurfaceMode.Picture;
                _status.Text = Lang.Get("status_picture_mode");
            }
            catch (Exception ex) { Surface = TextSurfaceMode.Text; _status.Text = Lang.Get("status_picture_failed", Lang.Text(ex.Message)); }
        }
        else
        {
            try
            {
                if (BinaryView is { } view) await view.ShowHexAsync(result.LeftPath, result.RightPath, (file.BinaryDiffs ?? []).Select(difference => (difference.Offset, difference.Length)).ToArray(), token);
                Surface = TextSurfaceMode.Hex;
                _status.Text = Lang.Get("status_hex_mode");
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { Surface = TextSurfaceMode.Text; _status.Text = Lang.Get("status_hex_load_failed", Lang.Text(ex.Message)); }
        }
    }

    // ── edits ──

    /// <summary>An edit the user made in a pane: the buffer takes it, the panes show the unaligned
    /// draft, and the comparison that follows it is started (or waits for the manual ⟳).</summary>
    public void ApplyEdit(EditSide side, TextEdit edit)
    {
        if (IsSyncActive || Buffer(side) is not { } buffer) return;
        try
        {
            buffer.Apply(edit); ActiveSide = side;
            ShowDraft(); EditStateChanged?.Invoke();
            ScheduleRecompare(debounce: true);
        }
        catch (Exception ex) { _status.Text = Lang.Get("status_edit_failed", Lang.Text(ex.Message)); }
    }

    /// <summary>Shared tail for edits issued from line tools and replace: refresh the draft view and
    /// realign immediately when ⚡ is on, otherwise wait for the manual ⟳.</summary>
    public async Task AfterProgrammaticEdit(EditSide side, string message)
    {
        ActiveSide = side;
        ShowDraft(); EditStateChanged?.Invoke();
        if (AutoRealign) EditTask = RecompareBuffersAsync(debounce: false);
        else { _status.Hunk = Lang.Get("hunks_unaligned"); _status.Text = message; }
        await EditTask;
    }

    /// <summary>Undo or redo on one side; the caret goes where the history entry puts it.</summary>
    public async Task HistoryAsync(EditSide side, bool redo)
    {
        if (IsSyncActive || Buffer(side) is not { } buffer || (redo ? !buffer.CanRedo : !buffer.CanUndo)) return;
        ActiveSide = side;
        int caret = redo ? buffer.Redo() : buffer.Undo();
        ShowDraft(); EditStateChanged?.Invoke();
        CaretSet?.Invoke(new CaretRequest(side, caret, false, true));
        ScheduleRecompare(debounce: false);
        await EditTask;
    }

    private void ScheduleRecompare(bool debounce)
    {
        if (AutoRealign) EditTask = RecompareBuffersAsync(debounce);
        else _status.Hunk = Lang.Get("hunks_unaligned");
    }

    /// <summary>The panes show the two texts as they are now, line against line, until the comparison
    /// of the edited buffers arrives.</summary>
    public void ShowDraft()
    {
        if (Session is not { } session || LeftBuffer is not { } left || RightBuffer is not { } right) return;
        session.State.SetComparison(null); session.State.SetPresentation(null); CurrentHunk = -1;
        var leftLines = DocumentLines.Parse(left.Text); var rightLines = DocumentLines.Parse(right.Text);
        var rows = new List<AlignedRow>();
        for (int i = 0; i < Math.Max(leftLines.Count, rightLines.Count); i++)
        {
            TextCell? a = i < leftLines.Count ? new(i + 1, leftLines[i].Text, leftLines[i].Ending, []) : null;
            TextCell? b = i < rightLines.Count ? new(i + 1, rightLines[i].Text, rightLines[i].Ending, []) : null;
            rows.Add(new(i, a, b));
        }
        RowsSet?.Invoke(rows, false);
        PresentationSet?.Invoke();
        BinaryView?.HideBinary(); Surface = TextSurfaceMode.Text;
        _status.Hunk = Lang.Get("activity_recomparing"); _status.Activity = Lang.Get("activity_buffer_updated");
        IsDraft = true;
    }

    /// <summary>Compares the edited buffers and shows the result. A comparison that is still due is
    /// replaced; one whose buffers changed meanwhile is dropped.</summary>
    public async Task RecompareBuffersAsync(bool debounce)
    {
        if (Session is not { Request: { } request } session || LeftBuffer is not { } leftBuffer || RightBuffer is not { } rightBuffer
            || _options.BufferComparison is not { } comparer) return;
        _recompareCancellation?.Cancel(); _recompareCancellation?.Dispose();
        var cancellation = new CancellationTokenSource(); _recompareCancellation = cancellation; var token = cancellation.Token;
        var left = leftBuffer.Snapshot(); var right = rightBuffer.Snapshot();
        try
        {
            if (debounce) await Task.Delay(100, token);
            var result = await Task.Run(() => comparer.Compare(left, right, request.AlgorithmId, request.EffectiveOptions, _plugins, token), token);
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(LeftBuffer, leftBuffer) || !ReferenceEquals(RightBuffer, rightBuffer)
                || leftBuffer.Version != left.Version || rightBuffer.Version != right.Version) return;
            session.State.SetComparison(result);
            session.TextFile = result.File with { RelativePath = SourceNode?.RelativePath ?? result.File.RelativePath };
            session.FileResult = new(left.Path, right.Path, "files", request.AlgorithmId, [session.TextFile], []);
            await BuildPresentationAsync(token, preservePosition: true);
            token.ThrowIfCancellationRequested();
            CaretPreserveRequested?.Invoke(ActiveSide);
            int row = SelectedRow;
            if (Presentation is { } presentation && row >= 0 && row < presentation.Rows.Count)
            {
                CurrentHunk = presentation.Rows[row].HunkId;
                if (CurrentHunk >= 0) _status.Hunk = Lang.Get("hunks_index", CurrentHunk + 1, presentation.Hunks.Count);
            }
            IsDraft = false; _status.Activity = Lang.Get("activity_ready"); EditStateChanged?.Invoke();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
            {
                session.State.SetComparison(null); EditStateChanged?.Invoke();
                _status.Text = Lang.Get("status_recompare_failed", Lang.Text(ex.Message));
            }
        }
    }

    /// <summary>Builds the aligned presentation of the pair on screen (a binary pair gets its hex
    /// dump or picture instead) and gives the panes its rows.</summary>
    public async Task BuildPresentationAsync(CancellationToken token = default, bool preservePosition = false)
    {
        if (Session is not { TextFile: { } file, FileResult: { } result } session) return;
        UpdateSyntaxHighlighter();
        if (file.IsBinary)
        {
            await ShowBinaryAsync(token);
            RefreshFileMessages(); RefreshHunkLabel(); IsDraft = false;
            return;
        }
        BinaryView?.HideBinary(); Surface = TextSurfaceMode.Text;
        if (_options.Presentation is not { } presenter) throw new InvalidOperationException(Lang.Get("status_no_presentation"));
        long version = session.State.Version;   // a presentation of text that changed meanwhile is not shown
        int context = FilterIndex switch { 1 => 0, 2 => 3, _ => -1 };
        var presentation = await Task.Run(() => presenter.Build(file.Lines, context, token), token);
        token.ThrowIfCancellationRequested();
        if (version != session.State.Version || !ReferenceEquals(file, TextFile)) return;
        session.State.SetPresentation(presentation); CurrentHunk = -1; IsDraft = false;
        RowsSet?.Invoke(presentation.Rows, !preservePosition);
        PresentationSet?.Invoke();
        RefreshFileMessages(); RefreshHunkLabel(); EditStateChanged?.Invoke();
        Surface = presentation.Rows.Count == 0 && LeftBuffer is null ? TextSurfaceMode.Empty : TextSurfaceMode.Text;
    }

    private async Task RebuildFromFilterAsync()
    {
        if (TextFile is null) return;
        try { await BuildPresentationAsync(); }
        catch (Exception ex) { _status.Text = Lang.Text(ex.Message); }
    }

    /// <summary>Opens both files for editing and compares the buffers, so that editing starts from
    /// an aligned pair. Read-only (no buffer plugin, or a file that cannot be loaded) keeps the
    /// panes as they are and says why.</summary>
    public async Task AttachEditorsAsync(string left, string right, CancellationToken token)
    {
        if (TextFile is null || TextFile.IsBinary || TextFile.Status == FileStatus.Error
            || _options.Storage is not { } storage || _options.BufferFactory is not { } factory || _options.BufferComparison is null) return;
        try
        {
            var snapshots = await Task.WhenAll(storage.LoadAsync(left, true, token), storage.LoadAsync(right, true, token));
            token.ThrowIfCancellationRequested();
            Session!.State.Attach(factory.Create(snapshots[0]), factory.Create(snapshots[1]));
            BuffersAttached?.Invoke(); ActiveSide = EditSide.Left;
            EditTask = RecompareBuffersAsync(debounce: false); await EditTask;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ResetSession();
            _status.Text = Lang.Get("status_readonly_keep", Lang.Text(ex.Message));
        }
        EditStateChanged?.Invoke();
    }

    /// <summary>Copies the difference block at the cursor to the other side and moves on to the next
    /// difference — like Beyond Compare. The edit goes through the pane that receives it, so the
    /// caret follows the copied text.</summary>
    public async Task CopyBlockAsync(bool toRight)
    {
        if (IsSyncActive || Session is not { } session || session.State.Comparison is not { } diff || LeftBuffer is null || RightBuffer is null
            || _options.BlockMerge is not { } merge || CurrentHunk < 0) return;
        try
        {
            TextEdit edit = merge.Plan(diff, LeftBuffer.Snapshot(), RightBuffer.Snapshot(), CurrentHunk,
                toRight ? MergeDirection.LeftToRight : MergeDirection.RightToLeft);
            EditSide side = toRight ? EditSide.Right : EditSide.Left;
            Buffer(side)!.Apply(edit);
            ActiveSide = side;
            ShowDraft(); EditStateChanged?.Invoke();
            CaretSet?.Invoke(new CaretRequest(side, edit.Offset + edit.Text.Length, false, true));
            EditTask = RecompareBuffersAsync(debounce: false);
            await EditTask;
            HunkAdvanceRequested?.Invoke();
        }
        catch (Exception ex) { _status.Text = Lang.Get("status_copy_block_failed", Lang.Text(ex.Message)); }
    }

    /// <summary>Raised after a single-hunk block copy: the owner advances to the next difference.</summary>
    public event Action? HunkAdvanceRequested;

    /// <summary>Copies every difference block to the other side in one pass — like Beyond
    /// Compare's "Copy All Left→Right". Plans all edits from one consistent snapshot, then
    /// applies them bottom-up so lower offsets are never shifted by higher edits.</summary>
    public async Task CopyAllBlocksAsync(bool toRight)
    {
        if (IsSyncActive || Session is not { State.Comparison: { } diff } session || LeftBuffer is null || RightBuffer is null
            || Presentation is not { Hunks.Count: > 0 } presentation || _options.BlockMerge is not { } merge) return;
        int copied = 0;
        try
        {
            var leftSnapshot = LeftBuffer.Snapshot(); var rightSnapshot = RightBuffer.Snapshot();
            var edits = new List<TextEdit>();
            for (int hunk = presentation.Hunks.Count - 1; hunk >= 0; hunk--)
                edits.Add(merge.Plan(diff, leftSnapshot, rightSnapshot, hunk, toRight ? MergeDirection.LeftToRight : MergeDirection.RightToLeft));
            EditSide side = toRight ? EditSide.Right : EditSide.Left;
            IEditBuffer destination = Buffer(side)!;
            foreach (TextEdit edit in edits) destination.Apply(edit);
            copied = edits.Count;
            ActiveSide = side;
            ShowDraft(); EditStateChanged?.Invoke();
            EditTask = RecompareBuffersAsync(debounce: false);
            await EditTask;
            _status.Text = Lang.Get("status_copied_hunks", copied, Lang.Get(toRight ? "side_right" : "side_left"));
        }
        catch (Exception ex) { _status.Text = Lang.Get("status_copy_all_failed", copied, Lang.Text(ex.Message)); }
    }
}
