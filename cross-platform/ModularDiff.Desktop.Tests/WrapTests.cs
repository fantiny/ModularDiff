using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ModularDiff.Contracts;
using ModularDiff.Core;
using ModularDiff.Desktop;

/// <summary>自动换行 —— WPF 版有(Alt+Z,WrapLines),macOS 版此前长行只能截断。同一套算法:过长的行按字符列折成几条视觉行
/// (Tab 占 4 列、宽字符占 2 列),一行的高度取两侧的较大值,所以两边保持对齐。关着的时候布局必须与原先逐像素一致。</summary>
internal static class WrapTests
{
    private static void Pump(Window window, int milliseconds = 150)
    {
        var end = DateTime.UtcNow.AddMilliseconds(milliseconds);
        while (DateTime.UtcNow < end) { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Thread.Sleep(10); }
    }

    private static void Press(Window window, PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        HeadlessWindowExtensions.KeyPressQwerty(window, key, modifiers);
        HeadlessWindowExtensions.KeyReleaseQwerty(window, key, modifiers);
        Pump(window, 200);
    }

    /// <summary>Like a real click: the press, a moment (the view takes the focus), then the release at the same place.</summary>
    private static void Click(MainWindow window, Point point)
    {
        HeadlessWindowExtensions.MouseDown(window, point, MouseButton.Left);
        Pump(window, 60);
        HeadlessWindowExtensions.MouseUp(window, point, MouseButton.Left);
        Pump(window, 150);
    }

    private static bool TextRowsShown(MainWindow w) => w.GetVisualDescendants().OfType<AlignedRowsView>().Any(v => v.RowCount > 0);

    private static MainWindow Open(string plugins, string left, string right, Action<bool, string> check, string[]? extra = null, string what = "file compare")
    {
        string[] arguments = ["--plugins", plugins, "--left", left, "--right", right, "--auto-compare", .. extra ?? []];
        var window = new MainWindow(arguments);
        window.Show();
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (!TextRowsShown(window) && DateTime.UtcNow < deadline) Pump(window, 20);
        check(TextRowsShown(window), $"{what}: the window did not get ready (status: {window.StatusText})");
        Pump(window, 150);
        return window;
    }

    private static AlignedRowsView View(MainWindow window) => window.GetVisualDescendants().OfType<AlignedRowsView>().Single();
    private static ScrollViewer Scroller(AlignedRowsView view) => view.GetVisualAncestors().OfType<ScrollViewer>().First();
    private static string X(int count, char c = 'x') => new(c, count);
    private static int Ceil(int a, int b) => (a + b - 1) / b;

    /// <summary>One pixel of the rendered window, as red, green, blue, alpha.</summary>
    private static (byte R, byte G, byte B, byte A) Pixel(Window window, Point point)
    {
        using var frame = window.CaptureRenderedFrame();
        Check(frame is not null && frame.Format == PixelFormat.Rgba8888, $"a rendered frame in RGBA is expected (got {frame?.Format})");
        var buffer = new byte[4];
        var pinned = GCHandle.Alloc(buffer, GCHandleType.Pinned);
        try { frame!.CopyPixels(new PixelRect((int)Math.Round(point.X), (int)Math.Round(point.Y), 1, 1), pinned.AddrOfPinnedObject(), 4, 4); }
        finally { pinned.Free(); }
        return (buffer[0], buffer[1], buffer[2], buffer[3]);
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    /// <summary>一个控件的范围内,每一行文字的墨迹:最左、最右的墨点(相对控件)。一帧里量完。</summary>
    private static (double First, double Last)[] InkLines(Window window, Control control)
    {
        window.UpdateLayout();
        var origin = control.TranslatePoint(new Point(0, 0), window)!.Value; var size = control.Bounds.Size;
        using var frame = window.CaptureRenderedFrame();
        int w = (int)size.Width, h = (int)size.Height;
        var buffer = new byte[w * h * 4]; var pinned = GCHandle.Alloc(buffer, GCHandleType.Pinned);
        try { frame!.CopyPixels(new PixelRect((int)origin.X, (int)origin.Y, w, h), pinned.AddrOfPinnedObject(), buffer.Length, w * 4); }
        finally { pinned.Free(); }
        var lines = new List<(double, double)>(); int start = -1, first = -1, last = -1;
        void Flush() { if (start >= 0) lines.Add((first, last)); start = -1; }
        for (int y = 0; y < h; y++)
        {
            int rowFirst = -1, rowLast = -1;
            for (int x = 0; x < w; x++)
            {
                int i = (y * w + x) * 4;
                if (buffer[i] < 110 && buffer[i + 1] < 120 && buffer[i + 2] < 140) { if (rowFirst < 0) rowFirst = x; rowLast = x; }   // the ink colour, not the blue focus border
            }
            if (rowFirst >= 0) { if (start < 0) { start = y; first = rowFirst; last = rowLast; } else last = rowLast; }
            else Flush();
        }
        Flush();
        return lines.ToArray();
    }
    private static Point InWindow(AlignedRowsView view, Window window, double x, double y) => view.TranslatePoint(new Point(x, y), window)!.Value;
    private static bool IsInk((byte R, byte G, byte B, byte A) pixel) => pixel.R < 140 && pixel.G < 140 && pixel.B < 170;   // the dark text colour, not any row tint

    /// <summary>Edits a cell inline and closes the editor with Enter.</summary>
    private static void EditCell(MainWindow window, int row, bool left, string text, Action<bool, string> check)
    {
        window.UpdateLayout(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); window.UpdateLayout();
        window.BeginEditRow(row, left);
        var editor = window.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(t => t.Name == "CellEditor" && t.IsVisible);
        check(editor is not null, "inline cell editor realized");
        editor!.Text = text; Dispatcher.UIThread.RunJobs(); Pump(window, 150);
        HeadlessWindowExtensions.KeyPressQwerty(window, PhysicalKey.Enter, RawInputModifiers.None);
        HeadlessWindowExtensions.KeyReleaseQwerty(window, PhysicalKey.Enter, RawInputModifiers.None);
        Pump(window, 150);
    }

    private static Avalonia.Controls.Primitives.ToggleButton WrapButton(MainWindow window) => window.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>().Single(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "md_tip_wrap");

    public static void Run(string pluginsPath, PluginCatalog plugins, Action<bool, string> check)
    {
        check(Dispatcher.UIThread.CheckAccess() && SynchronizationContext.Current is not null, "wrap tests create windows: they need the UI thread and its synchronization context");

        // ───────── 算术 ─────────
        check(AlignedRowsView.VisualLines("", 64) == 1 && AlignedRowsView.VisualLines(X(64), 64) == 1 && AlignedRowsView.VisualLines(X(65), 64) == 2
            && AlignedRowsView.VisualLines(X(128), 64) == 2 && AlignedRowsView.VisualLines(X(129), 64) == 3,
            "a visual line holds so many columns; what does not fit goes on to the next");
        check(AlignedRowsView.VisualLines("a\tb", 5) == 2 && AlignedRowsView.VisualLines("a\tb", 6) == 1, "a tab takes four columns");
        check(AlignedRowsView.VisualLines("中文", 3) == 2 && AlignedRowsView.VisualLines("中文", 4) == 1 && AlignedRowsView.VisualLines("a中", 2) == 2,
            "a wide character takes two columns, and moves whole to the next line when one column is left");
        check(AlignedRowsView.VisualLines("🙂a", 2) == 2 && AlignedRowsView.VisualLines("🙂", 2) == 1, "an emoji takes two columns, not four");
        // 快捷键判定(纯函数):⌥Z 换行;不带 ⌘/Ctrl,免得和撤销混在一起
        var (meta, control, alt, shift, none) = (Avalonia.Input.KeyModifiers.Meta, Avalonia.Input.KeyModifiers.Control, Avalonia.Input.KeyModifiers.Alt, Avalonia.Input.KeyModifiers.Shift, Avalonia.Input.KeyModifiers.None);
        check(MainWindow.IsWrapKey(Avalonia.Input.Key.Z, alt) && MainWindow.IsWrapKey(Avalonia.Input.Key.Z, alt | shift), "⌥Z (⌥⇧Z too) toggles wrapping");
        check(!MainWindow.IsWrapKey(Avalonia.Input.Key.Z, meta | alt) && !MainWindow.IsWrapKey(Avalonia.Input.Key.Z, control | alt) && !MainWindow.IsWrapKey(Avalonia.Input.Key.Z, meta)
            && !MainWindow.IsWrapKey(Avalonia.Input.Key.Z, control) && !MainWindow.IsWrapKey(Avalonia.Input.Key.Z, none) && !MainWindow.IsWrapKey(Avalonia.Input.Key.F, alt),
            "⌘Z, ⌃Z, ⌥⌘Z and ⌥⌃Z are left to undo, as are Z alone and ⌥F");
        // 切片与定位:Tab 占 4 列;放不下的字符整段挪到下一条视觉行
        check(AlignedRowsView.Slices("a\tbcdef", 5).SequenceEqual([(0, 0, 2), (1, 2, 7)]) && AlignedRowsView.Slices("", 5).SequenceEqual([(0, 0, 0)])
            && AlignedRowsView.Slices("中文", 3).SequenceEqual([(0, 0, 1), (1, 1, 2)]),
            $"where each visual line begins and ends in the text ({string.Join(" ; ", AlignedRowsView.Slices("a\tbcdef", 5))})");
        check(AlignedRowsView.ColumnsIn("a\tb", 0, 2) == 5 && AlignedRowsView.ColumnsIn("中文", 0, 2) == 4 && AlignedRowsView.ColumnsIn("ab", 1, 2) == 1, "how many columns a stretch of text takes");
        check(AlignedRowsView.CharacterAt("a\tbcdef", 5, 1, 3) == 5 && AlignedRowsView.CharacterAt("a\tbcdef", 5, 0, 4) == 2 && AlignedRowsView.CharacterAt("a\tbcdef", 5, 0, 0) == 0
            && AlignedRowsView.CharacterAt("a\tbcdef", 5, 1, 99) == 7 && AlignedRowsView.CharacterAt("中文", 2, 1, 0) == 1,
            "the character at a column of a visual line: inside the tab is the end of that line, past the end is the end");

        string root = Path.Combine(Path.GetTempPath(), "ModularDiff-wrap-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string left = Path.Combine(root, "L.txt"), right = Path.Combine(root, "R.txt");
        string longLine = X(150), longer = X(300, 'y');
        File.WriteAllText(left, $"one\n{longLine}\n{longer}\nfour\n"); File.WriteAllText(right, $"one\n{longLine}\nthree\nfour\n");
        string bigLeft = Path.Combine(root, "big-L.txt"), bigRight = Path.Combine(root, "big-R.txt");
        try
        {
            var pair = Open(pluginsPath, left, right, check);
            var view = View(pair);
            // 这份对齐把左右都不同的行拆成"删除一行、插入一行":one | X150 | (右侧 three) | (左侧 Y300) | four
            check(view.RowCount == 5 && View(pair).Rows[1].Left?.Text == longLine && View(pair).Rows[1].Right?.Text == longLine
                && View(pair).Rows[2].Right?.Text == "three" && View(pair).Rows[2].Left is null && View(pair).Rows[3].Left?.Text == longer && View(pair).Rows[3].Right is null,
                $"the sample aligns as five rows ({view.RowCount} rows)");
            int columns = AlignedRowsView.ColumnsThatFit(Math.Max(80, view.Bounds.Width / 2));
            check(columns == (int)((Math.Max(80, view.Bounds.Width / 2) - 100) / view.CharacterWidth) && columns >= 40,
                $"the columns a visual line holds follow from the width of a side, the number column and the ending marker taken off ({columns})");
            check(AlignedRowsView.ColumnsThatFit(100 + 40 * view.CharacterWidth) == 40 && AlignedRowsView.ColumnsThatFit(150) == 10, "… forty where forty fit, and ten at the very least");

            // ───────── 关着(默认):与原先一致 ─────────
            check(!view.Wrap && view.WrapColumns == -1 && WrapButton(pair).IsChecked != true, "wrapping is off until it is asked for");
            check(Enumerable.Range(0, 5).All(i => view.RowHeightOf(i) == 22 && view.RowTopOf(i) == i * 22) && view.CellRect(1, true).Height == 22 && view.Measured().Height == 110,
                "off: every row is one line high, stacked as before");
            double viewWidth = view.Bounds.Width;

            // ───────── 开着:长行变高,两侧一样高 ─────────
            // 键盘焦点要先在本窗口里:无头环境关掉窗口后不清焦点,按键会送到已关窗口里最后聚焦的那个输入框。
            view.Focus(); Pump(pair, 50);
            Press(pair, PhysicalKey.Z, RawInputModifiers.Alt);
            check(view.Wrap && WrapButton(pair).IsChecked == true, "⌥Z turns wrapping on, and the toolbar button shows it");
            int c = view.WrapColumns;
            check(c == columns, $"the view wraps at {columns} columns (does {c})");
            int[] lines = [1, Ceil(150, c), 1, Ceil(300, c), 1];
            double[] tops = [0, lines[0] * 22, (lines[0] + lines[1]) * 22, (lines[0] + lines[1] + lines[2]) * 22, (lines[0] + lines[1] + lines[2] + lines[3]) * 22];
            check(Enumerable.Range(0, 5).All(i => view.RowHeightOf(i) == lines[i] * 22),
                $"a long line is as high as its visual lines ({string.Join(",", Enumerable.Range(0, 5).Select(i => view.RowHeightOf(i)))}; {string.Join(",", lines)} lines expected)");
            check(Enumerable.Range(0, 5).All(i => view.RowTopOf(i) == tops[i]) && view.Measured().Height == tops[4] + 22,
                $"the rows are stacked by their heights ({string.Join(",", Enumerable.Range(0, 5).Select(i => view.RowTopOf(i)))})");

            // 像素:长行的第二条视觉行上有字;最后一条上字到头之后是空的
            double glyphX = 46 + view.CharacterWidth * 5.5;   // past the number column (46 wide), in the middle of the sixth character
            Pump(pair, 150);
            check(IsInk(Pixel(pair, InWindow(view, pair, glyphX, tops[1] + 11))) && IsInk(Pixel(pair, InWindow(view, pair, glyphX, tops[1] + 22 + 11))),
                "on: the long line's text shows on its first visual line and on its second");
            int lastLine = lines[1] - 1, onLast = 150 - lastLine * c;   // characters shown on the last visual line
            check(IsInk(Pixel(pair, InWindow(view, pair, glyphX, tops[1] + lastLine * 22 + 11)))
                && !IsInk(Pixel(pair, InWindow(view, pair, 46 + (onLast + 5) * view.CharacterWidth, tops[1] + lastLine * 22 + 11))),
                $"the last visual line has text up to where the line ends ({onLast} characters) and nothing after");

            // 编辑框随行变高,里面的文字也折行
            pair.UpdateLayout(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); pair.UpdateLayout();
            pair.BeginEditRow(1, true);
            var editor = pair.GetVisualDescendants().OfType<TextBox>().First(t => t.Name == "CellEditor" && t.IsVisible);
            Pump(pair, 150);
            check(editor.Bounds.Height == lines[1] * 22 && editor.TextWrapping == TextWrapping.Wrap,
                $"the cell editor is as high as its row and wraps its text (height {editor.Bounds.Height}, {editor.TextWrapping})");
            // 编辑框折在视图折的地方:一行排得下同样多的字符 —— 行尾标记的位置留给视图,编辑框不去占。
            // 2026-11-30 实机截图:编辑框每行比视图多排六七个字符,一进编辑模式长行就重排。
            // (带空格的文字例外:文本框按词折,视图按列折 —— 那是文本框的天性,这里只保证"一行排得下一样多"。)
            string foldLeft = Path.Combine(root, "fold-L.txt"), foldRight = Path.Combine(root, "fold-R.txt");
            File.WriteAllText(foldLeft, "head\n" + X(135) + "\nshort\n"); File.WriteAllText(foldRight, "head\n" + X(135) + "\nshort\n");
            var folding = Open(pluginsPath, foldLeft, foldRight, check, ["--wrap"], "file compare with a line that folds twice");
            var foldingView = View(folding);
            check(foldingView.WrapColumns == c && foldingView.VisualLinesOf(1, true) == 3, $"the 135-character line folds into three visual lines at {c} columns ({foldingView.WrapColumns} columns, {foldingView.VisualLinesOf(1, true)} lines)");
            folding.BeginEditRow(1, true);
            var foldEditor = folding.GetVisualDescendants().OfType<TextBox>().First(t => t.Name == "CellEditor" && t.IsVisible);
            Pump(folding, 150);
            check(Math.Floor(foldEditor.Bounds.Width / foldingView.CharacterWidth) == foldingView.WrapColumns,
                $"the editor is as wide as the view's text: it holds as many characters per line as the view folds at ({foldEditor.Bounds.Width} px = {foldEditor.Bounds.Width / foldingView.CharacterWidth:0.0} characters; the view folds at {foldingView.WrapColumns})");
            // 折在哪几个字符之后:看像素。三行文字,第三行只有剩下的 7 个字符那么宽(按 71 个字符折的话只有两行)。
            var ink = InkLines(folding, foldEditor); double cw = foldingView.CharacterWidth;
            check(ink.Length == 3 && ink[2].Last < 8 * cw && ink[1].Last > 63 * cw,
                $"… and folds after the same characters: three lines of text in the editor, the third as long as the {135 - 2 * c} characters left over ({ink.Length} lines; last x of each: {string.Join(", ", ink.Select(line => line.Last.ToString("0")))}; a character is {cw:0.0} px)");
            folding.Close();
            HeadlessWindowExtensions.KeyPressQwerty(pair, PhysicalKey.Escape, RawInputModifiers.None); HeadlessWindowExtensions.KeyReleaseQwerty(pair, PhysicalKey.Escape, RawInputModifiers.None); Pump(pair, 100);

            // 两侧不一样长的一行(右侧就地改短):两侧同高 —— 取较高的那一侧
            EditCell(pair, 1, false, X(70), check);
            Pump(pair, 150);
            check(view.RowHeightOf(1) == lines[1] * 22 && view.CellRect(1, true).Height == view.CellRect(1, false).Height && view.CellRect(1, true).Y == view.CellRect(1, false).Y,
                $"both sides of a row are as high as the taller one, so they stay aligned (left {view.CellRect(1, true).Height}, right {view.CellRect(1, false).Height}; {lines[1]} lines expected)");
            EditCell(pair, 1, false, X(200, 'w'), check);      // now the right side is the longer one
            Pump(pair, 150);
            check(view.RowHeightOf(1) == Ceil(200, c) * 22 && view.CellRect(1, true).Height == Ceil(200, c) * 22 && view.CellRect(1, false).Height == Ceil(200, c) * 22,
                $"whichever side is longer decides the height: now the right one (left {view.CellRect(1, true).Height}, right {view.CellRect(1, false).Height}; {Ceil(200, c)} lines expected)");
            check(Enumerable.Range(0, 5).All(i => view.RowAt(view.RowTopOf(i)) == i) && view.RowAt(view.RowTopOf(2) + 21.9) == 2 && view.RowAt(view.RowTopOf(3) - 0.1) == 2,
                $"a coordinate belongs to the row it is in, boundaries included ({string.Join(",", Enumerable.Range(0, 5).Select(i => view.RowAt(view.RowTopOf(i))))})");
            EditCell(pair, 1, false, X(70), check);          // back to the left side being the longer one, as the rest expects
            Pump(pair, 150);
            check(view.RowHeightOf(1) == lines[1] * 22, $"… and back once the right side is short again ({view.RowHeightOf(1)})");

            // 命中:长行第三条视觉行上的点击落在那一行(不折行时这个纵坐标已经在好几行之外)
            Point deep = InWindow(view, pair, glyphX, tops[3] + 2 * 22 + 11);
            Click(pair, deep);
            var deepEditor = pair.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(t => t.Name == "CellEditor" && t.IsVisible);
            check(view.PrimarySelected == 3 && deepEditor is not null && deepEditor.Text == longer, "a click on a lower visual line of a long line lands on that line's row and opens it for editing");
            HeadlessWindowExtensions.KeyPressQwerty(pair, PhysicalKey.Escape, RawInputModifiers.None); HeadlessWindowExtensions.KeyReleaseQwerty(pair, PhysicalKey.Escape, RawInputModifiers.None); Pump(pair, 100);

            // 跨视觉行的拖选:从第一条视觉行的第 60 列拖到第二条的第 5 列
            // 落点取在列的内部:正好压在两列的边界上,浮点误差会把它算到隔壁一列
            HeadlessWindowExtensions.MouseDown(pair, InWindow(view, pair, 46 + (60 + 0.3) * view.CharacterWidth, tops[1] + 11), MouseButton.Left); Pump(pair, 30);
            HeadlessWindowExtensions.MouseMove(pair, InWindow(view, pair, 46 + (5 + 0.3) * view.CharacterWidth, tops[1] + 22 + 11), RawInputModifiers.LeftMouseButton); Pump(pair, 30);
            HeadlessWindowExtensions.MouseUp(pair, InWindow(view, pair, 46 + (5 + 0.3) * view.CharacterWidth, tops[1] + 22 + 11), MouseButton.Left); Pump(pair, 150);
            check(view.TextSelectionRange == (1, 1, true) && view.SelectedText() == X(9),
                $"dragging from one visual line of a row to the next selects the text between, in that one row (range {view.TextSelectionRange}, '{view.SelectedText()}')");
            // 选区铺在第一条视觉行的末尾和第二条的开头,中间没有
            // 选区是半透明的蓝,和底色混在一起(白、或者差异行的浅黄):看蓝比红高出多少,不比纯色值
            bool IsSelection((byte R, byte G, byte B, byte A) pixel) => pixel.B - pixel.R > 60;
            view.SetTextSelection(1, 60, 1, 69, true); Pump(pair, 100);
            check(IsSelection(Pixel(pair, InWindow(view, pair, 46 + 62 * view.CharacterWidth, tops[1] + 3))) && IsSelection(Pixel(pair, InWindow(view, pair, 46 + 2 * view.CharacterWidth, tops[1] + 22 + 3)))
                && !IsSelection(Pixel(pair, InWindow(view, pair, 46 + 30 * view.CharacterWidth, tops[1] + 22 + 3))) && !IsSelection(Pixel(pair, InWindow(view, pair, 46 + 30 * view.CharacterWidth, tops[1] + 3))),
                "a selection that crosses from one visual line to the next is painted on both, where it is");
            view.ClearTextSelection();

            // 查找匹配跨过视觉行的边界:底色和当前匹配的描边分两段画,各在各自那条视觉行上
            string straddle = Path.Combine(root, "straddle-L.txt"), straddleRight = Path.Combine(root, "straddle-R.txt");
            string straddling = X(c - 2, 'p') + "TARGET" + X(80, 'q');
            File.WriteAllText(straddle, $"head\n{straddling}\n"); File.WriteAllText(straddleRight, $"head\n{straddling}\n");
            var found = Open(pluginsPath, straddle, straddleRight, check, ["--wrap"], "file compare with a match across visual lines");
            var foundView = View(found);
            foundView.Focus(); Pump(found, 50);
            found.FindText = "TARGET"; Pump(found, 150);
            double rowTop = foundView.RowTopOf(1), rowHeight = foundView.RowHeightOf(1);
            // 取样点在当前匹配的上描边上:橙色描边压着琥珀底色。判据只看"暖"和"蓝分量低",不比对纯色值。
            bool Amber((byte R, byte G, byte B, byte A) pixel) => pixel.B < 120 && pixel.R - pixel.B > 100;
            bool Orange((byte R, byte G, byte B, byte A) pixel) => pixel.R >= 160 && pixel.B < 60;
            var onFirst = Pixel(found, InWindow(foundView, found, 46 + (c - 1) * foundView.CharacterWidth, rowTop + 3));
            var onSecond = Pixel(found, InWindow(foundView, found, 46 + 2 * foundView.CharacterWidth, rowTop + 22 + 3));
            var beside = Pixel(found, InWindow(foundView, found, 46 + 10 * foundView.CharacterWidth, rowTop + 3));
            var outlineFirst = Pixel(found, InWindow(foundView, found, 46 + (c - 2) * foundView.CharacterWidth + 0.5, rowTop + 12));
            var outlineSecond = Pixel(found, InWindow(foundView, found, 46 + 0.5, rowTop + 22 + 12));
            check(foundView.RowCount == 2 && rowHeight == Ceil(c + 84, c) * 22 && found.FindState.Count == 2 && found.FindMatch == (1, true, c - 2, 6) && foundView.WrapColumns == c,
                $"the sample as expected (rows {foundView.RowCount}, row height {rowHeight}, columns {foundView.WrapColumns} vs {c}, match {found.FindMatch})");
            check(Amber(onFirst) && Amber(onSecond) && !Amber(beside),
                $"a match that crosses from one visual line to the next is painted on both ({onFirst}; {onSecond}; beside it {beside})");
            // 当前匹配的描边:第一段在它自己的左边缘,第二段在这条视觉行的开头
            check(Orange(outlineFirst) && Orange(outlineSecond), $"the outline follows the match onto the next visual line ({outlineFirst}; {outlineSecond})");
            var pastSecond = Pixel(found, InWindow(foundView, found, 46 + (6 - (c - (c - 2))) * foundView.CharacterWidth + 0.5 * foundView.CharacterWidth, rowTop + 22 + 3));
            check(!Amber(pastSecond), $"the second part of the match ends where the match does, four columns into the visual line ({pastSecond})");
            found.Close();

            // 宽字符占两列,一条视觉行上放得下的字符数不到列数的一半:跨过边界的匹配,前一段在这一行就停住,
            // 不会按"列数"铺到这一行文字之外的地方去。(切片的字符数可以比列数少 —— 只有宽字符和 Tab 会这样。)
            string wideLeft = Path.Combine(root, "wide-L.txt"), wideRight = Path.Combine(root, "wide-R.txt");
            int perLine = c / 2;                                                   // wide characters on a visual line
            string wideText = new string('甲', perLine - 1) + "目标" + new string('乙', 40);   // 目标 begins on the last wide character of the first visual line
            File.WriteAllText(wideLeft, wideText + "\n"); File.WriteAllText(wideRight, wideText + "\n");
            var wided = Open(pluginsPath, wideLeft, wideRight, check, ["--wrap"], "file compare in wide characters");
            var widedView = View(wided);
            widedView.Focus(); Pump(wided, 50);
            wided.FindText = "目标"; Pump(wided, 150);
            double wideTop = widedView.RowTopOf(0);
            var lastWide = Pixel(wided, InWindow(widedView, wided, 46 + (c - 1.5) * widedView.CharacterWidth, wideTop + 3));
            var pastTheLine = Pixel(wided, InWindow(widedView, wided, 46 + (c + 0.5) * widedView.CharacterWidth, wideTop + 3));
            var further = Pixel(wided, InWindow(widedView, wided, 46 + (c + 2.5) * widedView.CharacterWidth, wideTop + 3));
            check(widedView.WrapColumns == c && widedView.FindMatch == (0, true, perLine - 1, 2) && widedView.RowHeightOf(0) == Ceil(2 * (wideText.Length), c) * 22,
                $"the sample as expected (columns {widedView.WrapColumns}, match {widedView.FindMatch}, row height {widedView.RowHeightOf(0)})");
            check(Amber(lastWide) && !Amber(pastTheLine) && !Amber(further),
                $"a match that crosses the end of a visual line of wide characters is painted up to that end and no further ({lastWide}; past it {pastTheLine}, {further})");
            wided.Close();

            // 折行的绘制里 Tab 占 4 列(画成 4 个空格),和高亮的位置同一个算法
            string tabLeft = Path.Combine(root, "tab-L.txt"), tabRight = Path.Combine(root, "tab-R.txt");
            File.WriteAllText(tabLeft, "head\n\txxxxxxxx\n"); File.WriteAllText(tabRight, "head\n\txxxxxxxx\n");
            var tabbed = Open(pluginsPath, tabLeft, tabRight, check, ["--wrap"], "file compare with a tab");
            var tabbedView = View(tabbed);
            double tabTop = tabbedView.RowTopOf(1);
            check(!IsInk(Pixel(tabbed, InWindow(tabbedView, tabbed, 46 + 1.5 * tabbedView.CharacterWidth, tabTop + 11))) && IsInk(Pixel(tabbed, InWindow(tabbedView, tabbed, 46 + 4.5 * tabbedView.CharacterWidth, tabTop + 11)))
                && IsInk(Pixel(tabbed, InWindow(tabbedView, tabbed, 46 + 5.5 * tabbedView.CharacterWidth, tabTop + 11))),
                "on: a tab takes four columns, so what follows it starts in the fifth");
            tabbed.Close();

            // Tab 不在制表位上的时候也是 4 列(从它自己起算,不是到下一个制表位):x 之后是 Tab,后面的 x 在第 6 列(下标 5)
            string offStopLeft = Path.Combine(root, "offstop-L.txt"), offStopRight = Path.Combine(root, "offstop-R.txt");
            File.WriteAllText(offStopLeft, "head\nx\txxxxxxxx\n"); File.WriteAllText(offStopRight, "head\nx\txxxxxxxx\n");
            var offStop = Open(pluginsPath, offStopLeft, offStopRight, check, ["--wrap"], "file compare with a tab off a tab stop");
            var offStopView = View(offStop);
            double offStopTop = offStopView.RowTopOf(1);
            check(IsInk(Pixel(offStop, InWindow(offStopView, offStop, 46 + 0.5 * offStopView.CharacterWidth, offStopTop + 11)))
                && !IsInk(Pixel(offStop, InWindow(offStopView, offStop, 46 + 3.5 * offStopView.CharacterWidth, offStopTop + 11)))
                && !IsInk(Pixel(offStop, InWindow(offStopView, offStop, 46 + 4.5 * offStopView.CharacterWidth, offStopTop + 11)))
                && IsInk(Pixel(offStop, InWindow(offStopView, offStop, 46 + 5.5 * offStopView.CharacterWidth, offStopTop + 11))),
                "on: a tab off a tab stop still takes four columns from where it is: x, four blank, then x in the sixth");
            offStop.Close();

            // 行尾标记(CRLF)只在最后一条视觉行上,不跟着每一条视觉行走
            string endedLeft = Path.Combine(root, "ended-L.txt"), endedRight = Path.Combine(root, "ended-R.txt");
            File.WriteAllText(endedLeft, "head\r\n" + X(150) + "\r\n"); File.WriteAllText(endedRight, "head\r\n" + X(150) + "\r\n");
            var ended = Open(pluginsPath, endedLeft, endedRight, check, ["--wrap"], "file compare with CRLF endings");
            var endedView = View(ended);
            double bandRight = endedView.Bounds.Width / 2;                 // the left side's band
            // 标记在行尾标记的地方(右起 54 像素):那里除了标记没有别的。看有没有深色的像素(标记是灰的,底色是白的)。
            const double markerWidth = 54;
            bool Dark((byte R, byte G, byte B, byte A) pixel) => pixel.R < 200 && pixel.G < 200 && pixel.B < 200;
            bool MarkerInk(double y) => Enumerable.Range(0, (int)markerWidth - 6).Any(step => Dark(Pixel(ended, InWindow(endedView, ended, bandRight - markerWidth + 5 + step, y))));
            double endedTop = endedView.RowTopOf(1); int endedLines = (int)(endedView.RowHeightOf(1) / 22);
            check(endedLines == Ceil(150, c) && endedLines >= 2 && MarkerInk(endedView.RowTopOf(0) + 11),
                $"the sample as expected, and the marker is found where it is drawn on a one-line row ({endedLines} visual lines; head row: {MarkerInk(endedView.RowTopOf(0) + 11)})");
            check(!MarkerInk(endedTop + 11) && MarkerInk(endedTop + (endedLines - 1) * 22 + 11),
                $"the ending marker sits on the last visual line of a folded line, and on no other ({endedLines} visual lines; first {MarkerInk(endedTop + 11)}, last {MarkerInk(endedTop + (endedLines - 1) * 22 + 11)})");
            ended.Close();

            // 语法着色:落在第二条视觉行上的关键字仍然是关键字的颜色。
            // (引擎的规则正则在进程里第一次执行时要现编译,会超过它自己的匹配超时:一种语言的首帧可能不着色,下一次重绘才有。
            //  那是共享引擎的事,不在这里管 —— 所以先让它重绘一次再取样。)
            string syntaxLeft = Path.Combine(root, "syntax-L.cs"), syntaxRight = Path.Combine(root, "syntax-R.cs");
            string syntaxLine = "int first;" + new string(' ', c - 10 + 4) + "class Second {}";   // "class" begins in column c + 4
            File.WriteAllText(syntaxLeft, syntaxLine + "\n"); File.WriteAllText(syntaxRight, syntaxLine + "\n");
            var folded = Open(pluginsPath, syntaxLeft, syntaxRight, check, ["--wrap"], "code, wrapped");
            var foldedView = View(folded);
            foldedView.InvalidateVisual(); Pump(folded, 200);
            var keywordLater = Pixel(folded, InWindow(foldedView, folded, 46 + 5.5 * foldedView.CharacterWidth, 22 + 11));   // the 'l' of class
            var keywordNow = Pixel(folded, InWindow(foldedView, folded, 46 + 0.5 * foldedView.CharacterWidth, 11));          // the 'i' of int
            var plainInk = Pixel(folded, InWindow(foldedView, folded, 46 + 4.5 * foldedView.CharacterWidth, 11));            // the 'f' of first: a stem, in ink
            check(foldedView.RowHeightOf(0) == 2 * 22 && keywordLater.B - keywordLater.R > 40 && keywordNow.B - keywordNow.R > 40 && IsInk(plainInk) && !IsInk(keywordNow),
                $"keywords keep their colour on a visual line after the first (int {keywordNow}, class {keywordLater}, plain ink {plainInk})");
            folded.Close();

            // 词级高亮跨过视觉行的边界:两段各铺各的
            string wordLeft = Path.Combine(root, "word-L.txt"), wordRight = Path.Combine(root, "word-R.txt");
            // The changed word straddles the boundary between two visual lines (it begins two columns before it); words are set off by spaces,
            // or the word-level diff would see the whole line as one word.
            File.WriteAllText(wordLeft, X(c - 3, 'p') + " LEFT " + X(70, 'q') + "\n"); File.WriteAllText(wordRight, X(c - 3, 'p') + " RITE " + X(70, 'q') + "\n");
            var worded = Open(pluginsPath, wordLeft, wordRight, check, ["--wrap"], "file compare with a changed word across visual lines");
            var wordedView = View(worded);
            double wordTop = wordedView.RowTopOf(0);
            // 取样在每条视觉行的上部(高亮矩形之内、字形之上)。高亮是不透明的浅桃色,行的底色是浅黄:看绿色分量。
            var wordFirst = Pixel(worded, InWindow(wordedView, worded, 46 + (c - 1.5) * wordedView.CharacterWidth, wordTop + 3));
            var wordSecond = Pixel(worded, InWindow(wordedView, worded, 46 + 1.5 * wordedView.CharacterWidth, wordTop + 22 + 3));
            var wordBeside = Pixel(worded, InWindow(wordedView, worded, 46 + 30 * wordedView.CharacterWidth, wordTop + 22 + 3));
            bool Word((byte R, byte G, byte B, byte A) pixel) => pixel.R >= 248 && pixel.G < 230;
            check(wordedView.RowHeightOf(0) >= 2 * 22 && Word(wordFirst) && Word(wordSecond) && !Word(wordBeside),
                $"a changed word that crosses from one visual line to the next is highlighted on both ({wordFirst}; {wordSecond}; beside it {wordBeside})");
            worded.Close();

            // 滚动:选中最下面那一行时整行都在视口里
            string tallLeft = Path.Combine(root, "tall-L.txt"), tallRight = Path.Combine(root, "tall-R.txt");
            File.WriteAllText(tallLeft, string.Join("", Enumerable.Range(0, 60).Select(i => $"line {i}\n")) + X(900) + "\n");
            File.WriteAllText(tallRight, string.Join("", Enumerable.Range(0, 60).Select(i => $"line {i}\n")) + X(900) + "\nend\n");
            var tall = Open(pluginsPath, tallLeft, tallRight, check, what: "tall file");
            var tallView = View(tall);
            tallView.Focus(); Pump(tall, 50);
            Press(tall, PhysicalKey.Z, RawInputModifiers.Alt);
            int tallColumns = tallView.WrapColumns;
            int tallRow = Array.FindIndex(tallView.Rows.ToArray(), row => row.Left?.Text.Length == 900);
            double tallTop = tallView.RowTopOf(tallRow), tallHeight = tallView.RowHeightOf(tallRow);
            check(tallHeight == Ceil(900, tallColumns) * 22, $"the very long line is as high as it takes ({tallHeight} px at {tallColumns} columns)");
            ScrollViewer scroller = Scroller(tallView);
            check(scroller.Offset.Y + scroller.Viewport.Height < tallTop + tallHeight, "… taller than the viewport shows at first");
            tallView.SelectRows([tallView.Rows[tallRow]]); tallView.EnsureVisible(tallRow); Pump(tall, 150);
            check(scroller.Offset.Y <= tallTop + 0.5 && scroller.Offset.Y + scroller.Viewport.Height >= tallTop + tallHeight - 0.5,
                $"selecting it brings the whole of it into view (offset {scroller.Offset.Y}, bottom {scroller.Offset.Y + scroller.Viewport.Height}, row {tallTop}–{tallTop + tallHeight})");
            tall.Close();

            // 性能门:十万字符的一行折行之后,渲染和进出编辑仍是毫秒级
            string hugeLeft = Path.Combine(root, "huge-L.txt"), hugeRight = Path.Combine(root, "huge-R.txt");
            File.WriteAllText(hugeLeft, string.Join("", Enumerable.Range(0, 200).Select(i => $"row {i}\n")) + X(100_000) + "\n");
            File.WriteAllText(hugeRight, string.Join("", Enumerable.Range(0, 200).Select(i => $"row {i}\n")) + X(100_000) + "\nend\n");
            var huge = Open(pluginsPath, hugeLeft, hugeRight, check, what: "huge line");
            var hugeView = View(huge);
            hugeView.Focus(); Pump(huge, 50);
            Press(huge, PhysicalKey.Z, RawInputModifiers.Alt);
            var clock = new Stopwatch();
            int hugeRow = Array.FindIndex(hugeView.Rows.ToArray(), row => row.Left?.Text.Length == 100_000);
            check(hugeRow >= 0 && hugeView.RowHeightOf(hugeRow) == Ceil(100_000, hugeView.WrapColumns) * 22, "the hundred-thousand-character line is laid out by its length");
            // 超长行:编辑框退回单行(文本框给一条很长的折行文本排版是超线性的),编辑期间视图不画这一格的折行文字
            huge.UpdateLayout(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); huge.UpdateLayout();
            hugeView.EnsureVisible(hugeRow);
            Pump(huge, 150);   // 它在两百行之后:先滚进视口,取样点才落在窗口里
            huge.BeginEditRow(hugeRow, true);
            var hugeEditor = huge.GetVisualDescendants().OfType<TextBox>().First(t => t.Name == "CellEditor" && t.IsVisible);
            Pump(huge, 100);
            check(hugeEditor.Bounds.Height == 22 && hugeEditor.TextWrapping == TextWrapping.NoWrap && hugeView.HiddenCell == (hugeRow, true),
                $"a very long line is edited in a single-line box (height {hugeEditor.Bounds.Height}, {hugeEditor.TextWrapping})");
            // 文本框里面有自己的内衬,字形的准确位置不好算:沿一小段横线扫,有墨就算有字
            bool InkAlong(double y) => Enumerable.Range(0, 60).Any(step => IsInk(Pixel(huge, InWindow(hugeView, huge, 48 + step, y))));
            check(InkAlong(hugeView.RowTopOf(hugeRow) + 11) && !InkAlong(hugeView.RowTopOf(hugeRow) + 22 + 11),
                "while it is being edited the first visual line shows the box's text and the ones below it show none");
            HeadlessWindowExtensions.KeyPressQwerty(huge, PhysicalKey.Enter, RawInputModifiers.None); HeadlessWindowExtensions.KeyReleaseQwerty(huge, PhysicalKey.Enter, RawInputModifiers.None); Pump(huge, 150);
            check(hugeView.HiddenCell is null && InkAlong(hugeView.RowTopOf(hugeRow) + 22 + 11), "closed, the box lets the wrapped text show again");
            check(Math.Abs(Scroller(hugeView).Offset.Y - hugeView.RowTopOf(hugeRow)) < 0.5, $"a line taller than the view is shown from its beginning (offset {Scroller(hugeView).Offset.Y}, top {hugeView.RowTopOf(hugeRow)})");
            // 只量产品做的事(进编辑、改文字、重绘、收起),不含测试自己的等待
            var box = huge.GetVisualDescendants().OfType<TextBox>().First(t => t.Name == "CellEditor");
            clock.Restart();
            for (int round = 0; round < 5; round++)
            {
                huge.BeginEditRow(hugeRow, true);
                box.Text = X(100_000, round % 2 == 0 ? 'z' : 'x');                       // an edit: the row follows, the view lays out and draws again
                Dispatcher.UIThread.RunJobs(); huge.UpdateLayout(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Dispatcher.UIThread.RunJobs();
                HeadlessWindowExtensions.KeyPressQwerty(huge, PhysicalKey.Enter, RawInputModifiers.None);   // close, as the user does
                HeadlessWindowExtensions.KeyReleaseQwerty(huge, PhysicalKey.Enter, RawInputModifiers.None);
                Dispatcher.UIThread.RunJobs(); huge.UpdateLayout(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Dispatcher.UIThread.RunJobs();
            }
            for (int tick = 0; tick < 20; tick++) { huge.UpdateLayout(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Dispatcher.UIThread.RunJobs(); }
            clock.Stop();
            check(clock.ElapsedMilliseconds < 1500, $"with wrapping on, a hundred-thousand-character line costs no seconds: {clock.ElapsedMilliseconds} ms for five edits and thirty frames");
            huge.Close();

            // 只画落在视口里的那几条视觉行:一百万字符的一行折成两万条,一帧画的仍然只是看得见的三十来条
            string millionLeft = Path.Combine(root, "million-L.txt"), millionRight = Path.Combine(root, "million-R.txt");
            File.WriteAllText(millionLeft, X(1_000_000) + "\n"); File.WriteAllText(millionRight, X(1_000_000) + "\n");
            var million = Open(pluginsPath, millionLeft, millionRight, check, ["--wrap"], "million-character line");
            var millionView = View(million);
            check(millionView.RowCount == 1 && millionView.RowHeightOf(0) == Ceil(1_000_000, millionView.WrapColumns) * 22, $"the million-character line is laid out by its length ({millionView.RowHeightOf(0) / 22} visual lines)");
            clock.Restart();
            for (int tick = 0; tick < 10; tick++) { millionView.InvalidateVisual(); million.UpdateLayout(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Dispatcher.UIThread.RunJobs(); }
            clock.Stop();
            check(clock.ElapsedMilliseconds < 500, $"only the visual lines on the screen are drawn: a million-character line, ten frames in {clock.ElapsedMilliseconds} ms");
            million.Close();

            // 关着的时候行变了,再打开:按现在的行重排(窗口宽度没变,不会因为宽度而重排)
            var again = Open(pluginsPath, left, right, check);
            var againView = View(again);
            againView.Focus(); Pump(again, 50);
            Press(again, PhysicalKey.Z, RawInputModifiers.Alt);
            int againColumns = againView.WrapColumns;
            check(againView.RowHeightOf(1) == Ceil(150, againColumns) * 22, $"on: the long line is laid out ({againView.RowHeightOf(1) / 22} visual lines at {againColumns} columns)");
            Press(again, PhysicalKey.Z, RawInputModifiers.Alt);
            EditCell(again, 1, true, X(400, 'z'), check);                  // the rows change while wrapping is off
            check(!againView.Wrap && againView.RowHeightOf(1) == 22 && againView.Rows[1].Left?.Text.Length == 400, $"off: the edit took, every row one line high ({againView.Rows[1].Left?.Text.Length} characters)");
            Press(again, PhysicalKey.Z, RawInputModifiers.Alt);
            check(againView.Wrap && againView.WrapColumns == againColumns && againView.RowHeightOf(1) == Ceil(400, againColumns) * 22
                && againView.RowTopOf(2) == 22 + Ceil(400, againColumns) * 22 && againView.Rows[1].Left?.Text.Length == 400,
                $"on again at the same width: the rows are laid out as they are now ({againView.RowHeightOf(1) / 22} visual lines, {Ceil(400, againColumns)} expected)");
            again.Close();

            // ───────── 关回去:一切照旧 ─────────
            view.Focus(); Pump(pair, 50);
            Press(pair, PhysicalKey.Z, RawInputModifiers.Alt);
            Pump(pair, 150);
            check(!view.Wrap && view.WrapColumns == -1 && WrapButton(pair).IsChecked != true && Enumerable.Range(0, 5).All(i => view.RowHeightOf(i) == 22 && view.RowTopOf(i) == i * 22),
                "⌥Z again turns it off, and every row is one line high again");
            check(view.CellRect(1, true).Height == 22 && view.Measured().Height == 110, "… and the cell is one line high, as before");

            // 不折行时的就地编辑框与单元格矩形完全重合(此前主题给文本框的最小高度是 32:编辑框比一行高,压到下一行的上沿)
            pair.UpdateLayout(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); pair.UpdateLayout();
            pair.BeginEditRow(1, false);
            var plain = pair.GetVisualDescendants().OfType<TextBox>().First(t => t.Name == "CellEditor" && t.IsVisible);
            Pump(pair, 150);
            Rect plainCell = view.CellRect(1, false), plainBox = plain.Bounds;
            var plainOrigin = plain.TranslatePoint(new Point(0, 0), view)!.Value;
            check(plainBox.Height == 22 && plainBox.Width == plainCell.Width && plain.TextWrapping == TextWrapping.NoWrap
                && Math.Abs(plainOrigin.X - plainCell.X) < 0.01 && Math.Abs(plainOrigin.Y - plainCell.Y) < 0.01,
                $"off: the cell editor lies exactly on its cell (box {plainOrigin.X},{plainOrigin.Y} {plainBox.Width}x{plainBox.Height}; cell {plainCell})");
            HeadlessWindowExtensions.KeyPressQwerty(pair, PhysicalKey.Escape, RawInputModifiers.None); HeadlessWindowExtensions.KeyReleaseQwerty(pair, PhysicalKey.Escape, RawInputModifiers.None); Pump(pair, 100);

            // ───────── 窗口变宽、上下布局、参数、按钮 ─────────
            WrapButton(pair).IsChecked = true; Pump(pair, 150);
            check(view.Wrap, "the toolbar button turns wrapping on");
            int before = view.WrapColumns;
            pair.Width = 1700; Pump(pair, 300);
            check(view.WrapColumns > before && view.RowHeightOf(1) == Ceil(150, view.WrapColumns) * 22 && view.Bounds.Width > viewWidth,
                $"a wider window holds more columns and the rows are laid out again ({before} → {view.WrapColumns}; the long line {view.RowHeightOf(1) / 22} lines)");
            view.Vertical = true; Pump(pair, 150);
            int wideColumns = view.WrapColumns;
            check(wideColumns > before * 2 - 2 && view.CellRect(1, false).Y == view.CellRect(1, true).Y + view.RowHeightOf(1) / 2 && view.CellRect(1, true).Height == Ceil(150, wideColumns) * 22
                && view.RowHeightOf(1) == 2 * Ceil(150, wideColumns) * 22 && view.RowTopOf(2) == view.RowTopOf(1) + 2 * Ceil(150, wideColumns) * 22,
                $"over-under: each side has the whole width and its own band of the row's height ({view.CellRect(1, true).Height}, then {view.CellRect(1, false).Y - view.CellRect(1, true).Y} below)");
            Click(pair, InWindow(view, pair, glyphX, view.RowTopOf(2) + view.RowHeightOf(2) / 2 + 11));
            check(view.PrimarySelected == 2, "over-under, a click on the lower band selects the row");
            Press(pair, PhysicalKey.Escape, RawInputModifiers.None);
            view.Vertical = false; Pump(pair, 100);
            pair.Close();

            var argument = Open(pluginsPath, left, right, check, ["--wrap"], "file compare with --wrap");
            var argumentView = View(argument);
            check(argumentView.Wrap && argumentView.RowHeightOf(1) == Ceil(150, argumentView.WrapColumns) * 22 && WrapButton(argument).IsChecked == true, "--wrap starts with wrapping on");
            argument.Close();

            // ───────── 语言 ─────────
            Palette.SaveLanguage("English"); Lang.Apply("English");
            try
            {
                var english = Open(pluginsPath, left, right, check, ["--wrap"], "file compare in English");
                check(ToolTip.GetTip(WrapButton(english))?.ToString() == Lang.Get("md_tip_wrap") && (ToolTip.GetTip(WrapButton(english))?.ToString() ?? "").StartsWith("Wrap long lines"),
                    $"the tip comes from the pack (shows '{ToolTip.GetTip(WrapButton(english))}')");
                string[] tips = english.GetVisualDescendants().OfType<Control>().Where(c => Avalonia.Automation.AutomationProperties.GetAutomationId(c) != "md_tip_lang")
                    .Select(c => ToolTip.GetTip(c)?.ToString() ?? "").ToArray();
                string[] foreign = tips.Where(t => t.Any(ch => ch is >= '\u3040' and <= '\u30ff' or >= '\u3400' and <= '\u9fff')).ToArray();
                check(foreign.Length == 0, $"English: no tip in a Far-East script: {string.Join(" | ", foreign.Take(4))}");
                english.Close();
            }
            finally { Palette.SaveLanguage("中文"); Lang.Apply("中文"); }
        }
        finally
        {
            Palette.SaveLanguage("中文"); Lang.Apply("中文");
            try { Directory.Delete(root, true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Console.WriteLine("wrap test files await process exit: " + root); }
        }
    }
    private static Size Measured(this AlignedRowsView view) { view.Measure(new Size(view.Bounds.Width, double.PositiveInfinity)); return view.DesiredSize; }
}
