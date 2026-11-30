using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using ModularDiff.Contracts;

namespace ModularDiff.Syntax.Engine;

/// <summary>Generic declarative syntax engine: reads grammar-*.json files from the package
/// directory, compiles regex rules, and tokenizes lines per extension. Adding a language
/// means dropping a new grammar JSON file — no engine changes, no recompilation.
/// Malformed files are reported in LoadDiagnostics (file, line, column) instead of silently
/// skipped, so the host can surface an actionable warning to the user.</summary>
public sealed class GrammarEngine : ISyntaxGrammar
{
    /// <summary>一个文法编译好的规则。同一文法的所有扩展共用同一组 —— 此前每个扩展各编译一份:164 个正则,其实只有 43 条规则。</summary>
    private sealed class Compiled(List<(Regex Pattern, SyntaxTokenKind Kind)> rules)
    {
        public readonly List<(Regex Pattern, SyntaxTokenKind Kind)> Rules = rules;
        /// <summary>这一组规则在进程里是不是已经真正匹配过一遍。编译过的正则第一次执行要先把生成的代码编译成机器码
        /// (2026-11-30 实测:每条 2–12ms,一个 C 系扩展的第一行 45–65ms),会被规则自己的 20ms 超时打断 —— 首帧因此缺颜色
        /// (.js 第一行 1 个 token,之后 3 个)。所以第一次用之前拿一条热身行把每条规则跑一遍;之后的超时才是真的遇到了坏输入。</summary>
        public bool Warm;
    }

    /// <summary>热身行:字母、数字、引号串、行注释与块注释、标签、括号和运算符都有一点 —— 让每条规则走过的分支尽量多
    /// (编译过的正则是按方法编译的,跑不到的方法不会被编译)。</summary>
    private const string WarmUpLine = "a_b 12.3e4 \"str\" 'c' // line /* block */ <t a=\"b\"> {x} [y] (z) = + - * / # @ ~ $ % ^ & | ! ? : ; , .";

    private readonly Dictionary<string, Compiled> _compiled = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _languageNames = new(StringComparer.OrdinalIgnoreCase);

    public string Id => "syntax-engine";
    public string DisplayName => "Declarative syntax highlighting";
    public IReadOnlyList<string> Extensions => [.. _compiled.Keys];
    public string LanguageName => "Auto";
    public IReadOnlyList<GrammarRule> Rules { get; } = [];
    /// <summary>Per-file load errors (e.g. "grammar-python.json: Invalid escape at line 8 col 5").</summary>
    private readonly List<string> _loadDiagnostics = [];
    public IReadOnlyList<string> LoadDiagnostics => _loadDiagnostics;

    public GrammarEngine()
    {
        string dir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? ".";
        string grammarDir = Path.Combine(dir, "grammars");
        if (!Directory.Exists(grammarDir)) grammarDir = dir;
        if (!Directory.Exists(grammarDir)) return;
        foreach (string file in Directory.EnumerateFiles(grammarDir, "grammar-*.json"))
            try { Load(File.ReadAllText(file)); }
            catch (Exception ex) when (ex is JsonException or ArgumentException or KeyNotFoundException
                or InvalidOperationException or FormatException or IOException or UnauthorizedAccessException)
            {
                // 逐文件隔离:一个坏文法只进诊断,不炸掉整个引擎/插件包(此前类型错误会中断全部 10 种语言)。
                _loadDiagnostics.Add($"{Path.GetFileName(file)}: {ex.Message}");
            }
    }

    private void Load(string json)
    {
        using var doc = JsonDocument.Parse(json);
        string language = doc.RootElement.GetProperty("language").GetString() ?? "unknown";
        // 先在局部构建,全部成功才提交:半途失败不再留下"已注册但零规则"的扩展(那种状态会让
        // Tokenize 返回 [] —— 声称支持却不着色 —— 而不是回退到别的提供者)。
        var extensions = new List<string>();
        foreach (var ext in doc.RootElement.GetProperty("extensions").EnumerateArray())
        {
            if (ext.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(ext.GetString()))
                throw new InvalidOperationException("extensions[] 必须是非空字符串");
            extensions.Add(ext.GetString()!);
        }
        var rules = new List<(int Priority, string Pattern, SyntaxTokenKind Kind)>();
        foreach (var rule in doc.RootElement.GetProperty("rules").EnumerateArray())
        {
            string pattern = rule.GetProperty("pattern").GetString()
                ?? throw new InvalidOperationException("rules[].pattern 必须是字符串");
            string kindStr = rule.GetProperty("kind").GetString() ?? "Default";
            int priority = rule.TryGetProperty("priority", out var p) && p.ValueKind == JsonValueKind.Number ? p.GetInt32() : 5;
            if (!Enum.TryParse<SyntaxTokenKind>(kindStr, true, out var kind))
                throw new KeyNotFoundException($"rules[].kind '{kindStr}' 不是有效的 SyntaxTokenKind");
            rules.Add((priority, pattern, kind));
        }
        // 编译就在这里做:坏的模式在这一步抛出来,整份文法一条也不提交(见调用处的逐文件隔离)。
        var set = new Compiled(rules.OrderBy(r => r.Priority).Select(r => (new Regex(r.Pattern, RegexOptions.Compiled, TimeSpan.FromMilliseconds(20)), r.Kind)).ToList());
        foreach (string extension in extensions)
        {
            _languageNames[extension] = language;
            _compiled[extension] = set;
        }
    }

    public IReadOnlyList<SyntaxToken>? Tokenize(string line, string extension)
    {
        if (line.Length == 0 || line.Length > 8192) return [];
        if (!_compiled.TryGetValue(extension, out var rules)) return null;
        // 这组规则第一次用:先拿热身行跑一遍(见 Compiled.Warm),走的是同一条匹配路径。热身时哪条规则超时都接着热下一条 ——
        // 它超时是因为正在被编译,而编译已经开始了;真正的行不该再为这件事超时一次。
        if (!rules.Warm) { Run(rules, WarmUpLine, warmUp: true); rules.Warm = true; }
        return Run(rules, line, warmUp: false);
    }

    private static List<SyntaxToken> Run(Compiled rules, string line, bool warmUp)
    {
        var claimed = new bool[line.Length];
        var tokens = new List<SyntaxToken>();
        foreach (var (pattern, kind) in rules.Rules)
            try
            {
                foreach (Match match in pattern.Matches(line))
                {
                    bool free = true;
                    for (int i = match.Index; i < match.Index + match.Length && i < line.Length; i++)
                        if (claimed[i]) { free = false; break; }
                    if (!free) continue;
                    for (int i = match.Index; i < match.Index + match.Length && i < line.Length; i++) claimed[i] = true;
                    tokens.Add(new(match.Index, match.Length, kind));
                }
            }
            catch (RegexMatchTimeoutException) { if (!warmUp) break; }
        return tokens;
    }

    public string LanguageForExtension(string extension) =>
        _languageNames.TryGetValue(extension, out var name) ? name : "Unknown";
}
