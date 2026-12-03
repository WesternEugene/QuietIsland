using System.Windows.Media.Imaging;
using QuietIsland.Models;
using QuietIsland.Services;
using QuietIsland.Windows;
using Rectangle = System.Drawing.Rectangle;
using Desktop = System.Windows.Forms.SystemInformation;
using Display = System.Windows.Forms.Screen;

namespace QuietIsland;

internal enum ScreenshotMode
{
    Region, TransparentRegion, Desktop, Monitor, ActiveMonitor, ActiveWindow,
    LastRegion, CustomRegion, SetCustomRegion, Scrolling, Automatic, ImageEditor, ClipboardEditor, Settings, History
}

public partial class MainWindow
{
    private CancellationTokenSource? screenshotSession;
    private ScreenshotMode? runningScreenshotSession;
    private ScreenshotOptions ScreenshotPreferences => c.Settings.Screenshots;
    internal bool IsAutomaticScreenshotRunning => (mirrorOwner ?? this).runningScreenshotSession == ScreenshotMode.Automatic;

    public Task ScreenshotFullAsync() => TakeScreenshotAsync(ScreenshotMode.Monitor, Screen.Bounds);
    private Task ScreenshotDesktopAsync() => TakeScreenshotAsync(ScreenshotMode.Desktop);

    internal async Task TakeScreenshotAsync(ScreenshotMode mode, Rectangle? monitor = null, IntPtr target = default)
    {
        var owner = mirrorOwner ?? this;
        if (owner.runningScreenshotSession == mode && owner.screenshotSession is { } running)
        {
            running.Cancel();
            return;
        }
        if (owner.selectionBusy)
        {
            c.Notify("Завершите текущий снимок. Esc отменяет захват.");
            return;
        }

        try
        {
            switch (mode)
            {
                case ScreenshotMode.Settings:
                    Collapse();
                    new ScreenshotSettingsWindow(c.State).ShowDialog();
                    return;
                case ScreenshotMode.ImageEditor:
                    Collapse();
                    await OpenScreenshotEditorAsync();
                    return;
                case ScreenshotMode.ClipboardEditor:
                    Collapse();
                    if (System.Windows.Clipboard.GetImage() is { } clipboard)
                        await OpenScreenshotEditorAsync(CaptureService.Detach(clipboard));
                    else c.Notify("В буфере обмена нет изображения.");
                    return;
                case ScreenshotMode.History:
                    Collapse();
                    new ScreenshotHistoryWindow(c.Settings.CaptureFolder, OpenScreenshotEditorAsync, c.Error).ShowDialog();
                    return;
                case ScreenshotMode.Automatic:
                    await StartAutomaticScreenshotsAsync();
                    return;
                case ScreenshotMode.Scrolling:
                    await TakeScrollingScreenshotAsync();
                    return;
                case ScreenshotMode.Region:
                case ScreenshotMode.TransparentRegion:
                    var area = await ChooseScreenshotRegionAsync(annotate: mode == ScreenshotMode.Region,
                        transparent: mode == ScreenshotMode.TransparentRegion);
                    if (area != null)
                    {
                        var image = mode == ScreenshotMode.TransparentRegion
                            ? await CaptureBoundsAsync(area.Bounds, delay: 75) : area.Image;
                        if (image != null)
                        {
                            RememberScreenshotRegion(area.Bounds);
                            await CompleteScreenshotAsync(image);
                        }
                    }
                    return;
                case ScreenshotMode.SetCustomRegion:
                    await ConfigureFixedScreenshotRegionAsync();
                    return;
            }

            var desktop = Desktop.VirtualScreen;
            var window = mode == ScreenshotMode.ActiveWindow ? GetScreenshotWindow(target) : IntPtr.Zero;
            var bounds = mode switch
            {
                ScreenshotMode.Desktop => desktop,
                ScreenshotMode.Monitor => monitor ?? Screen.Bounds,
                ScreenshotMode.ActiveMonitor => Display.FromPoint(System.Windows.Forms.Cursor.Position).Bounds,
                ScreenshotMode.ActiveWindow => CaptureWindows.BoundsForWindow(window),
                ScreenshotMode.LastRegion => ScreenshotPreferences.LastRegion?.Bounds ?? Rectangle.Empty,
                ScreenshotMode.CustomRegion => ScreenshotPreferences.FixedRegion?.Bounds ?? Rectangle.Empty,
                _ => Rectangle.Empty
            };
            if (mode == ScreenshotMode.CustomRegion && bounds.IsEmpty)
                bounds = await ConfigureFixedScreenshotRegionAsync();
            if (bounds.IsEmpty)
            {
                if (mode != ScreenshotMode.CustomRegion)
                    c.Notify(mode == ScreenshotMode.LastRegion ? "Сначала сделайте снимок области." : "Окно для снимка недоступно.");
                return;
            }

            var captured = await CaptureBoundsAsync(bounds, window);
            if (captured != null) await CompleteScreenshotAsync(captured);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { c.Error(error); }
    }

    private Task<CaptureResult?> ChooseScreenshotRegionAsync(bool annotate = false, bool transparent = false, bool pickWindows = true)
    {
        var s = ScreenshotPreferences;
        var options = new CaptureSelectionOptions(s.QuickCapture, s.ShowMagnifier, s.ShowInfo,
            Transparent: transparent, IncludeCursor: s.IncludeCursor, PickWindows: pickWindows);
        return SelectRegionAsync(annotate: annotate, options: options, delay: ScreenshotDelay());
    }

    private int ScreenshotDelay() => Math.Max(270, Math.Clamp(ScreenshotPreferences.DelayMilliseconds, 0, 60_000));

    private async Task<Rectangle> ConfigureFixedScreenshotRegionAsync()
    {
        var selected = await ChooseScreenshotRegionAsync(transparent: true, pickWindows: false);
        if (selected == null) return Rectangle.Empty;
        ScreenshotPreferences.FixedRegion = new(selected.Bounds);
        c.State.Touch();
        c.Notify($"Фиксированная область сохранена · {selected.Bounds.Width} × {selected.Bounds.Height}");
        return selected.Bounds;
    }

    private void RememberScreenshotRegion(Rectangle bounds)
    {
        var region = new ScreenshotRegion(bounds);
        if (region == ScreenshotPreferences.LastRegion) return;
        ScreenshotPreferences.LastRegion = region;
        c.State.Touch();
    }

    private IntPtr GetScreenshotWindow(IntPtr target)
    {
        if (Native.IsWindow(target)) return target;
        var foreground = Native.GetForegroundWindow();
        Native.GetWindowThreadProcessId(foreground, out var process);
        return foreground != IntPtr.Zero && process != Environment.ProcessId ? foreground : c.PasteTarget;
    }

    private async Task<BitmapSource?> CaptureBoundsAsync(Rectangle bounds, IntPtr window = default, int? delay = null)
    {
        BitmapSource? image = null;
        await RunScreenshotSessionAsync(ScreenshotMode.Desktop, async token =>
        {
            using var suppression = SuppressForCapture();
            Collapse();
            if (window != IntPtr.Zero && Native.IsWindow(window)) Native.SetForegroundWindow(window);
            await Task.Delay(delay ?? ScreenshotDelay(), token);
            if (window != IntPtr.Zero) bounds = CaptureWindows.BoundsForWindow(window);
            image = CaptureVisibleBounds(bounds);
        });
        return image;
    }

    private BitmapSource CaptureVisibleBounds(Rectangle bounds)
    {
        var visible = Rectangle.Intersect(bounds, Desktop.VirtualScreen);
        if (visible.Width < 2 || visible.Height < 2) throw new InvalidOperationException("Область снимка находится вне подключённых экранов.");
        return CaptureService.Screen(visible, ScreenshotPreferences.IncludeCursor);
    }

    private async Task TakeScrollingScreenshotAsync()
    {
        var chosen = await ChooseScreenshotRegionAsync(transparent: true, pickWindows: false);
        if (chosen == null) return;
        BitmapSource? image = null;
        string? note = null;
        try
        {
            await RunScreenshotSessionAsync(ScreenshotMode.Scrolling, async token =>
            {
                using var suppression = SuppressForCapture();
                await Task.Delay(150, token);
                image = await ScrollingScreenshot.CaptureAsync(chosen.Bounds, token, ScreenshotPreferences.ScrollDelayMilliseconds);
            });
        }
        catch (ScrollingScreenshot.IncompleteCaptureException error)
        {
            image = error.Image;
            note = error.Message;
        }
        if (image != null)
        {
            RememberScreenshotRegion(chosen.Bounds);
            await CompleteScreenshotAsync(image, note);
        }
    }

    private async Task StartAutomaticScreenshotsAsync()
    {
        Collapse();
        var settings = new AutomaticScreenshotWindow();
        if (settings.ShowDialog() != true) return;
        var area = Desktop.VirtualScreen;
        if (settings.UseRegion)
        {
            var selected = await ChooseScreenshotRegionAsync(transparent: true);
            if (selected == null) return;
            area = selected.Bounds;
        }

        var saved = 0;
        c.Notify("Автосъёмка запущена · Esc или «Автосъёмка» — остановка");
        try
        {
            await RunScreenshotSessionAsync(ScreenshotMode.Automatic, async token =>
            {
                // The app remains interactive between frames. Hide overlays only for each shot.
                for (var index = 0; index < settings.Count; index++)
                {
                    if (index > 0) await Task.Delay(settings.Interval, token);
                    BitmapSource image;
                    using (SuppressForCapture())
                    {
                        Collapse();
                        await Task.Delay(index == 0 ? ScreenshotDelay() : 80, token);
                        image = CaptureVisibleBounds(area);
                    }
                    await c.Capture.SaveScreenshotAsync(image, ScreenshotPreferences.Format);
                    if (index == 0 && settings.UseRegion) RememberScreenshotRegion(area);
                    saved++;
                }
            });
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (!IsClosing) c.Notify($"Автосъёмка завершена · снимков сохранено: {saved}");
        }
    }

    private async Task RunScreenshotSessionAsync(ScreenshotMode mode, Func<CancellationToken, Task> work)
    {
        var owner = mirrorOwner ?? this;
        using var cancellation = new CancellationTokenSource();
        using var escape = new CaptureEscape(() => cancellation.Cancel());
        owner.screenshotSession = cancellation;
        owner.runningScreenshotSession = mode;
        owner.selectionBusy = true;
        try { await work(cancellation.Token); }
        finally
        {
            owner.screenshotSession = null;
            owner.runningScreenshotSession = null;
            owner.selectionBusy = false;
        }
    }
}
