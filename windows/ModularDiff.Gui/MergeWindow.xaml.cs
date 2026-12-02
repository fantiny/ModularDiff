using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using Microsoft.Extensions.DependencyInjection;
using ModularDiff.Presentation.Merge;

namespace ModularDiff.Gui;

/// <summary>Three-way merge workbench: base + two sides in, one editable result out. What is merged,
/// which conflicts the result has and what taking a side comes to is the <see cref="MergeViewModel"/>'s;
/// the window shows the result's lines, colours them by conflict, and follows the navigation.</summary>
public partial class MergeWindow : Window
{
    private static Brush Marker => Controls.Theme.ChangedText;
    private static Brush MarkerBack => Controls.Theme.ChangedBackground;
    private static Brush LeftBack => Controls.Theme.DiffModified;
    private static Brush RightBack => Controls.Theme.DiffInserted;
    private static Brush Ink() => Brushes.Black;

    public MergeViewModel ViewModel { get; }
    private readonly string? _gitOutputPath;
    private bool _painting;

    /// <summary>Git mergetool support: pass the MERGED path — the window auto-saves to it on close and
    /// fires <see cref="GitMergeCompleted"/> with the resolution state. Closing before any merge ran is
    /// fail-closed: MERGED is left untouched (git keeps its own conflict version) and the exit state
    /// stays unresolved — an empty result never silently counts as "resolved". (Never expose this as an
    /// init-only property checked inside the ctor: object initializers run after the ctor, that wiring
    /// was dead code.)</summary>
    public MergeWindow((MergeViewModel ViewModel, IServiceScope Scope) owner, string? basePath, string? leftPath, string? rightPath, string? gitOutputPath)
    {
        var viewModel = owner.ViewModel;
        ViewModel = viewModel;
        _gitOutputPath = gitOutputPath;
        if (basePath is not null) viewModel.BasePath = basePath;
        if (leftPath is not null) viewModel.LeftPath = leftPath;
        if (rightPath is not null) viewModel.RightPath = rightPath;
        InitializeComponent();
        DataContext = viewModel;
        viewModel.ResultChanged += Render;
        viewModel.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MergeViewModel.CurrentConflict)) RevealConflict(); };
        Result.TextChanged += ResultChanged;
        LocalizeUI();
        Lang.Changed += LocalizeUI;
        Closed += (_, _) => { Lang.Changed -= LocalizeUI; viewModel.ResultChanged -= Render; owner.Scope.Dispose(); };
        if (_gitOutputPath is not null)
            Closing += (_, _) =>
            {
                if (!ViewModel.EverMerged) { GitMergeCompleted?.Invoke(false); return; }
                try
                {
                    ViewModel.WriteResultToAsync(_gitOutputPath).GetAwaiter().GetResult();
                    GitMergeCompleted?.Invoke(ViewModel.Conflicts.Count == 0);
                }
                catch { GitMergeCompleted?.Invoke(false); }
            };
        if (basePath is not null && leftPath is not null && rightPath is not null)
            Loaded += async (_, _) => await ViewModel.RunMergeAsync();
    }

    /// <summary>For a merge started from the command line or a test: the window opens its own view model scope.</summary>
    public MergeWindow(string? basePath = null, string? leftPath = null, string? rightPath = null, string? gitOutputPath = null)
        : this(App.MergeScope(), basePath, leftPath, rightPath, gitOutputPath) { }

    public event Action<bool>? GitMergeCompleted;

    /// <summary>Every caption is declared in XAML with a Loc key, so one pass re-applies the whole
    /// window on construction and on each language switch.</summary>
    private void LocalizeUI()
    {
        Controls.Loc.Apply(this);
        ViewModel.Relocalize();
    }

    /// <summary>测试/程序化入口:与 ▶ 按钮同一合并入口。</summary>
    public Task RunMergeAsync() => ViewModel.RunMergeAsync();

    /// <summary>Resolves the current conflict by taking one side — the same path as the ⇐/⇒ buttons.</summary>
    public bool TakeSide(bool left) => ViewModel.TakeSide(left);

    // ── showing the result ──

    private void Render()
    {
        _painting = true;
        try
        {
            Result.Document.Blocks.Clear();
            foreach (string line in ViewModel.Lines)
                Result.Document.Blocks.Add(new Paragraph(new Run(line)) { Margin = new(0, 0, 0, 0) });
            PaintConflicts();
        }
        finally { _painting = false; }
    }

    /// <summary>The user edited the result: the view model reads its conflicts again, and they are coloured again.</summary>
    private void ResultChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        if (_painting) return;
        _painting = true;
        try
        {
            ViewModel.Edit(Result.Document.Blocks.OfType<Paragraph>().Select(paragraph => new TextRange(paragraph.ContentStart, paragraph.ContentEnd).Text).ToArray());
            PaintConflicts();
        }
        finally { _painting = false; }
    }

    /// <summary>Colours the conflict blocks of the result: the markers, the left side, the right side.</summary>
    private void PaintConflicts()
    {
        var paragraphs = Result.Document.Blocks.OfType<Paragraph>().ToList();
        foreach (Paragraph paragraph in paragraphs) new TextRange(paragraph.ContentStart, paragraph.ContentEnd).ClearAllProperties();
        foreach (ConflictRange range in ViewModel.Conflicts)
        {
            for (int i = range.Start; i <= range.End && i < paragraphs.Count; i++)
            {
                var span = new TextRange(paragraphs[i].ContentStart, paragraphs[i].ContentEnd);
                if (i == range.Start || i == range.Middle || i == range.End) ApplyStyle(span, Marker, MarkerBack);
                else if (i < range.Middle) ApplyStyle(span, Ink(), LeftBack);
                else ApplyStyle(span, Ink(), RightBack);
            }
        }
    }

    private static void ApplyStyle(TextRange range, Brush foreground, Brush background)
    {
        range.ApplyPropertyValue(TextElement.ForegroundProperty, foreground);
        range.ApplyPropertyValue(TextElement.BackgroundProperty, background);
    }

    /// <summary>Brings the conflict the navigation is on into view and marks it.</summary>
    private void RevealConflict()
    {
        if (ViewModel.CurrentConflict < 0 || ViewModel.CurrentConflict >= ViewModel.Conflicts.Count) return;
        var paragraphs = Result.Document.Blocks.OfType<Paragraph>().ToList();
        int start = ViewModel.Conflicts[ViewModel.CurrentConflict].Start;
        if (start >= paragraphs.Count) return;
        paragraphs[start].BringIntoView();
        paragraphs[start].Background = MarkerBack;
    }
}
