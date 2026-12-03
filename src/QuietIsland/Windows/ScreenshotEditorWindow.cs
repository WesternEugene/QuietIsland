using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using QuietIsland.Controls;
using QuietIsland.Services;
using Outline = System.Windows.Shapes.Rectangle;

namespace QuietIsland.Windows;

internal sealed class ScreenshotEditorWindow : Window
{
    private enum CropMode { None, Crop, RemoveRows, RemoveColumns }

    private readonly Action<Exception> reportError;
    private readonly Grid imageSurface = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border toolBar = new();
    private readonly Canvas cropSurface = new() { Background = Brushes.Transparent, Visibility = Visibility.Collapsed, Cursor = Cursors.Arrow };
    private readonly Outline cropFrame = new() { StrokeThickness = 2, StrokeDashArray = [3, 2], IsHitTestVisible = false };
    private readonly ScaleTransform scale = new(1, 1);
    private readonly ScrollViewer viewport;
    private readonly Slider zoom = new() { Width = 130, Minimum = 1, Maximum = 400, Value = 100, ToolTip = "Масштаб (Ctrl+колесо)" };
    private readonly TextBlock status = Ui.Text("", 11, "Muted");
    private readonly Button restore;
    private AnnotationEditor editor = null!;
    private BitmapSource image = null!;
    private BitmapSource? beforeImageEdit;
    private CropMode cropMode;
    private Point? cropStart;
    private Point? panStart;
    private double horizontalStart, verticalStart;

    internal BitmapSource? Result { get; private set; }

    internal ScreenshotEditorWindow(BitmapSource source, Action<Exception> error)
    {
        reportError = error;
        var area = SystemParameters.WorkArea;
        ScreenshotTaskOptions.ConfigureWindow(this, "Quiet Island · Редактор снимков",
            Math.Min(1120, area.Width * .93), Math.Min(820, area.Height * .92), modal: false);
        MinWidth = Math.Min(500, Width);
        MinHeight = Math.Min(360, Height);

        toolBar.SetResourceReference(Border.BackgroundProperty, "Card");
        toolBar.Padding = new Thickness(8, 4, 8, 4);
        cropFrame.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "Accent");
        cropSurface.Children.Add(cropFrame);
        imageSurface.LayoutTransform = scale;
        viewport = new ScrollViewer
        {
            Content = imageSurface, PanningMode = PanningMode.Both,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        viewport.SetResourceReference(Control.BackgroundProperty, "Surface");
        restore = Ui.Button("Вернуть изображение", RestoreImage, tip: "Отменить последнее кадрирование или изменение изображения");
        restore.IsEnabled = false;
        var crop = Ui.Button("Обрезать", () => StartCrop(CropMode.Crop), tip: "Перетащите рамку вокруг нужной части снимка");
        var cut = Ui.Button("Вырезать полосу", () => { });
        AttachMenu(cut,
            ("Удалить горизонтальную полосу", () => StartCrop(CropMode.RemoveRows)),
            ("Удалить вертикальную полосу", () => StartCrop(CropMode.RemoveColumns)));
        var effects = Ui.Button("Эффекты", () => { });
        AttachMenu(effects,
            ("Оттенки серого", () => ApplyImageEdit(source => Filter(source, grayscale: true))),
            ("Инверсия", () => ApplyImageEdit(source => Filter(source, grayscale: false))),
            ("Повернуть вправо", () => ApplyImageEdit(source => Transform(source, new RotateTransform(90)))),
            ("Отразить по горизонтали", () => ApplyImageEdit(source => Transform(source, new ScaleTransform(-1, 1)))));
        var backdrop = Ui.Button("Фон", () => { });
        AttachMenu(backdrop,
            ("Подложка в цвете темы", () => ApplyImageEdit(source => Backdrop(source, Ui.Brush("Card")))),
            ("Белый фон", () => ApplyImageEdit(source => Backdrop(source, Brushes.White))),
            ("Чёрный фон", () => ApplyImageEdit(source => Backdrop(source, Brushes.Black))),
            ("Прозрачные поля", () => ApplyImageEdit(source => Backdrop(source, Brushes.Transparent))));
        var editing = Ui.Row(crop, cut, effects, backdrop, restore);
        editing.Margin = new Thickness(8, 0, 8, 0);

        var apply = Ui.Button("Готово", Accept, true);
        var zoomRow = Ui.Row(Ui.Button("Вписать", Fit), zoom, status);
        zoomRow.VerticalAlignment = VerticalAlignment.Center;
        status.VerticalAlignment = VerticalAlignment.Center;
        status.Margin = new Thickness(8, 0, 0, 0);
        var actions = Ui.Row(Ui.AsyncButton("Копировать", CopyAsync, reportError),
            Ui.AsyncButton("Сохранить как…", SaveAsync, reportError), apply, Ui.Button("Отмена", () => DialogResult = false));
        var footer = Ui.Card(Ui.Stack(zoomRow, actions), 8);

        var layout = new DockPanel();
        DockPanel.SetDock(toolBar, Dock.Top);
        DockPanel.SetDock(editing, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        layout.Children.Add(toolBar);
        layout.Children.Add(editing);
        layout.Children.Add(footer);
        layout.Children.Add(viewport);
        Content = layout;

        zoom.ValueChanged += (_, _) => UpdateZoom();
        viewport.PreviewMouseWheel += (_, e) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.Control) return;
            zoom.Value = Math.Clamp(zoom.Value * (e.Delta > 0 ? 1.12 : 1 / 1.12), zoom.Minimum, zoom.Maximum);
            e.Handled = true;
        };
        viewport.PreviewMouseDown += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Middle) return;
            panStart = e.GetPosition(viewport);
            horizontalStart = viewport.HorizontalOffset;
            verticalStart = viewport.VerticalOffset;
            viewport.CaptureMouse();
            e.Handled = true;
        };
        viewport.PreviewMouseMove += (_, e) =>
        {
            if (panStart is not { } start || e.MiddleButton != MouseButtonState.Pressed) return;
            var delta = e.GetPosition(viewport) - start;
            viewport.ScrollToHorizontalOffset(horizontalStart - delta.X);
            viewport.ScrollToVerticalOffset(verticalStart - delta.Y);
        };
        viewport.PreviewMouseUp += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Middle || panStart == null) return;
            panStart = null;
            viewport.ReleaseMouseCapture();
            e.Handled = true;
        };
        cropSurface.MouseLeftButtonDown += (_, e) =>
        {
            cropStart = e.GetPosition(cropSurface);
            cropSurface.CaptureMouse();
            UpdateCropFrame(cropStart.Value);
        };
        cropSurface.MouseMove += (_, e) => { if (cropStart != null) UpdateCropFrame(e.GetPosition(cropSurface)); };
        cropSurface.MouseLeftButtonUp += (_, e) =>
        {
            if (cropStart is not { } start) return;
            var bounds = CropBounds(start, e.GetPosition(cropSurface));
            var kind = cropMode;
            CancelCrop();
            if (bounds.Width < 2 || bounds.Height < 2) return;
            TryImageOperation(() =>
            {
                var previous = editor.Export();
                var next = kind == CropMode.Crop
                    ? new CroppedBitmap(previous, bounds) : CutStrip(previous, bounds, kind == CropMode.RemoveRows);
                PushImage(previous, next);
            });
        };
        PreviewKeyDown += HandleKeyDown;
        SetImage(source);
        Loaded += (_, _) => Fit();
    }

    private void SetImage(BitmapSource source)
    {
        CancelCrop();
        toolBar.Child = null;
        imageSurface.Children.Clear();
        image = CaptureService.Detach(source);
        editor = new AnnotationEditor(image, captureMode: false);
        editor.ToolChanged += CancelCrop;
        editor.CancelRequested += () => DialogResult = false;
        imageSurface.Children.Add(editor);
        imageSurface.Children.Add(cropSurface);
        toolBar.Child = editor.Toolbar;
        UpdateZoom();
    }

    private void AttachMenu(Button button, params (string Label, Action Action)[] items)
    {
        var menu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var (label, action) in items)
        {
            var item = new MenuItem { Header = label };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        button.ContextMenu = menu;
        button.Click += (_, _) => menu.IsOpen = true;
    }

    private void Fit()
    {
        var horizontal = Math.Max(1, viewport.ViewportWidth - 8) / image.PixelWidth;
        var vertical = Math.Max(1, viewport.ViewportHeight - 8) / image.PixelHeight;
        zoom.Value = Math.Clamp(Math.Min(horizontal, vertical) * 100, zoom.Minimum, 100);
    }

    private void UpdateZoom()
    {
        scale.ScaleX = scale.ScaleY = zoom.Value / 100;
        status.Text = $"{image.PixelWidth} × {image.PixelHeight} px · {zoom.Value:0}%";
    }

    private async void HandleKeyDown(object sender, KeyEventArgs e)
    {
        if (editor.IsOptionsOpen) return;
        if (editor.IsEditingText || e.OriginalSource is System.Windows.Controls.Primitives.TextBoxBase)
        {
            e.Handled = editor.HandleShortcut(e.Key, Keyboard.Modifiers);
            return;
        }
        if (e.Key == Key.Escape)
        {
            if (cropMode != CropMode.None) CancelCrop();
            else if (!editor.HandleShortcut(e.Key, Keyboard.Modifiers) && !editor.CancelGesture()) DialogResult = false;
            e.Handled = true;
            return;
        }
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key is Key.S or Key.C)
        {
            e.Handled = true;
            if (e.Key == Key.C && editor.HandleShortcut(e.Key, Keyboard.Modifiers)) return;
            try { if (e.Key == Key.S) await SaveAsync(); else await CopyAsync(); }
            catch (Exception error) { reportError(error); }
            return;
        }
        if (editor.HandleShortcut(e.Key, Keyboard.Modifiers))
        {
            e.Handled = true;
            return;
        }
        if (Keyboard.Modifiers != ModifierKeys.None) return;
        if (e.Key == Key.Enter && e.OriginalSource is not Button)
        {
            Accept();
            e.Handled = true;
        }
        else if (e.Key is Key.C or Key.U)
        {
            StartCrop(e.Key == Key.C ? CropMode.Crop : CropMode.RemoveRows);
            e.Handled = true;
        }
    }

    private void Accept()
    {
        if (cropStart != null) return;
        TryImageOperation(() => { Result = ExportImage(); DialogResult = true; });
    }

    private BitmapSource ExportImage()
    {
        editor.CommitText();
        return editor.Export();
    }

    private Task CopyAsync() => CaptureService.CopyImageAsync(ExportImage());

    private async Task SaveAsync()
    {
        var dialog = new SaveFileDialog { Filter = CaptureService.SaveFilter, DefaultExt = ".png", AddExtension = true };
        if (dialog.ShowDialog(this) != true) return;
        await CaptureService.WriteScreenshotAsync(ExportImage(), dialog.FileName, CaptureService.FormatForPath(dialog.FileName), overwrite: true);
    }

    private void StartCrop(CropMode mode)
    {
        CancelCrop();
        editor.CancelGesture();
        cropMode = mode;
        cropSurface.Visibility = Visibility.Visible;
        cropFrame.Visibility = Visibility.Collapsed;
    }

    private void CancelCrop()
    {
        cropMode = CropMode.None;
        cropStart = null;
        if (cropSurface.IsMouseCaptured) cropSurface.ReleaseMouseCapture();
        cropSurface.Visibility = Visibility.Collapsed;
    }

    private Int32Rect CropBounds(Point a, Point b)
    {
        var x = Math.Clamp((int)Math.Floor(Math.Min(a.X, b.X)), 0, image.PixelWidth);
        var y = Math.Clamp((int)Math.Floor(Math.Min(a.Y, b.Y)), 0, image.PixelHeight);
        var right = Math.Clamp((int)Math.Ceiling(Math.Max(a.X, b.X)), x, image.PixelWidth);
        var bottom = Math.Clamp((int)Math.Ceiling(Math.Max(a.Y, b.Y)), y, image.PixelHeight);
        return cropMode switch
        {
            CropMode.RemoveRows => new(0, y, image.PixelWidth, bottom - y),
            CropMode.RemoveColumns => new(x, 0, right - x, image.PixelHeight),
            _ => new(x, y, right - x, bottom - y)
        };
    }

    private void UpdateCropFrame(Point cursor)
    {
        if (cropStart is not { } start) return;
        var bounds = CropBounds(start, cursor);
        Canvas.SetLeft(cropFrame, bounds.X);
        Canvas.SetTop(cropFrame, bounds.Y);
        cropFrame.Width = bounds.Width;
        cropFrame.Height = bounds.Height;
        cropFrame.Visibility = Visibility.Visible;
    }

    private void ApplyImageEdit(Func<BitmapSource, BitmapSource> edit) => TryImageOperation(() =>
    {
        var previous = editor.Export();
        PushImage(previous, edit(previous));
    });

    private void PushImage(BitmapSource previous, BitmapSource next)
    {
        beforeImageEdit = previous;
        restore.IsEnabled = true;
        SetImage(next);
        Dispatcher.BeginInvoke(Fit);
    }

    private void RestoreImage()
    {
        if (beforeImageEdit is not { } previous) return;
        beforeImageEdit = null;
        restore.IsEnabled = false;
        SetImage(previous);
        Dispatcher.BeginInvoke(Fit);
    }

    private void TryImageOperation(Action action)
    {
        try { action(); }
        catch (Exception error) { reportError(error); }
    }

    internal static BitmapSource FitBitmap(BitmapSource source, int maxPixels)
    {
        var factor = (double)maxPixels / Math.Max(source.PixelWidth, source.PixelHeight);
        return factor >= 1 ? source : Transform(source, new ScaleTransform(factor, factor));
    }

    private static BitmapSource Transform(BitmapSource bitmap, Transform transform)
    {
        var result = new TransformedBitmap(bitmap, transform);
        result.Freeze();
        return result;
    }

    private static BitmapSource CutStrip(BitmapSource bitmap, Int32Rect cut, bool rows)
    {
        var width = bitmap.PixelWidth;
        var height = bitmap.PixelHeight;
        var newWidth = rows ? width : width - cut.Width;
        var newHeight = rows ? height - cut.Height : height;
        if (newWidth < 2 || newHeight < 2) throw new InvalidOperationException("После вырезания должна остаться часть снимка.");

        return Render(newWidth, newHeight, drawing =>
        {
            void DrawPart(Int32Rect rect, int x, int y)
            {
                if (rect.Width > 0 && rect.Height > 0) drawing.DrawImage(new CroppedBitmap(bitmap, rect), new Rect(x, y, rect.Width, rect.Height));
            }
            if (rows)
            {
                var bottom = cut.Y + cut.Height;
                DrawPart(new Int32Rect(0, 0, width, cut.Y), 0, 0);
                DrawPart(new Int32Rect(0, bottom, width, height - bottom), 0, cut.Y);
            }
            else
            {
                var right = cut.X + cut.Width;
                DrawPart(new Int32Rect(0, 0, cut.X, height), 0, 0);
                DrawPart(new Int32Rect(right, 0, width - right, height), cut.X, 0);
            }
        });
    }

    private static BitmapSource Backdrop(BitmapSource image, Brush brush)
    {
        const int padding = 28;
        var width = checked(image.PixelWidth + padding * 2);
        var height = checked(image.PixelHeight + padding * 2);
        return Render(width, height, drawing =>
        {
            drawing.DrawRectangle(brush, null, new Rect(0, 0, width, height));
            var photo = new Rect(padding, padding, image.PixelWidth, image.PixelHeight);
            drawing.PushClip(new RectangleGeometry(photo, 8, 8));
            drawing.DrawImage(image, photo);
            drawing.Pop();
        });
    }

    private static BitmapSource Render(int width, int height, Action<DrawingContext> paint)
    {
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen()) paint(drawing);
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    private static BitmapSource Filter(BitmapSource source, bool grayscale)
    {
        var bitmap = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        var stride = checked(bitmap.PixelWidth * 4);
        var pixels = new byte[checked(stride * bitmap.PixelHeight)];
        bitmap.CopyPixels(pixels, stride, 0);
        for (var index = 0; index < pixels.Length; index += 4)
        {
            if (grayscale)
                pixels[index] = pixels[index + 1] = pixels[index + 2] =
                    (byte)((29 * pixels[index] + 150 * pixels[index + 1] + 77 * pixels[index + 2]) >> 8);
            else
                for (var channel = 0; channel < 3; channel++) pixels[index + channel] = (byte)(255 - pixels[index + channel]);
        }
        var result = BitmapSource.Create(bitmap.PixelWidth, bitmap.PixelHeight, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        result.Freeze();
        return result;
    }
}
