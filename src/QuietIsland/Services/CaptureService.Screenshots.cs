using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QuietIsland.Models;

namespace QuietIsland.Services;

public sealed partial class CaptureService
{
    internal static Task CopyImageAsync(BitmapSource image) => WriteClipboardAsync(() => System.Windows.Clipboard.SetImage(image));

    internal static async Task WriteClipboardAsync(Action write)
    {
        for (var attempt = 0; ; attempt++)
        {
            try { write(); return; }
            catch (ExternalException) when (attempt < 4) { await Task.Delay(60); }
        }
    }

    internal Task<string> SaveScreenshotAsync(BitmapSource image, ScreenshotFormat format) =>
        WriteScreenshotAsync(image, NewPath(Extension(format)), format, overwrite: false);

    internal static Task<string> WriteScreenshotAsync(BitmapSource image, string path, ScreenshotFormat format, bool overwrite)
    {
        var pixels = Detach(image);
        return Task.Run(() =>
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            BitmapEncoder encoder = format switch
            {
                ScreenshotFormat.Jpeg => new JpegBitmapEncoder { QualityLevel = 92 },
                ScreenshotFormat.Bmp => new BmpBitmapEncoder(),
                ScreenshotFormat.Tiff => new TiffBitmapEncoder { Compression = TiffCompressOption.Zip },
                _ => new PngBitmapEncoder()
            };
            encoder.Frames.Add(BitmapFrame.Create(pixels));
            if (!overwrite)
            {
                // Multiple shots can finish within the same millisecond.
                for (var attempt = 0; ; attempt++)
                {
                    var target = attempt == 0 ? path : Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path) + "-" + attempt + Path.GetExtension(path));
                    FileStream output;
                    try { output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None); }
                    catch (IOException) when (attempt < 32 && File.Exists(target)) { continue; }
                    try { using (output) encoder.Save(output); return target; }
                    catch { File.Delete(target); throw; }
                }
            }

            var pending = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var output = File.Create(pending)) encoder.Save(output);
                File.Move(pending, path, overwrite: true);
                return path;
            }
            finally { File.Delete(pending); }
        });
    }

    internal static ScreenshotFormat FormatForPath(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => ScreenshotFormat.Jpeg,
        ".bmp" => ScreenshotFormat.Bmp,
        ".tif" or ".tiff" => ScreenshotFormat.Tiff,
        ".png" => ScreenshotFormat.Png,
        _ => throw new InvalidOperationException("Сохраните снимок в формате PNG, JPEG, BMP или TIFF.")
    };

    internal static string Extension(ScreenshotFormat format) => format switch
    {
        ScreenshotFormat.Jpeg => ".jpg",
        ScreenshotFormat.Bmp => ".bmp",
        ScreenshotFormat.Tiff => ".tif",
        _ => ".png"
    };

    internal const string SaveFilter = "PNG (*.png)|*.png|JPEG (*.jpg)|*.jpg|BMP (*.bmp)|*.bmp|TIFF (*.tif)|*.tif";
    internal const string OpenFilter = "Изображения|*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff;*.gif;*.ico|Все файлы|*.*";

    internal static BitmapSource LoadScreenshot(string path, int previewWidth = 0)
    {
        using var stream = File.OpenRead(path);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        if (previewWidth > 0) image.DecodePixelWidth = previewWidth;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }

    internal static BitmapSource Detach(BitmapSource image)
    {
        // A cropped WPF bitmap otherwise keeps its entire desktop source alive.
        if (image.IsFrozen && image is not CroppedBitmap) return image;
        var bgra = image.Format == PixelFormats.Bgra32 ? image : new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        var stride = checked(bgra.PixelWidth * 4);
        var bytes = new byte[checked(stride * bgra.PixelHeight)];
        bgra.CopyPixels(bytes, stride, 0);
        var result = BitmapSource.Create(bgra.PixelWidth, bgra.PixelHeight, 96, 96, PixelFormats.Bgra32, null, bytes, stride);
        result.Freeze();
        return result;
    }

    internal static (BitmapSource Image, int HotspotX, int HotspotY)? ReadNormalCursor()
    {
        const int normalSelectCursor = 32512;
        var cursor = LoadCursorW(IntPtr.Zero, new IntPtr(normalSelectCursor));
        if (cursor == IntPtr.Zero || !GetIconInfo(cursor, out var info)) return null;
        try
        {
            // WIC accepts an icon handle. Copy the cursor bitmaps and keep the original hot spot.
            info.IsIcon = true;
            var icon = CreateIconIndirect(ref info);
            if (icon == IntPtr.Zero) return null;
            try
            {
                var image = Imaging.CreateBitmapSourceFromHIcon(icon, System.Windows.Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                image.Freeze();
                return (image, (int)info.HotspotX, (int)info.HotspotY);
            }
            finally { DestroyIcon(icon); }
        }
        finally { ReleaseIconBitmaps(info); }
    }

    private static void DrawCursor(Graphics graphics, Rectangle bounds)
    {
        var info = new CursorInfo { Size = Marshal.SizeOf<CursorInfo>() };
        if (!GetCursorInfo(ref info) || (info.Flags & 1) == 0 || !GetIconInfo(info.Cursor, out var icon)) return;
        try
        {
            var x = info.X - (int)icon.HotspotX - bounds.X;
            var y = info.Y - (int)icon.HotspotY - bounds.Y;
            var context = graphics.GetHdc();
            try { DrawIconEx(context, x, y, info.Cursor, 0, 0, 0, IntPtr.Zero, 3); }
            finally { graphics.ReleaseHdc(context); }
        }
        finally { ReleaseIconBitmaps(icon); }
    }

    private static void ReleaseIconBitmaps(IconInfo info)
    {
        if (info.Mask != IntPtr.Zero) Native.DeleteObject(info.Mask);
        if (info.Color != IntPtr.Zero) Native.DeleteObject(info.Color);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CursorInfo
    {
        public int Size, Flags;
        public IntPtr Cursor;
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconInfo
    {
        [MarshalAs(UnmanagedType.Bool)] public bool IsIcon;
        public uint HotspotX, HotspotY;
        public IntPtr Mask, Color;
    }

    [DllImport("user32.dll")] private static extern bool GetCursorInfo(ref CursorInfo info);
    [DllImport("user32.dll")] private static extern bool GetIconInfo(IntPtr cursor, out IconInfo info);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern IntPtr LoadCursorW(IntPtr instance, IntPtr name);
    [DllImport("user32.dll")] private static extern IntPtr CreateIconIndirect(ref IconInfo info);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
    [DllImport("user32.dll")] private static extern bool DrawIconEx(IntPtr dc, int x, int y, IntPtr icon, int width, int height, uint step, IntPtr brush, uint flags);
}
