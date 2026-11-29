using ModularDiff.Contracts;

namespace ModularDiff.Desktop;

/// <summary>目录页的树。目录是可折叠的节点 —— 包括比较结果里没有单列的中间目录,它们从文件的路径合成;文件挂在下面。
/// 与 WPF 的 FolderTree 同一约定:同一层里目录排在文件前,再按名字排;目录的状态由内容汇总(错误 &gt; 等待 &gt; 有差异 &gt; 相同,
/// 一侧没有就是单侧);默认折叠,名称筛选的时候全部展开;筛选之下,目录自己过得去、或者它下面有看得见的内容,它才占一行。
/// 纯逻辑:不认识控件。行对象就是 <see cref="FileComparison"/> —— 文件是结果里的条目,目录是结果里的条目或一个合成的。
/// 扫描期间结果是一条条来的:树可以增量地长(<see cref="Add"/>、<see cref="Update"/>),沿途经过的目录重新汇总 ——
/// 每来一批(120ms)就拿整个清单重新建树的话,五万个文件每批要上百毫秒。增量长出来的树与拿全部条目建出来的是同一个(测试拿两者对照)。</summary>
internal sealed class FolderTree
{
    private sealed class Node
    {
        public required string Name { get; init; }
        public required string RelativePath { get; init; }
        public bool IsDirectory { get; set; }
        /// <summary>比较结果里单列的条目:文件;或者目录自己(单侧的、读不了的、还在扫的)。两侧都有的普通目录没有条目。</summary>
        public FileComparison? Listed { get; set; }
        public FileStatus Status { get; set; } = FileStatus.Equal;
        public bool LeftExists { get; set; }
        public bool RightExists { get; set; }
        /// <summary>这一行第一次要的时候合成一次,之后一直是同一个对象,直到这个目录的状态变了(那时换新对象,清单同步时才替换那一行)。</summary>
        public FileComparison? Synthesized { get; set; }
        public readonly List<Node> Children = [];
        /// <summary>这一行显示的对象。目录行的状态一律是汇总出来的那个 —— 结果里单列的条目带着它自己的状态(比如"等待中"),
        /// 照搬的话行上显示的就不是目录现在的样子;条目的其余部分(单侧、读不了、备注)留着。</summary>
        public FileComparison Row => !IsDirectory ? Listed!
            : Synthesized ??= Listed is { } listed ? (listed.Status == Status ? listed : listed with { Status = Status })
                : new FileComparison(RelativePath, Status, [], IsDirectory: true);
    }

    private static readonly char[] Separators = [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar];
    private readonly Dictionary<string, Node> _nodes = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Node> _roots = [];

    /// <summary>节点总数,目录和文件都算。测试用。</summary>
    public int NodeCount => _nodes.Count;
    /// <summary>一个路径在树里的深度:根上的文件和目录是 0,往下每一层加一。路径分隔符按平台的和 '/' 都认。</summary>
    public static int DepthOf(string relativePath)
    {
        int depth = 0;
        foreach (char c in relativePath) if (c == Path.DirectorySeparatorChar || c == '/' || c == '\\') depth++;
        return depth;
    }

    /// <summary>拿一批条目建一棵树:全部挂上,然后自下而上汇总一次。大目录的这一步放在后台线程上做。</summary>
    public static FolderTree Build(IReadOnlyList<FileComparison> entries, CancellationToken token = default)
    {
        var tree = new FolderTree();
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            tree.Walk(entry, newest: false, out _);
        }
        RollUp(tree._roots);
        return tree;
    }

    /// <summary>结果里多了一条(扫描期间的增量):挂进树,沿途经过的目录自下而上重新汇总。</summary>
    public void Add(FileComparison entry) => Apply(entry, newest: false);

    /// <summary>一条结果换了内容(等待中的占位解析成了真正的状态;目录模块对一个目录的应答到了):换掉它,沿途重新汇总。
    /// 树里还没有这个路径,就当新增。</summary>
    public void Update(FileComparison entry) => Apply(entry, newest: true);

    private void Apply(FileComparison entry, bool newest)
    {
        var chain = Walk(entry, newest, out var touched);
        // 自下而上:这一条经过的目录重新汇总。它自己没变、下面也没变的,上面都不会变 —— 到此为止。
        bool below = true;
        for (int i = chain.Length - 1; i >= 0; i--)
        {
            var node = chain[i];
            if (!below && !touched[i]) break;
            if (!node.IsDirectory) { below = touched[i]; continue; }   // 文件的状态就是它那条结果的状态
            var status = Aggregate(node);
            // 新来的、换过条目的、多了一侧的、状态变了的:它的行换一个新对象(清单同步时才替换那一行),上面那位也要重算。
            // 状态变没变要在写回之前比:最后那一格的结果换了,Walk 已经把它的状态写成了新结果的状态。
            below = touched[i] || status != node.Status;
            node.Status = status;
            if (below) node.Synthesized = null;
        }
    }

    /// <summary>把一条结果挂进树:沿途缺的节点建出来(建的时候按顺序插好),两侧存在与否并上去,最后那一格记下这条结果。
    /// <paramref name="touched"/>:这一格自己有没有变(新建、翻转成目录、多了一侧、换了一条结果)。</summary>
    private Node[] Walk(FileComparison entry, bool newest, out bool[] touched)
    {
        string[] parts = entry.RelativePath.Split(Separators, StringSplitOptions.RemoveEmptyEntries);
        var chain = new Node[parts.Length]; touched = new bool[parts.Length];
        Node? parent = null; string path = "";
        bool onLeft = entry.Status != FileStatus.RightOnly, onRight = entry.Status != FileStatus.LeftOnly;
        for (int i = 0; i < parts.Length; i++)
        {
            path = path.Length == 0 ? parts[i] : path + Path.DirectorySeparatorChar + parts[i];
            if (!_nodes.TryGetValue(path, out var node))
            {
                node = new Node { Name = parts[i], RelativePath = path };
                _nodes.Add(path, node);
                Insert(parent is null ? _roots : parent.Children, node);
                touched[i] = true;
            }
            chain[i] = node;
            bool wasLeft = node.LeftExists, wasRight = node.RightExists;
            node.LeftExists |= onLeft; node.RightExists |= onRight;
            touched[i] |= node.LeftExists != wasLeft || node.RightExists != wasRight;
            bool wasDirectory = node.IsDirectory;
            if (i == parts.Length - 1)
            {
                // 文件之后又以目录的身份出现(或者反过来):目录说了算,条目留着。
                node.IsDirectory |= entry.IsDirectory;
                if (newest || node.Listed is null || entry.IsDirectory && !node.Listed.IsDirectory) { touched[i] |= !ReferenceEquals(node.Listed, entry); node.Listed = entry; node.Status = entry.Status; }
            }
            else node.IsDirectory = true;
            if (node.IsDirectory != wasDirectory)
            {   // 先当文件排了进去,后来才知道是目录:挪到目录那一段去
                (parent is null ? _roots : parent.Children).Remove(node);
                Insert(parent is null ? _roots : parent.Children, node);
                touched[i] = true;
            }
            parent = node;
        }
        return chain;
    }

    /// <summary>自下而上给每个目录汇总状态。次序不用管:节点是按次序插进每一层的(见 Insert),之后只在"其实是目录"的时候挪一次。</summary>
    private static void RollUp(List<Node> nodes)
    {
        foreach (var node in nodes)
            if (node.IsDirectory)
            {
                RollUp(node.Children);
                node.Status = Aggregate(node);   // 自下而上:下面的目录先汇总完
            }
    }

    /// <summary>同一层里的先后:目录在文件前,再按名字(不管大小写)。</summary>
    private static bool ComesBefore(Node a, Node b) =>
        a.IsDirectory != b.IsDirectory ? a.IsDirectory : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase) < 0;

    private static void Insert(List<Node> level, Node node)
    {
        int low = 0, high = level.Count;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (ComesBefore(level[middle], node)) low = middle + 1; else high = middle;
        }
        level.Insert(low, node);
    }

    /// <summary>目录的状态看内容:一侧什么都没有就是单侧;自己读不了是错误;下面有错误、有等待、有差异,依次往上传;都没有才是相同。
    /// 空目录(还在扫的)按它自己的条目算。</summary>
    private static FileStatus Aggregate(Node node)
    {
        if (!node.LeftExists) return FileStatus.RightOnly;
        if (!node.RightExists) return FileStatus.LeftOnly;
        if (node.Listed is { Status: FileStatus.Error }) return FileStatus.Error;
        if (node.Children.Count == 0)
            return node.Status == FileStatus.Pending ? FileStatus.Pending : FileStatus.Equal;
        if (node.Children.Any(c => c.Status == FileStatus.Error)) return FileStatus.Error;
        if (node.Children.Any(c => c.Status == FileStatus.Pending)) return FileStatus.Pending;
        if (node.Children.Any(c => c.Status != FileStatus.Equal)) return FileStatus.Modified;
        return FileStatus.Equal;
    }

    /// <summary>看得见的行,按树的顺序。<paramref name="passes"/> 是筛选(状态、名称都算在里面),null 表示没有筛选、每一行都过得去 ——
    /// 那时折叠着的目录不必走下去(五万个文件、全部折叠:只碰看得见的那几百行);
    /// <paramref name="isExpanded"/> 说一个目录是不是展开的;<paramref name="openEverything"/> 是名称筛选在用 —— 那时全部展开。
    /// 折叠的目录只占自己一行,但它下面有过得去的内容时也在(看得出里面有东西);没有内容、自己也过不去的目录不占行。</summary>
    public IReadOnlyList<FileComparison> Rows(Func<FileComparison, bool>? passes, Func<string, bool>? isExpanded = null, bool openEverything = false)
    {
        var rows = new List<FileComparison>();
        void Visit(Node node)
        {
            if (!node.IsDirectory)
            {
                if (passes is null || passes(node.Listed!)) rows.Add(node.Listed!);
                return;
            }
            bool open = openEverything || isExpanded?.Invoke(node.RelativePath) == true;
            if (!open && passes is null) { rows.Add(node.Row); return; }   // 没有筛选:它一定占一行,下面的不必看
            int start = rows.Count;
            foreach (var child in node.Children) Visit(child);
            int content = rows.Count - start;                 // 下面看得见的内容
            if (!open) rows.RemoveRange(start, content);
            if (passes is null || passes(node.Row) || content > 0) rows.Insert(start, node.Row);
        }
        foreach (var root in _roots) Visit(root);
        return rows;
    }

    /// <summary>树里的每一个目录的相对路径,按树的顺序。</summary>
    public IReadOnlyList<string> Directories()
    {
        var found = new List<string>();
        void Walk(Node node)
        {
            if (!node.IsDirectory) return;
            found.Add(node.RelativePath);
            foreach (var child in node.Children) Walk(child);
        }
        foreach (var root in _roots) Walk(root);
        return found;
    }
}
