using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using QuietIsland.Services;
using ScreenRectangle = System.Drawing.Rectangle;

namespace QuietIsland.Windows;

internal sealed record CaptureSelectionOptions(
    bool QuickCapture = true, bool ShowMagnifier = true,
    bool ShowInfo = true, bool Transparent = false, bool IncludeCursor = false, bool PickWindows = true);

public sealed partial class SelectionWindow : Window
{
    private readonly BitmapSource image;
    private readonly ScreenRectangle screen;
    private readonly IReadOnlyList<ScreenRectangle> windows;
    private readonly IReadOnlyList<ScreenRectangle> snapAreas;
    private readonly bool color;
    private readonly bool screenshot;
    private CaptureSelectionOptions options;
    private readonly Canvas overlay = new() { Background = Brushes.Transparent, ClipToBounds = true };
    private readonly AnnotationEditor? editor;
    private readonly Viewbox? editorHost;
    private Point? start;
    private Point pointer;
    private Int32Rect region, pressedWindow, lastWindow, accepted;
    private bool dragged;
    private CaptureEscape? escape;
    private bool cancelQueued;
    private bool IsSelecting => editor?.IsSelecting != false;
    private bool QuickCapture => !screenshot || options.QuickCapture;
    public CaptureResult? Result { get; private set; }

    public SelectionWindow(BitmapSource source, ScreenRectangle bounds, bool pickColor, bool annotate = false,
        IReadOnlyList<ScreenRectangle>? windows = null, IReadOnlyList<ScreenRectangle>? snapAreas = null)
        : this(source, bounds, pickColor, annotate, windows, snapAreas, null)
    {
    }

    internal SelectionWindow(BitmapSource source, ScreenRectangle bounds, bool pickColor, bool annotate,
        IReadOnlyList<ScreenRectangle>? windows, IReadOnlyList<ScreenRectangle>? snapAreas, CaptureSelectionOptions? options)
    {
        image = source;
        screen = bounds;
        color = pickColor;
        screenshot = !pickColor && (annotate || options != null);
        this.options = screenshot ? options ?? new() : new();
        if (windows == null && !pickColor && this.options.PickWindows)
        {
            var targets = CaptureWindows.SnapshotTargets();
            this.windows = targets.Select(x => x.Bounds).ToArray();
            this.snapAreas = targets.Select(x => x.ActivationBounds).ToArray();
        }
        else
        {
            this.windows = windows ?? [];
            this.snapAreas = snapAreas ?? this.windows;
        }
        if (this.snapAreas.Count != this.windows.Count)
            throw new ArgumentException("Each window needs a corresponding activation area.", nameof(snapAreas));

        Title = pickColor ? "Выбрать цвет" : "Quiet Island · Снимок экрана";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        Topmost = true;
        ShowInTaskbar = false;
        Cursor = screenshot ? Cursors.Arrow : Cursors.Cross;
        Left = SystemParameters.VirtualScreenLeft;
        Top = SystemParameters.VirtualScreenTop;
        Width = SystemParameters.VirtualScreenWidth;
        Height = SystemParameters.VirtualScreenHeight;
        if (this.options.Transparent)
        {
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            // A nonzero alpha keeps the uncovered selection interactive in a layered HWND.
            overlay.Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
        }

        var root = new Grid();
        if (!this.options.Transparent && (!annotate || pickColor))
            root.Children.Add(new Image { Source = image, Stretch = Stretch.Fill, IsHitTestVisible = false });
        root.Children.Add(overlay);
        if (annotate && !pickColor && !this.options.Transparent)
        {
            editor = new AnnotationEditor(image);
            editor.ToolChanged += OnToolChanged;
            editor.CancelRequested += Cancel;
            editorHost = new Viewbox { Child = editor, Stretch = Stretch.Fill };
            overlay.Children.Add(editorHost);
        }
        BuildChrome();
        Content = root;
        SourceInitialized += (_, _) => Native.SetWindowPos(new WindowInteropHelper(this).Handle, new IntPtr(-1),
            bounds.Left, bounds.Top, bounds.Width, bounds.Height, 0x0040);
        Loaded += (_, _) =>
        {
            InputManager.Current.PreProcessInput += SelectionInput;
            try { escape = new CaptureEscape(() => Dispatcher.BeginInvoke(Cancel, DispatcherPriority.Input)); }
            catch (System.ComponentModel.Win32Exception e) { Log.Write("Capture Escape", e); }
            Activate();
            Focus();
            Keyboard.Focus(this);
            PlaceChrome();
            Move(Mouse.GetPosition(overlay));
        };
        SizeChanged += (_, _) =>
        {
            UpdateFrame();
            PlaceChrome();
            UpdatePointerChrome();
        };
        PreviewKeyDown += OnKeyDown;
        PreviewKeyUp += (_, e) =>
        {
            if (start != null && screenshot && IsDragModifier(e.Key)) Move(pointer);
        };
        MouseRightButtonDown += (_, e) => { Cancel(); e.Handled = true; };
        PreviewMouseDown += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Middle || editor == null || start != null || toolbar.IsMouseOver) return;
            editor.ToggleCaptureTool();
            e.Handled = true;
        };
        overlay.MouseLeftButtonDown += (_, e) =>
        {
            if (!IsSelecting) return;
            var point = e.GetPosition(overlay);
            if (!QuickCapture && e.ClickCount == 2 && Contains(accepted, point))
            {
                ConfirmRegion();
                e.Handled = true;
                return;
            }
            Keyboard.Focus(this);
            Down(point);
            if (start != null) overlay.CaptureMouse();
        };
        overlay.MouseMove += (_, e) =>
        {
            if ((start != null || !toolbar.IsMouseOver) && IsSelecting) Move(e.GetPosition(overlay));
        };
        overlay.MouseLeftButtonUp += (_, e) => { if (IsSelecting) Up(e.GetPosition(overlay)); };
        overlay.LostMouseCapture += (_, _) => { if (!overlay.IsMouseCaptured) AbortDrag(); };
        Deactivated += (_, _) => { AbortDrag(); editor?.CancelGesture(); };
        Closed += (_, _) =>
        {
            CancelPointerFrame();
            escape?.Dispose();
            InputManager.Current.PreProcessInput -= SelectionInput;
            editor?.CancelGesture();
            start = null;
            if (overlay.IsMouseCaptured) overlay.ReleaseMouseCapture();
        };
        UpdateInstruction();
        UpdateFrame();
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Escape)
        {
            Cancel();
            e.Handled = true;
            return;
        }
        if (editor?.IsOptionsOpen == true || captureOptionsMenu?.IsOpen == true) return;
        if (editor?.IsEditingText == true)
        {
            e.Handled = editor.HandleShortcut(key, Keyboard.Modifiers);
            return;
        }
        e.Handled = e.IsRepeat && key == Key.Space && screenshot || HandleKey(key, Keyboard.Modifiers);
    }

    private bool HandleKey(Key key, ModifierKeys modifiers)
    {
        if (!screenshot) return false;
        if (key == Key.H && modifiers == ModifierKeys.Control)
        {
            toolbar.Visibility = toolbar.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
            PlaceChrome();
            return true;
        }
        if (!IsSelecting)
        {
            if ((key is Key.Tab or Key.Space) && modifiers == ModifierKeys.None)
            {
                editor?.SetTool("select");
                return true;
            }
            return editor?.HandleShortcut(key, modifiers) == true;
        }
        if (start != null && IsDragModifier(key)) Move(pointer);
        if (ArrowInput(key, modifiers)) return true;
        if (modifiers == ModifierKeys.None && key == Key.Delete)
        {
            accepted = region = lastWindow = default;
            AbortDrag();
            UpdateInstruction();
            UpdateFrame();
            PlaceChrome();
            UpdatePointerChrome();
            return true;
        }
        if (start == null && !toolbar.IsKeyboardFocusWithin)
        {
            if (key == Key.Enter && modifiers == ModifierKeys.None && !QuickCapture)
            {
                ConfirmRegion();
                return true;
            }
            if (key == Key.Space && modifiers == ModifierKeys.None)
            {
                CaptureBounds(screen);
                return true;
            }
            if (key == Key.OemTilde && (modifiers & ~ModifierKeys.Shift) == ModifierKeys.None)
            {
                CaptureBounds(PointerMonitor());
                return true;
            }
            if (modifiers == ModifierKeys.None && key is >= Key.D0 and <= Key.D9)
            {
                var number = key == Key.D0 ? 10 : (int)(key - Key.D0);
                var monitors = System.Windows.Forms.Screen.AllScreens;
                if (number <= monitors.Length) CaptureBounds(monitors[number - 1].Bounds);
                return true;
            }
            if (key == Key.Q && modifiers == ModifierKeys.None)
            {
                ToggleQuickCapture();
                return true;
            }
        }
        return start == null && editor?.HandleShortcut(key, modifiers) == true;
    }

    private static bool IsDragModifier(Key key) => key is Key.LeftShift or Key.RightShift or Key.LeftCtrl or Key.RightCtrl;

    private void SelectionInput(object sender, PreProcessInputEventArgs e)
    {
        // A popup can own input in a separate HWND while the selector is still active.
        if (IsVisible && e.StagingItem.Input is KeyEventArgs { Key: Key.Escape } key && key.RoutedEvent == Keyboard.PreviewKeyDownEvent)
        {
            key.Handled = true;
            e.Cancel();
            Dispatcher.BeginInvoke(Cancel, DispatcherPriority.Input);
        }
    }

    private void Down(Point point)
    {
        if (!IsSelecting) return;
        pointer = point;
        if (color)
        {
            var (x, y) = Pixel(point);
            region = new Int32Rect(x, y, 1, 1);
            Complete();
            return;
        }
        start = point;
        pressedWindow = WindowAt(point);
        dragged = false;
        BeginRegionGesture(point);
    }

    private void Move(Point point)
    {
        pointer = point;
        if (!IsSelecting) return;
        if (!color)
        {
            if (start is { } a) Drag(a, point, Keyboard.Modifiers);
            else
            {
                region = Usable(accepted) ? accepted : WindowAt(point);
                if (!Usable(accepted) && Usable(region)) lastWindow = region;
            }
        }
        QueuePointerFrame();
    }

    private void Up(Point point)
    {
        if (start is not { } a || color || !IsSelecting) return;
        pointer = point;
        Drag(a, point, Keyboard.Modifiers);
        var candidate = dragged ? region : editingRegion ? accepted : pressedWindow;
        start = null;
        if (overlay.IsMouseCaptured) overlay.ReleaseMouseCapture();
        if (Usable(candidate)) accepted = candidate;
        region = accepted;
        if (!QuickCapture)
        {
            UpdateInstruction();
            PlaceChrome();
        }
        UpdateFrame();
        UpdatePointerChrome();
        if (QuickCapture && Usable(candidate)) Complete();
    }

    private void AbortDrag()
    {
        if (start == null) return;
        start = null;
        if (overlay.IsMouseCaptured) overlay.ReleaseMouseCapture();
        region = accepted;
        UpdateFrame();
        UpdatePointerChrome();
    }

    private void OnToolChanged()
    {
        AbortDrag();
        if (IsSelecting)
        {
            if (toolbar.IsMouseOver) region = Usable(accepted) ? accepted : lastWindow;
            else Move(Mouse.GetPosition(overlay));
        }
        else region = default;
        UpdateInstruction();
        UpdateFrame();
        PlaceChrome();
        UpdatePointerChrome();
    }

    private void CaptureBounds(ScreenRectangle bounds)
    {
        if (start != null || !IsSelecting) return;
        region = ToImageBounds(ScreenRectangle.Intersect(bounds, screen));
        Complete();
    }

    private void ConfirmRegion()
    {
        if (!IsSelecting || start != null || !Usable(accepted)) return;
        region = accepted;
        Complete();
    }

    private CaptureResult CreateResult()
    {
        BitmapSource cropped = editor?.ExportRegion(region) ?? new CroppedBitmap(image, region);
        cropped.Freeze();
        var position = ToDesktop(region.X, region.Y);
        return new(cropped, new ScreenRectangle(position.X, position.Y, cropped.PixelWidth, cropped.PixelHeight));
    }

    private void Complete()
    {
        var minimum = color ? 1 : 2;
        if (region.Width < minimum || region.Height < minimum || start != null || !IsSelecting || editor?.HasActiveGesture == true) return;
        Result = CreateResult();
        DialogResult = true;
    }

    internal void CancelSelection() => Cancel();

    private void Cancel()
    {
        if (cancelQueued || !IsVisible) return;
        editor?.CancelGesture();
        Result = null;
        var dialogs = OwnedWindows.Cast<Window>().Where(x => x.IsVisible).ToArray();
        if (dialogs.Length > 0)
        {
            // Unwind the inner ShowDialog before closing its modal owner.
            cancelQueued = true;
            foreach (var dialog in dialogs) dialog.Close();
            Dispatcher.BeginInvoke(() => { cancelQueued = false; Cancel(); }, DispatcherPriority.Background);
            return;
        }
        DialogResult = false;
    }
}
