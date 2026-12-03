using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace QuietIsland.Windows;

internal sealed partial class AnnotationEditor
{
    private const int EffectPixels = 2_097_152;
    private static readonly Typeface LabelFont = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Typeface EmojiFont = new("Segoe UI Emoji");
    private static readonly Brush SelectionInk = Solid(Color.FromRgb(255, 139, 129));

    internal BitmapSource Export() => ExportRegion(new Int32Rect(0, 0, source.PixelWidth, source.PixelHeight));

    internal BitmapSource ExportRegion(Int32Rect region)
    {
        if (region.IsEmpty || region.Width <= 0 || region.Height <= 0 || region.X < 0 || region.Y < 0 ||
            (long)region.X + region.Width > source.PixelWidth || (long)region.Y + region.Height > source.PixelHeight)
            throw new ArgumentOutOfRangeException(nameof(region));

        if (marks.Count == 0)
        {
            if (source.IsFrozen && region.X == 0 && region.Y == 0 && region.Width == source.PixelWidth && region.Height == source.PixelHeight)
                return source;
            var cropped = new CroppedBitmap(source, region);
            cropped.Freeze();
            return cropped;
        }
        return Rasterize(region, marks.Count);
    }

    private void RenderArtwork(DrawingContext dc, Rect area, int count, bool preview = false)
    {
        dc.DrawImage(source, ImageFrame);
        GeometryGroup? holes = null;
        for (var index = 0; index < count; index++)
        {
            if (preview && index == textIndex) continue;
            var mark = preview && index == selected && movingMark != null ? movingMark : marks[index];
            if (mark.Tool == Tool.Spotlight)
            {
                holes ??= new GeometryGroup { FillRule = FillRule.Nonzero };
                holes.Children.Add(new RectangleGeometry(mark.Bounds));
                continue;
            }

            var visible = mark.Bounds;
            var padding = mark.Tool == Tool.Arrow ? mark.Style.Size * 2 + 6 : mark.Style.Size;
            visible.Inflate(padding, padding);
            if (visible.IntersectsWith(area)) PaintMark(dc, mark);
        }
        if (holes != null)
            dc.DrawGeometry(Solid(Color.FromArgb(142, 0, 0, 0)), null,
                new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(ImageFrame), holes));
    }

    private void RenderInteraction(DrawingContext dc)
    {
        if (mode == Tool.Move && (movingMark ?? Selected) is { } mark && !IsEditingText)
        {
            var scale = DrawingScale();
            var handles = Handles(mark);
            var guide = GuidePen(SelectionInk, 1.25 / scale);
            if (handles.Length == 2) dc.DrawLine(guide, handles[0], handles[1]);
            else dc.DrawRectangle(null, guide, mark.Bounds);
            var border = new Pen(Brushes.Black, 1 / scale);
            var half = 3.5 / scale;
            foreach (var corner in handles)
                dc.DrawRectangle(SelectionInk, border, new Rect(corner.X - half, corner.Y - half, half * 2, half * 2));
        }
        if (mode == Tool.Clone && cloneSample is { } sample)
        {
            var pen = new Pen(SelectionInk, 1.5);
            dc.DrawLine(pen, new Point(sample.X - 7, sample.Y), new Point(sample.X + 7, sample.Y));
            dc.DrawLine(pen, new Point(sample.X, sample.Y - 7), new Point(sample.X, sample.Y + 7));
            dc.DrawEllipse(null, new Pen(Brushes.White, 1), sample, 9, 9);
        }
        if (start is not { } a || end is not { } b || moving) return;
        var boundsPreview = new Rect(a, b);
        var preview = new Mark(mode, boundsPreview, ActiveStyle) { ReverseX = a.X > b.X, ReverseY = a.Y > b.Y };
        if (mode is Tool.Redact or Tool.Clone or Tool.SmartErase or Tool.Soften or Tool.Pixelate or Tool.Magnify or Tool.Spotlight)
        {
            var tint = mode == Tool.Redact ? Color.FromArgb(188, 0, 0, 0) : Color.FromArgb(47, 255, 139, 129);
            dc.DrawRectangle(Solid(tint), GuidePen(Brushes.White), boundsPreview);
        }
        else PaintMark(dc, preview);
    }

    private static Pen GuidePen(Brush brush, double thickness = 1.25) => new(brush, thickness) { DashStyle = DashStyles.Dash };

    private static void PaintMark(DrawingContext dc, Mark mark)
    {
        var bounds = mark.Bounds;
        var style = mark.Style;
        var color = Solid(style.Color);
        var pen = new Pen(color, style.Size) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        switch (mark.Tool)
        {
            case Tool.Rectangle:
                dc.DrawRectangle(style.Filled ? color : null, pen, bounds);
                break;
            case Tool.Ellipse:
                dc.DrawEllipse(style.Filled ? color : null, pen, Center(bounds), bounds.Width / 2, bounds.Height / 2);
                break;
            case Tool.Line:
            case Tool.Arrow:
                var (a, b) = Endpoints(mark);
                if (mark.Tool == Tool.Line) dc.DrawLine(pen, a, b);
                else dc.DrawGeometry(color, null, AnnotationGeometry.Arrow(a, b, style.Size));
                break;
            case Tool.Pen when mark.Stroke is { } stroke:
                var original = stroke.GetBounds();
                var sx = bounds.Width / Math.Max(.001, original.Width);
                var sy = bounds.Height / Math.Max(.001, original.Height);
                dc.PushTransform(new MatrixTransform(sx, 0, 0, sy, bounds.X - original.X * sx, bounds.Y - original.Y * sy));
                stroke.Draw(dc);
                dc.Pop();
                break;
            case Tool.Text:
            case Tool.Speech:
                PaintText(dc, mark, color);
                break;
            case Tool.Step:
                dc.DrawEllipse(color, new Pen(Brushes.White, 2), Center(bounds), bounds.Width / 2, bounds.Height / 2);
                var contrast = style.Color.A > 0 && Luminance(style.Color) < 110 ? Brushes.White : Brushes.Black;
                PaintCenteredText(dc, mark.Number.ToString(CultureInfo.InvariantCulture), bounds, LabelFont, contrast, .61);
                break;
            case Tool.Emoji:
                PaintCenteredText(dc, mark.Label ?? "🙂", bounds, EmojiFont, Brushes.Black, .8);
                break;
            case Tool.Highlight:
                dc.DrawRectangle(Solid(Color.FromArgb((byte)style.Size, style.Color.R, style.Color.G, style.Color.B)), null, bounds);
                break;
            case Tool.Redact:
            case Tool.SmartErase:
                dc.DrawRectangle(color, null, bounds);
                break;
            case Tool.Magnify:
                dc.PushClip(new EllipseGeometry(bounds));
                dc.DrawImage(mark.Texture, bounds);
                dc.Pop();
                dc.DrawEllipse(null, new Pen(color, 2), Center(bounds), bounds.Width / 2, bounds.Height / 2);
                break;
            default:
                if (mark.Texture != null) dc.DrawImage(mark.Texture, bounds);
                break;
        }
    }

    private static void PaintText(DrawingContext dc, Mark mark, Brush brush)
    {
        var bounds = mark.Bounds;
        var style = mark.Style;
        var padding = TextPadding(style.Size);
        var availableWidth = Math.Max(1, bounds.Width - 2 * padding);
        var availableHeight = Math.Max(1, bounds.Height - 2 * padding - (mark.Tool == Tool.Speech ? padding : 0));
        var text = FormatLabel(mark.Label ?? "", LabelFont, style.Size, mark.Tool == Tool.Speech ? Brushes.Black : brush, availableWidth);
        if (text.Height > availableHeight && style.Size > 3)
        {
            var size = Math.Max(3, style.Size * availableHeight / text.Height);
            text = FormatLabel(mark.Label ?? "", LabelFont, size, mark.Tool == Tool.Speech ? Brushes.Black : brush, availableWidth);
        }

        dc.PushClip(new RectangleGeometry(bounds));
        var origin = new Point(bounds.X + padding, bounds.Y + padding);
        if (mark.Tool == Tool.Speech)
        {
            var body = new Rect(bounds.X + .8, bounds.Y + .8, Math.Max(0, bounds.Width - 1.6), Math.Max(0, bounds.Height - padding - .8));
            var speechPen = new Pen(brush, 1.8);
            dc.DrawRoundedRectangle(Brushes.White, speechPen, body, padding, padding);
            var tailX = body.Left + body.Width * .24;
            var tip = new Point(tailX - padding * .6, bounds.Bottom - .9);
            var tail = new StreamGeometry();
            using (var ctx = tail.Open())
            {
                ctx.BeginFigure(new Point(tailX, body.Bottom - .9), true, false);
                ctx.LineTo(tip, true, false);
                ctx.LineTo(new Point(tailX + padding * 1.3, body.Bottom - .9), true, false);
            }
            dc.DrawGeometry(Brushes.White, speechPen, tail);
            dc.DrawText(text, origin);
        }
        else if (style.Filled)
        {
            dc.DrawRoundedRectangle(Solid(Color.FromArgb(218, 0, 0, 0)), null, bounds, 4, 4);
            dc.DrawText(text, origin);
        }
        else
        {
            var outline = brush is SolidColorBrush solid && Luminance(solid.Color) < 70 ? Brushes.White : Brushes.Black;
            dc.DrawGeometry(brush, new Pen(outline, Math.Max(1, style.Size / 16d)) { LineJoin = PenLineJoin.Round }, text.BuildGeometry(origin));
        }
        dc.Pop();
    }

    private static void PaintCenteredText(DrawingContext dc, string label, Rect bounds, Typeface family, Brush brush, double scale)
    {
        var fontSize = Math.Max(1, bounds.Height * scale);
        var text = FormatLabel(label, family, fontSize, brush);
        if (text.Width > bounds.Width * .85)
            text = FormatLabel(label, family, Math.Max(1, fontSize * bounds.Width * .85 / text.Width), brush);
        dc.DrawText(text, new Point(bounds.X + (bounds.Width - text.Width) / 2, bounds.Y + (bounds.Height - text.Height) / 2));
    }

    private static FormattedText FormatLabel(string label, Typeface family, double size, Brush brush, double? maxWidth = null)
    {
        var text = new FormattedText(label, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, family, Math.Max(1, size), brush, 1);
        if (maxWidth is { } width) text.MaxTextWidth = width;
        return text;
    }

    private static Point Center(Rect rect) => new(rect.Left + rect.Width / 2, rect.Top + rect.Height / 2);
    private static double TextPadding(int size) => Math.Max(4, size * .25);
    private static int Luminance(Color color) => (299 * color.R + 587 * color.G + 114 * color.B) / 1000;

    private static (Point Start, Point End) Endpoints(Mark mark)
    {
        var bounds = mark.Bounds;
        return (new Point(mark.ReverseX ? bounds.Right : bounds.Left, mark.ReverseY ? bounds.Bottom : bounds.Top),
            new Point(mark.ReverseX ? bounds.Left : bounds.Right, mark.ReverseY ? bounds.Top : bounds.Bottom));
    }

    private static Brush Solid(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static Geometry FrozenGeometry(string data)
    {
        var geometry = Geometry.Parse(data);
        geometry.Freeze();
        return geometry;
    }

    private BitmapSource Rasterize(Int32Rect pixels, int beforeIndex, int? limit = null)
    {
        var region = new Rect(pixels.X, pixels.Y, pixels.Width, pixels.Height);
        return RenderToBitmap(region, dc => RenderArtwork(dc, region, beforeIndex), limit);
    }

    private BitmapSource RenderClipboardMark(Mark mark)
    {
        if (mark.Tool == Tool.Spotlight)
            return RenderToBitmap(ImageFrame, dc => RenderArtwork(dc, ImageFrame, marks.Count), EffectPixels);
        var region = mark.Bounds;
        region.Inflate(Math.Max(2, mark.Style.Size / 2d), Math.Max(2, mark.Style.Size / 2d));
        return RenderToBitmap(region, dc => PaintMark(dc, mark), EffectPixels);
    }

    private static BitmapSource RenderToBitmap(Rect region, Action<DrawingContext> render, int? limit)
    {
        var area = region.Width * region.Height;
        var scale = limit is { } maxPixels && area > maxPixels ? Math.Sqrt(maxPixels / area) : 1;
        var width = Math.Max(1, (int)Math.Floor(region.Width * scale));
        var height = Math.Max(1, (int)Math.Floor(region.Height * scale));
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.PushTransform(new MatrixTransform(width / region.Width, 0, 0, height / region.Height,
                -region.X * width / region.Width, -region.Y * height / region.Height));
            render(dc);
            dc.Pop();
        }
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    private Mark ApplyEffect(Mark mark, int beforeIndex)
    {
        if (mark.Tool is not (Tool.Redact or Tool.SmartErase or Tool.Soften or Tool.Pixelate or Tool.Magnify or Tool.Clone))
            return mark;
        var pixels = AnnotationGeometry.RedactionBounds(mark.Bounds.TopLeft, mark.Bounds.BottomRight, source.PixelWidth, source.PixelHeight);
        if (pixels.Width < 1 || pixels.Height < 1) return mark;
        mark = mark with { Bounds = new Rect(pixels.X, pixels.Y, pixels.Width, pixels.Height) };
        switch (mark.Tool)
        {
            case Tool.SmartErase:
                return mark with { Style = mark.Style with { Color = NearbyColor(pixels, beforeIndex) } };
            case Tool.Soften:
            case Tool.Pixelate:
                var bitmap = Rasterize(pixels, beforeIndex, EffectPixels);
                var size = Math.Max(1, (int)Math.Round(mark.Style.Size * bitmap.PixelWidth / (double)pixels.Width));
                return mark with { Texture = Filter(bitmap, size, mark.Tool == Tool.Pixelate) };
            case Tool.Magnify:
                var factor = Math.Max(2, mark.Style.Size);
                var sampleWidth = Math.Max(1, pixels.Width / factor);
                var sampleHeight = Math.Max(1, pixels.Height / factor);
                var middle = new Point(pixels.X + pixels.Width / 2d, pixels.Y + pixels.Height / 2d);
                return mark with { Texture = Rasterize(SampleAt(middle.X - sampleWidth / 2d, middle.Y - sampleHeight / 2d, sampleWidth, sampleHeight), beforeIndex, EffectPixels) };
            case Tool.Clone when mark.Sample is { } sample:
                return mark with { Texture = Rasterize(SampleAt(sample.X, sample.Y, pixels.Width, pixels.Height), beforeIndex, EffectPixels) };
            default:
                return mark;
        }
    }

    private Int32Rect SampleAt(double x, double y, int width, int height) =>
        new((int)Math.Clamp(Math.Floor(x), 0, source.PixelWidth - width),
            (int)Math.Clamp(Math.Floor(y), 0, source.PixelHeight - height), width, height);

    private Color NearbyColor(Int32Rect region, int beforeIndex)
    {
        var red = new List<byte>(12);
        var green = new List<byte>(12);
        var blue = new List<byte>(12);
        var pixel = new byte[4];
        void Sample(int x, int y)
        {
            if (x < 0 || y < 0 || x >= source.PixelWidth || y >= source.PixelHeight) return;
            var bitmap = new FormatConvertedBitmap(Rasterize(new Int32Rect(x, y, 1, 1), beforeIndex), PixelFormats.Bgra32, null, 0);
            bitmap.CopyPixels(pixel, 4, 0);
            if (pixel[3] == 0) return;
            red.Add(pixel[2]);
            green.Add(pixel[1]);
            blue.Add(pixel[0]);
        }

        for (var step = 1; step <= 3; step++)
        {
            var x = region.X + (region.Width - 1) * step / 4;
            var y = region.Y + (region.Height - 1) * step / 4;
            Sample(x, region.Y - 1);
            Sample(x, region.Y + region.Height);
            Sample(region.X - 1, y);
            Sample(region.X + region.Width, y);
        }
        if (red.Count == 0) return Colors.Black;
        red.Sort();
        green.Sort();
        blue.Sort();
        return Color.FromRgb(red[red.Count / 2], green[green.Count / 2], blue[blue.Count / 2]);
    }

    private static BitmapSource Filter(BitmapSource bitmap, int size, bool pixelate)
    {
        var width = bitmap.PixelWidth;
        var height = bitmap.PixelHeight;
        var stride = width * 4;
        var data = new byte[stride * height];
        bitmap.CopyPixels(data, stride, 0);
        if (pixelate) Pixelate(data, width, height, size);
        else
        {
            var working = new byte[data.Length];
            BlurPass(data, working, width, height, 4, stride, size);
            BlurPass(working, data, height, width, stride, 4, size);
        }
        var output = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, data, stride);
        output.Freeze();
        return output;
    }

    private static void Pixelate(byte[] data, int width, int height, int size)
    {
        var sums = new int[4];
        for (var top = 0; top < height; top += size)
        {
            for (var left = 0; left < width; left += size)
            {
                Array.Clear(sums);
                var bottom = Math.Min(top + size, height);
                var right = Math.Min(left + size, width);
                var total = (bottom - top) * (right - left);
                for (var y = top; y < bottom; y++)
                    for (var x = left; x < right; x++)
                        for (var channel = 0; channel < 4; channel++)
                            sums[channel] += data[(y * width + x) * 4 + channel];
                for (var y = top; y < bottom; y++)
                    for (var x = left; x < right; x++)
                        for (var channel = 0; channel < 4; channel++)
                            data[(y * width + x) * 4 + channel] = (byte)(sums[channel] / total);
            }
        }
    }

    private static void BlurPass(byte[] input, byte[] output, int length, int rows, int step, int rowStep, int radius)
    {
        for (var row = 0; row < rows; row++)
        {
            var offset = row * rowStep;
            for (var channel = 0; channel < 4; channel++)
            {
                var sum = 0;
                for (var index = 0; index < Math.Min(length, radius); index++)
                    sum += input[offset + index * step + channel];
                for (var index = 0; index < length; index++)
                {
                    if (index + radius < length) sum += input[offset + (index + radius) * step + channel];
                    var first = Math.Max(0, index - radius);
                    var last = Math.Min(length - 1, index + radius);
                    output[offset + index * step + channel] = (byte)(sum / (last - first + 1));
                    if (index >= radius) sum -= input[offset + first * step + channel];
                }
            }
        }
    }
}
