using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ModularDiff.Contracts;
using ModularDiff.Core;
using ModularDiff.Desktop;

/// <summary>指针命中与就地编辑(不折行)。三处回归,都是折行功能的测试用指针事件点击时才暴露的:
/// 一、命中测试把"在右半边"当成了"左侧"(11-15 加上下布局那次起)—— 点左边的文字只是选中、进不了编辑,点右边打开的是左边那一格;
/// 二、渲染器的命中测试按"画了什么"逐笔判定,两侧相等的行(没有底色)只有压在字形上才点得到 —— 点行号列选不中、拖选断掉(自 11-10 改成自绘以来如此);
/// 三、编辑框比一行高(主题给文本框的最小高度是 32),以及它获得焦点时滚动容器滚到顶上。
/// 此前没有一个测试用指针事件点过:都用 BeginEditRow 直接进编辑。</summary>
internal static class PointerTests
{
    private static void Pump(Window window, int milliseconds = 150)
    {
        var end = DateTime.UtcNow.AddMilliseconds(milliseconds);
        while (DateTime.UtcNow < end) { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Thread.Sleep(10); }
    }

    /// <summary>Like a real click: the press, a moment (the view takes the focus), then the release at the same place.</summary>
    private static void Click(MainWindow window, Point point)
    {
        HeadlessWindowExtensions.MouseDown(window, point, MouseButton.Left);
        Pump(window, 60);
        HeadlessWindowExtensions.MouseUp(window, point, MouseButton.Left);
        Pump(window, 150);
    }

    private static MainWindow Open(string plugins, string left, string right, Action<bool, string> check, string what)
    {
        var window = new MainWindow(["--plugins", plugins, "--left", left, "--right", right, "--auto-compare"]);
        window.Show();
        var deadline = DateTime.UtcNow.AddSeconds(20);
        bool Ready() => View(window).RowCount > 0;
        while (!Ready() && DateTime.UtcNow < deadline) Pump(window, 20);
        check(Ready(), $"{what}: the window did not get ready (status: {window.StatusText})");
        Pump(window, 150);
        return window;
    }

    private static AlignedRowsView View(MainWindow window) => window.GetVisualDescendants().OfType<AlignedRowsView>().Single();
    private static ScrollViewer Scroller(AlignedRowsView view) => view.GetVisualAncestors().OfType<ScrollViewer>().First();
    private static string X(int count, char c = 'x') => new(c, count);
    private static Point InWindow(AlignedRowsView view, Window window, double x, double y) => view.TranslatePoint(new Point(x, y), window)!.Value;

    public static void Run(string pluginsPath, PluginCatalog plugins, Action<bool, string> check)
    {
        check(Dispatcher.UIThread.CheckAccess() && SynchronizationContext.Current is not null, "pointer tests create windows: they need the UI thread and their synchronization context");
        string root = Path.Combine(Path.GetTempPath(), "ModularDiff-pointer-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string left = Path.Combine(root, "L.txt"), right = Path.Combine(root, "R.txt");
        string longLine = X(150), longer = X(300, 'y');
        File.WriteAllText(left, $"one\n{longLine}\n{longer}\nfour\n"); File.WriteAllText(right, $"one\n{longLine}\nthree\nfour\n");
        string tallLeft = Path.Combine(root, "tall-L.txt"), tallRight = Path.Combine(root, "tall-R.txt");
        File.WriteAllText(tallLeft, string.Join("", Enumerable.Range(0, 60).Select(i => $"line {i}\n")) + X(900) + "\n");
        File.WriteAllText(tallRight, string.Join("", Enumerable.Range(0, 60).Select(i => $"line {i}\n")) + X(900) + "\nend\n");
        try
        {
// 回归一:11-15 起命中测试把"在右半边"当成了"左侧"—— 点左边的文字只是选中、进不了编辑,点右边打开的是左边那一格。
//        没有一个测试用指针事件点过,所以一直没被发现。
var hits = Open(pluginsPath, left, right, check, "file compare for pointer hits");
var hitsView = View(hits);
hitsView.Focus(); Pump(hits, 50);
double half = Math.Max(80, hitsView.Bounds.Width / 2);
TextBox? OpenBox() => hits.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(t => t.Name == "CellEditor" && t.IsVisible);
int SideOf(TextBox box)     // 0 = 左侧,1 = 右侧:看编辑框落在哪一侧的单元格矩形上(上下布局里两侧的横坐标相同,不能看 x)
{
    var origin = box.TranslatePoint(new Point(0, 0), hitsView)!.Value;
    bool On(Rect rect) => Math.Abs(origin.X - rect.X) < 0.01 && Math.Abs(origin.Y - rect.Y) < 0.01;
    return Enumerable.Range(0, hitsView.RowCount).Any(i => On(hitsView.CellRect(i, false))) ? 1 : 0;
}
void Leave() { HeadlessWindowExtensions.KeyPressQwerty(hits, PhysicalKey.Escape, RawInputModifiers.None); HeadlessWindowExtensions.KeyReleaseQwerty(hits, PhysicalKey.Escape, RawInputModifiers.None); Pump(hits, 80); }
bool Opens(string expected, int side)     // the box that is open shows this text on this side; closed again afterwards
{
    var open = OpenBox();
    bool ok = open is not null && open.Text == expected && SideOf(open) == side;
    if (open is not null) Leave();
    return ok;
}

Click(hits, InWindow(hitsView, hits, 46 + 10 * hitsView.CharacterWidth, 22 + 11));                 // 左半边第 2 行的文字
check(Opens(longLine, 0), "the left half's text opens the left cell for editing");
Click(hits, InWindow(hitsView, hits, half + 46 + 10 * hitsView.CharacterWidth, 22 + 11));            // 右半边同一行
check(Opens(longLine, 1), "the right half's text opens the right cell");
Click(hits, InWindow(hitsView, hits, 46 + 10 * hitsView.CharacterWidth, 44 + 11));                 // 第 3 行:右边才有文字(three)
check(OpenBox() is null && hitsView.PrimarySelected == 2, "the half that has no text of its own only selects the row");
Click(hits, InWindow(hitsView, hits, half + 46 + 10 * hitsView.CharacterWidth, 44 + 11));
check(Opens("three", 1), "… and the half that has opens it");
Click(hits, InWindow(hitsView, hits, 46 + 10 * hitsView.CharacterWidth, 66 + 11));                 // 第 4 行:左边才有
check(Opens(longer, 0), "the left-only line opens from the left half");
Click(hits, InWindow(hitsView, hits, half + 46 + 10 * hitsView.CharacterWidth, 66 + 11));
check(OpenBox() is null && hitsView.PrimarySelected == 3, "… and not from the right half");
Click(hits, InWindow(hitsView, hits, 20, 88 + 11));                                                  // 行号列
check(OpenBox() is null && hitsView.PrimarySelected == 4, "the number column selects the row and opens nothing");
// 回归二:编辑框比一行高(主题给文本框的最小高度是 32):要和单元格矩形完全重合。
hits.BeginEditRow(1, false);
var lying = OpenBox()!; Pump(hits, 100);
Rect cell = hitsView.CellRect(1, false); var lyingOrigin = lying.TranslatePoint(new Point(0, 0), hitsView)!.Value;
check(lying.Bounds.Height == 22 && Math.Abs(lyingOrigin.X - cell.X) < 0.01 && Math.Abs(lyingOrigin.Y - cell.Y) < 0.01 && lying.Bounds.Width == cell.Width,
    $"the editor lies exactly on its cell, no taller than the row (box {lyingOrigin.X},{lyingOrigin.Y} {lying.Bounds.Width}x{lying.Bounds.Height}; cell {cell})");
Leave();
// 上下布局:上面一条是左侧,下面一条是右侧。
hitsView.Vertical = true; Pump(hits, 100);
Click(hits, InWindow(hitsView, hits, 46 + 10 * hitsView.CharacterWidth, 4 * 22 + 11));              // 第 3 行的上面一条:没有左侧文字
check(OpenBox() is null && hitsView.PrimarySelected == 2, "over-under: the upper band of the right-only line only selects");
Click(hits, InWindow(hitsView, hits, 46 + 10 * hitsView.CharacterWidth, 4 * 22 + 22 + 11));        // 下面一条
check(Opens("three", 1), "over-under: the lower band opens the right cell");
Click(hits, InWindow(hitsView, hits, 46 + 10 * hitsView.CharacterWidth, 6 * 22 + 11));              // 第 4 行的上面一条:左侧
check(Opens(longer, 0), "over-under: the upper band opens the left cell");
hitsView.Vertical = false; Pump(hits, 100);
hits.Close();

// 回归三:滚到很远的行再进编辑,滚动位置不许动(编辑框获得焦点时,滚动容器曾把它"滚进视口",而它还没按新位置排版 → 滚到顶上)
var far = Open(pluginsPath, tallLeft, tallRight, check, "long file");
var farView = View(far);
TextBox? FarBox() => far.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(t => t.Name == "CellEditor" && t.IsVisible);
farView.EnsureVisible(50); Pump(far, 100);
double scrolled = Scroller(farView).Offset.Y;
check(scrolled > 500, $"the view is scrolled down (offset {scrolled})");
far.BeginEditRow(50, true); Pump(far, 150);
check(Math.Abs(Scroller(farView).Offset.Y - scrolled) < 0.5 && FarBox() is not null, $"entering a cell far down leaves the scroll where it is (offset {Scroller(farView).Offset.Y}, was {scrolled})");
far.Close();

        }
        finally
        {
            try { Directory.Delete(root, true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Console.WriteLine("pointer test files await process exit: " + root); }
        }
    }
}
