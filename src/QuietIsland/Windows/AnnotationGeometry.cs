using System.Windows;
using System.Windows.Media;

namespace QuietIsland.Windows;

internal static class AnnotationGeometry
{
    internal static Point Clamp(Point point, Size image) => new(
        Math.Clamp(point.X, 0, image.Width),
        Math.Clamp(point.Y, 0, image.Height));

    internal static Point SnapAngle(Point start, Point end, Size image)
    {
        var delta = end - start;
        if (delta.LengthSquared == 0) return start;

        var angle = Math.Round(Math.Atan2(delta.Y, delta.X) / (Math.PI / 4)) * (Math.PI / 4);
        var direction = new Vector(Math.Round(Math.Cos(angle), 10), Math.Round(Math.Sin(angle), 10));
        var distance = Math.Min(delta.Length, Math.Min(
            Room(start.X, direction.X, image.Width), Room(start.Y, direction.Y, image.Height)));
        return Clamp(start + direction * distance, image);
    }

    internal static Point ConstrainSquare(Point start, Point end, Size image) => ConstrainAspect(start, end, image, 1);

    internal static Point ConstrainAspect(Point start, Point end, Size image, double aspect)
    {
        var delta = end - start;
        var x = delta.X < 0 || delta.X == 0 && start.X == image.Width ? -1 : 1;
        var y = delta.Y < 0 || delta.Y == 0 && start.Y == image.Height ? -1 : 1;
        var height = Math.Min(Math.Max(Math.Abs(delta.X) / aspect, Math.Abs(delta.Y)),
            Math.Min(Room(start.X, x, image.Width) / aspect, Room(start.Y, y, image.Height)));
        return Clamp(start + new Vector(x * height * aspect, y * height), image);
    }

    private static double Room(double start, double direction, double extent) => direction switch
    {
        > 0 => (extent - start) / direction,
        < 0 => -start / direction,
        _ => double.PositiveInfinity
    };

    internal static StreamGeometry Arrow(Point start, Point tip, double thickness)
    {
        var geometry = new StreamGeometry();
        var direction = tip - start;
        var length = direction.Length;
        if (length > .001)
        {
            direction /= length;
            var normal = new Vector(-direction.Y, direction.X);
            var headLength = Math.Min(length * .7, Math.Max(12, thickness * 3.5));
            var headHalfWidth = headLength * .5;
            var shaftHalfWidth = Math.Min(thickness / 2, headLength * .3);
            var neck = tip - direction * headLength;
            using var path = geometry.Open();
            path.BeginFigure(start + normal * shaftHalfWidth, true, true);
            path.LineTo(neck + normal * shaftHalfWidth, true, false);
            path.LineTo(neck + normal * headHalfWidth, true, false);
            path.LineTo(tip, true, false);
            path.LineTo(neck - normal * headHalfWidth, true, false);
            path.LineTo(neck - normal * shaftHalfWidth, true, false);
            path.LineTo(start - normal * shaftHalfWidth, true, false);
        }
        geometry.Freeze();
        return geometry;
    }

    internal static Int32Rect RedactionBounds(Point start, Point end, int width, int height)
    {
        var size = new Size(width, height);
        var bounds = new Rect(Clamp(start, size), Clamp(end, size));
        var left = (int)Math.Floor(bounds.Left);
        var top = (int)Math.Floor(bounds.Top);
        return new Int32Rect(left, top, (int)Math.Ceiling(bounds.Right) - left, (int)Math.Ceiling(bounds.Bottom) - top);
    }
}
