using Avalonia.VisualTree;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using ModularDiff.Contracts;

namespace ModularDiff.Desktop;

/// <summary>差异对齐自绘视图(移植 WPF DiffPane 思路):统一行高、只渲染视口、词级高亮、行背景与行号。
/// 渲染与输入分离 —— 点击文本区时向宿主请求就地编辑(宿主把 TextBox 覆盖到单元格上,输入法安全);
/// 行号列负责选择(单击/Shift 范围/Cmd 点选/左键拖动),右键交宿主构建换行/格式化菜单。</summary>
public sealed class AlignedRowsView : Control, Avalonia.Rendering.ICustomHitTest
{
    public const double RowHeight = 22;
    /// <summary>整个控件的范围之内都算点中了它。渲染器的命中测试是按画了什么逐笔判定的:没有底色的行(两侧相等的行)只有压在字形上才点得到,
    /// 于是点行号列选不中、拖选断掉、空白处右键没有菜单 —— 自 11-10 改成自绘以来一直如此。</summary>
    bool Avalonia.Rendering.ICustomHitTest.HitTest(Point point) => Bounds.Contains(point);
    private const double NumberWidth = 46, TextSize = 13;
    /// <summary>每行右端给行尾标记(⏎CRLF)留的地方;折行时文字不排进这里,就地编辑框也不占 —— 编辑框一行排得下同样多的字符。</summary>
    internal const double MarkerWidth = 54;
    private static readonly FontFamily Mono = new("Cascadia Code,Menlo,DejaVu Sans Mono,monospace");
    private static readonly Typeface Typeface = new(Mono);

    private IReadOnlyList<AlignedRow> _rows = [];
    private (int Row, int Column, bool Left)? _textAnchor, _textHead;
    private bool _textSelecting, _pressPending;
    private readonly HashSet<int> _selected = [];
    private int _primary = -1, _anchor = -1;
    private bool _dragging;
    private bool _vertical;
    // ─── 自动换行(⌥Z,或工具栏的 ↩):过长的行按字符列折成几条视觉行,一行的高度取两侧的较大值,两边保持对齐。
    // 与 WPF 的 WrapLines 同一套算法:一条视觉行放得下的列数由宽度定(下限 10),Tab 占 4 列,宽字符占 2 列、放不下就整段挪到下一条。
    // 关着的时候这些都不参与 —— 行高、位置仍是乘法,布局与原先逐像素一致。───
    private bool _wrap;
    private int _wrapColumns = -1;
    private double _laidOutWidth = double.NaN;
    private double _viewTop, _viewHeight;   // 上一次绘制时视口在内容里的位置
    private int[] _lines = [];        // 开着换行时每一行的视觉行数(两侧的较大值)
    private double[] _tops = [];      // 开着换行时每一行顶部的前缀和;末尾多一项是总高
    private sealed class Counted(int columns, int left, int right) { public readonly int Columns = columns, Left = left, Right = right; }
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<AlignedRow, Counted> _lineCache = new();
    /// <summary>开着换行时一条视觉行放得下的列数;没开为 -1。</summary>
    public int WrapColumns => _wrap ? _wrapColumns : -1;
    /// <summary>一格的视觉行数(不折行时为 1)。宿主据此决定就地编辑框随行变高,还是对超长行退回单行。</summary>
    public int VisualLinesOf(int index, bool left) => (uint)index < (uint)_rows.Count ? LinesOf(left ? _rows[index].Left : _rows[index].Right) : 1;
    /// <summary>一格超过这个视觉行数,编辑框就不再随行变高:文本框给一条很长的折行文本排版是超线性的(十万字符的一行要十几秒)。</summary>
    public const int MostLinesForATallEditor = 40;
    /// <summary>正在用单行编辑框编辑、视图暂不画其折行文字的那一格(见 MostLinesForATallEditor);没有为 null。</summary>
    private (int Row, bool Left)? _hiddenCell;
    public (int Row, bool Left)? HiddenCell { get => _hiddenCell; set { if (_hiddenCell == value) return; _hiddenCell = value; InvalidateVisual(); } }
    public bool Wrap
    {
        get => _wrap;
        set { if (_wrap == value) return; _wrap = value; if (_wrap) LayoutRows(Bounds.Width); InvalidateMeasure(); InvalidateVisual(); }
    }
    private double Step => RowHeight * (_vertical ? 2 : 1);   // 上下布局里一条视觉行占两条(左上、右下)
    private double HalfWidth => Math.Max(80, Bounds.Width / 2);
    /// <summary>一行顶部在内容里的位置。</summary>
    public double RowTopOf(int index) => _wrap && (uint)index < (uint)_lines.Length ? _tops[index] : index * Step;
    /// <summary>一行的高度;上下布局里含左右两条。</summary>
    public double RowHeightOf(int index) => _wrap && (uint)index < (uint)_lines.Length ? _lines[index] * Step : Step;
    /// <summary>纵坐标落在哪一行。折行时在高度的前缀和上二分;负坐标算第 0 行(和原先一样)。</summary>
    public int RowAt(double y)
    {
        if (!_wrap) return (int)(y / Step);
        if (y < 0 || _lines.Length == 0) return 0;
        int low = 0, high = _lines.Length;
        while (low < high)
        {
            int middle = (low + high + 1) / 2;
            if (_tops[middle] <= y) low = middle; else high = middle - 1;
        }
        return low;
    }
    /// <summary>按宽度重排:一条视觉行多少列,每行几条、从哪里开始。行对象没换(文字没动)就沿用上次数出来的结果。</summary>
    private void LayoutRows(double width)
    {
        _laidOutWidth = width;
        int count = _rows.Count;
        _lines = new int[count]; _tops = new double[count + 1];
        _wrapColumns = ColumnsThatFit(_vertical ? width : Math.Max(80, width / 2));
        for (int i = 0; i < count; i++)
        {
            _tops[i] = i == 0 ? 0 : _tops[i - 1] + _lines[i - 1] * Step;
            if (!_lineCache.TryGetValue(_rows[i], out var counted) || counted.Columns != _wrapColumns)
            {
                counted = new Counted(_wrapColumns, LinesOf(_rows[i].Left), LinesOf(_rows[i].Right));
                _lineCache.AddOrUpdate(_rows[i], counted);
            }
            _lines[i] = Math.Max(counted.Left, counted.Right);
        }
        _tops[count] = count == 0 ? 0 : _tops[count - 1] + _lines[count - 1] * Step;
    }
    private int LinesOf(TextCell? cell) => cell is null ? 1 : VisualLines(cell.Text, _wrapColumns);
    /// <summary>这个宽度的一条视觉行放得下多少列:去掉行号列和行尾标记的地方;至少 10 列。</summary>
    internal static int ColumnsThatFit(double bandWidth) => Math.Max(10, (int)Math.Floor((bandWidth - NumberWidth - MarkerWidth) / CharWidth + 1e-9));
    /// <summary>一个字符占几列:Tab 4 列,CJK 等宽字符 2 列,代理对的后一半不另算(一个表情 2 列,不是 4 列)。</summary>
    internal static int Columns(char c) => char.IsLowSurrogate(c) ? 0 : c == '\t' ? 4 : c > 0x2FFF ? 2 : 1;
    /// <summary><paramref name="text"/> 在一条视觉行 <paramref name="columns"/> 列时占几条视觉行(至少 1)。放不下的字符整段挪到下一条,不劈开。</summary>
    internal static int VisualLines(string text, int columns)
    {
        int lines = 1, used = 0;
        foreach (char c in text)
        {
            int width = Columns(c);
            if (used + width > columns) { lines++; used = 0; }
            used += width;
        }
        return lines;
    }
    /// <summary>依次给出每一条视觉行:序号,和它在文本里的起止(字符下标,止不含)。</summary>
    internal static IEnumerable<(int Line, int Start, int End)> Slices(string text, int columns)
    {
        int line = 0, start = 0, used = 0;
        for (int i = 0; i < text.Length; i++)
        {
            int width = Columns(text[i]);
            if (used + width > columns) { yield return (line, start, i); line++; start = i; used = 0; }
            used += width;
        }
        yield return (line, start, text.Length);
    }
    /// <summary>从字符 <paramref name="from"/> 到 <paramref name="until"/> 一共占多少列。</summary>
    internal static int ColumnsIn(string text, int from, int until)
    {
        int columns = 0;
        for (int i = from; i < until; i++) columns += Columns(text[i]);
        return columns;
    }
    /// <summary>第 <paramref name="visual"/> 条视觉行上第 <paramref name="column"/> 列处的字符下标(那一列上或它之后第一个字符的);越过行尾就是行尾。</summary>
    internal static int CharacterAt(string text, int columns, int visual, int column)
    {
        int line = 0, used = 0;
        for (int i = 0; i < text.Length; i++)
        {
            int width = Columns(text[i]);
            if (used + width > columns)
            {
                if (line == visual) return i;   // 这一条视觉行到头了
                line++; used = 0;
            }
            if (line == visual && used >= column) return i;
            used += width;
        }
        return text.Length;
    }
    private readonly Dictionary<int, int> _bookmarks = new();
    // ─── 查找:两侧的行文本里都找。行集合一换就按原查询重找 ───
    private readonly List<(int Row, bool Left, int Start, int Length)> _findMatches = [];
    private Dictionary<int, List<(bool Left, int Start, int Length)>> _findInRow = [];
    private int _findCurrent = -1;
    private string _findQuery = "";
    private bool _findIgnoreCase = true;
    private static readonly IBrush FindMatchBrush = new SolidColorBrush(Color.FromArgb(0x70, 0xF5, 0xA6, 0x23));
    private static readonly IBrush FindCurrentBrush = new SolidColorBrush(Color.FromArgb(0xFF, 0xC2, 0x6A, 0x00));
    private static readonly Pen FindCurrentPen = new(FindCurrentBrush, 1.5);

    public AlignedRowsView()
    {
        Focusable = true;
        // 订阅与可视树生命周期绑定:脱离时必须退订静态事件,否则窗口关闭后控件被 Palette 永久强引用(泄漏+重绘)。
        AttachedToVisualTree += (_, _) => { Palette.Changed -= OnPaletteChanged; Palette.Changed += OnPaletteChanged; };
        DetachedFromVisualTree += (_, _) => Palette.Changed -= OnPaletteChanged;
    }
    private void OnPaletteChanged() => InvalidateVisual();
    /// <summary>上下布局(true=左右两侧改为上下两栏);渲染与命中统一走 Band 几何。</summary>
    public bool Vertical { get => _vertical; set { if (_vertical == value) return; _vertical = value; if (_wrap) LayoutRows(Bounds.Width); InvalidateMeasure(); InvalidateVisual(); } }   // 上下布局里每条视觉行有整个宽度:列数要重算
    private Rect Band(int row, bool left)
    {
        double height = RowHeightOf(row), top = RowTopOf(row);
        if (_vertical) return new Rect(0, top + (left ? 0 : height / 2), Bounds.Width, height / 2);
        return new Rect(left ? 0 : HalfWidth, top, HalfWidth, height);
    }
    /// <summary>一个点落在哪一行、哪一侧。左侧是左半边(上下布局里是上面那一条)。
    /// 此前这里返回的是"在右半边",调用处却当"左侧"用:点左边的文字只是选中、进不了编辑,点右边打开的是左边那一格。</summary>
    private (int Row, bool Left)? BandAt(Point point)
    {
        int row = RowAt(point.Y);
        if (row < 0 || row >= _rows.Count) return null;
        if (_vertical) return (row, point.Y - RowTopOf(row) < RowHeightOf(row) / 2);
        return (row, point.X < HalfWidth);
    }
    public IReadOnlyList<AlignedRow> Rows { get => _rows; set { _rows = value; HiddenCell = null; if (_wrap) LayoutRows(Bounds.Width); _selected.Clear(); _primary = _anchor = -1; _textAnchor = _textHead = null; ResetPointerState(); SetFind(_findQuery, _findIgnoreCase); InvalidateMeasure(); InvalidateVisual(); } }
    /// <summary>一侧的文字变了而对齐不动:换成跟随后的行(见 RowFollow)。选中的行、书签、跨行选区按"还是同一行"跟过去;
    /// 与 Rows 的 set 不同 —— 那个是换了一份比较结果,选中自然作废。</summary>
    internal void FollowRows(FollowedRows followed)
    {
        var rows = followed.Rows; var map = followed.OldToNew;
        int? Move(int index) => index >= 0 && index < map.Count && map[index] >= 0 ? map[index] : null;
        var selected = _selected.Select(Move).Where(index => index is not null).Select(index => index!.Value).ToArray();
        _selected.Clear(); foreach (int index in selected) _selected.Add(index);
        _primary = Move(_primary) ?? -1; _anchor = Move(_anchor) ?? -1;
        if (_textAnchor is { } selectionStart && _textHead is { } selectionEnd)
        {
            // A selection across rows that lost one of its ends is no longer a selection.
            if (Move(selectionStart.Row) is not { } startRow || Move(selectionEnd.Row) is not { } endRow) _textAnchor = _textHead = null;
            else { _textAnchor = selectionStart with { Row = startRow }; _textHead = selectionEnd with { Row = endRow }; }
        }
        if (_bookmarks.Count > 0)
        {
            var marks = _bookmarks.ToArray(); _bookmarks.Clear();
            foreach (var mark in marks) if (Move(mark.Key) is { } moved) _bookmarks[moved] = mark.Value;
        }
        _rows = rows;
        if (HiddenCell is { } hidden && (uint)hidden.Row >= (uint)rows.Count) HiddenCell = null;   // 行集合换了:编辑框也会被收起
        if (_wrap) LayoutRows(Bounds.Width);
        SetFind(_findQuery, _findIgnoreCase);
        InvalidateMeasure(); InvalidateVisual();
    }
    public int RowCount => _rows.Count;
    public IReadOnlyList<AlignedRow> SelectedRows => _selected.OrderBy(i => i).Select(i => _rows[i]).ToList();
    public int PrimarySelected => _primary;
    /// <summary>行文本区左键(请求就地编辑):(行, 作用左/右侧)。</summary>
    /// <summary>语法着色(按侧):null=默认墨色。宿主按文件扩展名从 IFileTypeProvider 接入。</summary>
    public Func<string, IReadOnlyList<SyntaxToken>?>? SyntaxLeft, SyntaxRight;
    public event Action<AlignedRow, bool>? EditRequested;
    /// <summary>右键任意位置(宿主按行+侧构建换行等菜单,并调用 OpenMenu 挂到本控件)。</summary>
    public event Action<AlignedRow, bool>? MenuRequested;
    public event Action? SelectionChanged;

    public void SelectRows(IReadOnlyList<AlignedRow> rows)
    {
        _selected.Clear();
        foreach (var row in rows)
        {
            int index = IndexOf(row);
            if (index >= 0 && !_selected.Add(index)) { }
        }
        _primary = _selected.Count == 0 ? -1 : _selected.Min();
        _anchor = _primary;
        InvalidateVisual();
        SelectionChanged?.Invoke();
    }
    public void EnsureVisible(int index)
    {
        if (Scroller is not { } scroller || index < 0 || index >= _rows.Count) return;
        double top = RowTopOf(index), bottom = top + RowHeightOf(index), viewBottom = scroller.Offset.Y + scroller.Viewport.Height;
        // 折行时一行可以比一条高:整行都进来。比视口还高的行做不到,那就从它的开头看起(对齐到行尾的话,开头反而在上面看不见)。
        if (top < scroller.Offset.Y || bottom - top > scroller.Viewport.Height) scroller.Offset = new(scroller.Offset.X, top);
        else if (bottom > viewBottom) scroller.Offset = new(scroller.Offset.X, bottom - scroller.Viewport.Height);
    }
    public Rect CellRect(int index, bool left)
    {
        Rect band = Band(index, left);
        return new Rect(band.X + NumberWidth, band.Y, band.Width - NumberWidth, band.Height);
    }
    private void DrawBookmark(DrawingContext context, int index, int digit)
    {
        Rect band = Band(index, true);
        var rect = new Rect(band.X + 1, band.Y + 3, 14, RowHeight - 6);
        context.FillRectangle(Palette.Bookmark, rect, 3);
        var label = new FormattedText(digit.ToString(CultureInfo.InvariantCulture), CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface, 9, Brushes.White);
        context.DrawText(label, new Point(rect.X + (rect.Width - label.Width) / 2, rect.Y + 2));
    }
    /// <summary>设置/清除书签(⌘⇧数字);行索引绑定,重对齐后语义上可能漂移。</summary>
    public void ToggleBookmark(int row, int digit)
    {
        if (row < 0 || row >= _rows.Count || digit is < 1 or > 9) return;
        if (!_bookmarks.Remove(row)) _bookmarks[row] = digit;
        InvalidateVisual();
    }
    /// <summary>跳到书签(⌘数字);命中则选中并滚动到该行。</summary>
    public bool GoToBookmark(int digit)
    {
        foreach (var (row, mark) in _bookmarks)
            if (mark == digit)
            {
                _selected.Clear(); _selected.Add(row); _primary = _anchor = row;
                EnsureVisible(row); InvalidateVisual(); SelectionChanged?.Invoke();
                return true;
            }
        return false;
    }
    /// <summary>匹配的总数。</summary>
    public int FindMatchCount => _findMatches.Count;
    /// <summary>当前匹配的序号(从 0 起);没有匹配为 -1。</summary>
    public int FindIndex => _findCurrent;
    /// <summary>当前匹配:行、侧、在行文本里的起点与长度。</summary>
    public (int Row, bool Left, int Start, int Length)? FindMatch => _findCurrent >= 0 ? _findMatches[_findCurrent] : null;

    /// <summary>按 <paramref name="query"/> 重新找一遍,按行、左侧先于右侧、起点的顺序排列。
    /// 当前匹配还是原来那一处(如果它仍是匹配);否则取原行上的第一处,原行没有就取其后第一处,再没有就回到第一处 —— 眼睛不用跟着跳远。</summary>
    public void SetFind(string query, bool ignoreCase = true)
    {
        (int Row, bool Left, int Start, int Length)? was = FindMatch;
        _findQuery = query ?? "";
        _findIgnoreCase = ignoreCase;
        _findMatches.Clear();
        if (_findQuery.Length > 0)
        {
            var comparison = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            for (int i = 0; i < _rows.Count; i++)
                foreach (bool left in new[] { true, false })
                {
                    var text = (left ? _rows[i].Left : _rows[i].Right)?.Text;
                    if (string.IsNullOrEmpty(text)) continue;
                    for (int at = text.IndexOf(_findQuery, comparison); at >= 0; at = text.IndexOf(_findQuery, at + _findQuery.Length, comparison))
                        _findMatches.Add((i, left, at, _findQuery.Length));
                }
        }
        _findInRow = _findMatches.GroupBy(match => match.Row).ToDictionary(group => group.Key, group => group.Select(match => (match.Left, match.Start, match.Length)).ToList());
        _findCurrent = was is { } keep ? _findMatches.IndexOf(keep) : -1;
        if (_findCurrent < 0 && _findMatches.Count > 0)
            _findCurrent = Math.Max(0, _findMatches.FindIndex(match => match.Row >= (was?.Row ?? 0)));
        InvalidateVisual();
    }

    /// <summary>走到下一处 / 上一处(首尾相接),选中它所在的行并滚动到可见。没有匹配时返回 false。</summary>
    public bool FindNext(bool backwards = false)
    {
        if (_findMatches.Count == 0) return false;
        return ShowMatch(_findCurrent < 0 ? (backwards ? _findMatches.Count - 1 : 0)
            : (_findCurrent + (backwards ? -1 : 1) + _findMatches.Count) % _findMatches.Count);
    }

    /// <summary>现在所有的匹配,排法同上。</summary>
    public IReadOnlyList<(int Row, bool Left, int Start, int Length)> FindMatches => _findMatches;

    /// <summary>把第 <paramref name="index"/> 处当作当前匹配:选中它所在的行,滚动到可见。越了界或没有匹配时返回 false,什么也不动。</summary>
    public bool ShowMatch(int index)
    {
        if ((uint)index >= (uint)_findMatches.Count) return false;
        _findCurrent = index;
        var match = _findMatches[_findCurrent];
        _selected.Clear(); _selected.Add(match.Row); _primary = _anchor = match.Row;
        EnsureVisible(match.Row);
        InvalidateVisual();
        SelectionChanged?.Invoke();
        return true;
    }

    /// <summary>查找匹配:文字下面铺一层底色,当前匹配再描一圈边。只画可见前缀里的部分。</summary>
    private void DrawFindMatches(DrawingContext context, int index, bool left, int drawnLength, double textX, double charWidth, Rect band)
    {
        if (!_findInRow.TryGetValue(index, out var matches)) return;
        foreach (var match in matches)
        {
            if (match.Left != left) continue;
            int start = Math.Clamp(match.Start, 0, drawnLength), length = Math.Clamp(match.Length, 0, drawnLength - start);
            if (length <= 0) continue;
            var rect = new Rect(textX + start * charWidth, band.Y + 2, length * charWidth, RowHeight - 5);
            context.FillRectangle(FindMatchBrush, rect, 2);
            if (_findCurrent >= 0 && _findMatches[_findCurrent] == (index, left, match.Start, match.Length))
                context.DrawRectangle(FindCurrentPen, rect.Deflate(0.75), 2);
        }
    }

    /// <summary>折行时的文字:按视觉行切片,只画落在视口里的那几条。词级高亮、查找匹配、语法着色都按切片裁开;
    /// Tab 画成 4 个空格,和高亮的位置同一个算法。切片最长一条视觉行,所以超长行也不会让一次绘制排版整行。</summary>
    private void DrawWrapped(DrawingContext context, TextCell cell, Rect band, int index, bool left)
    {
        if (HiddenCell is { } hidden && hidden.Row == index && hidden.Left == left) return;   // 单行编辑框正盖在它的第一条视觉行上:别的视觉行不画,免得文字重复
        string text = cell.Text; int columns = _wrapColumns;
        double charWidth = CharWidth, textX = band.X + NumberWidth;
        int lines = LinesOf(cell);
        int firstLine = Math.Clamp((int)Math.Floor((_viewTop - band.Y) / RowHeight), 0, Math.Max(0, lines - 1));
        int lastLine = Math.Clamp((int)Math.Floor((_viewTop + _viewHeight - band.Y - 1) / RowHeight), firstLine, Math.Max(0, lines - 1));
        var tokens = (left ? SyntaxLeft : SyntaxRight)?.Invoke(text);
        _findInRow.TryGetValue(index, out var matches);
        foreach (var (line, start, end) in Slices(text, columns))
        {
            if (line < firstLine) continue;
            if (line > lastLine) break;
            double y = band.Y + line * RowHeight;
            void Fill(int from, int until, IBrush brush, bool outlined)
            {
                int a = Math.Max(from, start), b = Math.Min(until, end);
                if (b <= a) return;
                var rect = new Rect(textX + ColumnsIn(text, start, a) * charWidth, y + 2, ColumnsIn(text, a, b) * charWidth, RowHeight - 5);
                context.FillRectangle(brush, rect, 2);
                if (outlined) context.DrawRectangle(FindCurrentPen, rect.Deflate(0.75), 2);
            }
            foreach (var span in cell.Highlights) Fill(span.Start, span.Start + span.Length, Palette.Word, false);
            if (matches is not null)
                foreach (var match in matches)
                {
                    if (match.Left == left) Fill(match.Start, match.Start + match.Length, FindMatchBrush,
                        _findCurrent >= 0 && _findMatches[_findCurrent] == (index, left, match.Start, match.Length));
                }
            double textY = y + (RowHeight - TextSize * 1.35) / 2;   // 与居中编辑器的文本基线对齐
            void Piece(int from, int until, IBrush brush)
            {
                string piece = text[from..until];
                if (piece.Contains('\t')) piece = piece.Replace("\t", "    ", StringComparison.Ordinal);
                context.DrawText(new FormattedText(piece, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface, TextSize, brush),
                    new Point(textX + ColumnsIn(text, start, from) * charWidth, textY));
            }
            if (tokens is { Count: > 0 })
            {
                int cursor = start;
                foreach (var token in tokens)
                {
                    int from = Math.Max(token.Start, start), until = Math.Min(token.Start + token.Length, end);
                    if (until <= from) continue;
                    if (from > cursor) Piece(cursor, from, Palette.Ink);
                    Piece(from, until, TokenBrush(token.Kind));
                    cursor = Math.Max(cursor, until);
                }
                if (cursor < end) Piece(cursor, end, Palette.Ink);
            }
            else Piece(start, end, Palette.Ink);
            if (line == lines - 1 && cell.Ending is "CRLF" or "CR")
            {
                var marker = new FormattedText(cell.Ending == "CRLF" ? "⏎CRLF" : "⏎CR", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface, 10, Palette.Number);
                context.DrawText(marker, new Point(band.Right - MarkerWidth + 4, y + 5));
            }
        }
    }

    /// <summary>折行时跨行文本选区在一行里的那一段:从 <paramref name="fromColumn"/> 列(字符下标)到 <paramref name="toColumn"/>,
    /// 跨过几条视觉行就分段铺。</summary>
    private void DrawWrappedSelection(DrawingContext context, int index, bool left, int fromColumn, int toColumn)
    {
        var cell = left ? _rows[index].Left : _rows[index].Right;
        Rect band = Band(index, left);
        double charWidth = CharWidth, textX = band.X + NumberWidth;
        if (cell is null)
        {
            context.FillRectangle(Palette.TextSelection, new Rect(textX, band.Y + 1, Math.Max(2, band.Width - NumberWidth), band.Height - 2), 2);
            return;
        }
        string text = cell.Text; int columns = _wrapColumns, lines = LinesOf(cell);
        (int Line, int Column) At(int character)
        {
            character = Math.Clamp(character, 0, text.Length);
            foreach (var (line, start, end) in Slices(text, columns))
                if (character <= end) return (line, ColumnsIn(text, start, character));
            return (lines - 1, columns);
        }
        var from = At(fromColumn); var to = At(toColumn);
        foreach (var (line, start, end) in Slices(text, columns))
        {
            if (line < from.Line) continue;
            if (line > to.Line) break;
            double x0 = line == from.Line ? textX + from.Column * charWidth : textX;
            double x1 = line == to.Line ? textX + to.Column * charWidth : textX + ColumnsIn(text, start, end) * charWidth;
            if (x1 - x0 >= 0.5) context.FillRectangle(Palette.TextSelection, new Rect(x0, band.Y + line * RowHeight + 1, x1 - x0, RowHeight - 2), 2);
        }
    }

    /// <summary>选中当前行所在的整个差异块(所有同 HunkId 的行)。</summary>
    public void SelectHunk(AlignedRow row)
    {
        if (row.HunkId < 0) { SelectRows([row]); return; }
        SelectRows(_rows.Where(r => r.HunkId == row.HunkId).ToList());
    }
    /// <summary>当前跨行文本选区的行范围与侧;无选区为 null。</summary>
    public (int FromRow, int ToRow, bool Left)? TextSelectionRange
    {
        get
        {
            if (_textAnchor is not { } a || _textHead is not { } b || a.Left != b.Left) return null;
            return (Math.Min(a.Row, b.Row), Math.Max(a.Row, b.Row), a.Left);
        }
    }
    /// <summary>宿主构建好菜单后挂到视图并打开(在指针位置弹出)。</summary>
    public void OpenMenu(ContextMenu menu) { ContextMenu = menu; menu.Open(this); }
    private ContextMenu? _menu;
    public new ContextMenu? ContextMenu { get => _menu; set { _menu = value; base.ContextMenu = value; } }
    private ScrollViewer? _scroller;

    protected override Size MeasureOverride(Size availableSize)
    {
        if (_wrap && availableSize.Width != _laidOutWidth) LayoutRows(availableSize.Width);   // 宽度变了,每条视觉行的列数才变
        return new(availableSize.Width, Math.Ceiling(_wrap ? _tops[^1] : _rows.Count * Step));
    }
    private ScrollViewer? Scroller
    {
        get
        {
            if (_scroller is not null) return _scroller;
            _scroller = this.GetVisualAncestors().OfType<ScrollViewer>().FirstOrDefault();
            if (_scroller is not null) _scroller.ScrollChanged += (_, _) => InvalidateVisual();
            return _scroller;
        }
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (_rows.Count == 0) return;
        var scroller = Scroller;
        double top = scroller?.Offset.Y ?? 0;
        _viewTop = top; _viewHeight = scroller?.Viewport.Height ?? Bounds.Height;
        double divisor = Step;
        int first = Math.Max(0, RowAt(top) - 1);
        int last = Math.Min(_rows.Count, RowAt(top + _viewHeight) + 2);
        for (int i = first; i < last; i++)
        {
            var row = _rows[i];
            DrawSide(context, row, i, true);
            DrawSide(context, row, i, false);
            if (_bookmarks.TryGetValue(i, out int digit)) DrawBookmark(context, i, digit);
        }
        if (_textAnchor is { } anchor && _textHead is { } head && anchor.Left == head.Left)
        {
            var (from, to) = anchor.Row <= head.Row ? (anchor, head) : (head, anchor);
            for (int i = from.Row; i <= Math.Min(to.Row, _rows.Count - 1); i++)
            {
                Rect band = Band(i, from.Left);
                double textX = band.X + NumberWidth;
                if (_wrap) { DrawWrappedSelection(context, i, from.Left, i == from.Row ? from.Column : 0, i == to.Row ? to.Column : int.MaxValue); continue; }
                double x0 = i == from.Row ? textX + from.Column * CharWidth : textX;
                double x1 = i == to.Row ? textX + to.Column * CharWidth : band.Right;
                context.FillRectangle(Palette.TextSelection, new Rect(Math.Min(x0, x1), band.Y + 1, Math.Max(2, Math.Abs(x1 - x0)), RowHeight - 2), 2);
            }
        }
    }
    private void DrawSide(DrawingContext context, AlignedRow row, int index, bool left)
    {
        TextCell? cell = left ? row.Left : row.Right;
        Rect band = Band(index, left);
        IBrush? tint = cell is null ? Palette.Ghost
            : row.IsDifferent ? (left ? (row.Right is null ? Palette.Deleted : Palette.Modified) : (row.Left is null ? Palette.Inserted : Palette.Modified))
            : null;
        if (_selected.Contains(index))
        {
            context.FillRectangle(Palette.Selected, band);
            if (tint is not null)
                using (context.PushOpacity(0.45))
                    context.FillRectangle(tint, band);   // 选中时差异色以 45% 叠加
        }
        else if (tint is not null) context.FillRectangle(tint, band);
        if (cell is null) return;
        var number = new FormattedText(cell.LineNumber.ToString(CultureInfo.InvariantCulture), CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface, 11, Palette.Number);
        context.DrawText(number, new Point(band.X + NumberWidth - 8 - number.Width, band.Y + 4));
        if (_wrap) { DrawWrapped(context, cell, band, index, left); return; }
        // 性能关键:FormattedText 会对整行做排版,压缩文件的超长行(数万字符)会让每次重绘卡几秒。
        // 只对"视口内可见的前缀"排版与绘制,其余截断;词级高亮同样按可见前缀裁剪。
        double charWidth = CharWidth;
        int visibleChars = Math.Max(1, (int)((band.Width - NumberWidth - 10) / charWidth) + 1);
        string drawn = cell.Text.Length > visibleChars ? cell.Text[..visibleChars] : cell.Text;
        double textX = band.X + NumberWidth;
        foreach (var span in cell.Highlights)
        {
            int start = Math.Clamp(span.Start, 0, drawn.Length), length = Math.Clamp(span.Length, 0, drawn.Length - start);
            if (length <= 0) continue;
                context.FillRectangle(Palette.Word, new Rect(textX + start * charWidth, band.Y + 2, length * charWidth, RowHeight - 5), 2);
        }
        DrawFindMatches(context, index, left, drawn.Length, textX, charWidth, band);
        // 语法着色:令牌分彩段绘制(等宽字体按字符宽推进,避免逐字符排版开销)
        var syntax = (left ? SyntaxLeft : SyntaxRight)?.Invoke(cell.Text);
        double y = band.Y + (RowHeight - TextSize * 1.35) / 2;   // 与居中编辑器的文本基线对齐
        if (syntax is { Count: > 0 })
        {
            int cursor = 0;
            foreach (var token in syntax)
            {
                int start = Math.Clamp(token.Start, 0, drawn.Length), length = Math.Clamp(token.Length, 0, drawn.Length - start);
                if (start > cursor)
                    context.DrawText(new FormattedText(drawn[cursor..start], CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface, TextSize, Palette.Ink), new Point(textX + cursor * charWidth, y));
                if (length > 0)
                    context.DrawText(new FormattedText(drawn[start..(start + length)], CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface, TextSize, TokenBrush(token.Kind)), new Point(textX + start * charWidth, y));
                cursor = Math.Max(cursor, start + length);
            }
            if (cursor < drawn.Length)
                context.DrawText(new FormattedText(drawn[cursor..], CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface, TextSize, Palette.Ink), new Point(textX + cursor * charWidth, y));
        }
        else
        {
            var text = new FormattedText(drawn, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface, TextSize, Palette.Ink);
            context.DrawText(text, new Point(textX, y));
        }
        if (cell.Text.Length > drawn.Length)
        {
            var more = new FormattedText("…", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface, TextSize, Palette.Number);
            context.DrawText(more, new Point(textX + drawn.Length * charWidth, band.Y + 3));
        }
        if (cell.Ending is "CRLF" or "CR")
        {
            var marker = new FormattedText(cell.Ending == "CRLF" ? "⏎CRLF" : "⏎CR", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface, 10, Palette.Number);
            context.DrawText(marker, new Point(band.Right - MarkerWidth + 4, band.Y + 5));
        }
    }
    private static IBrush TokenBrush(SyntaxTokenKind kind) => kind switch
    {
        SyntaxTokenKind.Keyword => Palette.Keyword,
        SyntaxTokenKind.String => Palette.String,
        SyntaxTokenKind.Comment => Palette.Comment,
        SyntaxTokenKind.Number => Palette.NumberBrush,
        SyntaxTokenKind.Type => Palette.Type,
        _ => Palette.Operator,
    };
    private static double _charWidth;
    private static double CharWidth => _charWidth != 0 ? _charWidth : _charWidth = new FormattedText("M", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface, TextSize, Palette.Ink).Width;
    /// <summary>一行文本里一个字符的宽度(等宽字体);查找匹配的位置按它算。</summary>
    public double CharacterWidth => CharWidth;

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Point point = e.GetPosition(this);
        if (BandAt(point) is not { } hit) return;
        int index = hit.Row;
        bool left = hit.Left;
        var properties = e.GetCurrentPoint(this).Properties;
        if (properties.IsRightButtonPressed)
        {
            // 右键即清除陈旧文本选区:否则旧的拖选范围会劫持"复制此行到对侧"(CopyToSide 优先读选区,审查发现)。
            ClearTextSelection();
            if (!_selected.Contains(index)) { _selected.Clear(); _selected.Add(index); _primary = _anchor = index; InvalidateVisual(); SelectionChanged?.Invoke(); }
            MenuRequested?.Invoke(_rows[index], left);
            e.Handled = true;
            return;
        }
        if (!properties.IsLeftButtonPressed) return;
        Focus();
        if (point.X - Band(index, left).X < NumberWidth)   // 行号列:单击/Shift 范围/Cmd 点选/拖动选择行
        {
            ClearTextSelection();
            ApplyClickSelection(index, e.KeyModifiers);
            _dragging = true;
            e.Pointer.Capture(this);
            e.Handled = true;
            return;
        }
        // 文本区:先按下待判 —— 松开前几乎未移动 = 点击(进编辑);拖动超过阈值 = 跨行文本选择。
        _pressPoint = e.GetPosition(this);
        _pressLocation = LocationAt(_pressPoint.Value, index, left);
        _pressPending = true;
        e.Handled = true;
    }
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_dragging)
        {
            int index = Math.Clamp(RowAt(e.GetPosition(this).Y), 0, _rows.Count - 1);
            if (index != _primary)
            {
                _selected.Clear();
                for (int i = Math.Min(_anchor, index); i <= Math.Max(_anchor, index); i++) _selected.Add(i);
                _primary = index;
                InvalidateVisual(); SelectionChanged?.Invoke();
            }
            return;
        }
        if (!_pressPending || _pressPoint is not { } origin) return;
        var point = e.GetPosition(this);
        if (Math.Abs(point.X - origin.X) < 4 && Math.Abs(point.Y - origin.Y) < 3) return;   // 拖动阈值
        if (!_textSelecting)
        {
            _textSelecting = true;
            _textAnchor = _pressLocation;
            e.Pointer.Capture(this);
        }
        if (BandAt(point) is { } location)
            _textHead = LocationAt(point, location.Row, location.Left);
        InvalidateVisual();
    }
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_dragging) { _dragging = false; e.Pointer.Capture(null); e.Handled = true; return; }
        if (!_pressPending) { if (_textSelecting) { e.Pointer.Capture(null); e.Handled = true; } return; }
        _pressPending = false;
        var location = _pressLocation;
        _pressPoint = null;
        e.Handled = true;
        if (_textSelecting) { _textSelecting = false; e.Pointer.Capture(null); return; }   // 拖选结束,保留文本选区
        if (location.Row >= _rows.Count) return;   // 按住期间行集被替换:越界即放弃本次点击,不误编辑错误行
        ClearTextSelection();
        _selected.Clear(); _selected.Add(location.Row); _primary = _anchor = location.Row;
        InvalidateVisual(); SelectionChanged?.Invoke();
        EditRequested?.Invoke(_rows[location.Row], location.Left);
    }
    /// <summary>行集替换(重对齐/新文件)时丢弃进行中的指针交互:陈旧的按下/拖选状态指向旧行号,会误编辑甚至越界。</summary>
    private void ResetPointerState()
    {
        _pressPending = false;
        _pressPoint = null;
        _textSelecting = false;
        _dragging = false;
    }
    private (int Row, int Column, bool Left) LocationAt(Point point, int row, bool left)
    {
        var cell = left ? _rows[row].Left : _rows[row].Right;
        string text = cell?.Text ?? "";
        double textX = Band(row, left).X + NumberWidth;
        if (!_wrap)
        {
            int column = Math.Clamp((int)((point.X - textX) / CharWidth), 0, text.Length);
            return (row, column, left);
        }
        int visual = Math.Clamp((int)((point.Y - Band(row, left).Y) / RowHeight), 0, LinesOf(cell) - 1);
        return (row, CharacterAt(text, _wrapColumns, visual, Math.Max(0, (int)((point.X - textX) / CharWidth))), left);
    }
    /// <summary>当前跨行文本选区(单侧);无选区返回空串。</summary>
    public string SelectedText()
    {
        if (_textAnchor is not { } a || _textHead is not { } b || a.Left != b.Left) return "";
        var (from, to) = a.Row <= b.Row ? (a, b) : (b, a);
        var builder = new System.Text.StringBuilder();
        for (int i = from.Row; i <= to.Row; i++)
        {
            var cell = from.Left ? _rows[i].Left : _rows[i].Right;
            if (cell is null) { builder.AppendLine(); continue; }
            int start = i == from.Row ? from.Column : 0;
            int end = i == to.Row ? Math.Min(to.Column, cell.Text.Length) : cell.Text.Length;
            if (end > start) builder.Append(cell.Text[start..end]);
            if (i < to.Row) builder.Append('\n');
        }
        return builder.ToString();
    }
    public void ClearTextSelection()
    {
        if (_textAnchor is null && _textHead is null) return;
        _textAnchor = _textHead = null;
        InvalidateVisual();
    }
    /// <summary>测试/程序化入口:设置跨行文本选区。</summary>
    public void SetTextSelection(int fromRow, int fromColumn, int toRow, int toColumn, bool left)
    {
        _textAnchor = (fromRow, fromColumn, left);
        _textHead = (toRow, toColumn, left);
        InvalidateVisual();
    }

    private Point? _pressPoint;
    private (int Row, int Column, bool Left) _pressLocation;
    private void ApplyClickSelection(int index, KeyModifiers modifiers)
    {
        bool toggle = modifiers.HasFlag(KeyModifiers.Control) || modifiers.HasFlag(KeyModifiers.Meta);
        if (modifiers.HasFlag(KeyModifiers.Shift) && _anchor >= 0)
        {
            _selected.Clear();
            for (int i = Math.Min(_anchor, index); i <= Math.Max(_anchor, index); i++) _selected.Add(i);
        }
        else if (toggle)
        {
            if (!_selected.Remove(index)) _selected.Add(index);
            _anchor = index;
        }
        else { _selected.Clear(); _selected.Add(index); _anchor = index; }
        _primary = index;
        InvalidateVisual(); SelectionChanged?.Invoke();
    }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if ((e.KeyModifiers & (KeyModifiers.Meta | KeyModifiers.Control)) != 0 && e.Key is >= Key.D1 and <= Key.D9)
        {
            int digit = e.Key - Key.D1 + 1;
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) ToggleBookmark(Math.Max(0, _primary), digit);
            else GoToBookmark(digit);
            e.Handled = true;
            return;
        }
        if (e.Key != Key.C || (e.KeyModifiers & (KeyModifiers.Meta | KeyModifiers.Control)) == 0) return;
        string text = SelectedText();
        if (text.Length == 0) return;
        TopLevel.GetTopLevel(this)?.Clipboard?.SetTextAsync(text);
        e.Handled = true;
    }
    public int IndexOfRow(AlignedRow row) => IndexOf(row);
    private int IndexOf(AlignedRow row)
    {
        for (int i = 0; i < _rows.Count; i++) if (ReferenceEquals(_rows[i], row)) return i;
        return -1;
    }
}
