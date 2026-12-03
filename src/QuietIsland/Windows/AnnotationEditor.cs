using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace QuietIsland.Windows;

internal sealed partial class AnnotationEditor : ContentControl
{
    private enum Tool
    {
        Capture, Move, Rectangle, Ellipse, Line, Arrow, Pen, Text, Speech, Step, Image, Clone, Emoji,
        Cursor, Highlight, SmartErase, Soften, Pixelate, Redact, Magnify, Spotlight
    }

    private readonly record struct MarkStyle(Color Color, int Size, bool Filled = false);
    private sealed record Mark(Tool Tool, Rect Bounds, MarkStyle Style)
    {
        internal bool ReverseX { get; init; }
        internal bool ReverseY { get; init; }
        internal string? Label { get; init; }
        internal int Number { get; init; }
        internal Stroke? Stroke { get; init; }
        internal BitmapSource? Texture { get; init; }
        internal Point? Sample { get; init; }
        internal Vector CursorHotspot { get; init; }
    }

    private sealed record State(BitmapSource Source, Mark[] Marks);
    private sealed class DrawingLayer(Action<DrawingContext> render) : FrameworkElement
    {
        protected override void OnRender(DrawingContext dc) => render(dc);
    }

    private const int HistoryLimit = 64;
    private const long HistoryBitmapLimit = 160L * 1024 * 1024;
    private BitmapSource source;
    private readonly bool captureMode;
    private readonly Grid drawing;
    private readonly DrawingLayer artwork;
    private readonly DrawingLayer interaction;
    private readonly Canvas textLayer = new();
    private readonly InkCanvas ink = new() { Background = Brushes.Transparent, UseCustomCursor = true };
    private readonly List<Mark> marks = [];
    private readonly List<State> undo = [];
    private readonly List<State> redo = [];
    private readonly Dictionary<Tool, MarkStyle> styles = new();
    private Tool mode;
    private Tool lastAnnotationTool = Tool.Move;
    private Point? start, end, cloneSample;
    private Point moveOrigin;
    private Mark? movingMark;
    private int selected = -1;
    private int resizeCorner = -1;
    private bool moving, discardInk, openingFile;
    private TextBox? textInput;
    private Mark? copiedMark;
    private string? clipboardTag;
    private string emoji = "🙂";

    internal UIElement Toolbar { get; }
    internal bool IsSelecting => captureMode && mode == Tool.Capture;
    internal bool IsEditingText => textInput != null;
    internal bool HasActiveGesture => start != null || moving || textInput != null || ink.IsMouseCaptureWithin || ink.IsStylusCaptureWithin;
    internal bool IsOptionsOpen => optionsMenu?.IsOpen == true || openingFile;
    internal string ToolHint => IsSelecting
        ? "Клик по окну или выделение области"
        : mode == Tool.Clone && cloneSample == null
            ? "Щёлкните по точке, откуда нужно взять фрагмент"
            : Description(mode).Hint;
    internal event Action? ToolChanged;
    internal event Action? CancelRequested;

    private Size ImageSize => new(source.PixelWidth, source.PixelHeight);
    private Rect ImageFrame => new(ImageSize);
    private Mark? Selected => selected >= 0 && selected < marks.Count ? marks[selected] : null;
    private MarkStyle ActiveStyle => StyleFor(mode);

    internal AnnotationEditor(BitmapSource image, bool captureMode = true)
    {
        source = image;
        this.captureMode = captureMode;
        Width = image.PixelWidth;
        Height = image.PixelHeight;
        ClipToBounds = true;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;

        drawing = new Grid { ClipToBounds = true, Background = Brushes.Transparent, Focusable = true };
        artwork = new DrawingLayer(dc => RenderArtwork(dc, ImageFrame, marks.Count, preview: true)) { IsHitTestVisible = false };
        interaction = new DrawingLayer(RenderInteraction) { IsHitTestVisible = false };
        drawing.Children.Add(artwork);
        drawing.Children.Add(ink);
        drawing.Children.Add(interaction);
        drawing.Children.Add(textLayer);
        Content = drawing;

        ink.StrokeCollected += (_, e) =>
        {
            // The input canvas holds only the current stroke. The shared layer owns its place in the z-order.
            ink.Strokes.Remove(e.Stroke);
            if (!discardInk)
                AddMark(new Mark(Tool.Pen, e.Stroke.GetBounds(), ActiveStyle) { Stroke = e.Stroke });
        };
        Toolbar = BuildToolbar();
        PreviewKeyDown += OnEditorKeyDown;
        Toolbar.PreviewKeyDown += OnEditorKeyDown;
        drawing.PreviewMouseLeftButtonDown += Down;
        drawing.PreviewMouseMove += Move;
        drawing.PreviewMouseLeftButtonUp += Up;
        drawing.PreviewMouseRightButtonUp += (_, e) =>
        {
            if (IsSelecting || captureMode || textInput?.IsMouseOver == true) return;
            if (!CancelGesture())
            {
                if (mode == Tool.Move) SelectMark(Clamp(e.GetPosition(drawing)));
                if (HasStyleOptions(mode)) OpenOptions(drawing);
                else OpenEditingMenu(drawing);
            }
            e.Handled = true;
        };
        drawing.LostMouseCapture += (_, _) =>
        {
            if (!drawing.IsMouseCaptured && (start != null || moving)) CancelGesture();
        };
        drawing.AllowDrop = !captureMode;
        drawing.DragOver += OnImageDragOver;
        drawing.Drop += OnImageDrop;
        Unloaded += (_, _) => CancelGesture();
        SetMode(captureMode ? Tool.Capture : Tool.Move);
    }

    internal void SetTool(string tool)
    {
        // The earlier editor used "blur" for its only privacy tool.
        var id = tool switch { "rectangle" => "box", "redact" => "blur", _ => tool };
        var match = ToolDescriptions.FirstOrDefault(entry => entry.Id == id);
        if (match != null) SetMode(match.Tool);
    }

    internal void ToggleCaptureTool()
    {
        if (captureMode) SetMode(IsSelecting ? lastAnnotationTool : Tool.Capture);
    }

    private void SetMode(Tool tool)
    {
        CommitText();
        CancelGesture();
        mode = tool == Tool.Capture && !captureMode ? Tool.Move : tool;
        if (mode != Tool.Capture) lastAnnotationTool = mode;
        if (mode != Tool.Clone) cloneSample = null;
        if (mode != Tool.Move) selected = -1;
        IsHitTestVisible = !IsSelecting;
        ink.EditingMode = mode == Tool.Pen ? InkCanvasEditingMode.Ink : InkCanvasEditingMode.None;
        ink.IsHitTestVisible = mode == Tool.Pen;
        drawing.Cursor = mode is Tool.Text or Tool.Speech ? Cursors.IBeam : Cursors.Arrow;
        Refresh();
        ToolChanged?.Invoke();
    }

    private void OnEditorKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space && e.OriginalSource is ButtonBase) return;
        if (HandleShortcut(e.Key, Keyboard.Modifiers)) e.Handled = true;
    }

    internal bool HandleShortcut(Key key, ModifierKeys modifiers)
    {
        if (textInput != null)
        {
            if (key == Key.Escape) return CancelGesture();
            if (key == Key.Enter && modifiers == ModifierKeys.None)
            {
                FinishText(true);
                drawing.Focus();
                return true;
            }
            return false;
        }
        if (IsOptionsOpen || Keyboard.FocusedElement is TextBoxBase) return false;
        if (key == Key.Escape)
        {
            if (CancelGesture()) return true;
            if (selected < 0 && cloneSample == null) return false;
            selected = -1;
            cloneSample = null;
            Refresh();
            ToolChanged?.Invoke();
            return true;
        }

        if (modifiers == ModifierKeys.Control)
        {
            switch (key)
            {
                case Key.Z: Undo(); return true;
                case Key.Y: Redo(); return true;
                case Key.V: return Paste();
                case Key.D: return DuplicateSelection();
                case Key.C: return CopySelection();
                case Key.X:
                    if (!CopySelection()) return false;
                    DeleteSelection(false);
                    return true;
            }
        }
        if (modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            if (key == Key.Z) { Redo(); return true; }
            if (key == Key.F && !captureMode) { Flatten(); return true; }
        }

        if (modifiers is ModifierKeys.None or ModifierKeys.Shift)
        {
            if (key == Key.Delete) return DeleteSelection(modifiers == ModifierKeys.Shift);
            if (Selected != null)
            {
                var delta = key switch
                {
                    Key.Left => new Vector(-1, 0), Key.Right => new Vector(1, 0),
                    Key.Up => new Vector(0, -1), Key.Down => new Vector(0, 1),
                    _ => default
                };
                if (delta.LengthSquared > 0)
                {
                    MoveSelection(delta * (modifiers == ModifierKeys.Shift ? 10 : 1));
                    return true;
                }
                if (modifiers == ModifierKeys.None)
                {
                    switch (key)
                    {
                        case Key.Home: Reorder(marks.Count - 1); return true;
                        case Key.PageUp: Reorder(selected + 1); return true;
                        case Key.PageDown: Reorder(selected - 1); return true;
                        case Key.End: Reorder(0); return true;
                    }
                }
            }
        }
        if (modifiers != ModifierKeys.None) return false;
        if (key == Key.Space && captureMode) { SetMode(Tool.Capture); return true; }
        var tool = ToolDescriptions.FirstOrDefault(entry => entry.Shortcut == key && key != Key.None);
        if (tool == null) return false;
        SetMode(tool.Tool);
        return true;
    }

    private void Down(object sender, MouseButtonEventArgs e)
    {
        if (mode is Tool.Capture or Tool.Pen || textInput?.IsMouseOver == true) return;
        e.Handled = true;
        CommitText();
        drawing.Focus();
        var point = Clamp(e.GetPosition(drawing));
        switch (mode)
        {
            case Tool.Move:
                SelectOrMove(point, e.ClickCount);
                break;
            case Tool.Text:
            case Tool.Speech:
                StartText(point);
                break;
            case Tool.Image:
                ChooseImage(point);
                break;
            case Tool.Step:
                AddStamp(Tool.Step, point);
                break;
            case Tool.Emoji:
                AddStamp(Tool.Emoji, point);
                break;
            case Tool.Cursor:
                AddStamp(Tool.Cursor, point);
                break;
            case Tool.Clone when cloneSample == null || Keyboard.Modifiers.HasFlag(ModifierKeys.Alt):
                cloneSample = point;
                Refresh();
                ToolChanged?.Invoke();
                break;
            default:
                BeginShape(point);
                if (!drawing.CaptureMouse()) CancelGesture();
                break;
        }
    }

    private void BeginShape(Point point)
    {
        CancelGesture();
        start = end = Clamp(point);
        Refresh();
    }

    private void Move(object sender, MouseEventArgs e)
    {
        if (start == null && !moving) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            CancelGesture();
            return;
        }
        e.Handled = true;
        if (moving)
        {
            UpdateMove(Clamp(e.GetPosition(drawing)));
            artwork.InvalidateVisual();
        }
        else end = ShapeEnd(start!.Value, e.GetPosition(drawing));
        interaction.InvalidateVisual();
    }

    private void Up(object sender, MouseButtonEventArgs e)
    {
        if (start == null && !moving) return;
        e.Handled = true;
        var point = e.GetPosition(drawing);
        if (moving) FinishMove(Clamp(point));
        else FinishShape(point);
    }

    private void FinishShape(Point point)
    {
        if (start is not { } a || moving) return;
        var b = ShapeEnd(a, point);
        start = end = null;
        if (drawing.IsMouseCaptured) drawing.ReleaseMouseCapture();
        var bounds = new Rect(a, b);
        if (mode is Tool.Arrow or Tool.Line ? (b - a).Length >= 3 : bounds.Width >= 2 && bounds.Height >= 2)
        {
            var mark = new Mark(mode, bounds, ActiveStyle) { ReverseX = a.X > b.X, ReverseY = a.Y > b.Y, Sample = cloneSample };
            AddMark(ApplyEffect(mark, marks.Count));
        }
        else Refresh();
    }

    private Point ShapeEnd(Point a, Point b)
    {
        if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) return Clamp(b);
        return mode switch
        {
            Tool.Line or Tool.Arrow => AnnotationGeometry.SnapAngle(a, Clamp(b), ImageSize),
            Tool.Rectangle or Tool.Ellipse => AnnotationGeometry.ConstrainSquare(a, Clamp(b), ImageSize),
            _ => Clamp(b)
        };
    }

    private Point Clamp(Point point) => AnnotationGeometry.Clamp(point, ImageSize);

    private bool AddMark(Mark mark)
    {
        Remember();
        marks.Add(mark);
        Refresh();
        return true;
    }

    private void Remember()
    {
        undo.Add(new State(source, [.. marks]));
        redo.Clear();
        TrimUndo();
    }

    private void TrimUndo()
    {
        // Count each bitmap once when a source or annotation is shared between snapshots.
        var bitmaps = new HashSet<BitmapSource> { source };
        foreach (var mark in marks)
            if (mark.Texture != null) bitmaps.Add(mark.Texture);

        long bytes = 0;
        var remove = Math.Max(0, undo.Count - HistoryLimit);
        for (var index = undo.Count - 1; index >= remove; index--)
        {
            void Count(BitmapSource? image)
            {
                if (image != null && bitmaps.Add(image)) bytes += (long)image.PixelWidth * image.PixelHeight * 4;
            }

            Count(undo[index].Source);
            foreach (var mark in undo[index].Marks) Count(mark.Texture);
            if (bytes <= HistoryBitmapLimit) continue;
            remove = index + 1;
            break;
        }
        if (remove > 0) undo.RemoveRange(0, remove);
    }

    internal void Undo()
    {
        if (CancelGesture()) return;
        Restore(undo, redo);
    }

    internal void Redo()
    {
        if (CancelGesture()) return;
        Restore(redo, undo);
    }

    private void Restore(List<State> from, List<State> to)
    {
        if (from.Count == 0) return;
        var previous = from[^1];
        from.RemoveAt(from.Count - 1);
        to.Add(new State(source, [.. marks]));
        source = previous.Source;
        marks.Clear();
        marks.AddRange(previous.Marks);
        selected = -1;
        Refresh();
    }

    internal bool CancelGesture()
    {
        var hadGesture = HasActiveGesture;
        start = end = null;
        moving = false;
        movingMark = null;
        resizeCorner = -1;
        if (drawing.IsMouseCaptured) drawing.ReleaseMouseCapture();
        if (textInput != null) FinishText(false);
        if (ink.IsMouseCaptureWithin || ink.IsStylusCaptureWithin)
        {
            discardInk = true;
            ink.EditingMode = InkCanvasEditingMode.None;
            ink.ReleaseMouseCapture();
            ink.ReleaseStylusCapture();
            ink.EditingMode = mode == Tool.Pen ? InkCanvasEditingMode.Ink : InkCanvasEditingMode.None;
            discardInk = false;
        }

        if (hadGesture) Refresh();
        return hadGesture;
    }

    private void Refresh()
    {
        artwork.InvalidateVisual();
        interaction.InvalidateVisual();
        RefreshToolbar();
    }

    private bool CopySelection()
    {
        if (Selected is not { } mark) return false;
        try
        {
            var tag = Guid.NewGuid().ToString();
            var data = new DataObject("QuietIsland.Annotation", tag);
            data.SetImage(RenderClipboardMark(mark));
            Clipboard.SetDataObject(data, true);
            clipboardTag = tag;
            copiedMark = mark;
            return true;
        }
        catch (ExternalException error) { Services.Log.Write("Screenshot annotation clipboard", error); }
        return false;
    }

    private bool Paste()
    {
        try
        {
            if (copiedMark is { } mark && Clipboard.GetData("QuietIsland.Annotation") as string == clipboardTag)
                return AddMovedCopy(mark);
            if (Clipboard.GetImage() is { } bitmap)
                return InsertImage(bitmap, null);
            if (Clipboard.ContainsFileDropList())
                return Clipboard.GetFileDropList().Cast<string>().Any(path => InsertFile(path, null));
        }
        catch (ExternalException error) { Services.Log.Write("Screenshot annotation clipboard", error); }
        return false;
    }

    private void Flatten()
    {
        CommitText();
        if (marks.Count == 0) return;
        var flattened = Export();
        Remember();
        source = flattened;
        marks.Clear();
        selected = -1;
        Refresh();
    }
}
