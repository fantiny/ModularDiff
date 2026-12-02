using System.IO;
using ModularDiff.Presentation.Abstractions;
using ModularDiff.Presentation.Text;
using ModularDiff.Presentation.Tabs;

namespace ModularDiff.Presentation.Comparison;

public sealed partial class ComparisonViewModel
{
    // ── the tabs ──

    /// <summary>The tab whose bytes the window-wide hex or picture pane holds (unsaved hex edits live there).</summary>
    private TextSessionViewModel? _binarySession;
    private bool _binaryIsPicture;
    private bool _tabCloseBusy;
    private bool _activatingProgrammatically;

    private void BindBinaryView(TextSessionViewModel session)
    {
        _binarySession = session;
        _binaryIsPicture = session.Surface == TextSurfaceMode.Picture;
    }

    /// <summary>Root comparison done: a file pair is on screen as a tab, a folder comparison sends
    /// the window to the folder view. Session management stays out of the compare itself.</summary>
    public async Task CompareAndTrackSessionAsync()
    {
        await CompareAsync();
        if (Text.FileResult is not null && RootRequest is not null && !Directory.Exists(RootRequest.LeftPath))
        {
            var session = Tabs.FindOrAdopt(RootRequest.LeftPath, RootRequest.RightPath);
            if (Text.Session is { } loaded && !ReferenceEquals(loaded, session))
            {
                session.TakeOver(loaded);
                Text.Adopt(session);
            }
            IsTextView = true; RefreshChrome();
            await ActivateSessionAsync(session);
            if (session.TextFile is { IsBinary: true }) BindBinaryView(session);
        }
        else if (FolderResult is not null && Tabs.Active is not null) SwitchToFolderView();
    }

    /// <summary>The strip's selection moved to a tab: put it on screen.</summary>
    private async void OnTabActivated(TextSessionViewModel session)
    {
        if (_activatingProgrammatically) return;
        try { await SwitchToSessionAsync(session); }
        catch (Exception ex) { _status.Text = Lang.Text(ex.Message); }
    }

    private void Activate(TextSessionViewModel? session)
    {
        _activatingProgrammatically = true;
        try { Tabs.Active = session; }
        finally { _activatingProgrammatically = false; }
    }

    /// <summary>Marks the tab as the active one and shows the file view without going through the strip.</summary>
    public async Task ActivateSessionAsync(TextSessionViewModel session)
    {
        if (!ReferenceEquals(Tabs.Active, session)) Activate(session);
        await SwitchToSessionAsync(session);
    }

    /// <summary>Puts a tab on screen. A tab that is already on screen is only revealed (the strip may
    /// have scrolled away from it); one that was left before is restored from its own state; one that
    /// was created for a pair but never loaded gets its content now.</summary>
    public async Task SwitchToSessionAsync(TextSessionViewModel session)
    {
        if (IsTextView && ReferenceEquals(session, Text.Session) && session.FileResult is not null)
        {
            Text.RequestTabReveal();
            return;
        }
        await ShowSessionAsync(session);
        Text.RequestTabReveal();
        // Load content only when the session has no cached results (a freshly created tab whose
        // pair is already known; tabs with content just restore their state).
        if (session.FileResult is null && File.Exists(session.LeftPath) && File.Exists(session.RightPath))
            await LoadSessionContentAsync(session);
    }

    /// <summary>Puts one tab back on screen: its panes, titles, paths and indicators.</summary>
    public async Task ShowSessionAsync(TextSessionViewModel session)
    {
        await Text.ShowSessionAsync(session, ReferenceEquals(_binarySession, session), _binaryIsPicture);
        LeftPath = session.LeftPath; RightPath = session.RightPath;
        RememberCommitted(session.LeftPath, session.RightPath);
        IsTextView = true;
        RefreshSummary(); RefreshEditState();
        CanOpenSelected = false;
        CanNavigateFiles = FolderResult is not null;
        CanExport = session.FileResult is not null && !Text.IsDraft;
    }

    /// <summary>Content for a freshly created tab: while a folder comparison is loaded the pair
    /// opens as a text tab inside it (a root compare would wipe the Folder tab); otherwise the pair
    /// becomes the root comparison.</summary>
    private async Task LoadSessionContentAsync(TextSessionViewModel session)
    {
        if (FolderResult is not null && RootRequest is not null)
        {
            await LoadPairAsync(session.LeftPath, session.RightPath, PairCaption.Of(session.LeftPath, session.RightPath), knownError: null, sourceNode: session.SourceNode);
            return;
        }
        LeftPath = session.LeftPath; RightPath = session.RightPath;
        await CompareAndTrackSessionAsync();
    }

    /// <summary>Folder tab owns the directory roots. File tabs temporarily overwrite the path
    /// boxes; switching back must restore the comparison roots (not the last opened file).</summary>
    private void RestoreFolderPathBar()
    {
        if (FolderResult is null) return;
        LeftPath = FolderResult.LeftPath;
        RightPath = FolderResult.RightPath;
        RememberCommitted(FolderResult.LeftPath, FolderResult.RightPath);
    }

    /// <summary>Back to the folder view: no tab is active, the path bar shows the roots, the file-only
    /// indicators are cleared. (Alt+Left, the Folder tab, and the end of a tab close.)</summary>
    public void SwitchToFolderView()
    {
        if (Tabs.Active is not null) Activate(null);
        IsTextView = false;
        RefreshChrome();
    }

    [RelayCommand] private void ShowFolderView() => SwitchToFolderView();

    /// <summary>A new "new comparison" tab, blank, and active.</summary>
    [RelayCommand] private async Task NewTabAsync() => await CreateTextTabAsync("", "");

    public async Task CreateTextTabAsync(string left, string right)
    {
        var session = Tabs.Create(left, right);
        await ActivateSessionAsync(session);
    }

    /// <summary>关闭一个文本标签页;返回是否真的关闭(取消/保存失败返回 false,批量关闭据此中止)。</summary>
    public async Task<bool> CloseTabAsync(TextSessionViewModel session)
    {
        if (_tabCloseBusy) return false;   // 连点 × 或与批量关闭并发时的重入保护
        _tabCloseBusy = true;
        try
        {
            // Unsaved byte edits live in the window-wide hex pane that belongs to this tab: closing
            // the tab would drop them, so ask first (text edits are covered by the prompt below).
            if (ReferenceEquals(_binarySession, session) && !_binaryIsPicture && Text.BinaryView?.IsHexDirty == true)
            {
                if (!await CanLeaveEditsAsync()) return false;
                Text.BinaryView.DiscardHexEdits();   // "discard" (after "save" the pane is no longer dirty and this is a no-op)
            }
            if (ReferenceEquals(_binarySession, session)) _binarySession = null;
            if (session.IsDirty)
            {
                DialogAnswer choice = _dialogs.Ask(Lang.Get("dlg_unsaved_tab", session.Title), Lang.Get("dlg_unsaved_title"), DialogButtons.YesNoCancel, DialogIcon.Warning);
                if (choice == DialogAnswer.Cancel) return false;
                if (choice == DialogAnswer.Yes)
                {
                    await ActivateSessionAsync(session);
                    // 保存失败必须中止关闭:SaveBuffers 返回 false 时弹窗已承诺"编辑仍保留",
                    // 无条件移除 session 会把唯一的缓冲区引用丢掉(数据丢失路径)。
                    if (!await Editing.SaveBuffersAsync([session.LeftBuffer, session.RightBuffer])) return false;
                }
            }
            if (ReferenceEquals(Tabs.Active, session)) Activate(null);
            Tabs.Remove(session);
            if (Tabs.Sessions.Count > 0) await ActivateSessionAsync(Tabs.Sessions[^1]);
            else SwitchToFolderView();
            return true;
        }
        finally { _tabCloseBusy = false; }
    }

    [RelayCommand] private Task<bool> CloseTab(TextSessionViewModel? session) =>
        session is null ? Task.FromResult(false) : CloseTabAsync(session);

    /// <summary>关闭除指定标签外的全部文本标签;任一保存提示被取消则中止后续。</summary>
    public async Task CloseOtherTabsAsync(TextSessionViewModel keep)
    {
        foreach (var session in Tabs.Sessions.Where(candidate => !ReferenceEquals(candidate, keep)).ToArray())
            if (!await CloseTabAsync(session)) return;
        if (Tabs.Sessions.Contains(keep) && !ReferenceEquals(Tabs.Active, keep)) await ActivateSessionAsync(keep);
    }

    [RelayCommand] private Task CloseOtherTabs(TextSessionViewModel? keep) =>
        keep is null ? Task.CompletedTask : CloseOtherTabsAsync(keep);

    /// <summary>关闭全部文本标签,然后保留一个两侧空白的比较页(浏览器习惯)。</summary>
    public async Task CloseAllTabsAsync()
    {
        foreach (var session in Tabs.Sessions.ToArray())
            if (!await CloseTabAsync(session)) return;
        await CreateTextTabAsync("", "");
    }

    [RelayCommand] private Task CloseAllTabs() => CloseAllTabsAsync();
}
