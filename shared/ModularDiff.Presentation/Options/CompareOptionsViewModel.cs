using System.Text.RegularExpressions;

namespace ModularDiff.Presentation.Options;

/// <summary>An entry of the module list: a comparison module plugin, or "automatic" (the engine picks).</summary>
public sealed record ModuleChoice(string? Id, string DisplayName);

/// <summary>
/// Everything a comparison is run with, and the plugins the text tools use: the ignore flags, the
/// unimportant-difference rules, and which algorithm, module, presentation, formatter and editing
/// plugin is selected. The settings pop-up binds to it; a saved session is these values by name.
/// </summary>
public sealed partial class CompareOptionsViewModel : ObservableObject
{
    private readonly PluginCatalog _plugins;

    public CompareOptionsViewModel(PluginCatalog plugins)
    {
        _plugins = plugins;
        Algorithms = plugins.GetAll<IDiffAlgorithm>();
        Algorithm = Algorithms.FirstOrDefault(plugin => plugin.Id == "myers");
        Presentations = plugins.GetAll<ITextPresentation>();
        Presentation = Presentations.FirstOrDefault(plugin => plugin.Id == "side-by-side") ?? Presentations.FirstOrDefault();
        Formatters = plugins.GetAll<IResultFormatter>(); Formatter = Formatters.FirstOrDefault();
        BufferFactories = plugins.GetAll<IEditBufferFactory>(); BufferFactory = BufferFactories.FirstOrDefault();
        Storages = plugins.GetAll<ITextStorage>(); Storage = Storages.FirstOrDefault();
        BufferComparisons = plugins.GetAll<IBufferComparison>(); BufferComparison = BufferComparisons.FirstOrDefault();
        BlockMerges = plugins.GetAll<IBlockMerge>(); BlockMerge = BlockMerges.FirstOrDefault();
        SyncPlanners = plugins.GetAll<ISyncPlanner>(); SyncPlanner = SyncPlanners.FirstOrDefault();
        SyncPreviews = plugins.GetAll<ISyncPreview>(); SyncPreview = SyncPreviews.FirstOrDefault();
        SyncExecutors = plugins.GetAll<ISyncExecutor>(); SyncExecutor = SyncExecutors.FirstOrDefault();
        SyncBackups = plugins.GetAll<ISyncBackup>(); SyncBackup = SyncBackups.FirstOrDefault();
        SyncJournals = plugins.GetAll<ISyncJournal>(); SyncJournal = SyncJournals.FirstOrDefault();
        SyncRecoveries = plugins.GetAll<ISyncRecovery>(); SyncRecovery = SyncRecoveries.FirstOrDefault();
        RebuildModules();
    }

    [ObservableProperty] private bool _ignoreCase;
    [ObservableProperty] private bool _ignoreWhitespace;
    [ObservableProperty] private bool _ignoreEol;
    [ObservableProperty] private bool _recursive = true;

    /// <summary>The unimportant-difference rules as typed: one regular expression per line.</summary>
    [ObservableProperty] private string _unimportantRules = "";

    [ObservableProperty] private IDiffAlgorithm? _algorithm;
    [ObservableProperty] private ModuleChoice? _module;
    [ObservableProperty] private ITextPresentation? _presentation;
    [ObservableProperty] private IResultFormatter? _formatter;
    [ObservableProperty] private IEditBufferFactory? _bufferFactory;
    [ObservableProperty] private ITextStorage? _storage;
    [ObservableProperty] private IBufferComparison? _bufferComparison;
    [ObservableProperty] private IBlockMerge? _blockMerge;
    [ObservableProperty] private ISyncPlanner? _syncPlanner;
    [ObservableProperty] private ISyncPreview? _syncPreview;
    [ObservableProperty] private ISyncExecutor? _syncExecutor;
    [ObservableProperty] private ISyncBackup? _syncBackup;
    [ObservableProperty] private ISyncJournal? _syncJournal;
    [ObservableProperty] private ISyncRecovery? _syncRecovery;

    public IReadOnlyList<IDiffAlgorithm> Algorithms { get; }
    public IReadOnlyList<ModuleChoice> Modules { get; private set; } = [];
    public IReadOnlyList<ITextPresentation> Presentations { get; }
    public IReadOnlyList<IResultFormatter> Formatters { get; }
    public IReadOnlyList<IEditBufferFactory> BufferFactories { get; }
    public IReadOnlyList<ITextStorage> Storages { get; }
    public IReadOnlyList<IBufferComparison> BufferComparisons { get; }
    public IReadOnlyList<IBlockMerge> BlockMerges { get; }
    public IReadOnlyList<ISyncPlanner> SyncPlanners { get; }
    public IReadOnlyList<ISyncPreview> SyncPreviews { get; }
    public IReadOnlyList<ISyncExecutor> SyncExecutors { get; }
    public IReadOnlyList<ISyncBackup> SyncBackups { get; }
    public IReadOnlyList<ISyncJournal> SyncJournals { get; }
    public IReadOnlyList<ISyncRecovery> SyncRecoveries { get; }

    public int PluginCount => _plugins.GetAll<IPlugin>().Count;
    public IReadOnlyList<string> PluginDiagnostics => _plugins.Diagnostics;
    public IReadOnlyList<ISyntaxGrammar> Grammars => _plugins.GetAll<ISyntaxGrammar>();
    public IReadOnlyList<IFileTypeProvider> FileTypes => _plugins.GetAll<IFileTypeProvider>();
    public IReadOnlyList<ILineSplitter> LineSplitters => _plugins.GetAll<ILineSplitter>();
    public IReadOnlyList<ICodeFormatter> CodeFormatters => _plugins.GetAll<ICodeFormatter>();

    /// <summary>The unimportant rules as the request takes them: null for none. An invalid rule
    /// fails with its reason — the comparison does not start on a pattern that cannot be used.</summary>
    public IReadOnlyList<string>? UnimportantPatterns()
    {
        if (UnimportantRules.Length == 0) return null;
        string[] patterns = UnimportantRules.Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0).ToArray();
        foreach (string pattern in patterns)
        {
            try { _ = new Regex(pattern); }
            catch (ArgumentException ex) { throw new InvalidOperationException(Lang.Get("err_unimportant_rule", pattern, Lang.Text(ex.Message))); }
        }
        return patterns.Length > 0 ? patterns : null;
    }

    /// <summary>The request for a root comparison of these two paths. Both paths must be given
    /// and an algorithm selected; anything else fails with the reason.</summary>
    public ComparisonRequest BuildRequest(string leftPath, string rightPath)
    {
        if (string.IsNullOrWhiteSpace(leftPath) || string.IsNullOrWhiteSpace(rightPath)) throw new InvalidOperationException(Lang.Get("status_fill_paths"));
        if (Algorithm is not { } algorithm) throw new InvalidOperationException(Lang.Get("status_no_algorithm"));
        return new ComparisonRequest(Path.GetFullPath(leftPath), Path.GetFullPath(rightPath), algorithm.Id,
            new(IgnoreCase, IgnoreWhitespace, IgnoreEol, Recursive, UnimportantPatterns: UnimportantPatterns()));
    }

    /// <summary>The module the engine should route to: null lets it choose by the paths' kinds.</summary>
    public string? ModuleId => Module?.Id;

    public void ApplySaved(SavedSession session)
    {
        IgnoreCase = session.IgnoreCase; IgnoreWhitespace = session.IgnoreWhitespace; IgnoreEol = session.IgnoreEol; Recursive = session.Recursive;
        UnimportantRules = session.UnimportantPatterns is { } patterns ? string.Join("\n", patterns) : "";
        if (session.Algorithm is { } id && Algorithms.FirstOrDefault(plugin => plugin.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) is { } algorithm)
            Algorithm = algorithm;
    }

    public SavedSession ToSaved(string name, string left, string right) =>
        new(name, left, right, Algorithm?.Id, IgnoreCase, IgnoreWhitespace, IgnoreEol, Recursive, DateTime.Now, UnimportantRules.Length > 0
            ? [.. UnimportantRules.Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0)]
            : null);

    /// <summary>The "automatic" entry's caption comes from the language pack, and the plugins' names
    /// are translated when bound: both are re-issued when the language changes.</summary>
    public void Relocalize()
    {
        RebuildModules();
        OnPropertyChanged(nameof(Algorithms)); OnPropertyChanged(nameof(Presentations)); OnPropertyChanged(nameof(Formatters));
        OnPropertyChanged(nameof(BufferFactories)); OnPropertyChanged(nameof(Storages)); OnPropertyChanged(nameof(BufferComparisons));
        OnPropertyChanged(nameof(BlockMerges)); OnPropertyChanged(nameof(SyncPlanners)); OnPropertyChanged(nameof(SyncPreviews));
        OnPropertyChanged(nameof(SyncExecutors)); OnPropertyChanged(nameof(SyncBackups)); OnPropertyChanged(nameof(SyncJournals)); OnPropertyChanged(nameof(SyncRecoveries));
    }

    private void RebuildModules()
    {
        ModuleChoice? selected = Module;
        Modules = [new ModuleChoice(null, Lang.Get("module_auto")), .. _plugins.GetAll<IComparisonModule>().Select(plugin => new ModuleChoice(plugin.Id, plugin.DisplayName))];
        Module = Modules.FirstOrDefault(choice => choice.Id == selected?.Id) ?? Modules[0];
    }
}
