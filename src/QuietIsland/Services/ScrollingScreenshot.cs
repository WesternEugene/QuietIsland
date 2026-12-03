using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace QuietIsland.Services;

internal static partial class ScrollingScreenshot
{
    private const int MaximumImagePixels = 24_000_000;
    private const int MaximumImageHeight = 32_768;
    private const string WindowChanged = "Область прокрутки стала недоступна.";

    internal sealed class IncompleteCaptureException(BitmapSource image, string message) : InvalidOperationException(message)
    {
        internal BitmapSource Image { get; } = image;
    }

    internal static async Task<BitmapSource> CaptureAsync(Rectangle bounds, CancellationToken token,
        int waitMilliseconds = 350, int maxFrames = 50, IProgress<int>? progress = null)
    {
        token.ThrowIfCancellationRequested();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxFrames);
        bounds = Rectangle.Intersect(bounds, System.Windows.Forms.SystemInformation.VirtualScreen);
        if (bounds.Width < 2 || bounds.Height <= MinimumOverlap)
            throw new InvalidOperationException("Выберите более высокую область для снимка с прокруткой.");
        if ((long)bounds.Width * bounds.Height > MaximumImagePixels || bounds.Height > MaximumImageHeight)
            throw new InvalidOperationException("Выбранная область слишком велика для снимка с прокруткой.");

        var anchor = new Native.POINT { X = bounds.Left + bounds.Width / 2, Y = bounds.Top + bounds.Height / 2 };
        var target = RootWindowAt(anchor);
        if (CaptureWindows.BoundsForWindow(target).IsEmpty)
            throw new InvalidOperationException("Выберите область внутри окна с прокруткой.");

        // Request activation on the caller's UI thread while it still owns the selection gesture.
        if (Native.GetForegroundWindow() != target) Native.SetForegroundWindow(target);
        if (!Native.GetCursorPos(out var original) || !SetCursorPos(anchor.X, anchor.Y))
            throw new InvalidOperationException("Не удалось установить курсор в области прокрутки.");
        try
        {
            await Task.Delay(150, token).ConfigureAwait(false);
            var windowBounds = CaptureWindows.BoundsForWindow(target);
            if (windowBounds.IsEmpty)
                throw new InvalidOperationException(WindowChanged);
            if (InterruptionReason(target, anchor, windowBounds) is { } reason)
                throw new InvalidOperationException(reason);
            return await CaptureFramesAsync(bounds, target, anchor, windowBounds, token,
                Math.Clamp(waitMilliseconds, 80, 5_000), maxFrames, progress).ConfigureAwait(false);
        }
        finally
        {
            if (CursorIsAt(anchor)) SetCursorPos(original.X, original.Y);
        }
    }

    private static async Task<BitmapSource> CaptureFramesAsync(Rectangle bounds, nint target, Native.POINT anchor,
        Rectangle windowBounds, CancellationToken token, int waitMilliseconds, int maxFrames, IProgress<int>? progress)
    {
        token.ThrowIfCancellationRequested();
        var width = bounds.Width;
        var height = bounds.Height;
        var stride = width * sizeof(int);
        var previous = new int[width * height];
        var current = new int[previous.Length];
        CaptureService.Screen(bounds).CopyPixels(previous, stride, 0);

        var slices = new List<int[]>();
        var rowsWritten = 0;
        var previousStart = 0;
        var unchanged = 0;
        var accepted = 1;
        string? incomplete = "Достигнут предел количества кадров.";
        progress?.Report(accepted);
        for (var frame = 1; frame < maxFrames; frame++)
        {
            token.ThrowIfCancellationRequested();
            if (InterruptionReason(target, anchor, windowBounds) is { } reason)
            {
                incomplete = reason;
                break;
            }
            if (ScrollModifiersHeld())
            {
                incomplete = "Съёмка остановлена из-за нажатой клавиши-модификатора.";
                break;
            }
            if (!ScrollDown(target, anchor))
            {
                incomplete = "Не удалось прокрутить окно.";
                break;
            }

            var match = new FrameMatch(MatchKind.NoMatch);
            string? frameError = null;
            // While a page is moving or loading, another sample can settle without sending more input.
            for (var attempt = 0; attempt < 2; attempt++)
            {
                await Task.Delay(waitMilliseconds, token).ConfigureAwait(false);
                frameError = InterruptionReason(target, anchor, windowBounds);
                if (frameError != null) break;

                try { CaptureService.Screen(bounds).CopyPixels(current, stride, 0); }
                catch (ExternalException) { frameError = "Не удалось снять очередной кадр."; break; }
                match = MatchFrames(previous, current, width, height, previousStart, token);
                if (match.Kind != MatchKind.NoMatch) break;
            }
            if (frameError != null || match.Kind == MatchKind.NoMatch)
            {
                incomplete = frameError ?? "Не удалось совместить кадры прокрутки.";
                break;
            }
            if (match.Kind == MatchKind.Unchanged)
            {
                if (++unchanged < 2) continue;
                incomplete = accepted == 1 ? "Не удалось прокрутить выбранную область." : null;
                break;
            }

            var rows = match.PreviousEnd - previousStart;
            var nextHeight = rowsWritten + rows + height - match.CurrentStart;
            if ((long)nextHeight * width > MaximumImagePixels || nextHeight > MaximumImageHeight)
            {
                incomplete = "Достигнут предел размера снимка.";
                break;
            }
            if (rows > 0) slices.Add(previous.AsSpan(previousStart * width, rows * width).ToArray());
            rowsWritten += rows;
            previousStart = match.CurrentStart;
            (previous, current) = (current, previous);
            unchanged = 0;
            accepted++;
            progress?.Report(accepted);
        }

        token.ThrowIfCancellationRequested();
        var finalHeight = rowsWritten + height - previousStart;
        var pixels = previous;
        if (accepted > 1)
        {
            pixels = new int[width * finalHeight];
            var offset = 0;
            foreach (var slice in slices)
            {
                token.ThrowIfCancellationRequested();
                slice.CopyTo(pixels, offset);
                offset += slice.Length;
            }
            previous.AsSpan(previousStart * width).CopyTo(pixels.AsSpan(offset));
        }

        var image = BitmapSource.Create(width, finalHeight, 96, 96, PixelFormats.Bgr32, null, pixels, stride);
        image.Freeze();
        token.ThrowIfCancellationRequested();
        return incomplete == null ? image : throw new IncompleteCaptureException(image, incomplete);
    }

    private static string? InterruptionReason(nint target, Native.POINT anchor, Rectangle originalWindowBounds)
    {
        if (!CursorIsAt(anchor)) return "Съёмка остановлена из-за движения курсора.";
        if (RootWindowAt(anchor) != target) return "Область прокрутки перекрыта другим окном.";
        return CaptureWindows.BoundsForWindow(target) != originalWindowBounds ? WindowChanged : null;
    }

    private static bool CursorIsAt(Native.POINT point) =>
        Native.GetCursorPos(out var cursor) && cursor.X == point.X && cursor.Y == point.Y;

    private static bool ScrollModifiersHeld() => Native.GetAsyncKeyState(0x10) < 0 // Shift
        || Native.GetAsyncKeyState(0x11) < 0 // Ctrl
        || Native.GetAsyncKeyState(0x12) < 0 // Alt
        || Native.GetAsyncKeyState(0x5B) < 0 || Native.GetAsyncKeyState(0x5C) < 0; // Win

    private static nint RootWindowAt(Native.POINT point) => GetAncestor(WindowFromPoint(point), 2 /* GA_ROOT */);

    private static bool ScrollDown(nint target, Native.POINT anchor)
    {
        var hovered = WindowFromPoint(anchor);
        if (GetAncestor(hovered, 2 /* GA_ROOT */) != target) return false;
        if (Native.GetForegroundWindow() != target)
        {
            // A capture selected from the overlay can start before Windows restores focus.
            // In that case address the selected control directly instead of the foreground app.
            var position = (nint)((uint)(ushort)anchor.X | ((uint)(ushort)anchor.Y << 16));
            const uint wheelDown = unchecked((uint)(ushort)(short)-120) << 16;
            return PostMessageW(hovered, 0x020A /* WM_MOUSEWHEEL */, wheelDown, position);
        }
        var input = new Input { Type = 0 /* INPUT_MOUSE */, Mouse = new() { Data = -120, Flags = 0x0800 /* MOUSEEVENTF_WHEEL */ } };
        return SendInput(1, in input, Marshal.SizeOf<Input>()) == 1;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public MouseInput Mouse;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int X, Y, Data;
        public uint Flags, Time;
        public nuint ExtraInfo;
    }

    [DllImport("user32.dll")] private static extern nint WindowFromPoint(Native.POINT point);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint window, uint flags);
    [DllImport("user32.dll")] private static extern bool PostMessageW(nint window, uint message, nuint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern uint SendInput(uint count, in Input input, int size);
}
