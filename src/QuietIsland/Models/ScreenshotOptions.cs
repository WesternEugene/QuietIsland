namespace QuietIsland.Models;

[Flags]
public enum ScreenshotActions
{
    None = 0,
    Save = 1 << 0,
    CopyImage = 1 << 1,
    Edit = 1 << 2,
    Ask = 1 << 3,
    SaveAs = 1 << 4,
    Pin = 1 << 5,
    Print = 1 << 6,
    ExtractText = 1 << 7,
    ScanQr = 1 << 8,
    CopyFile = 1 << 9,
    CopyPath = 1 << 10,
    ShowFile = 1 << 11,
    Thumbnail = 1 << 12
}

public enum ScreenshotFormat { Png, Jpeg, Bmp, Tiff }

public sealed record ScreenshotRegion(int X, int Y, int Width, int Height)
{
    internal ScreenshotRegion(System.Drawing.Rectangle bounds) : this(bounds.X, bounds.Y, bounds.Width, bounds.Height) { }

    internal System.Drawing.Rectangle Bounds => Width >= 2 && Height >= 2 &&
        (long)X + Width <= int.MaxValue && (long)Y + Height <= int.MaxValue
        ? new(X, Y, Width, Height) : System.Drawing.Rectangle.Empty;
}

public sealed class ScreenshotOptions
{
    public ScreenshotActions AfterCapture { get; set; } = ScreenshotActions.Save | ScreenshotActions.CopyImage;
    public ScreenshotFormat Format { get; set; }
    public bool QuickCapture { get; set; } = true;
    public bool ShowMagnifier { get; set; } = true;
    public bool ShowInfo { get; set; } = true;
    public bool IncludeCursor { get; set; }
    public int DelayMilliseconds { get; set; }
    public int ScrollDelayMilliseconds { get; set; } = 350;
    public ScreenshotRegion? FixedRegion { get; set; }
    public ScreenshotRegion? LastRegion { get; set; }
}
