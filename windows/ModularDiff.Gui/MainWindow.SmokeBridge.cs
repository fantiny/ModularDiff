using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ModularDiff.Contracts;
using ModularDiff.Gui.Controls;
using ModularDiff.Core;
using ModularDiff.Presentation.Tabs;

namespace ModularDiff.Gui;

// The smoke runs (MainWindow.*Smoke.cs) drive the window the way a user would and then look at its
// state. The state lives in the view models now; these are the names the runs read it under.
// Nothing outside the smoke runs uses this file.
public partial class MainWindow
{
    private ComparisonViewModel Comparison => ViewModel.Comparison;
    private StatusBarViewModel Status => ViewModel.Status;
    private IReadOnlyList<FolderNode> FolderRows => Folder.Rows;

    private IEditBuffer? _leftBuffer => Text.LeftBuffer;
    private IEditBuffer? _rightBuffer => Text.RightBuffer;
    private Task _editTask => Text.EditTask;
    private bool HasDirtyBuffers => Text.HasDirtyBuffers;
    private int _currentHunk { get => Text.CurrentHunk; set => Text.CurrentHunk = value; }
    private ComparisonResult? _folderResult => Comparison.FolderResult;
    private ComparisonResult? _fileResult => Text.FileResult;
    private FileComparison? _textFile => Text.TextFile;
    private TextPresentation? _presentation => Text.Presentation;
    private FolderTree? _tree => Comparison.Tree;
    private ComparisonRequest? _rootRequest => Comparison.RootRequest;
    private PluginCatalog _plugins => App.Plugins;
    private System.Collections.ObjectModel.ObservableCollection<TextSessionViewModel> _textSessions => Comparison.Tabs.Sessions;
    private TextSessionViewModel? _activeSession => Comparison.Tabs.Active;
    private FolderNode? _currentNode { get => Text.SourceNode; set => Text.SourceNode = value; }
    private DiffPane? _activePane { get => Pane(Text.ActiveSide); set => Text.ActiveSide = value is null ? Text.ActiveSide : Side(value); }
    private TextSessionViewModel? _binarySession => Comparison.BinarySession;
    private bool _binaryIsPicture => Comparison.BinarySessionIsPicture;

    private void HistoryRequested(DiffPane pane, bool redo) => _ = Text.HistoryAsync(Side(pane), redo);
    private Task NavigateHunk(int direction) => Text.NavigateHunkAsync(direction);
    private Task CopyBlock(bool toRight) => Text.CopyBlockAsync(toRight);
    private Task CopyAllBlocks(bool toRight) => Text.CopyAllBlocksAsync(toRight);
    private Task CopySelectionToSide(bool toRight) => Text.CopySelectionAsync(toRight);
    private Task<bool> SaveBuffers(IEnumerable<IEditBuffer?> buffers) => Comparison.Editing.SaveBuffersAsync(buffers);
    private Task<bool> CanLeaveEdits() => Comparison.CanLeaveEditsAsync();
    private Task CompareAsync() => Comparison.CompareAsync();
    private Task CommitPathBarAsync() => Comparison.CommitPathBarAsync();
    private Task SwitchToSession(TextSessionViewModel session) => Comparison.SwitchToSessionAsync(session);
    private Task CloseAllTabs() => Comparison.CloseAllTabsAsync();
    private Task CloseOtherTabs(TextSessionViewModel keep) => Comparison.CloseOtherTabsAsync(keep);
    private Task OpenNode(FolderNode node) => Comparison.OpenNodeAsync(node);
    private Task RebuildPresentation(CancellationToken token = default) => Text.BuildPresentationAsync(token);
    private Task ReplaceNext() => Text.ReplaceAsync(all: false);
    private Task ReplaceAllClick(object sender, RoutedEventArgs e) => Text.ReplaceAsync(all: true);
    private Task RealignClick(object sender, RoutedEventArgs e) => Text.RealignAsync();
    private Task FormatSideClick(object sender, RoutedEventArgs e) => Text.FormatSideAsync();
    private Task ApplySplit(DiffPane pane, ILineSplitter splitter, int[] targets) => Text.ApplySplitAsync(Side(pane), splitter, targets);
    private void ClearEditors() => Text.DetachScreen();
    private Task RefreshAfterSync() => Comparison.RefreshAfterSyncAsync();
    private void SetView(bool text)
    {
        if (text) Comparison.IsTextView = true;
        else Comparison.SwitchToFolderView();
    }
    private SyncSafetyContext SafetyContext => ViewModel.Sync.SafetyContext;
    private IReadOnlyList<string> SyncPaths(bool batch) => ViewModel.Sync.SyncPaths(batch);

    /// <summary>A comparison made by the run itself, shown as the root comparison.</summary>
    private void ShowSynthetic(ComparisonResult result, FolderTree tree, ComparisonRequest request) => Comparison.ShowSynthetic(result, tree, request);

    // ── the tab strip's chrome ──

    private const double MinTabWidth = 110;
    private double TabWidthLimit => Math.Max(FolderTab.ActualWidth, MinTabWidth);

    private ListBoxItem? TabButtonOf(TextSessionViewModel session) =>
        TabList.ItemContainerGenerator.ContainerFromItem(session) as ListBoxItem;

    private TextBlock? TabCaptionOf(TextSessionViewModel session)
    {
        if (TabButtonOf(session) is not { } container) return null;
        return FindChildren<TextBlock>(container).FirstOrDefault(text => Behaviors.FittedText.GetSource(text) is not null);
    }

    private static IEnumerable<T> FindChildren<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
            if (child is T typed) yield return typed;
            foreach (T found in FindChildren<T>(child)) yield return found;
        }
    }
}
