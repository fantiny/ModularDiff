using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using ModularDiff.Gui.Controls;

namespace ModularDiff.Gui;

/// <summary>
/// Real pointer and key input for the smoke runs. A <c>RoutedEventArgs</c> raised in code carries
/// no position — <c>GetPosition</c> answers with wherever the pointer last was — and no modifier
/// state. These post the window messages the system itself delivers, with the coordinates in
/// <c>lParam</c> and the modifiers in the UI thread's keyboard state, so the gesture handlers see
/// a click where the smoke says, with the keys it says held. For the length of a click the user's
/// pointer is moved onto the window and is put back where it was.
/// </summary>
public partial class MainWindow
{
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr window, int message, nuint parameter, nint data);
    [DllImport("user32.dll")] private static extern bool SetKeyboardState(byte[] state);
    [DllImport("user32.dll")] private static extern bool GetKeyboardState(byte[] state);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out NativePoint point);
    [DllImport("user32.dll")] private static extern uint MapVirtualKey(uint code, uint type);
    [DllImport("user32.dll")] private static extern uint GetDoubleClickTime();

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X, Y; }

    private const int MouseMoveMessage = 0x0200, LeftButtonDown = 0x0201, LeftButtonUp = 0x0202, KeyDownMessage = 0x0100, KeyUpMessage = 0x0101;
    private const byte KeyHeld = 0x80, VirtualShift = 0x10, VirtualControl = 0x11, VirtualLeftShift = 0xA0, VirtualLeftControl = 0xA2;

    /// <summary>Clicks the row of <paramref name="node"/> in <paramref name="list"/> — <paramref name="clicks"/>
    /// times, with <paramref name="modifiers"/> held — on its name, or on the folder arrow when
    /// <paramref name="onArrow"/> is set.</summary>
    private Task ClickRow(FolderList list, FolderNode node, int clicks = 1, ModifierKeys modifiers = ModifierKeys.None, bool onArrow = false)
    {
        list.ScrollIntoView(node);
        UpdateLayout();
        var host = FindChild<FolderRowHost>(list) ?? throw new InvalidOperationException("The folder list has no row host.");
        int index = 0;
        while (index < list.Rows.Count && !ReferenceEquals(list.Rows[index], node)) index++;
        if (index == list.Rows.Count) throw new InvalidOperationException($"'{node.RelativePath}' is not listed.");
        int shown = index - host.FirstRow;
        var point = new Point(120, shown * host.RowHeight + host.RowHeight / 2);
        if (onArrow)
        {
            var arrow = FindChild<DockPanel>(VisualTreeHelper.GetChild(host, shown))!.Children.OfType<TextBlock>().First();
            point = arrow.TranslatePoint(new Point(arrow.ActualWidth / 2, arrow.ActualHeight / 2), host);
        }
        return ClickAt(host, point, clicks, modifiers);
    }

    /// <summary>Clicks at <paramref name="point"/> (in <paramref name="target"/>'s coordinates),
    /// which may be beside the rows.</summary>
    private async Task ClickAt(FrameworkElement target, Point point, int clicks = 1, ModifierKeys modifiers = ModifierKeys.None)
    {
        if (clicks > 1)
        {
            // A click soon after the previous one, at the same place, is counted as its continuation —
            // the system would take the next double-click for the third and fourth click of one series.
            // As a person does, let that time pass first.
            while (unchecked(Environment.TickCount - _lastClick) < GetDoubleClickTime() + 50) await Task.Delay(20);
        }
        // lParam holds client pixels. WPF's coordinates are device-independent units, so the
        // point is scaled by the monitor's DPI.
        var client = target.TranslatePoint(point, RootLayout);
        double scale = VisualTreeHelper.GetDpi(RootLayout).DpiScaleX;
        int x = (int)(client.X * scale), y = (int)(client.Y * scale);
        nint packed = (nint)((ushort)x | ((ushort)y << 16));
        var origin = RootLayout.PointToScreen(new Point(0, 0));   // the client area's corner, in screen pixels
        var held = new byte[256];
        GetKeyboardState(held);
        var pressed = (byte[])held.Clone();
        GetCursorPos(out NativePoint cursor);
        IntPtr window = new WindowInteropHelper(this).Handle;
        try
        {
            // WPF answers a pointer message only while the pointer is over its window, and finds what
            // the pointer is on from the pointer's own position — never from the message. So the
            // pointer is put on the point for the click, and back where the user had it afterwards.
            SetCursorPos((int)origin.X + x, (int)origin.Y + y);
            WithModifiers(pressed, modifiers);
            PostMessage(window, MouseMoveMessage, 0, packed);   // as when the pointer arrives, just before it is pressed
            await Pump();
            for (int i = 0; i < clicks; i++)
            {
                PostMessage(window, LeftButtonDown, 1, packed);
                PostMessage(window, LeftButtonUp, 0, packed);
                await Pump();
            }
            _lastClick = Environment.TickCount;
        }
        finally { SetKeyboardState(held); SetCursorPos(cursor.X, cursor.Y); }
    }

    private int _lastClick = int.MinValue / 2;   // tick count of the last click posted

    /// <summary>Presses a key for the element that has the keyboard focus, as the system would.</summary>
    private async Task PressRealKey(Key key)
    {
        int virtualKey = KeyInterop.VirtualKeyFromKey(key);
        IntPtr window = new WindowInteropHelper(this).Handle;
        nint data = (nint)((long)MapVirtualKey((uint)virtualKey, 0) << 16 | 1);   // scan code, pressed once
        nint release = data | (nint)(1L << 30) | unchecked((nint)(1L << 31));    // was down, and is let go
        PostMessage(window, KeyDownMessage, (nuint)virtualKey, data);
        PostMessage(window, KeyUpMessage, (nuint)virtualKey, release);
        await Pump();
    }

    private static void WithModifiers(byte[] state, ModifierKeys modifiers)
    {
        // Both the generic key and its left variant: WPF asks whether the left Ctrl and the left
        // Shift are down, the system sets both when the user presses the key.
        state[VirtualControl] = state[VirtualLeftControl] = modifiers.HasFlag(ModifierKeys.Control) ? KeyHeld : (byte)0;
        state[VirtualShift] = state[VirtualLeftShift] = modifiers.HasFlag(ModifierKeys.Shift) ? KeyHeld : (byte)0;
        SetKeyboardState(state);
    }

    /// <summary>Lets the dispatcher deliver what was posted: input is processed before idle work.</summary>
    private Task Pump() => Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle).Task;

    /// <summary>Waits for what a gesture started, letting the dispatcher work between looks.</summary>
    private async Task Until(Func<bool> condition, string what, int seconds = 10)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            if (clock.Elapsed.TotalSeconds > seconds) throw new TimeoutException($"Gave up waiting for {what}.");
            await Task.Delay(20);
        }
    }
}
