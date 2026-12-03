using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using QuietIsland.Controls;
using QuietIsland.Services;

namespace QuietIsland.Windows;

internal sealed partial class AnnotationEditor
{
    private Point textOrigin;
    private int textIndex = -1;

    private static Point[] Handles(Mark mark)
    {
        if (mark.Tool is Tool.Line or Tool.Arrow)
        {
            var (start, end) = Endpoints(mark);
            return [start, end];
        }
        var bounds = mark.Bounds;
        return [bounds.TopLeft, bounds.TopRight, bounds.BottomRight, bounds.BottomLeft];
    }

    private void SelectOrMove(Point point, int clicks)
    {
        resizeCorner = -1;
        if (clicks == 1 && Selected is { } current)
        {
            resizeCorner = Array.FindIndex(Handles(current), corner => (corner - point).Length <= 5 / DrawingScale());
        }
        if (resizeCorner < 0) SelectMark(point);
        if (Selected is not { } mark) return;
        if (clicks > 1 && mark.Tool is Tool.Text or Tool.Speech)
        {
            StartText(mark.Bounds.TopLeft, selected);
            return;
        }

        moveOrigin = point;
        movingMark = mark;
        moving = true;
        if (!drawing.CaptureMouse()) CancelGesture();
    }

    private void SelectMark(Point point)
    {
        var tolerance = 4 / DrawingScale();
        selected = marks.FindLastIndex(mark => HitTest(mark, point, tolerance));
        Refresh();
    }

    private double DrawingScale()
    {
        if (PresentationSource.FromVisual(drawing)?.RootVisual is not Visual root || root == drawing) return 1;
        var transform = drawing.TransformToAncestor(root);
        return Math.Max(.05, (transform.Transform(new Point(1, 0)) - transform.Transform(new Point())).Length);
    }

    private static bool HitTest(Mark mark, Point point, double tolerance)
    {
        if (mark.Tool is Tool.Line or Tool.Arrow)
        {
            var (start, end) = Endpoints(mark);
            if (mark.Tool == Tool.Arrow && AnnotationGeometry.Arrow(start, end, mark.Style.Size).FillContains(point)) return true;
            var line = end - start;
            var t = line.LengthSquared <= 0 ? 0 : Math.Clamp(Vector.Multiply(point - start, line) / line.LengthSquared, 0, 1);
            return (point - (start + line * t)).Length <= Math.Max(tolerance, mark.Style.Size / 2d);
        }
        var bounds = mark.Bounds;
        var padding = mark.Tool is Tool.Rectangle or Tool.Ellipse ? Math.Max(tolerance, mark.Style.Size / 2d) : tolerance;
        bounds.Inflate(padding, padding);
        return bounds.Contains(point);
    }

    private void UpdateMove(Point point)
    {
        if (Selected is not { } mark) return;
        var delta = point - moveOrigin;
        if (resizeCorner < 0) movingMark = Offset(mark, delta);
        else
        {
            var handles = Handles(mark);
            var anchor = handles[(resizeCorner + handles.Length / 2) % handles.Length];
            var end = Clamp(handles[resizeCorner] + delta);
            var shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            if (mark.Tool is Tool.Line or Tool.Arrow)
            {
                if (shift) end = AnnotationGeometry.SnapAngle(anchor, end, ImageSize);
                var (a, b) = resizeCorner == 0 ? (end, anchor) : (anchor, end);
                if ((b - a).Length >= 3)
                    movingMark = mark with { Bounds = new Rect(a, b), ReverseX = a.X > b.X, ReverseY = a.Y > b.Y };
            }
            else
            {
                if (shift || mark.Tool is Tool.Image or Tool.Cursor or Tool.Step or Tool.Emoji)
                    end = AnnotationGeometry.ConstrainAspect(anchor, end, ImageSize, mark.Bounds.Width / mark.Bounds.Height);
                var bounds = new Rect(anchor, end);
                if (bounds.Width >= Math.Min(2, mark.Bounds.Width) && bounds.Height >= Math.Min(2, mark.Bounds.Height))
                    movingMark = mark with { Bounds = bounds };
            }
        }
    }

    private void FinishMove(Point point)
    {
        UpdateMove(point);
        var updated = movingMark;
        movingMark = null;
        moving = false;
        resizeCorner = -1;
        if (drawing.IsMouseCaptured) drawing.ReleaseMouseCapture();
        if (updated != null && updated != Selected)
        {
            var finished = ApplyEffect(updated, selected);
            Remember();
            marks[selected] = finished;
        }
        Refresh();
    }

    private Mark Offset(Mark mark, Vector offset)
    {
        var bounds = mark.Bounds;
        bounds.Location = PositionInside(bounds.TopLeft + offset, bounds.Size);
        return mark with { Bounds = bounds };
    }

    private Point PositionInside(Point point, Size size) => new(
        Math.Clamp(point.X, 0, Math.Max(0, ImageSize.Width - size.Width)),
        Math.Clamp(point.Y, 0, Math.Max(0, ImageSize.Height - size.Height)));

    private void MoveSelection(Vector offset)
    {
        if (Selected is not { } mark) return;
        var moved = Offset(mark, offset);
        if (mark == moved) return;
        moved = ApplyEffect(moved, selected);
        Remember();
        marks[selected] = moved;
        Refresh();
    }

    private void Reorder(int target)
    {
        if (Selected is not { } mark || target < 0 || target >= marks.Count || target == selected) return;
        Remember();
        marks.RemoveAt(selected);
        marks.Insert(target, mark);
        selected = target;
        Refresh();
    }

    private bool DeleteSelection(bool all)
    {
        if (all ? marks.Count == 0 : Selected == null) return false;
        CancelGesture();
        Remember();
        if (all) marks.Clear();
        else marks.RemoveAt(selected);
        selected = -1;
        Refresh();
        return true;
    }

    private bool DuplicateSelection() => Selected is { } mark && AddMovedCopy(mark);

    private bool AddMovedCopy(Mark mark)
    {
        SetMode(Tool.Move);
        var offset = new Vector(mark.Bounds.Right + 12 > ImageSize.Width ? -12 : 12,
            mark.Bounds.Bottom + 12 > ImageSize.Height ? -12 : 12);
        var copy = Offset(mark, offset);
        if (copy.Tool == Tool.Step) copy = copy with { Number = NextStep() };
        selected = marks.Count;
        return AddMark(ApplyEffect(copy, marks.Count));
    }

    private int NextStep() => marks.Where(mark => mark.Tool == Tool.Step).Select(mark => mark.Number).DefaultIfEmpty().Max() + 1;

    private void AddStamp(Tool tool, Point point)
    {
        var style = ActiveStyle;
        if (tool == Tool.Cursor)
        {
            if (CaptureService.ReadNormalCursor() is not { } cursor) return;
            var hotspot = new Vector(cursor.HotspotX, cursor.HotspotY);
            var bounds = CursorBounds(cursor.Image, hotspot, point, style.Size);
            AddMark(new Mark(tool, bounds, style) { Texture = cursor.Image, CursorHotspot = hotspot });
            return;
        }

        var height = Math.Min(style.Size, Math.Min(ImageSize.Width, ImageSize.Height));
        var size = new Size(height, height);
        var origin = point - new Vector(size.Width / 2, size.Height / 2);
        var stamp = new Mark(tool, new Rect(PositionInside(origin, size), size), style)
        {
            Label = tool == Tool.Emoji ? emoji : null,
            Number = tool == Tool.Step ? NextStep() : 0
        };
        AddMark(stamp);
    }

    private static Rect CursorBounds(BitmapSource cursor, Vector hotspot, Point point, int height)
    {
        var scale = height > 0 ? height / (double)cursor.PixelHeight : 1;
        return new Rect(point - hotspot * scale, new Size(cursor.PixelWidth * scale, cursor.PixelHeight * scale));
    }

    private void StartText(Point point, int index = -1)
    {
        CommitText();
        var existing = index >= 0 ? marks[index] : null;
        var style = existing?.Style ?? ActiveStyle;
        var padding = TextPadding(style.Size);
        var size = existing?.Bounds.Size ?? new Size(240, Math.Max(52, style.Size * 2.4));
        size = new Size(Math.Min(size.Width, ImageSize.Width), Math.Min(size.Height, ImageSize.Height));
        var position = PositionInside(point, size);
        var input = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            FontSize = style.Size,
            FontFamily = LabelFont.FontFamily,
            FontWeight = FontWeights.SemiBold,
            Text = existing?.Label ?? "",
            Tag = "Подпись",
            ToolTip = "Enter — применить, Shift+Enter — новая строка, Esc — отменить",
            Padding = new Thickness(padding),
            Width = size.Width,
            Height = size.Height,
            BorderBrush = SelectionInk
        };
        AutomationProperties.SetName(input, existing?.Tool == Tool.Speech || mode == Tool.Speech ? "Текст в облачке" : "Подпись");
        Ui.AttachEditMenu(input);
        textIndex = index;
        textOrigin = point;
        textInput = input;
        Canvas.SetLeft(input, position.X);
        Canvas.SetTop(input, position.Y);
        input.LostKeyboardFocus += (_, _) =>
        {
            if (textInput == input && input.ContextMenu?.IsOpen != true) CommitText();
        };
        textLayer.Children.Add(input);
        input.Focus();
        input.SelectAll();
        Refresh();
    }

    internal void CommitText() => FinishText(true);

    private void FinishText(bool commit)
    {
        if (textInput is not { } input) return;
        var label = input.Text.Trim();
        var index = textIndex;
        textIndex = -1;
        textInput = null;
        textLayer.Children.Remove(input);
        var existing = index >= 0 ? marks[index] : null;
        if (commit && label.Length > 0 && label != existing?.Label)
        {
            var tool = existing?.Tool ?? mode;
            var style = existing?.Style ?? ActiveStyle;
            var mark = new Mark(tool, LayoutText(tool, label, style, textOrigin), style) { Label = label };
            Remember();
            if (index >= 0) marks[index] = mark;
            else marks.Add(mark);
        }
        Refresh();
    }

    private Rect LayoutText(Tool tool, string label, MarkStyle style, Point origin)
    {
        var padding = TextPadding(style.Size);
        var available = Math.Max(1, ImageSize.Width - 2 * padding);
        var font = FormatLabel(label, LabelFont, style.Size, Brushes.Black, Math.Min(500, available));
        var tail = tool == Tool.Speech ? padding : 0;
        var width = Math.Min(ImageSize.Width, Math.Ceiling(font.Width + 2 * padding + 2));
        var height = Math.Min(ImageSize.Height, Math.Ceiling(font.Height + 2 * padding + tail + 2));
        var size = new Size(width, height);
        return new Rect(PositionInside(origin, size), size);
    }

    private void ChooseImage(Point point)
    {
        var dialog = new OpenFileDialog
        {
            CheckFileExists = true,
            Filter = "Изображения|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff;*.ico|Все файлы|*.*"
        };
        openingFile = true;
        try
        {
            var owner = Window.GetWindow(this);
            if ((owner == null ? dialog.ShowDialog() : dialog.ShowDialog(owner)) == true)
                InsertFile(dialog.FileName, point);
        }
        finally { openingFile = false; }
    }

    private bool InsertFile(string path, Point? position)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var bitmap = BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            return InsertImage(bitmap, position);
        }
        catch (Exception error) when (error is IOException or FileFormatException or NotSupportedException or UnauthorizedAccessException or ArgumentException or System.Runtime.InteropServices.COMException)
        {
            Services.Log.Write("Screenshot annotation image", error);
            return false;
        }
    }

    private bool InsertImage(BitmapSource bitmap, Point? position)
    {
        if (bitmap.PixelWidth <= 0 || bitmap.PixelHeight <= 0) return false;
        var scale = Math.Min(1, Math.Min(ImageSize.Width / bitmap.PixelWidth, ImageSize.Height / bitmap.PixelHeight));
        var size = new Size(bitmap.PixelWidth * scale, bitmap.PixelHeight * scale);
        var origin = position ?? (Center(ImageFrame) - new Vector(size.Width / 2, size.Height / 2));
        var texture = bitmap.IsFrozen ? bitmap : (BitmapSource)bitmap.GetAsFrozen();
        SetMode(Tool.Move);
        selected = marks.Count;
        return AddMark(new Mark(Tool.Image, new Rect(PositionInside(origin, size), size), StyleFor(Tool.Image)) { Texture = texture });
    }

    private void OnImageDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetDataPresent(DataFormats.Bitmap)
            ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnImageDrop(object sender, DragEventArgs e)
    {
        var point = Clamp(e.GetPosition(drawing));
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
            e.Effects = files.Any(file => InsertFile(file, point)) ? DragDropEffects.Copy : DragDropEffects.None;
        else if (e.Data.GetData(DataFormats.Bitmap) is BitmapSource image)
            e.Effects = InsertImage(image, point) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }
}
