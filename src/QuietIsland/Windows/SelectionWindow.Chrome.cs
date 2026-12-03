using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using QuietIsland.Controls;
using QuietIsland.Services;
using DesktopPoint = System.Drawing.Point;

namespace QuietIsland.Windows;

public sealed partial class SelectionWindow
{
    private const int LensPixels = 13;
    private const int LensSize = 104;
    private readonly SelectionShade dim = new();
    private readonly Rectangle selectionOutline = new() { Stroke = Brushes.Black, StrokeThickness = 3, IsHitTestVisible = false };
    private readonly Rectangle selection = new() { StrokeThickness = 1, IsHitTestVisible = false };
    private readonly Ellipse[] handles = Enumerable.Range(0, 8).Select(_ => new Ellipse
    {
        Stroke = Brushes.Black, StrokeThickness = 1.25, IsHitTestVisible = false
    }).ToArray();
    private readonly TextBlock hint = Ui.Text("", 12);
    private readonly TextBlock coordinates = CaptureText();
    private readonly TextBlock dimensions = CaptureText();
    private readonly Border instruction = Chrome(8, new Thickness(10, 5, 10, 5));
    private readonly Border toolbar = Chrome(12, new Thickness(4));
    private readonly Border loupe = Chrome(9, new Thickness(5));
    private readonly Border pointerInfo = Chrome(7, new Thickness(7, 4, 7, 4));
    private readonly Border regionInfo = Chrome(7, new Thickness(7, 4, 7, 4));
    private readonly Image zoom = new() { Width = LensSize, Height = LensSize, Stretch = Stretch.Fill };
    private readonly Rectangle zoomOutline = new() { Stroke = Brushes.Black, StrokeThickness = 3 };
    private readonly Rectangle zoomPixel = new() { StrokeThickness = 1 };
    private ContextMenu? captureOptionsMenu;
    private Button? confirm;
    private bool pointerFrameQueued;
    private (Size Viewport, Int32Rect Bounds, bool Selecting, bool Handles, bool Confirm)? lastFrame;
    private (Int32Rect Bounds, Size Viewport)? lastDimensionsFrame;
    private BitmapSource? lensSource;
    private WriteableBitmap? lensBitmap;
    private readonly byte[] lensPixels = new byte[LensPixels * LensPixels * 4];
    private Int32Rect lastLensBounds;
    private (int X, int Y)? lastZoom;

    private static Border Chrome(double radius, Thickness padding)
    {
        var card = new Border
        {
            CornerRadius = new CornerRadius(radius), Padding = padding, BorderThickness = new Thickness(1),
            UseLayoutRounding = true, SnapsToDevicePixels = true
        };
        card.SetResourceReference(Border.BackgroundProperty, "Card");
        card.SetResourceReference(Border.BorderBrushProperty, "Line");
        return card;
    }

    private static TextBlock CaptureText()
    {
        var text = Ui.Text("", 11);
        text.FontFamily = new FontFamily("Consolas, Segoe UI");
        text.TextWrapping = TextWrapping.NoWrap;
        return text;
    }

    private void BuildChrome()
    {
        void Add(UIElement visual, int z)
        {
            overlay.Children.Add(visual);
            Canvas.SetZIndex(visual, z);
        }

        selection.SetResourceReference(Shape.StrokeProperty, "Accent");
        Add(dim, 1);
        Add(selectionOutline, 3);
        Add(selection, 4);
        foreach (var handle in handles)
        {
            handle.SetResourceReference(Shape.FillProperty, "Accent");
            Add(handle, 5);
        }

        hint.TextAlignment = TextAlignment.Center;
        hint.TextWrapping = TextWrapping.Wrap;
        instruction.Child = hint;
        instruction.IsHitTestVisible = false;
        Add(instruction, 10);
        toolbar.Visibility = screenshot ? Visibility.Visible : Visibility.Collapsed;
        if (screenshot) toolbar.Child = BuildToolbar();
        Add(toolbar, 10);
        toolbar.MouseEnter += (_, _) =>
        {
            if (!IsSelecting || start != null) return;
            if (!Usable(accepted) && Usable(lastWindow)) region = lastWindow;
            UpdateFrame();
            UpdatePointerChrome();
        };
        toolbar.MouseDown += (_, e) => e.Handled = true;
        toolbar.MouseUp += (_, e) => e.Handled = true;

        var lens = new Grid { ClipToBounds = true };
        lens.Children.Add(zoom);
        var lensTarget = new Canvas { IsHitTestVisible = false };
        lensTarget.Children.Add(zoomOutline);
        lensTarget.Children.Add(zoomPixel);
        zoomPixel.SetResourceReference(Shape.StrokeProperty, "Accent");
        lens.Children.Add(lensTarget);
        RenderOptions.SetBitmapScalingMode(zoom, BitmapScalingMode.NearestNeighbor);
        var lensInfo = CaptureText();
        lensInfo.Margin = new Thickness(1, 4, 1, 0);
        lensInfo.HorizontalAlignment = HorizontalAlignment.Center;
        lensInfo.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(TextBlock.Text)) { Source = coordinates });
        lensInfo.SetBinding(VisibilityProperty, new System.Windows.Data.Binding(nameof(Visibility)) { Source = coordinates });
        loupe.Child = Ui.Stack(lens, lensInfo);
        pointerInfo.Child = coordinates;
        regionInfo.Child = dimensions;
        foreach (var card in new[] { loupe, pointerInfo, regionInfo })
        {
            card.IsHitTestVisible = false;
            card.Visibility = Visibility.Collapsed;
            Add(card, 9);
        }
    }

    private DockPanel BuildToolbar()
    {
        var bar = new DockPanel { LastChildFill = true };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
        DockPanel.SetDock(actions, Dock.Right);
        bar.Children.Add(actions);
        confirm = Icons.Button("check", "Снять выделенную область (Enter)", ConfirmRegion);
        actions.Children.Add(confirm);
        var settings = Icons.Button("settings", "Параметры захвата", () =>
        {
            if (captureOptionsMenu != null) captureOptionsMenu.IsOpen = true;
        });
        captureOptionsMenu = BuildCaptureOptions(settings);
        settings.ContextMenu = captureOptionsMenu;
        actions.Children.Add(settings);
        if (editor == null) actions.Children.Add(Icons.Button("close", "Отменить снимок (Esc)", Cancel));
        if (editor != null)
        {
            var separator = new Border { Width = 1, Height = 20, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 6, 0) };
            separator.SetResourceReference(Border.BackgroundProperty, "Line");
            actions.Children.Insert(0, separator);
            bar.Children.Add(new ScrollViewer
            {
                Content = editor.Toolbar, Focusable = false,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            });
        }
        return bar;
    }

    private ContextMenu BuildCaptureOptions(Button owner)
    {
        var menu = new ContextMenu { Placement = PlacementMode.Bottom, PlacementTarget = owner };
        void Toggle(string label, Func<bool> enabled, Action change)
        {
            var item = new MenuItem { Header = label, IsCheckable = true, StaysOpenOnClick = true };
            menu.Opened += (_, _) => item.IsChecked = enabled();
            item.Click += (_, _) =>
            {
                change();
                item.IsChecked = enabled();
                UpdatePointerChrome();
            };
            menu.Items.Add(item);
        }
        void Command(string label, string shortcut, Action action)
        {
            var item = new MenuItem { Header = label, InputGestureText = shortcut };
            item.Click += (_, _) =>
            {
                if (!IsSelecting) editor?.SetTool("select");
                action();
            };
            menu.Items.Add(item);
        }

        Toggle("Быстрый захват", () => options.QuickCapture, ToggleQuickCapture);
        if (!options.Transparent)
            Toggle("Лупа", () => options.ShowMagnifier, () => options = options with { ShowMagnifier = !options.ShowMagnifier });
        Toggle("Координаты и размеры", () => options.ShowInfo, () => options = options with { ShowInfo = !options.ShowInfo });
        if (options.PickWindows)
        {
            Toggle("Выбор окон", () => options.PickWindows, () =>
            {
                options = options with { PickWindows = !options.PickWindows };
                lastWindow = default;
                Move(pointer);
                UpdateInstruction();
                PlaceChrome();
            });
        }
        menu.Items.Add(new Separator());
        Command("Весь экран", "Пробел", () => CaptureBounds(screen));
        Command("Активный монитор", "~", () => CaptureBounds(PointerMonitor()));
        return menu;
    }

    private void ToggleQuickCapture()
    {
        options = options with { QuickCapture = !options.QuickCapture };
        if (QuickCapture) accepted = default;
        UpdateInstruction();
        Move(pointer);
        PlaceChrome();
    }

    private void UpdateInstruction()
    {
        hint.Text = color ? "Нажмите на цвет · Esc — отмена" :
            !screenshot ? "Клик — выбрать окно · Потяните — область · Esc — отмена" :
            !IsSelecting ? $"{editor!.ToolHint} · Tab — выбрать область · Esc — отмена" :
            !QuickCapture && Usable(accepted) ? "Enter — снять область · Delete — сбросить · Esc — отмена" :
            options.PickWindows ? "Клик — окно · Потяните — область · Пробел — весь экран · Esc — отмена" :
            "Потяните — область · Пробел — весь экран · Esc — отмена";
        if (confirm == null) return;
        confirm.Visibility = QuickCapture ? Visibility.Collapsed : Visibility.Visible;
        confirm.IsEnabled = IsSelecting && start == null && Usable(accepted);
    }

    private void QueuePointerFrame()
    {
        if (!screenshot || !IsLoaded)
        {
            UpdateFrame();
            UpdatePointerChrome();
            return;
        }
        if (pointerFrameQueued) return;
        pointerFrameQueued = true;
        CompositionTarget.Rendering += RenderPointerFrame;
    }

    private void RenderPointerFrame(object? sender, EventArgs e)
    {
        CancelPointerFrame();
        UpdateFrame();
        UpdatePointerChrome();
    }

    private void CancelPointerFrame()
    {
        if (!pointerFrameQueued) return;
        CompositionTarget.Rendering -= RenderPointerFrame;
        pointerFrameQueued = false;
    }

    private void UpdateFrame()
    {
        var width = overlay.ActualWidth;
        var height = overlay.ActualHeight;
        if (width <= 0 || height <= 0) return;
        var selecting = IsSelecting;
        var selected = !color && selecting && Usable(region);
        var showHandles = selected && !QuickCapture && (start == null ? Usable(accepted) : editingRegion);
        var canConfirm = selecting && start == null && Usable(accepted);
        var viewport = new Size(width, height);
        var bounds = selected ? region : default;
        var frame = (viewport, bounds, selecting, showHandles, canConfirm);
        if (lastFrame == frame) return;
        var rect = ToOverlayRect(bounds);
        if (lastFrame is not { } previous || previous.Viewport != viewport || previous.Bounds != bounds)
        {
            dim.Update(viewport, selected ? rect : Rect.Empty);
            Place(selectionOutline, rect);
            Place(selection, rect);
        }
        lastFrame = frame;
        dim.Visibility = selecting ? Visibility.Visible : Visibility.Collapsed;
        selectionOutline.Visibility = selection.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;

        if (showHandles)
        {
            var centerX = rect.Left + rect.Width / 2;
            var centerY = rect.Top + rect.Height / 2;
            var diameter = Math.Min(7, Math.Min(rect.Width, rect.Height) / 3);
            void PlaceHandle(int index, double x, double y) =>
                Place(handles[index], new Rect(x - diameter / 2, y - diameter / 2, diameter, diameter));

            PlaceHandle(0, rect.Left, rect.Top);
            PlaceHandle(1, centerX, rect.Top);
            PlaceHandle(2, rect.Right, rect.Top);
            PlaceHandle(3, rect.Left, centerY);
            PlaceHandle(4, rect.Right, centerY);
            PlaceHandle(5, rect.Left, rect.Bottom);
            PlaceHandle(6, centerX, rect.Bottom);
            PlaceHandle(7, rect.Right, rect.Bottom);
        }
        foreach (var handle in handles)
            handle.Visibility = showHandles ? Visibility.Visible : Visibility.Collapsed;
        if (confirm != null) confirm.IsEnabled = canConfirm;
        if (editorHost != null)
        {
            editorHost.Width = width;
            editorHost.Height = height;
        }
    }

    private void PlaceChrome()
    {
        if (overlay.ActualWidth <= 0 || overlay.ActualHeight <= 0) return;
        var desktop = Native.GetCursorPos(out var cursor) ? new DesktopPoint(cursor.X, cursor.Y) : screen.Location;
        var monitor = ToOverlayRect(ToImageBounds(MonitorAt(desktop)));
        toolbar.MaxWidth = Math.Max(1, Math.Min(1100, monitor.Width - 24));
        instruction.MaxWidth = Math.Max(1, monitor.Width - 24);
        instruction.Measure(new Size(instruction.MaxWidth, double.PositiveInfinity));
        toolbar.MaxHeight = Math.Max(1, monitor.Height - instruction.DesiredSize.Height - 38);
        toolbar.Measure(new Size(toolbar.MaxWidth, toolbar.MaxHeight));
        Canvas.SetLeft(toolbar, monitor.Left + (monitor.Width - toolbar.DesiredSize.Width) / 2);
        Canvas.SetTop(toolbar, monitor.Top + 12);
        Canvas.SetLeft(instruction, monitor.Left + (monitor.Width - instruction.DesiredSize.Width) / 2);
        Canvas.SetTop(instruction, Math.Max(monitor.Top, monitor.Bottom - instruction.DesiredSize.Height - 14));
    }

    private void UpdatePointerChrome()
    {
        if (overlay.ActualWidth <= 0 || overlay.ActualHeight <= 0) return;
        var active = IsSelecting && (start != null || !toolbar.IsMouseOver);
        var lens = active && (color || (screenshot && options.ShowMagnifier && !options.Transparent));
        var info = active && screenshot && options.ShowInfo;
        loupe.Visibility = lens ? Visibility.Visible : Visibility.Collapsed;
        coordinates.Visibility = color || info ? Visibility.Visible : Visibility.Collapsed;
        pointerInfo.Visibility = info && !lens ? Visibility.Visible : Visibility.Collapsed;
        regionInfo.Visibility = info && Usable(region) ? Visibility.Visible : Visibility.Collapsed;

        if (lens || info)
        {
            var pixel = Pixel(pointer);
            var location = ToDesktop(pixel.X, pixel.Y);
            var monitor = ToOverlayRect(ToImageBounds(MonitorAt(location)));
            if (lens) UpdateLens(pixel);
            if (info) coordinates.Text = $"{location.X}, {location.Y}";
            PlaceNearPointer(lens ? loupe : pointerInfo, monitor);
        }
        if (regionInfo.Visibility != Visibility.Visible) return;
        var frame = (region, overlay.RenderSize);
        if (lastDimensionsFrame == frame) return;
        lastDimensionsFrame = frame;
        var rect = ToOverlayRect(region);
        dimensions.Text = $"{region.Width} × {region.Height}";
        var position = ToDesktop(region.X, region.Y);
        var frameMonitor = ToOverlayRect(ToImageBounds(MonitorAt(position)));
        regionInfo.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = regionInfo.DesiredSize;
        var top = rect.Top - size.Height - 6;
        if (top < frameMonitor.Top) top = rect.Bottom + 6;
        Canvas.SetLeft(regionInfo, Math.Clamp(rect.Left, frameMonitor.Left, Math.Max(frameMonitor.Left, frameMonitor.Right - size.Width)));
        Canvas.SetTop(regionInfo, Math.Clamp(top, frameMonitor.Top, Math.Max(frameMonitor.Top, frameMonitor.Bottom - size.Height)));
    }

    private void UpdateLens((int X, int Y) pixel)
    {
        if (lastZoom == pixel) return;
        var width = Math.Min(LensPixels, image.PixelWidth);
        var height = Math.Min(LensPixels, image.PixelHeight);
        var x = Math.Clamp(pixel.X - width / 2, 0, image.PixelWidth - width);
        var y = Math.Clamp(pixel.Y - height / 2, 0, image.PixelHeight - height);
        var bounds = new Int32Rect(x, y, width, height);
        var stride = width * 4;
        if (lensBitmap == null)
        {
            lensSource = image.Format == PixelFormats.Bgra32 ? image : new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
            zoom.Source = lensBitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgra32, null);
        }
        if (lastLensBounds != bounds)
        {
            if (!lensBitmap.TryLock(new Duration(TimeSpan.Zero))) return;
            try
            {
                lensSource!.CopyPixels(bounds, lensPixels, stride, 0);
                lensBitmap.WritePixels(new Int32Rect(0, 0, width, height), lensPixels, stride, 0);
            }
            finally { lensBitmap.Unlock(); }
            lastLensBounds = bounds;
        }
        lastZoom = pixel;
        var sx = LensSize / (double)width;
        var sy = LensSize / (double)height;
        var marker = new Rect((pixel.X - x) * sx, (pixel.Y - y) * sy, sx, sy);
        Place(zoomOutline, marker);
        Place(zoomPixel, marker);
        if (!color) return;
        var offset = (pixel.Y - y) * stride + (pixel.X - x) * 4;
        coordinates.Text = $"#{lensPixels[offset + 2]:X2}{lensPixels[offset + 1]:X2}{lensPixels[offset]:X2}";
    }

    private void PlaceNearPointer(Border card, Rect monitor)
    {
        card.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = card.DesiredSize;
        var x = pointer.X + 24;
        var y = pointer.Y + 24;
        if (x + size.Width > monitor.Right) x = pointer.X - size.Width - 24;
        if (y + size.Height > monitor.Bottom) y = pointer.Y - size.Height - 24;
        Canvas.SetLeft(card, Math.Clamp(x, monitor.Left, Math.Max(monitor.Left, monitor.Right - size.Width)));
        Canvas.SetTop(card, Math.Clamp(y, monitor.Top, Math.Max(monitor.Top, monitor.Bottom - size.Height)));
    }

    private static void Place(FrameworkElement element, Rect rect)
    {
        Canvas.SetLeft(element, rect.X);
        Canvas.SetTop(element, rect.Y);
        element.Width = rect.Width;
        element.Height = rect.Height;
    }
}
