using System.Windows;
using System.Windows.Input;
using QuietIsland.Services;
using DesktopPoint = System.Drawing.Point;
using ScreenRectangle = System.Drawing.Rectangle;

namespace QuietIsland.Windows;

public sealed partial class SelectionWindow
{
    [Flags]
    private enum ResizeEdge { None = 0, Left = 1, Top = 2, Right = 4, Bottom = 8 }

    private bool editingRegion;
    private ResizeEdge dragEdges;
    private (int X, int Y) dragAnchor, dragEnd, dragPointer, dragOffset;

    private static bool Usable(Int32Rect rect) => rect.Width >= 2 && rect.Height >= 2;

    private (int X, int Y) Pixel(Point point, bool edge = false)
    {
        int Coordinate(double value, int length)
        {
            var pixel = Math.Clamp((int)Math.Floor(value), 0, length - 1);
            // The final physical row and column also stand in for the outside edge.
            return edge && pixel == length - 1 ? length : pixel;
        }
        return (Coordinate(point.X / Math.Max(1, overlay.ActualWidth) * image.PixelWidth, image.PixelWidth),
            Coordinate(point.Y / Math.Max(1, overlay.ActualHeight) * image.PixelHeight, image.PixelHeight));
    }

    private DesktopPoint ToDesktop(int x, int y) => new(
        screen.Left + (int)Math.Round(x * (double)screen.Width / image.PixelWidth),
        screen.Top + (int)Math.Round(y * (double)screen.Height / image.PixelHeight));

    private Int32Rect ToImageBounds(ScreenRectangle rect)
    {
        if (rect.Width < 2 || rect.Height < 2) return default;
        var left = (int)Math.Floor((rect.Left - screen.Left) * (double)image.PixelWidth / screen.Width);
        var top = (int)Math.Floor((rect.Top - screen.Top) * (double)image.PixelHeight / screen.Height);
        var right = (int)Math.Ceiling((rect.Right - screen.Left) * (double)image.PixelWidth / screen.Width);
        var bottom = (int)Math.Ceiling((rect.Bottom - screen.Top) * (double)image.PixelHeight / screen.Height);
        return new Int32Rect(left, top, right - left, bottom - top);
    }

    private Rect ToOverlayRect(Int32Rect rect)
    {
        var sx = overlay.ActualWidth / image.PixelWidth;
        var sy = overlay.ActualHeight / image.PixelHeight;
        return new Rect(rect.X * sx, rect.Y * sy, rect.Width * sx, rect.Height * sy);
    }

    private ScreenRectangle PointerMonitor()
    {
        var (x, y) = Pixel(pointer);
        return MonitorAt(ToDesktop(x, y));
    }

    private ScreenRectangle MonitorAt(DesktopPoint point)
    {
        var monitor = ScreenRectangle.Intersect(System.Windows.Forms.Screen.FromPoint(point).Bounds, screen);
        return monitor.Width < 2 || monitor.Height < 2 ? screen : monitor;
    }

    private Int32Rect WindowAt(Point point)
    {
        if (!options.PickWindows) return default;
        var (x, y) = Pixel(point);
        var desktop = ToDesktop(x, y);
        for (var index = 0; index < windows.Count; index++)
        {
            var window = windows[index];
            if (!window.Contains(desktop)) continue;
            // The maximized client can obscure a target without snapping to itself.
            if (!snapAreas[index].Contains(desktop)) return default;
            return ToImageBounds(ScreenRectangle.Intersect(window, screen));
        }
        return default;
    }

    private Int32Rect DragBounds(Point a, Point b) => Between(Pixel(a, true), Pixel(b, true));

    private static Int32Rect Between((int X, int Y) a, (int X, int Y) b) => new(
        Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(b.X - a.X), Math.Abs(b.Y - a.Y));

    private bool Contains(Int32Rect rect, Point point) => Usable(rect) && ToOverlayRect(rect).Contains(point);

    private void BeginRegionGesture(Point point)
    {
        dragAnchor = dragEnd = dragPointer = Pixel(point, true);
        dragOffset = default;
        dragEdges = EdgesAt(point);
        editingRegion = !QuickCapture && (dragEdges != ResizeEdge.None || Contains(accepted, point));
    }

    private void Drag(Point origin, Point point, ModifierKeys modifiers)
    {
        if (!dragged)
        {
            if (Math.Abs(origin.X - point.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(origin.Y - point.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            dragged = true;
            if (!editingRegion) region = default;
        }
        if (!screenshot)
        {
            region = DragBounds(origin, point);
            return;
        }
        var next = Pixel(point, true);
        if (editingRegion)
        {
            var x = next.X - dragAnchor.X;
            var y = next.Y - dragAnchor.Y;
            region = dragEdges == ResizeEdge.None ? Offset(accepted, x, y) : Resize(accepted, dragEdges, x, y);
        }
        else if (modifiers.HasFlag(ModifierKeys.Control) && Usable(region))
        {
            var translated = Offset(region, next.X - dragPointer.X, next.Y - dragPointer.Y);
            var dx = translated.X - region.X;
            var dy = translated.Y - region.Y;
            dragAnchor = (dragAnchor.X + dx, dragAnchor.Y + dy);
            dragEnd = (dragEnd.X + dx, dragEnd.Y + dy);
            dragOffset = (next.X - dragEnd.X, next.Y - dragEnd.Y);
            region = translated;
        }
        else
        {
            dragEnd = (Math.Clamp(next.X - dragOffset.X, 0, image.PixelWidth),
                Math.Clamp(next.Y - dragOffset.Y, 0, image.PixelHeight));
            if (modifiers.HasFlag(ModifierKeys.Shift)) dragEnd = SquareEdge(dragAnchor, dragEnd);
            region = Between(dragAnchor, dragEnd);
        }
        dragPointer = next;
    }

    private (int X, int Y) SquareEdge((int X, int Y) anchor, (int X, int Y) end)
    {
        var dx = end.X - anchor.X;
        var dy = end.Y - anchor.Y;
        var left = dx < 0 || (dx == 0 && anchor.X == image.PixelWidth);
        var up = dy < 0 || (dy == 0 && anchor.Y == image.PixelHeight);
        var spaceX = left ? anchor.X : image.PixelWidth - anchor.X;
        var spaceY = up ? anchor.Y : image.PixelHeight - anchor.Y;
        var side = Math.Min(Math.Max(Math.Abs(dx), Math.Abs(dy)), Math.Min(spaceX, spaceY));
        return (anchor.X + (left ? -side : side), anchor.Y + (up ? -side : side));
    }

    private Int32Rect Offset(Int32Rect rect, int x, int y) => new(
        Math.Clamp(rect.X + x, 0, image.PixelWidth - rect.Width),
        Math.Clamp(rect.Y + y, 0, image.PixelHeight - rect.Height), rect.Width, rect.Height);

    private Int32Rect Resize(Int32Rect rect, ResizeEdge edges, int x, int y)
    {
        var left = rect.X;
        var top = rect.Y;
        var right = left + rect.Width;
        var bottom = top + rect.Height;
        if (edges.HasFlag(ResizeEdge.Left)) left = Math.Clamp(left + x, 0, right - 2);
        if (edges.HasFlag(ResizeEdge.Top)) top = Math.Clamp(top + y, 0, bottom - 2);
        if (edges.HasFlag(ResizeEdge.Right)) right = Math.Clamp(right + x, left + 2, image.PixelWidth);
        if (edges.HasFlag(ResizeEdge.Bottom)) bottom = Math.Clamp(bottom + y, top + 2, image.PixelHeight);
        return new Int32Rect(left, top, right - left, bottom - top);
    }

    private ResizeEdge EdgesAt(Point point)
    {
        if (QuickCapture || !Usable(accepted)) return ResizeEdge.None;
        var rect = ToOverlayRect(accepted);
        var insetX = Math.Min(6, rect.Width / 3);
        var insetY = Math.Min(6, rect.Height / 3);
        if (point.X < rect.Left - insetX || point.X > rect.Right + insetX ||
            point.Y < rect.Top - insetY || point.Y > rect.Bottom + insetY) return ResizeEdge.None;
        var horizontal = Math.Abs(point.X - rect.Left) <= insetX ? ResizeEdge.Left :
            Math.Abs(point.X - rect.Right) <= insetX ? ResizeEdge.Right : ResizeEdge.None;
        var vertical = Math.Abs(point.Y - rect.Top) <= insetY ? ResizeEdge.Top :
            Math.Abs(point.Y - rect.Bottom) <= insetY ? ResizeEdge.Bottom : ResizeEdge.None;
        return horizontal | vertical;
    }

    private bool ArrowInput(Key key, ModifierKeys modifiers)
    {
        var (x, y) = key switch
        {
            Key.Left => (-1, 0), Key.Up => (0, -1), Key.Right => (1, 0), Key.Down => (0, 1),
            _ => (0, 0)
        };
        if ((x == 0 && y == 0) || modifiers.HasFlag(ModifierKeys.Windows) || toolbar.IsKeyboardFocusWithin)
            return false;
        var step = modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1;
        if (start == null && Usable(accepted))
        {
            accepted = region = modifiers.HasFlag(ModifierKeys.Control) ? Resize(accepted, ResizeEdge.Right | ResizeEdge.Bottom, x * step, y * step) :
                modifiers.HasFlag(ModifierKeys.Alt) ? Resize(accepted, ResizeEdge.Left | ResizeEdge.Top, x * step, y * step) :
                Offset(accepted, x * step, y * step);
            UpdateFrame();
            UpdatePointerChrome();
        }
        else
        {
            var cursor = System.Windows.Forms.Cursor.Position;
            System.Windows.Forms.Cursor.Position = new DesktopPoint(cursor.X + x * step, cursor.Y + y * step);
            cursor = System.Windows.Forms.Cursor.Position;
            Move(new Point((cursor.X - screen.Left) * overlay.ActualWidth / screen.Width,
                (cursor.Y - screen.Top) * overlay.ActualHeight / screen.Height));
        }
        return true;
    }
}
