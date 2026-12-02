using ModularDiff.Presentation.Abstractions;
using ModularDiff.Presentation.Options;
using ModularDiff.Presentation.Text;
using ModularDiff.Presentation.Tabs;

namespace ModularDiff.Presentation.Editing;

/// <summary>
/// What may be done to the text on screen — save a side, undo and redo, copy a difference block
/// or all of them to the other side — and the guard that asks before unsaved edits are left
/// behind. The work itself is the text's (<see cref="TextViewModel"/>); this is the state the
/// toolbar binds to and the commands it calls.
/// </summary>
public sealed partial class EditingViewModel : ObservableObject
{
    private readonly StatusBarViewModel _status;
    private readonly TextViewModel _text;
    private readonly CompareOptionsViewModel _options;
    private readonly IDialogService _dialogs;

    public EditingViewModel(StatusBarViewModel status, TextViewModel text, CompareOptionsViewModel options, IDialogService dialogs)
    {
        _status = status; _text = text; _options = options; _dialogs = dialogs;
    }

    // ── bound state ──

    [ObservableProperty] private bool _canSaveLeft;
    [ObservableProperty] private bool _canSaveRight;
    [ObservableProperty] private bool _canSaveAll;
    [ObservableProperty] private bool _canUndo;
    [ObservableProperty] private bool _canRedo;
    [ObservableProperty] private bool _canMergeHunk;
    [ObservableProperty] private bool _canCopyAllHunks;

    // ── context, set by the owner ──

    /// <summary>A text tab is what the window shows (the folder view otherwise).</summary>
    public bool IsTextViewActive { get; set; }

    /// <summary>A folder sync holds the window: no edit may start, nothing is saved meanwhile.</summary>
    public bool IsSyncActive { get => _text.IsSyncActive; set => _text.IsSyncActive = value; }

    /// <summary>A folder comparison is loaded: saving a file means the folder view's rows are stale.</summary>
    public bool HasFolderResult { get; set; }

    /// <summary>A failed save is reported in the status line only (a test answers dialogs itself).</summary>
    public bool SuppressErrorDialog { get; set; }

    public bool IsSaving { get; private set; }
    public bool HasDirtyBuffers => _text.HasDirtyBuffers;

    /// <summary>Recomputes what the toolbar offers and what the status strip says about the edit
    /// state: from the text on screen, the tab that is active, and the tabs with unsaved edits.</summary>
    public void RefreshState(bool hasDirtyTabs = false, bool isBlankSession = false)
    {
        bool text = IsTextViewActive && !IsSyncActive;
        IEditBuffer? left = _text.LeftBuffer, right = _text.RightBuffer;
        // Path-bar Save Left/Right sit next to the address boxes; disabled on the folder tab
        // so directory roots are not paired with file-buffer save actions.
        CanSaveLeft = text && left is not null && !IsSaving && !IsSyncActive;
        CanSaveRight = text && right is not null && !IsSaving && !IsSyncActive;
        CanSaveAll = text && (left is not null || right is not null) && !IsSaving && !IsSyncActive;
        CanUndo = text && _text.ActiveBuffer?.CanUndo == true;
        CanRedo = text && _text.ActiveBuffer?.CanRedo == true;
        CanMergeHunk = text && _text.CanMergeCurrentBlock;
        CanCopyAllHunks = text && _text.CanMergeAllBlocks;

        _text.RefreshTitles();
        if (!text)
        {
            _status.EditStatus = hasDirtyTabs ? Lang.Get("edit_status_dirty_tabs") : Lang.Get("edit_status_folder");
            _status.EditStatusToolTip = hasDirtyTabs ? Lang.Get("edit_status_dirty_tabs_tip") : Lang.Get("edit_status_folder_tip");
        }
        else
        {
            _status.EditStatus = isBlankSession ? ""
                : left is null ? Lang.Get("edit_status_readonly")
                : HasDirtyBuffers ? Lang.Get("edit_status_dirty")
                : Lang.Get("edit_status_saved");
            _status.EditStatusToolTip = left is null ? Lang.Get("readonly_tooltip") : Lang.Get("dirty_tooltip");
        }

        // File facts for the status bar: line counts, encoding and line-ending style per side.
        // Cleared on the folder tab so directory view does not keep the last file's stats.
        if (!IsTextViewActive || left is null || right is null) { _status.FileStats = ""; return; }
        static string Describe(IEditBuffer buffer) =>
            Lang.Get("file_stats_lines", DocumentLines.Parse(buffer.Text).Count.ToString("N0"), buffer.Snapshot().Encoding.Name,
                buffer.NewLine == "\r\n" ? "CRLF" : buffer.NewLine == "\r" ? "CR" : "LF");
        _status.FileStats = Lang.Get("file_stats", Describe(left), Describe(right));
    }

    // ── commands ──

    [RelayCommand] private Task SaveLeftAsync() => SaveBuffersAsync([_text.LeftBuffer]);
    [RelayCommand] private Task SaveRightAsync() => SaveBuffersAsync([_text.RightBuffer]);
    [RelayCommand] private Task SaveAllAsync() => SaveBuffersAsync([_text.LeftBuffer, _text.RightBuffer]);

    [RelayCommand] private Task UndoAsync() => _text.HistoryAsync(_text.ActiveSide, redo: false);
    [RelayCommand] private Task RedoAsync() => _text.HistoryAsync(_text.ActiveSide, redo: true);

    [RelayCommand] private Task CopyLeftToRightAsync() => _text.CopyBlockAsync(toRight: true);
    [RelayCommand] private Task CopyRightToLeftAsync() => _text.CopyBlockAsync(toRight: false);
    [RelayCommand] private Task CopyAllLeftAsync() => _text.CopyAllBlocksAsync(toRight: false);
    [RelayCommand] private Task CopyAllRightAsync() => _text.CopyAllBlocksAsync(toRight: true);

    // ── saving ──

    /// <summary>Writes the dirty buffers (and those whose file is gone) to their files, then
    /// compares the buffers again. Returns whether nothing failed.</summary>
    public async Task<bool> SaveBuffersAsync(IEnumerable<IEditBuffer?> buffers)
    {
        if (IsSyncActive || IsSaving || _options.Storage is not { } storage) return false;
        IsSaving = true; RefreshState();
        int count = 0;
        try
        {
            foreach (IEditBuffer buffer in buffers.OfType<IEditBuffer>().Distinct())
            {
                BufferSnapshot snapshot = buffer.Snapshot();
                if (!buffer.IsDirty && snapshot.Disk.Exists) continue;
                DiskStamp disk = await storage.SaveAsync(snapshot);
                buffer.AcceptSave(snapshot, disk); count++;
            }
            if (HasFolderResult && count > 0) _status.FolderSummaryToolTip = Lang.Get("folder_saved_tip");
            await _text.RecompareBuffersAsync(debounce: false);
            _status.Text = count == 0 ? Lang.Get("status_nothing_to_save") : Lang.Get("status_saved_count", count);
            return true;
        }
        catch (Exception ex)
        {
            _status.Text = Lang.Get("status_saved_partial", count, Lang.Text(ex.Message));
            if (!SuppressErrorDialog) _dialogs.Inform(_status.Text, Lang.Get("dlg_save_failed_title"), DialogIcon.Warning);
            return false;
        }
        finally
        {
            IsSaving = false; RefreshState();
        }
    }

    /// <summary>Before unsaved edits are left behind — another pair is compared, the window closes —
    /// ask: save them, drop them, or stay. Hex edits live in the view's pane and are covered too.
    /// Returns whether the caller may go on.</summary>
    public async Task<bool> CanLeaveEditsAsync()
    {
        if (IsSaving) { _status.Text = Lang.Get("status_saving_wait"); return false; }
        bool hexDirty = _text.BinaryView?.IsHexDirty == true;
        if (!HasDirtyBuffers && !hexDirty) return true;
        DialogAnswer choice = _dialogs.Ask(
            hexDirty && !HasDirtyBuffers ? Lang.Get("dlg_unsaved_hex") : Lang.Get("dlg_unsaved_text"),
            Lang.Get("dlg_unsaved_title"), DialogButtons.YesNoCancel, DialogIcon.Warning);
        if (choice == DialogAnswer.No) return true;
        if (choice != DialogAnswer.Yes) return false;
        // 文本与十六进制编辑一并保存 —— hex 修改也要在离开/关闭提示内,不能静默丢弃。
        bool saved = await SaveBuffersAsync([_text.LeftBuffer, _text.RightBuffer]) && !HasDirtyBuffers;
        if (hexDirty && _text.BinaryView is { } binary) saved = binary.SaveHex() && saved;
        return saved;
    }
}
