using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QuietIsland.Windows;
using Rectangle = System.Drawing.Rectangle;

namespace QuietIsland.Services;

internal static class RegionCaptureProcess
{
    internal const string Argument = "--capture-region";
    private const int HeaderSize = 4 * sizeof(int);
    private static readonly string[] ThemeKeys = ["Surface", "Card", "Hover", "Line", "Text", "Muted", "Accent", "AccentText"];

    private sealed record Request(int OwnerProcessId, bool Annotate, CaptureSelectionOptions Options, Dictionary<string, string> Theme);

    internal static ProcessStartInfo? CreateStartInfo()
    {
        var application = typeof(App).Assembly;
        if (Assembly.GetEntryAssembly() != application || Environment.ProcessPath is not { } executable) return null;

        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true
        };
        if (string.Equals(Path.GetFileName(executable), "dotnet.exe", StringComparison.OrdinalIgnoreCase))
            info.ArgumentList.Add(application.Location);
        info.ArgumentList.Add(Argument);
        return info;
    }

    internal static async Task<CaptureResult?> SelectAsync(ProcessStartInfo info, bool annotate,
        CaptureSelectionOptions options, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var theme = new Dictionary<string, string>();
        foreach (var key in ThemeKeys)
            if (Application.Current.Resources[key] is SolidColorBrush brush)
                theme[key] = brush.Color.ToString(CultureInfo.InvariantCulture);

        using var worker = Process.Start(info) ?? throw new InvalidOperationException("Не удалось запустить захват области.");
        try
        {
            AllowSetForegroundWindow((uint)worker.Id);
            var request = JsonSerializer.Serialize(new Request(Environment.ProcessId, annotate, options, theme));
            await worker.StandardInput.WriteLineAsync(request.AsMemory(), token);
            worker.StandardInput.Close();

            var result = await ReadSelectionAsync(worker.StandardOutput.BaseStream, options.Transparent, token);
            await worker.WaitForExitAsync(token).WaitAsync(TimeSpan.FromSeconds(10), token);
            if (worker.ExitCode != 0) throw new InvalidOperationException("Не удалось завершить захват области.");
            return result;
        }
        finally
        {
            if (!worker.HasExited)
            {
                try { worker.Kill(); }
                catch (InvalidOperationException) when (worker.HasExited) { }
                await worker.WaitForExitAsync();
            }
        }
    }

    internal static async Task RunAsync()
    {
        using var input = new StreamReader(Console.OpenStandardInput());
        var line = await input.ReadLineAsync() ?? throw new InvalidDataException("Параметры захвата недоступны.");
        var request = JsonSerializer.Deserialize<Request>(line) ?? throw new InvalidDataException("Параметры захвата недоступны.");
        foreach (var (key, value) in request.Theme)
            if (ThemeKeys.Contains(key))
                Application.Current.Resources[key] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));

        using var owner = Process.GetProcessById(request.OwnerProcessId);
        using var cancellation = new CancellationTokenSource();
        var ownerExited = owner.WaitForExitAsync(cancellation.Token);
        try
        {
            var selection = CaptureService.SelectInWindowAsync(false, request.Annotate, cancellation.Token, request.Options, owner.Id);
            if (await Task.WhenAny(selection, ownerExited) == ownerExited)
            {
                cancellation.Cancel();
                try { await selection; }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
                return;
            }

            using var output = Console.OpenStandardOutput();
            await WriteSelectionAsync(output, await selection, request.Options.Transparent);
            await output.FlushAsync();
        }
        finally { cancellation.Cancel(); }
    }

    private static async Task WriteSelectionAsync(Stream output, CaptureResult? result, bool boundsOnly)
    {
        var bounds = result?.Bounds ?? Rectangle.Empty;
        var header = new byte[HeaderSize];
        BinaryPrimitives.WriteInt32LittleEndian(header, bounds.X);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4), bounds.Y);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8), bounds.Width);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(12), bounds.Height);
        await output.WriteAsync(header);
        if (result == null || boundsOnly) return;

        var bitmap = result.Image.Format == PixelFormats.Bgra32 ? result.Image :
            new FormatConvertedBitmap(result.Image, PixelFormats.Bgra32, null, 0);
        var stride = checked(bitmap.PixelWidth * 4);
        var pixels = GC.AllocateUninitializedArray<byte>(checked(stride * bitmap.PixelHeight));
        bitmap.CopyPixels(pixels, stride, 0);
        await output.WriteAsync(pixels);
    }

    private static async Task<CaptureResult?> ReadSelectionAsync(Stream input, bool boundsOnly, CancellationToken token)
    {
        var header = new byte[HeaderSize];
        await input.ReadExactlyAsync(header, token);
        var bounds = new Rectangle(BinaryPrimitives.ReadInt32LittleEndian(header),
            BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4)),
            BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(8)), BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(12)));
        if (bounds.IsEmpty) return null;
        if (bounds.Width < 2 || bounds.Height < 2 || (long)bounds.Width * bounds.Height > int.MaxValue / 4)
            throw new InvalidDataException("Некорректный размер снимка.");
        if (boundsOnly) return new(CaptureService.EmptySelectionSource(bounds), bounds);

        var stride = bounds.Width * 4;
        var pixels = GC.AllocateUninitializedArray<byte>(stride * bounds.Height);
        await input.ReadExactlyAsync(pixels, token);
        var image = BitmapSource.Create(bounds.Width, bounds.Height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        image.Freeze();
        return new(image, bounds);
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(uint processId);
}
