using System.Windows;
using System.Windows.Media;

namespace QuietIsland.Windows;

internal sealed class SelectionShade : FrameworkElement
{
    private readonly Brush fill;
    private readonly DrawingVisual[] strips = [new(), new(), new(), new()];
    private readonly Rect[] bounds = [Rect.Empty, Rect.Empty, Rect.Empty, Rect.Empty];

    internal SelectionShade()
    {
        IsHitTestVisible = false;
        var brush = new SolidColorBrush(Color.FromArgb(106, 0, 0, 0));
        brush.Freeze();
        fill = brush;
        RenderOptions.SetEdgeMode(this, EdgeMode.Aliased);
        foreach (var strip in strips) AddVisualChild(strip);
    }

    protected override int VisualChildrenCount => strips.Length;
    protected override Visual GetVisualChild(int index) => strips[index];

    internal void Update(Size viewport, Rect region)
    {
        if (region.IsEmpty)
        {
            UpdateStrip(0, new Rect(viewport));
            UpdateStrip(1, Rect.Empty);
            UpdateStrip(2, Rect.Empty);
            UpdateStrip(3, Rect.Empty);
            return;
        }

        // Retain the unchanged strips when the selection moves. Each strip is a simple rectangle.
        UpdateStrip(0, new Rect(0, 0, viewport.Width, region.Top));
        UpdateStrip(1, new Rect(0, region.Bottom, viewport.Width, Math.Max(0, viewport.Height - region.Bottom)));
        UpdateStrip(2, new Rect(0, region.Top, region.Left, region.Height));
        UpdateStrip(3, new Rect(region.Right, region.Top, Math.Max(0, viewport.Width - region.Right), region.Height));
    }

    private void UpdateStrip(int index, Rect rect)
    {
        if (bounds[index] == rect) return;
        bounds[index] = rect;
        using var drawing = strips[index].RenderOpen();
        if (!rect.IsEmpty && rect.Width > 0 && rect.Height > 0) drawing.DrawRectangle(fill, null, rect);
    }
}
