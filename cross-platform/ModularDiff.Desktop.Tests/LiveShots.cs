using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ModularDiff.Contracts;
using ModularDiff.Core;
using ModularDiff.Desktop;

/// <summary>实机模式(dotnet run --project ModularDiff.Desktop.Tests -c Release -- --live <插件目录> <输出目录>):用真实的平台后端开真实窗口,
/// 按脚本做几个动作,每个状态调用系统的 screencapture 截一张图。无头套件验证的是逻辑和布局;这里多出来的是真窗口、真渲染器、
/// 真字体、真窗口服务器 —— -6661 那类问题,以及焦点、缩放、字体回退引起的偏差,只有这里看得见。
/// 只在显示器醒着时跑(用户不在机器旁也行:窗口不抢焦点,截图按窗口编号截,拍不到别的窗口);锁屏时窗口服务器不让截,
/// 就退成把窗口内容画进位图(真平台、真字体,没有标题栏;文件名带 .rendered);不进套件。和套件一样:持久化位置全部重定向到私有目录,绝不碰用户的真实数据。
/// 系统不允许本进程发合成按键(需要辅助功能权限),所以动作走进程内的入口,与界面测试用的是同一批。</summary>
internal static class LiveShots
{
    public static void Run(string pluginsPath, string output)
    {
        string privateData = Path.Combine(Path.GetTempPath(), "ModularDiff.Desktop.Tests-live-data-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(privateData);
        Environment.SetEnvironmentVariable(AppPaths.OverrideVariable, privateData);
        output = Path.GetFullPath(output);
        Directory.CreateDirectory(output);
        AppBuilder.Configure<App>().UsePlatformDetect().LogToTrace().SetupWithoutStarting();
        var stop = new CancellationTokenSource();
        Dispatcher.UIThread.Post(async () =>
        {
            try { await Scenario(pluginsPath, output); Console.WriteLine("LIVE DONE: " + output); }
            catch (Exception ex) { Console.WriteLine("LIVE FAILED: " + ex.Message); Environment.ExitCode = 1; }
            finally { stop.Cancel(); }
        });
        Dispatcher.UIThread.MainLoop(stop.Token);   // the platform's own loop: windows come up and render through it
    }

    [System.Runtime.InteropServices.DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "sel_registerName")]
    private static extern IntPtr Selector(string name);
    [System.Runtime.InteropServices.DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    private static extern IntPtr Send(IntPtr receiver, IntPtr selector);

    /// <summary>窗口在窗口服务器那里的编号。macOS 上 Avalonia 给的平台句柄就是 NSWindow(AvnWindow),直接问它 windowNumber。</summary>
    private static long WindowNumber(Window window)
    {
        nint nsWindow = window.TryGetPlatformHandle()?.Handle ?? 0;
        if (nsWindow == 0) throw new InvalidOperationException("the window has no platform handle");
        return Send(nsWindow, Selector("windowNumber")).ToInt64();
    }

    private static async Task Scenario(string pluginsPath, string output)
    {
        string root = Path.Combine(Path.GetTempPath(), "ModularDiff-live-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string left = Path.Combine(root, "L.txt"), right = Path.Combine(root, "R.txt");
        File.WriteAllText(left, "a\nb\nc\nd\ne\nf\ng\n"); File.WriteAllText(right, "a\nx\nc\nd\ne\nx\ng\n");
        string wrapLeft = Path.Combine(root, "prose-L.txt"), wrapRight = Path.Combine(root, "prose-R.txt");
        const string prose = "The quick brown fox jumps over the lazy dog while the quiet librarian shelves every book that the readers left on the long wooden table by the window.";
        const string mixed = "\t\t这是第一段很长的中文,用来核对折行:宽字符占两列,遇到放不下的时候整段挪到下一条视觉行,不会被劈开。后面接一段 English words and\tsome tab stops,然后继续。";
        File.WriteAllText(wrapLeft, "short line\n" + prose + "\n" + mixed + "\nleft only\ntail\n");
        File.WriteAllText(wrapRight, "short line\n" + prose + "\n" + mixed.Replace("第一段", "第二段") + "\nright only\ntail\n");
        string codeLeft = Path.Combine(root, "Calculator.cs"), codeRight = Path.Combine(root, "Calculator.remote.cs");
        File.WriteAllText(codeLeft, "namespace Demo;\n\npublic sealed class Calculator\n{\n    public int Sum(int a, int b) => a + b;\n\n    // Multiply with overflow checks.\n    public int Multiply(int a, int b) => checked(a * b);\n}\n");
        File.WriteAllText(codeRight, "namespace Demo;\n\npublic sealed class Calculator\n{\n    public int Sum(int a, int b) => a - b;\n\n    public int Multiply(int a, int b) => checked(a * b);\n}\n");

        async Task<MainWindow> Open(string[] paths)
        {
            var window = new MainWindow(["--plugins", pluginsPath, "--left", paths[0], "--right", paths[1], "--auto-compare"])
            { WindowStartupLocation = WindowStartupLocation.Manual, Position = new PixelPoint(80, 80), ShowActivated = false };
            window.Show();
            var deadline = DateTime.UtcNow.AddSeconds(15);
            while (window.GetVisualDescendants().OfType<AlignedRowsView>().All(view => view.RowCount == 0) && DateTime.UtcNow < deadline) await Task.Delay(25);
            await Task.Delay(800);   // let it settle, and let it render
            return window;
        }
        void Shot(MainWindow window, string name)
        {
            window.UpdateLayout();
            // 按窗口编号截这一个窗口,不带阴影:截到的只会是它自己。按屏幕区域截的话,窗口在别的窗口后面时
            // 拍到的是前面那个 —— 用户正在用的窗口(2026-11-30 实测:拍到了别人的设置页)。
            var capture = new ProcessStartInfo("screencapture") { UseShellExecute = false };
            foreach (var argument in new[] { "-x", "-o", "-l", WindowNumber(window).ToString(), Path.Combine(output, name) })
                capture.ArgumentList.Add(argument);
            using var process = Process.Start(capture);
            process?.WaitForExit();
            string how = "captured";
            if (process?.ExitCode != 0)
            {   // 锁屏时窗口服务器不给截(could not create image from window;显示器休眠时更是连窗口都开不了,-6661)。
                // 退一步:把窗口内容画进一张位图 —— 真平台后端、真字体(表情还是文本字形、字体回退都和屏幕上一样),
                // 只是没有标题栏、不经窗口服务器合成。文件名后加 .rendered,一眼看得出不是屏幕截图。
                // 画的是窗口的视觉层根(客户区,从 (0,0) 起)而不是 window.Content:后者在窗口里有 10 的边距,按它画出来的图错位 22 像素。
                // 窗口底色画在 TopLevel 上、不在这棵树里:渲完是透明的,这里按窗口底色压平,不然浅色主题的字在黑色背景上看不见。
                if (window.GetVisualChildren().FirstOrDefault() is not Visual root) throw new IOException($"screencapture could not take {name} (exit {process?.ExitCode}) and the window has nothing to render");
                window.UpdateLayout();
                using var bitmap = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize((int)Math.Ceiling(root.Bounds.Width), (int)Math.Ceiling(root.Bounds.Height)), new Vector(96, 96));
                bitmap.Render(root);
                var size = bitmap.PixelSize; var pixels = new byte[size.Width * size.Height * 4];
                var pinned = GCHandle.Alloc(pixels, GCHandleType.Pinned);
                try { bitmap.CopyPixels(new PixelRect(size), pinned.AddrOfPinnedObject(), pixels.Length, size.Width * 4); }
                finally { pinned.Free(); }
                var background = window.Background is Avalonia.Media.ISolidColorBrush solid ? solid.Color : Avalonia.Media.Colors.White;   // 像素是预乘 alpha 的:直接加上底色乘以透明度
                for (int i = 0; i < pixels.Length; i += 4)
                {
                    int transparent = 255 - pixels[i + 3];
                    pixels[i] = (byte)Math.Min(255, pixels[i] + background.R * transparent / 255);
                    pixels[i + 1] = (byte)Math.Min(255, pixels[i + 1] + background.G * transparent / 255);
                    pixels[i + 2] = (byte)Math.Min(255, pixels[i + 2] + background.B * transparent / 255);
                    pixels[i + 3] = 255;
                }
                using var flattened = new Avalonia.Media.Imaging.WriteableBitmap(size, new Vector(96, 96));
                using (var locked = flattened.Lock()) System.Runtime.InteropServices.Marshal.Copy(pixels, 0, locked.Address, pixels.Length);
                flattened.Save(Path.Combine(output, Path.GetFileNameWithoutExtension(name) + ".rendered.png"));
                how = $"RENDERED (screencapture exit {process?.ExitCode})";
            }
            Console.WriteLine($"shot {name}: {how}; window {window.Position.X},{window.Position.Y}, {window.Bounds.Width}x{window.Bounds.Height}, rows {window.GetVisualDescendants().OfType<AlignedRowsView>().FirstOrDefault()?.RowCount}, status '{window.StatusText}'");
        }

        // 1 打开即比较。
        var edited = await Open([left, right]);
        Shot(edited, "01-open.png");

        // 2 就地编辑:输入框里是 D;关掉编辑框之后,那一行还是 D,状态栏提示未对齐。
        edited.BeginEditRow(3, true);
        var cell = edited.GetVisualDescendants().OfType<TextBox>().First(t => t.Name == "CellEditor" && t.IsVisible);
        cell.Text = "D"; await Task.Delay(600);
        Shot(edited, "02-editing.png");
        cell.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
        await Task.Delay(600);
        Shot(edited, "03-edited.png");

        // 3 查找,然后替换:替换一行露在查找行下面,匹配处铺色、当前匹配描边。
        edited.FindText = "D"; edited.ReplaceText = "x"; edited.ShowReplace();
        await Task.Delay(600);
        Shot(edited, "04-replace.png");
        edited.ReplaceOne();
        await Task.Delay(600);
        Shot(edited, "05-replaced.png");

        // 4 把一行复制到对侧:它落在被复制那一行的对侧。
        var copied = await Open([left, right]);
        copied.CopyToSide(copied.GetVisualDescendants().OfType<AlignedRowsView>().Single().Rows[2], fromLeft: true);
        await Task.Delay(600);
        Shot(copied, "06-copied.png");

        // 5 代码文件:语法着色。
        var code = await Open([codeLeft, codeRight]);
        Shot(code, "07-code.png");

        // 6 折行:长行、中文和 Tab;在折行的行上就地编辑,编辑框随行变高。
        var wrapped = await Open([wrapLeft, wrapRight]);
        wrapped.Wrap = true;
        await Task.Delay(700);
        Shot(wrapped, "09-wrap.png");
        wrapped.BeginEditRow(2, true);
        await Task.Delay(700);
        Shot(wrapped, "10-wrap-editing.png");

        // 7 目录页的树:默认折叠;展开两层;名称筛选时全开、只列通向匹配项的目录。
        string treeLeft = Path.Combine(root, "tree-L"), treeRight = Path.Combine(root, "tree-R");
        void Put(string path, string text) { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, text); }
        Put(Path.Combine(treeLeft, "readme.md"), "same\n"); Put(Path.Combine(treeRight, "readme.md"), "same\n");
        Put(Path.Combine(treeLeft, "notes.md"), "a\n"); Put(Path.Combine(treeRight, "notes.md"), "b\n");
        Put(Path.Combine(treeLeft, "src", "a.cs"), "x\n"); Put(Path.Combine(treeRight, "src", "a.cs"), "y\n");
        Put(Path.Combine(treeLeft, "src", "deep", "b.cs"), "y\n"); Put(Path.Combine(treeRight, "src", "deep", "b.cs"), "y\n");
        Put(Path.Combine(treeRight, "docs", "manual.md"), "right only\n");
        var tree = new MainWindow(["--plugins", pluginsPath, "--left", treeLeft, "--right", treeRight, "--auto-compare"])
            { WindowStartupLocation = WindowStartupLocation.Manual, Position = new PixelPoint(80, 80), ShowActivated = false };
        tree.Show();
        var treeDeadline = DateTime.UtcNow.AddSeconds(15);
        while (!tree.FolderCompareComplete && DateTime.UtcNow < treeDeadline) await Task.Delay(25);
        await Task.Delay(800);
        Console.WriteLine($"tree: {tree.FolderVisibleCount} rows, {tree.FolderTotalFiles} files in all, '{tree.FolderCountText}'");
        Shot(tree, "11-tree.png");
        tree.ToggleFolder(Path.Combine("src")); tree.ToggleFolder(Path.Combine("src", "deep"));
        await Task.Delay(500);
        Shot(tree, "12-tree-open.png");
        tree.SetFolderFilter("*.cs", regexMode: false, statusFilter: 0);
        await Task.Delay(500);
        Console.WriteLine($"tree, searched: {tree.FolderVisibleCount} rows, '{tree.FolderCountText}'");
        Shot(tree, "13-tree-filter.png");
        tree.Close();

        // 7 英语、深色,带替换一行。
        Palette.SetDark(true); Palette.SaveLanguage("English"); Lang.Apply("English");
        var english = await Open([codeLeft, codeRight]);
        english.FindText = "int"; english.ShowReplace();
        await Task.Delay(600);
        Shot(english, "08-english-dark-replace.png");
    }
}
