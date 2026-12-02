using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using ModularDiff.Presentation.Abstractions;

namespace ModularDiff.Gui;

/// <summary>
/// The window as the hex and picture panes of a file tab (<see cref="IBinaryViewHost"/>): it reads
/// the bytes and the images of a pair and shows them. Which pair, and whether it is a hex dump or a
/// picture, is the view model's decision; the unsaved byte edits live in the hex pane, so the
/// questions about leaving them are answered from here.
/// </summary>
public partial class MainWindow
{
    private const long HexReadLimit = 16L << 20;   // the view loads at most 16 MB per side

    bool IBinaryViewHost.IsHexDirty => Hex.IsDirty;
    long IBinaryViewHost.HexLength => Hex.Rows * 16L;
    bool IBinaryViewHost.SaveHex() => Hex.Save();
    void IBinaryViewHost.DiscardHexEdits() => Hex.DiscardEdits();

    void IBinaryViewHost.HideBinary()
    {
        HexHost.Visibility = Visibility.Collapsed;
        PictureHost.Visibility = Visibility.Collapsed;
    }

    void IBinaryViewHost.ShowBinaryPane(bool picture)
    {
        HexHost.Visibility = picture ? Visibility.Collapsed : Visibility.Visible;
        PictureHost.Visibility = picture ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Binary files render as a virtualized side-by-side hex dump with the differing
    /// bytes colored.</summary>
    async Task IBinaryViewHost.ShowHexAsync(string leftPath, string rightPath, IReadOnlyList<(long Offset, long Length)> differences, CancellationToken token)
    {
        try
        {
            Task<byte[]> Read(string path) => Task.Run(async () =>
            {
                await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
                var data = new byte[Math.Min(stream.Length, HexReadLimit)];
                await stream.ReadExactlyAsync(data, token);
                return data;
            }, token);
            byte[] left = await Read(leftPath), right = await Read(rightPath);
            token.ThrowIfCancellationRequested();
            Hex.SetContent(left, right, differences, editablePath: leftPath);
            PictureHost.Visibility = Visibility.Collapsed;   // one binary pane at a time, whichever tab is active
            HexHost.Visibility = Visibility.Visible;
            if (differences.Count > 0)
                Hex.SetVerticalOffset(Math.Max(0, differences[0].Offset / 16 * Hex.RowHeight - 120));
        }
        catch { HexHost.Visibility = Visibility.Collapsed; throw; }
    }

    /// <summary>Pictures render side by side; when dimensions match, differing pixels are
    /// overlaid in translucent red on the right image (up to 4096² pixels).</summary>
    async Task IBinaryViewHost.ShowPictureAsync(string leftPath, string rightPath, bool markDifferences)
    {
        try
        {
            var left = LoadPicture(leftPath);
            var right = LoadPicture(rightPath);
            LeftPicture.Source = left;
            RightPicture.Source = right;
            if (markDifferences && left.PixelWidth == right.PixelWidth && left.PixelHeight == right.PixelHeight
                && (long)left.PixelWidth * left.PixelHeight <= 4096L * 4096L)
            {
                WriteableBitmap overlay = await Task.Run(() => OverlayDifference(left, right));
                RightPicture.Source = overlay;
            }
            HexHost.Visibility = Visibility.Collapsed;
            PictureHost.Visibility = Visibility.Visible;
        }
        catch { PictureHost.Visibility = Visibility.Collapsed; throw; }
    }

    private static BitmapImage LoadPicture(string path)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.UriSource = new Uri(path);
        image.EndInit();
        image.Freeze();
        return image;
    }

    private static WriteableBitmap OverlayDifference(BitmapSource left, BitmapSource right)
    {
        int width = left.PixelWidth, height = left.PixelHeight, stride = width * 4;
        var a = new byte[stride * height];
        var b = new byte[stride * height];
        left.CopyPixels(a, stride, 0);
        right.CopyPixels(b, stride, 0);
        var pixels = new int[width * height];
        right.CopyPixels(pixels, stride, 0);
        for (int i = 0; i < pixels.Length; i++)
        {
            int o = i * 4;
            if (a[o] == b[o] && a[o + 1] == b[o + 1] && a[o + 2] == b[o + 2]) continue;
            pixels[i] = unchecked((int)0x46FF2020);   // translucent red over the right image
        }
        var overlay = new WriteableBitmap(right);
        overlay.WritePixels(new System.Windows.Int32Rect(0, 0, width, height), pixels, stride, 0);
        overlay.Freeze();
        return overlay;
    }
}
