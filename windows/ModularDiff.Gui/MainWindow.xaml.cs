using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using ModularDiff.Gui.Behaviors;
using ModularDiff.Gui.Controls;
using ModularDiff.Presentation.Abstractions;

namespace ModularDiff.Gui;

/// <summary>
/// The main window: its XAML and the glue only a window can do. Everything it shows and everything
/// a command does lives in <see cref="MainViewModel"/> and its parts; the XAML binds to them. What
/// is left here needs the controls themselves: the panes report their caret and selection to the
/// view model, the view model's visual requests (a row to reveal, a caret to place, a menu to show)
/// are carried out, scrolling is kept in step, the layout is rearranged, and the binary panes load
/// their bytes and pixels (<see cref="IBinaryViewHost"/>).
/// </summary>
public partial class MainWindow : Window, IBinaryViewHost
{
    private readonly string[] _arguments;
    private IServiceScope? _scope;   // the view model graph this window was made from; disposed with the window
    private MainViewModel ViewModel => (MainViewModel)DataContext;
    private FolderViewModel Folder => ViewModel.Folder;
    private TextViewModel Text => ViewModel.Comparison.Text;
    private static int _windowCount;
    private bool _syncText, _allowClose, _closingPrompt;

    public MainWindow(string[] arguments, MainViewModel viewModel, IWindowService windows)
    {
        _arguments = arguments;
        InitializeComponent();
        DataContext = viewModel;   // the XAML binds to the view model from here on
        int cascade = Interlocked.Increment(ref _windowCount) - 1;   // 新窗口级联偏移，避免完全叠加难发现
        Left = 70 + (cascade % 12) * 36; Top = 46 + (cascade % 12) * 30;
        viewModel.Comparison.Text.BinaryView = this;   // the hex and picture panes are this window's
        viewModel.Comparison.Editing.SuppressErrorDialog = arguments.Contains("--edit-smoke-test");
        viewModel.Comparison.LeftPath = Arg("--left") ?? ""; viewModel.Comparison.RightPath = Arg("--right") ?? "";

        // The panes report what the user does in them.
        LeftCode.EditRequested += (pane, edit) => Text.ApplyEdit(EditSide.Left, edit);
        RightCode.EditRequested += (pane, edit) => Text.ApplyEdit(EditSide.Right, edit);
        LeftCode.HistoryRequested += (_, redo) => Forget(Text.HistoryAsync(EditSide.Left, redo));
        RightCode.HistoryRequested += (_, redo) => Forget(Text.HistoryAsync(EditSide.Right, redo));
        LeftCode.GotKeyboardFocus += (_, _) => Text.ActiveSide = EditSide.Left;
        RightCode.GotKeyboardFocus += (_, _) => Text.ActiveSide = EditSide.Right;
        LeftCode.SplitMenuRequested += ShowEditorMenu;
        RightCode.SplitMenuRequested += ShowEditorMenu;
        LeftCode.SelectionChanged += ReportSelection;
        RightCode.SelectionChanged += ReportSelection;
        LeftCode.ViewChanged += CodeScrolled; RightCode.ViewChanged += CodeScrolled;
        LeftCode.RowSelected += index => RowSelected(LeftCode, index);
        RightCode.RowSelected += index => RowSelected(RightCode, index);
        LeftCode.ExpandContext += () => Text.FilterIndex = 0;
        RightCode.ExpandContext += () => Text.FilterIndex = 0;
        Overview.NavigateRequested += source => Text.NavigateSource(source);

        // The folder lists show the view model's selection and rows.
        LeftFolders.Selection = Folder.Left; RightFolders.Selection = Folder.Right;
        Folder.RowsChanged += (_, _) => { LeftFolders.SetRows(Folder.Rows); RightFolders.SetRows(Folder.Rows); };
        Folder.FilterChanged += (_, _) => ScrollFoldersToTop();
        Folder.RevealRequested += node => { LeftFolders.ScrollIntoView(node); RightFolders.ScrollIntoView(node); };
        LeftFolders.ContextMenuOpening += FolderMenuOpening;
        RightFolders.ContextMenuOpening += FolderMenuOpening;

        // What the view model asks of the view.
        Text.RowsSet += (rows, reset) => { _syncText = true; LeftCode.SetRows(rows, reset); RightCode.SetRows(rows, reset); _syncText = false; };
        Text.PresentationSet += () => Overview.SetPresentation(Text.Presentation);
        Text.BuffersAttached += AttachPaneBuffers;
        Text.Cleared += ClearPanes;
        Text.CaretSet += ApplyCaret;
        Text.RowRevealRequested += row => { LeftCode.SelectRow(row); RightCode.SelectRow(row); LeftCode.Focus(); };
        Text.RowSelectionRequested += row => { LeftCode.SelectRow(row); RightCode.SelectRow(row); };
        Text.RowSyncRequested += side => SyncRowFrom(side);
        Text.OffsetsRestoreRequested += (left, right) => { LeftCode.SetVerticalOffset(left); RightCode.SetVerticalOffset(right); };
        Text.ColumnSelectionRequested += (side, first, last) => Pane(side).SelectColumn(first, last, 0, int.MaxValue);
        Text.TabRevealRequested += BringActiveTabIntoView;
        Text.CaretPreserveRequested += side => Pane(side).SetCaret(Pane(side).CaretOffset, extend: true);
        Text.HexOffsetRequested += offset => Hex.GoToOffset(offset);
        Text.PropertyChanged += TextPropertyChanged;
        ViewModel.Comparison.PathErrorReported += (atRight, reason) => ShowPathError(atRight ? RightPath : LeftPath, reason);
        ViewModel.Comparison.FocusRequested += Focus;
        Text.FocusRequested += Focus;
        ViewModel.Theme.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ThemeViewModel.IsDark)) ApplyTheme(); };
        Hex.MouseRightButtonUp += HexContextMenu;

        ApplyTextSettings();
        ApplyTheme();
        Lang.Changed += LocalizeUI;   // shared catalog; every later switch re-applies the whole window
        Closing += EditorClosing;
        Closed += (_, _) => { Lang.Changed -= LocalizeUI; viewModel.Dispose(); _scope?.Dispose(); };
        LocalizeUI();
        ReportDeclarativeFileIssues();

        if (double.TryParse(Arg("--smoke-width"), out double width)) Width = Math.Max(MinWidth, width);
        if (arguments.Contains("--filter-smoke-test")) Loaded += FilterSmokeTest;
        else if (arguments.Contains("--sync-smoke-test")) Loaded += SyncSmokeTest;
        else if (arguments.Contains("--edit-smoke-test")) Loaded += EditSmokeTest;
        else if (arguments.Contains("--smoke-test")) Loaded += SmokeTest;
        else if (arguments.Contains("--auto-compare")) Loaded += async (_, _) =>
        {
            try { await ViewModel.Comparison.CompareAndTrackSessionAsync(); }
            catch (Exception ex) { System.IO.File.WriteAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "md-crash.log"), ex.ToString()); ViewModel.Status.Text = Lang.Get("status_auto_compare_failed", Lang.Text(ex.Message)); }
        };
        if (arguments.Contains("--wrap")) Text.WordWrap = true;
    }

    private string? Arg(string name) { int i = Array.IndexOf(_arguments, name); return i >= 0 && i + 1 < _arguments.Length ? _arguments[i + 1] : null; }

    /// <summary>The composition root hands over the scope the view model was built from.</summary>
    public void Owns(IServiceScope scope) => _scope = scope;

    /// <summary>A request the pane made that runs to its end on its own; its failures are reported by the view model.</summary>
    private static void Forget(Task task) => _ = task;

    private static EditSide Side(DiffPane pane) => pane.IsLeft ? EditSide.Left : EditSide.Right;
    private DiffPane Pane(EditSide side) => side == EditSide.Left ? LeftCode : RightCode;

    // ── the panes report to the view model ──

    private void ReportSelection(DiffPane pane) =>
        Text.ReportSelection(Side(pane), pane.CaretOffset, pane.SelectionAnchor, pane.SelectedSourceLines(), pane.SelectedRow);

    /// <summary>A row was selected in one pane: the other follows, and the hunk counter with them.</summary>
    private void RowSelected(DiffPane source, int index)
    {
        if (!ReferenceEquals(source, LeftCode)) LeftCode.SelectRow(index, false);
        if (!ReferenceEquals(source, RightCode)) RightCode.SelectRow(index, false);
        Text.SelectRow(index);
    }

    private void CodeScrolled(DiffPane source)
    {
        if (_syncText) return;
        var other = ReferenceEquals(source, LeftCode) ? RightCode : LeftCode;
        _syncText = true;
        other.SetVerticalOffset(source.VerticalOffset);
        if (Text.LockHorizontal) other.SetHorizontalOffset(source.HorizontalOffset);
        _syncText = false; UpdateOverview();
        // Where each pane is scrolled belongs to the tab on screen: the view model restores it when the tab is shown again.
        if (Text.Session is { } session) { session.LeftVOffset = LeftCode.VerticalOffset; session.RightVOffset = RightCode.VerticalOffset; }
    }

    private void UpdateOverview()
    {
        if (Text.Presentation is not { Rows.Count: > 0 } presentation) return;
        int first = Math.Clamp(LeftCode.FirstVisibleRow, 0, presentation.Rows.Count - 1);
        int last = Math.Clamp(LeftCode.LastVisibleRow, 0, presentation.Rows.Count - 1);
        Overview.SetViewport(presentation.Rows[first].SourceIndex, presentation.Rows[last].SourceIndex);
    }

    private void SyncRowFrom(EditSide side)
    {
        int row = Pane(side).SelectedRow;
        LeftCode.SelectRow(row, false); RightCode.SelectRow(row, false);
        Text.SelectRow(row);
    }

    // ── the view model's requests ──

    private void AttachPaneBuffers()
    {
        LeftCode.AttachBuffer(Text.LeftBuffer); RightCode.AttachBuffer(Text.RightBuffer);
    }

    private void ClearPanes()
    {
        LeftCode.SetRows([]); RightCode.SetRows([]); Overview.SetPresentation(null);
        ((IBinaryViewHost)this).HideBinary();
    }

    private void ApplyCaret(CaretRequest request)
    {
        DiffPane pane = Pane(request.Side);
        if (request.Focus) pane.Focus();
        pane.SetCaret(request.Offset, request.Extend);
    }

    private void Focus(FocusTarget target)
    {
        switch (target)
        {
            case FocusTarget.Find: FindBox.Focus(); FindBox.SelectAll(); break;
            case FocusTarget.Replace: ReplaceBox.Focus(); ReplaceBox.SelectAll(); break;
            case FocusTarget.FolderSearch: FolderSearch.Focus(); FolderSearch.SelectAll(); break;
            case FocusTarget.LeftPane: LeftCode.Focus(); break;
            case FocusTarget.RightPane: RightCode.Focus(); break;
            case FocusTarget.LeftPath: LeftPath.Focus(); break;
            case FocusTarget.RightPath: RightPath.Focus(); break;
        }
    }

    /// <summary>With more tabs than fit, the strip scrolls sideways: bring the tab that just became
    /// active into view (after the layout pass that positions it).</summary>
    private void BringActiveTabIntoView()
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (TabList.SelectedItem is { } selected && TabList.ItemContainerGenerator.ContainerFromItem(selected) is ListBoxItem container)
                container.BringIntoView();
        }));
    }

    private void ApplyTextSettings()
    {
        LeftCode.WrapLines = RightCode.WrapLines = Text.WordWrap;
        LeftCode.ShowEndings = RightCode.ShowEndings = Text.ShowEndings;
        LeftCode.SyntaxHighlighter = RightCode.SyntaxHighlighter = Text.SyntaxHighlighter;
    }

    /// <summary>The view model's display state changed: what only a control can do with it is done here.</summary>
    private void TextPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(TextViewModel.WordWrap):
                LeftCode.WrapLines = RightCode.WrapLines = Text.WordWrap; break;
            case nameof(TextViewModel.ShowEndings):
                LeftCode.ShowEndings = RightCode.ShowEndings = Text.ShowEndings;
                LeftCode.InvalidateVisual(); RightCode.InvalidateVisual(); break;
            case nameof(TextViewModel.CodeFontSize):
                _syncText = true; LeftCode.Zoom(Text.CodeFontSize); RightCode.Zoom(Text.CodeFontSize); _syncText = false; UpdateOverview(); break;
            case nameof(TextViewModel.SyntaxHighlighter):
                LeftCode.SyntaxHighlighter = RightCode.SyntaxHighlighter = Text.SyntaxHighlighter; break;
            case nameof(TextViewModel.IsReplaceVisible):
                if (Text.IsReplaceVisible) { ReplaceBox.Focus(); ReplaceBox.SelectAll(); } break;
            case nameof(TextViewModel.IsOverUnder):
                ArrangeLayout(Text.IsOverUnder); break;
            case nameof(TextViewModel.IsAwaitingAlignTarget):
                WireAlignTarget(); break;
        }
    }

    private void ApplyTheme()
    {
        Controls.Theme.SetDark(ViewModel.Theme.IsDark);
        Background = Controls.Theme.WindowBackground;
        LeftCode.InvalidateVisual(); RightCode.InvalidateVisual();
    }

    /// <summary>Applies the active language to the whole window: everything declared in XAML (Loc keys),
    /// the folder rows (their tooltips read the language at binding time), and — through the view
    /// model, on Lang.Changed — every text computed from state.</summary>
    private void LocalizeUI()
    {
        Loc.Apply(this);
        LeftFolders.Refresh(); RightFolders.Refresh();
    }

    /// <summary>Surfaces grammar/theme/language file load errors to the user instead of silently
    /// skipping them — each engine reports file, line, column so problems are immediately fixable.</summary>
    private void ReportDeclarativeFileIssues()
    {
        var issues = new List<string>(ViewModel.DeclarativeIssues);
        issues.AddRange(Controls.Theme.LoadDiagnostics);
        if (issues.Count == 0) return;
        ViewModel.Status.Text = Lang.Get("status_declarative_failed", issues.Count);
        ViewModel.Dialogs.Inform(Lang.Get("dlg_declarative_body", string.Join("\n  ", issues)), Lang.Get("dlg_declarative_title"), DialogIcon.Warning);
    }

    /// <summary>Reports a rejected path where it happened: status bar plus a tooltip that opens at
    /// once on the offending box (a status line at the bottom of the window is easy to miss).</summary>
    private void ShowPathError(TextBox box, string reason)
    {
        ViewModel.Status.Text = reason;
        var hint = (ToolTip)FindResource("PathErrorTip");
        hint.Content = reason;
        hint.PlacementTarget = box;
        box.Focus(); box.SelectAll();
        hint.IsOpen = true;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
        timer.Tick += (_, _) => { timer.Stop(); hint.IsOpen = false; };
        timer.Start();
    }

    // ── manual alignment: "Align with…" waits for a click on the other pane ──

    private void WireAlignTarget()
    {
        LeftCode.MouseLeftButtonUp -= AlignTargetClicked;
        RightCode.MouseLeftButtonUp -= AlignTargetClicked;
        if (!Text.IsAwaitingAlignTarget) return;
        DiffPane target = Text.AlignSourceSide == EditSide.Left ? RightCode : LeftCode;
        target.MouseLeftButtonUp += AlignTargetClicked;
    }

    private void AlignTargetClicked(object sender, MouseButtonEventArgs e)
    {
        if (!Text.IsAwaitingAlignTarget) return;
        e.Handled = true;
        Text.CompleteAlignWith(Side((DiffPane)sender));
    }

    // ── the over-under layout ──

    private void ArrangeLayout(bool overUnder)
    {
        var grid = TextGrid;
        grid.ColumnDefinitions.Clear(); grid.RowDefinitions.Clear();
        if (overUnder)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 100 });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 100 });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetColumn(LeftCodeScroll, 0); Grid.SetRow(LeftCodeScroll, 0);
            Grid.SetColumn(TextSplitter, 1); Grid.SetRow(TextSplitter, 1);
            TextSplitter.Width = double.NaN; TextSplitter.Height = 6;
            TextSplitter.HorizontalAlignment = HorizontalAlignment.Stretch; TextSplitter.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(RightCodeScroll, 2); Grid.SetRow(RightCodeScroll, 2);
            Grid.SetColumn(Overview, 3); Grid.SetRow(Overview, 3);
        }
        else
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 280 });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 280 });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetRow(LeftCodeScroll, 0); Grid.SetColumn(LeftCodeScroll, 0);
            Grid.SetRow(TextSplitter, 0); Grid.SetColumn(TextSplitter, 1);
            TextSplitter.Height = double.NaN; TextSplitter.Width = 6;
            TextSplitter.VerticalAlignment = VerticalAlignment.Stretch; TextSplitter.HorizontalAlignment = HorizontalAlignment.Center;
            Grid.SetRow(RightCodeScroll, 0); Grid.SetColumn(RightCodeScroll, 2);
            Grid.SetRow(Overview, 0); Grid.SetColumn(Overview, 3);
        }
        foreach (UIElement child in grid.Children)
            if (child is not ScrollViewer && child is not GridSplitter && child is not DiffOverview)
            {
                // Overlay elements (empty state, hex, picture) span the entire grid either way.
                Grid.SetRow(child, 0); Grid.SetColumn(child, 0); Grid.SetColumnSpan(child, 4); Grid.SetRowSpan(child, 4);
            }
    }

    // ── leaving: unsaved edits ──

    private async void EditorClosing(object? sender, CancelEventArgs e)
    {
        if (_allowClose) return;
        if (!Text.HasDirtyBuffers && !Hex.IsDirty && !ViewModel.Comparison.Editing.IsSaving) return;
        e.Cancel = true;
        if (_closingPrompt) return;
        _closingPrompt = true;
        try { if (await ViewModel.Comparison.CanLeaveEditsAsync()) { _allowClose = true; Close(); } }
        finally { _closingPrompt = false; }
    }

    private void ScrollFoldersToTop()
    {
        LeftFolders.ScrollToTop(); RightFolders.ScrollToTop();
    }

    internal static T? FindChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
        { var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i); if (child is T typed) return typed; var found = FindChild<T>(child); if (found is not null) return found; }
        return null;
    }

    internal static T? FindParent<T>(DependencyObject? element) where T : DependencyObject
    {
        while (element is not null)
        {
            if (element is T typed) return typed;
            element = element is FrameworkContentElement content ? content.Parent : System.Windows.Media.VisualTreeHelper.GetParent(element);
        }
        return null;
    }

    private void SaveScreenshot(string path)
    {
        UpdateLayout(); var surface = RootLayout;
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)surface.ActualWidth, (int)surface.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        var drawing = new System.Windows.Media.DrawingVisual();
        using (var dc = drawing.RenderOpen()) dc.DrawRectangle(new System.Windows.Media.VisualBrush(surface), null, new Rect(0, 0, surface.ActualWidth, surface.ActualHeight));
        bitmap.Render(drawing);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder(); encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using var output = System.IO.File.Create(path); encoder.Save(output);
    }
}
