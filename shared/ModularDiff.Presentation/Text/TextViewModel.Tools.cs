using System.IO;
using System.Text;
using ModularDiff.Presentation.Abstractions;
using ModularDiff.Presentation.Menus;

namespace ModularDiff.Presentation.Text;

public sealed partial class TextViewModel
{
    // ── navigation ──

    /// <summary>Previous or next difference: in the folder view the lists move among the changed
    /// files, in a tab the panes move among the difference blocks.</summary>
    public async Task NavigateHunkAsync(int direction)
    {
        if (!IsOnScreen) { FolderNavigateRequested?.Invoke(direction); return; }
        if (Presentation is not { Hunks.Count: > 0 } presentation) return;
        int count = presentation.Hunks.Count;
        int target = CurrentHunk < 0 ? direction > 0 ? 0 : count - 1 : (CurrentHunk + direction + count) % count;
        NavigateSource(presentation.Hunks[target].StartRow);
        await Task.CompletedTask;
    }

    /// <summary>Scrolls both panes to the row that shows a source line: the last row whose source
    /// line is not after it.</summary>
    public void NavigateSource(int source)
    {
        if (Presentation is null || Presentation.Rows.Count == 0) return;
        int row = 0;
        for (int i = 0; i < Presentation.Rows.Count; i++) { if (Presentation.Rows[i].SourceIndex > source) break; row = i; }
        SelectRow(row);
        RowRevealRequested?.Invoke(row);
    }

    /// <summary>Realign now (⟳): the comparison of the buffers as they are, whatever ⚡ is set to.</summary>
    [RelayCommand] public async Task RealignAsync()
    {
        if (LeftBuffer is null || RightBuffer is null) return;
        EditTask = RecompareBuffersAsync(debounce: false);
        await EditTask;
        string text = _status.Text ?? "";
        bool failed = text.Contains(Lang.Get("fail_token"), StringComparison.Ordinal) || text.Contains("fail", StringComparison.OrdinalIgnoreCase);
        if (text.Length == 0 || !failed) _status.Text = Lang.Get("status_realigned");
    }

    // ── find and replace ──

    private bool _suspendFilterRebuild;

    public async Task FindNext()
    {
        if (TextFile is null || FindQuery.Length == 0) return;
        if (FilterIndex != 0)
        {
            // Everything is to be searched: show all rows, then search them — once.
            _suspendFilterRebuild = true; FilterIndex = 0; _suspendFilterRebuild = false;
            await BuildPresentationAsync();
        }
        if (Presentation is not { Rows.Count: > 0 } presentation) return;
        int count = presentation.Rows.Count, selected = SelectedRow;
        for (int step = 1; step <= count; step++)
        {
            int index = (selected + step + count) % count; var row = presentation.Rows[index];
            if (row.Left?.Text.Contains(FindQuery, StringComparison.OrdinalIgnoreCase) == true || row.Right?.Text.Contains(FindQuery, StringComparison.OrdinalIgnoreCase) == true)
            {
                SelectRow(index);
                RowSelectionRequested?.Invoke(index);
                _status.Text = Lang.Get("status_found_query", FindQuery);
                return;
            }
        }
        _status.Text = Lang.Get("status_not_found_query", FindQuery);
    }

    public async Task ReplaceAsync(bool all)
    {
        EditSide side = ActiveSide;
        if (ActiveBuffer is not { } buffer) { _status.Text = Lang.Get("status_readonly_file"); return; }
        if (FindQuery.Length == 0) { _status.Text = Lang.Get("status_enter_find"); return; }
        string text = buffer.Text;
        if (!all)
        {
            int from = Math.Min(Math.Max(ActiveSelection.Caret, 0), text.Length);
            int index = text.IndexOf(FindQuery, from, StringComparison.OrdinalIgnoreCase);
            if (index < 0) index = text.IndexOf(FindQuery, StringComparison.OrdinalIgnoreCase);
            if (index < 0) { _status.Text = Lang.Get("status_not_found_query", FindQuery); return; }
            FocusRequested?.Invoke(side == EditSide.Left ? FocusTarget.LeftPane : FocusTarget.RightPane);
            CaretSet?.Invoke(new CaretRequest(side, index, false, false));
            CaretSet?.Invoke(new CaretRequest(side, index + FindQuery.Length, true, false));
            ApplyEdit(side, new TextEdit(index, FindQuery.Length, ReplaceText, "Replace"));
            await EditTask;
            _status.Text = Lang.Get("status_replaced_one", FindQuery, ReplaceText);
            return;
        }
        var builder = new StringBuilder(text.Length);
        int at = 0, count = 0;
        while (true)
        {
            int found = text.IndexOf(FindQuery, at, StringComparison.OrdinalIgnoreCase);
            if (found < 0) { builder.Append(text.AsSpan(at)); break; }
            builder.Append(text.AsSpan(at, found - at)).Append(ReplaceText);
            at = found + FindQuery.Length;
            count++;
        }
        if (count == 0) { _status.Text = Lang.Get("status_not_found_query", FindQuery); return; }
        buffer.Apply(new TextEdit(0, text.Length, builder.ToString(), Lang.Get("edit_desc_replace_all", count)));
        await AfterProgrammaticEdit(side, Lang.Get("status_replaced_n", count, FindQuery, ReplaceText));
    }

    /// <summary>Go To (Ctrl+G): a line number from the user, and the caret goes to its start.</summary>
    [RelayCommand] public Task GoToLine()
    {
        EditSide side = ActiveSide;
        if (ActiveBuffer is not { } buffer) { _status.Text = Lang.Get("status_open_file_first"); return Task.CompletedTask; }
        var lines = DocumentLines.Parse(buffer.Text);
        string? input = _dialogs.Prompt(Lang.Get("dlg_goto_line_title"), Lang.Get("dlg_goto_line_hint", lines.Count), "1", "dlg_goto");
        if (!int.TryParse(input, out int line) || line < 1 || line > lines.Count)
        {
            if (input is not null) _status.Text = Lang.Get("status_line_range", lines.Count);
            return Task.CompletedTask;
        }
        FocusRequested?.Invoke(side == EditSide.Left ? FocusTarget.LeftPane : FocusTarget.RightPane);
        CaretSet?.Invoke(new CaretRequest(side, lines[line - 1].Offset, false, true));
        RowSyncRequested?.Invoke(side);
        return Task.CompletedTask;
    }

    // ── bookmarks (numbered 0-9) ──

    [RelayCommand] public void ToggleBookmark(int number)
    {
        EditSide side = ActiveSide;
        if (ActiveBuffer is null) return;
        int line = ActiveSelection.Lines.FirstOrDefault();
        if (line < 1) return;
        if (_bookmarks.TryGetValue(number, out var existing) && existing.Side == side && existing.Line == line)
        {
            _bookmarks.Remove(number);
            _status.Text = Lang.Get("status_bookmark_cleared", number);
        }
        else
        {
            _bookmarks[number] = (side, line);
            var lines = DocumentLines.Parse(ActiveBuffer.Text);
            _status.Text = Lang.Get("status_bookmark_set", number, line <= lines.Count ? lines[line - 1].Text : "");
        }
    }

    [RelayCommand] public void GoToBookmark(int number)
    {
        if (!_bookmarks.TryGetValue(number, out var mark)) { _status.Text = Lang.Get("status_bookmark_missing", number); return; }
        var lines = Buffer(mark.Side) is { } buffer ? DocumentLines.Parse(buffer.Text) : [];
        if (mark.Line > lines.Count) { _status.Text = Lang.Get("status_bookmark_gone", number); return; }
        FocusRequested?.Invoke(mark.Side == EditSide.Left ? FocusTarget.LeftPane : FocusTarget.RightPane);
        CaretSet?.Invoke(new CaretRequest(mark.Side, lines[mark.Line - 1].Offset, false, true));
        RowSyncRequested?.Invoke(mark.Side);
    }

    /// <summary>Selects the lines of the difference block the caret is in (Ctrl+E), through the
    /// block's real line numbers: the rows' and the documents' line numbers part ways as soon as
    /// a line exists on one side only.</summary>
    [RelayCommand] public void SelectSection()
    {
        if (Presentation is not { } presentation || ActiveBuffer is null) return;
        int currentRow = ActiveSelection.Row;
        if (currentRow < 0 || currentRow >= presentation.Rows.Count) return;
        int hunkId = presentation.Rows[currentRow].HunkId;
        if (hunkId < 0) { _status.Text = Lang.Get("status_not_in_hunk"); return; }
        bool leftPane = ActiveSide == EditSide.Left;
        var cells = presentation.Rows.Where(row => row.HunkId == hunkId)
            .Select(row => leftPane ? row.Left : row.Right).OfType<TextCell>().ToList();
        if (cells.Count == 0) return;
        ColumnSelectionRequested?.Invoke(ActiveSide, cells[0].LineNumber, cells[^1].LineNumber);
        _status.Text = Lang.Get("status_hunk_selected", hunkId + 1, cells.Count);
    }

    // ── line tools ──

    /// <summary>Copies the selected source lines to the other side, replacing the aligned
    /// destination lines — works on ANY selection, not just difference hunks.</summary>
    public async Task CopySelectionAsync(bool toRight)
    {
        EditSide sourceSide = toRight ? EditSide.Left : EditSide.Right, destSide = toRight ? EditSide.Right : EditSide.Left;
        if (Buffer(sourceSide) is not { } source || Buffer(destSide) is not { } dest || Presentation is not { } presentation) return;
        var selected = Selection(sourceSide).Lines;
        if (selected.Count == 0) { _status.Text = Lang.Get("status_select_copy_rows"); return; }
        try
        {
            // Source content for the selected lines, rebuilt in the DESTINATION's ending style.
            // TextEdit length spans whole lines (DocumentLine.Length includes the ending), so the
            // replacement must end with a terminator too — otherwise the next line gets glued on.
            var sourceDocs = DocumentLines.Parse(source.Text);
            if (selected[^1] > sourceDocs.Count) return;
            int srcFirst = selected[0] - 1, srcLast = selected[^1] - 1;
            string destEol = dest.Text.Contains("\r\n") ? "\r\n" : "\n";   // 目标侧行尾风格
            string replacement = string.Concat(Enumerable.Range(srcFirst, srcLast - srcFirst + 1).Select(i => sourceDocs[i].Text + destEol));

            // Find the destination range through the aligned rows.
            int destFirst = -1, destLast = -1;
            foreach (var row in presentation.Rows)
            {
                var srcCell = toRight ? row.Left : row.Right;
                var dstCell = toRight ? row.Right : row.Left;
                if (srcCell is null || srcCell.LineNumber < selected[0] || srcCell.LineNumber > selected[^1]) continue;
                if (dstCell is not null)
                {
                    if (destFirst < 0) destFirst = dstCell.LineNumber;
                    destLast = dstCell.LineNumber;
                }
            }
            if (destFirst < 0) { _status.Text = Lang.Get("status_no_dest_selection"); return; }
            var destDocs = DocumentLines.Parse(dest.Text);
            if (destFirst > destDocs.Count || destLast > destDocs.Count) return;
            int offset = destDocs[destFirst - 1].Offset;
            int length = destDocs[destLast - 1].Offset + destDocs[destLast - 1].Length - offset;
            dest.Apply(new TextEdit(offset, length, replacement, Lang.Get("edit_desc_copy_sel", Lang.Get(toRight ? "dir_ltr" : "dir_rtl"))));
            await AfterProgrammaticEdit(destSide, Lang.Get("status_copied_sel_rows", selected.Count, Lang.Get(toRight ? "side_right" : "side_left")));
        }
        catch (Exception ex) { _status.Text = Lang.Get("status_copy_sel_failed", Lang.Text(ex.Message)); }
    }

    /// <summary>Copies the current cursor line to the same aligned position on the other side (Ctrl+L).</summary>
    public async Task CopyLineAsync(bool toRight)
    {
        EditSide sourceSide = toRight ? EditSide.Left : EditSide.Right, destSide = toRight ? EditSide.Right : EditSide.Left;
        if (Buffer(sourceSide) is not { } source || Buffer(destSide) is not { } dest || Presentation is not { } presentation) return;
        var selected = Selection(sourceSide).Lines;
        if (selected.Count == 0) { _status.Text = Lang.Get("status_place_cursor_line"); return; }
        try
        {
            int srcLine = selected[0];
            var sourceDocs = DocumentLines.Parse(source.Text);
            if (srcLine > sourceDocs.Count) return;
            var doc = sourceDocs[srcLine - 1];
            var srcCell = presentation.Rows.Select(row => toRight ? row.Left : row.Right).FirstOrDefault(cell => cell?.LineNumber == srcLine);
            var dstCell = presentation.Rows
                .Where(row => (toRight ? row.Left : row.Right)?.LineNumber == srcLine)
                .Select(row => toRight ? row.Right : row.Left)
                .FirstOrDefault();
            if (dstCell is null) { _status.Text = Lang.Get("status_no_peer_line"); return; }
            var destDocs = DocumentLines.Parse(dest.Text);
            if (dstCell.LineNumber > destDocs.Count) return;
            var destDoc = destDocs[dstCell.LineNumber - 1];
            // 被替换的范围含目标行的行尾符(DocumentLine.Length = Text + Ending),替换文本必须带上
            // 同样的行尾 —— 此前裸文本替换会把下一行拼接进来(每次 Ctrl+L 损坏一次缓冲区)。
            string destEol = dest.Text.Contains("\r\n") ? "\r\n" : "\n";
            dest.Apply(new TextEdit(destDoc.Offset, destDoc.Length, doc.Text + destEol, Lang.Get("edit_desc_copy_line", Lang.Get(toRight ? "dir_ltr" : "dir_rtl"))));
            await AfterProgrammaticEdit(destSide, Lang.Get("status_copied_one_row"));
        }
        catch (Exception ex) { _status.Text = Lang.Get("status_copy_line_failed", Lang.Text(ex.Message)); }
    }

    /// <summary>Deletes the line the caret is on, its ending included (Ctrl+Shift+K).</summary>
    [RelayCommand] public async Task DeleteLineAsync()
    {
        EditSide side = ActiveSide;
        if (ActiveBuffer is not { } buffer) return;
        int line = ActiveSelection.Lines.FirstOrDefault();
        var docs = DocumentLines.Parse(buffer.Text);
        if (line < 1 || line > docs.Count) return;
        var doc = docs[line - 1];
        int length = doc.Length;
        if (doc.Offset + length < buffer.Text.Length) length += buffer.NewLine.Length;
        buffer.Apply(new TextEdit(doc.Offset, length, "", Lang.Get("edit_desc_delete_line")));
        await AfterProgrammaticEdit(side, Lang.Get("status_deleted_row"));
    }

    /// <summary>Formats the active side with the code formatter that handles its file type; says
    /// which formatters there are when none does.</summary>
    [RelayCommand] public async Task FormatSideAsync()
    {
        EditSide side = ActiveSide;
        if (ActiveBuffer is not { } buffer) { _status.Text = Lang.Get("status_readonly_format"); return; }
        var formatter = _options.CodeFormatters.FirstOrDefault(candidate => candidate.CanFormat(buffer.Path));
        if (formatter is null)
        {
            string available = string.Join(", ", _options.CodeFormatters.Select(candidate => Lang.Text(candidate.DisplayName)));
            _status.Text = Lang.Get("status_no_formatter", Path.GetFileName(buffer.Path), available.Length > 0 ? Lang.Get("status_formatter_list", available) : "");
            return;
        }
        try
        {
            var formatted = formatter.Format([.. DocumentLines.Parse(buffer.Text).Select(line => line.Text)]);
            // 行尾风格/结尾换行沿原文 —— 走 Core 助手;此前手写 join 把 CRLF 拼成 LFCR(审查 K3)。
            buffer.Apply(new TextEdit(0, buffer.Text.Length, LineText.Rebuild(formatted, buffer.Text), Lang.Get("edit_desc_format", Lang.Text(formatter.DisplayName))));
            await AfterProgrammaticEdit(side, Lang.Get("status_format_done", Lang.Text(formatter.DisplayName), Lang.Get(side == EditSide.Left ? "side_left" : "side_right")));
        }
        catch (Exception ex) { _status.Text = Lang.Get("status_format_failed", Lang.Text(ex.Message)); }
    }

    /// <summary>Replaces the covered block in one edit so a single undo restores it;
    /// per-line endings are preserved, and split lines inherit the original line's ending.</summary>
    public async Task ApplySplitAsync(EditSide side, ILineSplitter splitter, IReadOnlyList<int> targets)
    {
        if (targets.Count == 0 || Buffer(side) is not { } buffer) return;
        try
        {
            var docs = DocumentLines.Parse(buffer.Text);
            if (targets[^1] > docs.Count) return;
            int applied = 0;
            var block = new StringBuilder();
            for (int n = targets[0]; n <= targets[^1]; n++)
            {
                var line = docs[n - 1];
                string body = line.Text;
                if (targets.Contains(n) && splitter.CanSplit(buffer.Path, line.Text))
                {
                    var parts = splitter.Split(line.Text);
                    if (parts.Count >= 2) { body = string.Join(line.Ending.Length > 0 ? line.Ending : "\n", parts); applied++; }
                }
                block.Append(body);
                if (n < targets[^1]) block.Append(line.Ending.Length > 0 ? line.Ending : "\n");
                else block.Append(line.Ending);   // the block's final ending matches the replaced range exactly
            }
            if (applied == 0) return;
            buffer.Apply(new TextEdit(docs[targets[0] - 1].Offset, docs[targets[^1] - 1].Offset + docs[targets[^1] - 1].Length - docs[targets[0] - 1].Offset,
                block.ToString(), Lang.Get("edit_desc_split", Lang.Text(splitter.DisplayName))));
            await AfterProgrammaticEdit(side, Lang.Get("status_split_done", Lang.Text(splitter.DisplayName), applied));
        }
        catch (Exception ex) { _status.Text = Lang.Get("status_split_failed", Lang.Text(ex.Message)); }
    }

    // ── the editor's context menu ──

    /// <summary>
    /// The menu a right-click in a pane offers, in order: history, clipboard, block copies, line
    /// copies, manual alignment, the file type's text transforms and the line splitters that can
    /// split the clicked line. What is offered depends on the pane's selection and the row clicked.
    /// </summary>
    public IReadOnlyList<MenuAction> BuildEditorMenu(EditSide side, int rowIndex, IClipboardService clipboard)
    {
        var items = new List<MenuAction>();
        if (Buffer(side) is not { } buffer) return items;
        PaneSelection selection = Selection(side);
        bool hasSelection = Math.Abs(selection.Caret - selection.Anchor) > 0;
        string SelectedText() { int start = Math.Min(selection.Caret, selection.Anchor); return buffer.Text.Substring(start, Math.Abs(selection.Caret - selection.Anchor)); }
        bool toRight = side == EditSide.Left;
        void Cut()
        {
            int start = Math.Min(selection.Caret, selection.Anchor), length = Math.Abs(selection.Caret - selection.Anchor);
            clipboard.TrySetText(buffer.Text.Substring(start, length));
            ApplyEdit(side, new TextEdit(start, length, "", "Cut"));
            CaretSet?.Invoke(new CaretRequest(side, start, false, true));
        }
        void Paste()
        {
            int start = Math.Min(selection.Caret, selection.Anchor), length = Math.Abs(selection.Caret - selection.Anchor);
            string text = clipboard.GetText();
            ApplyEdit(side, new TextEdit(start, length, text, "Paste"));
            CaretSet?.Invoke(new CaretRequest(side, start + text.Length, false, true));
        }
        items.Add(MenuAction.Command(Lang.Get("menu_undo"), buffer.CanUndo, () => HistoryAsync(side, redo: false)));
        items.Add(MenuAction.Command(Lang.Get("menu_redo"), buffer.CanRedo, () => HistoryAsync(side, redo: true)));
        items.Add(MenuAction.Separator);
        items.Add(MenuAction.Command(Lang.Get("menu_cut"), hasSelection, () => { Cut(); return Task.CompletedTask; }));
        items.Add(MenuAction.Command(Lang.Get("menu_copy"), hasSelection, () => { clipboard.TrySetText(SelectedText()); return Task.CompletedTask; }));
        items.Add(MenuAction.Command(Lang.Get("menu_paste"), clipboard.ContainsText(), () => { Paste(); return Task.CompletedTask; }));
        items.Add(MenuAction.Command(Lang.Get("menu_copy_all_right"), IsOnScreen && CanMergeAllBlocks, () => CopyAllBlocksAsync(toRight: true)));
        items.Add(MenuAction.Command(Lang.Get("menu_copy_all_left"), IsOnScreen && CanMergeAllBlocks, () => CopyAllBlocksAsync(toRight: false)));
        items.Add(MenuAction.Separator);
        items.Add(MenuAction.Command(Lang.Get(toRight ? "menu_copy_diff_right" : "menu_copy_diff_left"), IsOnScreen && CanMergeCurrentBlock, () => CopyBlockAsync(toRight)));
        items.Add(MenuAction.Command(Lang.Get(toRight ? "menu_copy_selection_right" : "menu_copy_selection_left"), hasSelection && IsOnScreen, () => CopySelectionAsync(toRight)));
        items.Add(MenuAction.Command(Lang.Get(toRight ? "menu_copy_line_right" : "menu_copy_line_left"), IsOnScreen, () => CopyLineAsync(toRight)));
        items.Add(MenuAction.Separator);
        if (IsOnScreen)
        {
            // Manual alignment (Beyond Compare's Align With / Isolate)
            items.Add(MenuAction.Command(Lang.Get("menu_align_with"), hasSelection, () => { BeginAlignWith(side); return Task.CompletedTask; }));
            items.Add(MenuAction.Command(Lang.Get("menu_isolate"), hasSelection, () => { Isolate(side); return Task.CompletedTask; }));
            items.Add(MenuAction.Command(Lang.Get("menu_clear_align"), _alignmentHints.Count > 0 || _isolatedLeft.Count > 0 || _isolatedRight.Count > 0, () => { ClearAlignment(); return Task.CompletedTask; }));
        }
        // File-type-specific actions from IFileTypeProvider plugins (JSON format, C# comment, XML pretty, etc.)
        // Providers with "*" in Extensions are generic (match any file type).
        string extension = Path.GetExtension(buffer.Path);
        var specific = _options.FileTypes.Where(provider => provider.Extensions.Contains(extension, StringComparer.OrdinalIgnoreCase)).ToList();
        var generic = _options.FileTypes.Where(provider => provider.Extensions.Contains("*")).ToList();
        var providers = specific.Concat(generic).ToArray();
        if (providers.Length > 0)
        {
            items.Add(MenuAction.Separator);
            foreach (var provider in providers)
                foreach (var (label, shortcut, transform) in provider.EditActions)
                {
                    string caption = Lang.Text(label) + (shortcut is not null ? $" ({shortcut})" : "");   // plugin labels follow the UI language
                    items.Add(MenuAction.Command(caption, true, () =>
                    {
                        string newText = transform(new EditContext(buffer, Selection(side).Row, 0));
                        if (newText.Length > 0 && newText != buffer.Text)
                            buffer.Apply(new TextEdit(0, buffer.Text.Length, newText, caption));
                        return AfterProgrammaticEdit(side, caption);
                    }));
                }
        }
        int line = rowIndex >= 0 && rowIndex < Rows.Count ? (side == EditSide.Left ? Rows[rowIndex].Left : Rows[rowIndex].Right)?.LineNumber ?? -1 : -1;
        var docs = DocumentLines.Parse(buffer.Text);
        string current = line >= 1 && line <= docs.Count ? docs[line - 1].Text : "";
        if (line >= 1 && current.Length > 0)
        {
            var splitters = _options.LineSplitters.Where(splitter => splitter.CanSplit(buffer.Path, current)).ToArray();
            if (splitters.Length > 0)
            {
                var candidates = new HashSet<int>(selection.Lines) { line };
                items.Add(MenuAction.Separator);
                foreach (var splitter in splitters)
                {
                    var chosen = splitter;
                    int[] targets = [.. candidates.Where(n => n == line || chosen.CanSplit(buffer.Path, n <= docs.Count ? docs[n - 1].Text : "")).Order()];
                    items.Add(MenuAction.Command(
                        targets.Length > 1 ? Lang.Get("menu_split_many", Lang.Text(chosen.DisplayName), targets.Length) : Lang.Get("menu_split_one", Lang.Text(chosen.DisplayName)),
                        true, () => ApplySplitAsync(side, chosen, targets), Lang.Get("menu_split_tip")));
                }
            }
        }
        return items;
    }

    // ── manual alignment (Beyond Compare's Align With / Isolate) ──

    private bool _alignSourceIsLeft;
    private int _alignSourceLine = -1;

    /// <summary>"Align with…": remembers the selected lines of this side; the next click on the
    /// other side picks the target line (<see cref="CompleteAlignWith"/>).</summary>
    public bool BeginAlignWith(EditSide side)
    {
        var lines = Selection(side).Lines;
        if (lines.Count == 0) { _status.Text = Lang.Get("status_select_align_rows"); return false; }
        IsAwaitingAlignTarget = true;
        _alignSourceIsLeft = side == EditSide.Left;
        AlignSourceSide = side;
        _alignSourceLine = lines[0];
        _status.Text = Lang.Get("status_align_pick_target", Lang.Get(_alignSourceIsLeft ? "side_right" : "side_left"));
        return true;
    }

    /// <summary>The click on the other side: the two lines are forced side by side from now on.</summary>
    public void CompleteAlignWith(EditSide targetSide)
    {
        if (!IsAwaitingAlignTarget) return;
        IsAwaitingAlignTarget = false;
        AlignSourceSide = null;
        int targetLine = Selection(targetSide).Lines.FirstOrDefault();
        if (targetLine < 1) { _status.Text = Lang.Get("status_align_no_target"); return; }
        int left = _alignSourceIsLeft ? _alignSourceLine : targetLine;
        int right = _alignSourceIsLeft ? targetLine : _alignSourceLine;
        _alignmentHints.Add((left, right));
        _status.Text = Lang.Get("status_align_added", left, right);
        _ = RealignWithHintsAsync();
    }

    /// <summary>Marks the selected lines as standalone: never paired with a line of the other side.</summary>
    public void Isolate(EditSide side)
    {
        var lines = Selection(side).Lines;
        if (lines.Count == 0) { _status.Text = Lang.Get("status_select_isolate"); return; }
        HashSet<int> isolated = side == EditSide.Left ? _isolatedLeft : _isolatedRight;
        foreach (int line in lines) isolated.Add(line);
        _status.Text = Lang.Get("status_isolated", lines.Count);
        _ = RealignWithHintsAsync();
    }

    public void ClearAlignment()
    {
        _alignmentHints.Clear();
        _isolatedLeft.Clear();
        _isolatedRight.Clear();
        _status.Text = Lang.Get("status_align_cleared");
        _ = RealignWithHintsAsync();
    }

    /// <summary>Cancel a pending Align With (Esc key).</summary>
    public void CancelAlignWith()
    {
        if (!IsAwaitingAlignTarget) return;
        IsAwaitingAlignTarget = false;
        AlignSourceSide = null;
        _status.Text = Lang.Get("status_align_cancelled");
    }

    public bool HasAlignmentHints => _alignmentHints.Count > 0 || _isolatedLeft.Count > 0 || _isolatedRight.Count > 0;

    private async Task RealignWithHintsAsync()
    {
        if (TextFile is null || _options.Presentation is not { } presenter) return;
        try
        {
            var hints = new List<AlignmentHint>();
            foreach (var (left, right) in _alignmentHints) hints.Add(new(left, right));
            // 左右行号分开传递:合并成一个列表会把"隔离左侧第 N 行"误伤到右侧第 N 行。
            int[] isolatedLeft = [.. _isolatedLeft], isolatedRight = [.. _isolatedRight];
            int context = FilterIndex switch { 1 => 0, 2 => 3, _ => -1 };
            var presentation = await Task.Run(() => presenter.Build(TextFile.Lines, context, cancellationToken: default, hints: hints, isolatedLeftLines: isolatedLeft, isolatedRightLines: isolatedRight));
            Session!.State.SetPresentation(presentation);
            RowsSet?.Invoke(presentation.Rows, false);
            PresentationSet?.Invoke();
            _status.Hunk = Lang.Get("hunks_count", presentation.Hunks.Count);
            EditStateChanged?.Invoke();
        }
        catch (Exception ex) { _status.Text = Lang.Get("status_align_failed", Lang.Text(ex.Message)); }
    }
}
