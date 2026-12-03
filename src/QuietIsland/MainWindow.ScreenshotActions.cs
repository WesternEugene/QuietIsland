using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using QuietIsland.Models;
using QuietIsland.Services;
using QuietIsland.Windows;

namespace QuietIsland;

public partial class MainWindow
{
    private async Task CompleteScreenshotAsync(BitmapSource source, string? note = null, ScreenshotActions? selectedActions = null)
    {
        var owner = mirrorOwner ?? this;
        owner.selectionBusy = true;
        try
        {
            var image = CaptureService.Detach(source);
            var actions = selectedActions ?? ScreenshotPreferences.AfterCapture;
            if (actions.HasFlag(ScreenshotActions.Ask))
            {
                var dialog = new ScreenshotActionWindow(image, actions, note);
                if (dialog.ShowDialog() != true) return;
                actions = dialog.Actions;
            }
            if (actions == ScreenshotActions.None)
            {
                if (note != null) c.Notify(note);
                return;
            }
            if (actions.HasFlag(ScreenshotActions.Edit))
            {
                var editor = new ScreenshotEditorWindow(image, c.Error);
                if (editor.ShowDialog() != true || editor.Result is not { } edited) return;
                image = edited;
            }

            var path = actions.HasFlag(ScreenshotActions.SaveAs) ? await SaveScreenshotAsAsync(image) : null;
            if (path == null && (actions & ~(ScreenshotActions.SaveAs | ScreenshotActions.Edit)) == 0) return;
            const ScreenshotActions fileActions = ScreenshotActions.Save | ScreenshotActions.CopyFile | ScreenshotActions.CopyPath | ScreenshotActions.ShowFile;
            if (path == null && (actions & fileActions) != 0)
                path = await c.Capture.SaveScreenshotAsync(image, ScreenshotPreferences.Format);

            if (actions.HasFlag(ScreenshotActions.Thumbnail))
            {
                var thumbnail = ScreenshotEditorWindow.FitBitmap(image, 240);
                var thumbnailPath = path == null ? c.Capture.NewPath(".png")
                    : Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path) + "-миниатюра.png");
                await CaptureService.WriteScreenshotAsync(thumbnail, thumbnailPath, ScreenshotFormat.Png, overwrite: false);
            }

            string? text = null;
            if (actions.HasFlag(ScreenshotActions.ExtractText)) text = await c.Capture.OcrAsync(image);
            if (actions.HasFlag(ScreenshotActions.ScanQr)) text = CaptureService.DecodeQr(image) ?? text;
            var copyImage = actions.HasFlag(ScreenshotActions.CopyImage);
            var copyFile = path != null && actions.HasFlag(ScreenshotActions.CopyFile);
            var copyPath = path != null && actions.HasFlag(ScreenshotActions.CopyPath);
            if (string.IsNullOrWhiteSpace(text)) text = copyPath ? path : null;
            if (copyImage || copyFile || text != null)
            {
                if (!copyFile && text == null) await CaptureService.CopyImageAsync(image);
                else
                {
                    var data = new DataObject();
                    if (copyImage) data.SetImage(image);
                    if (copyFile) data.SetFileDropList(new StringCollection { path! });
                    if (text != null) data.SetText(text);
                    await CaptureService.WriteClipboardAsync(() => Clipboard.SetDataObject(data, true));
                }
            }

            if (actions.HasFlag(ScreenshotActions.Pin)) new PinnedScreenshotWindow(image).Show();
            if (actions.HasFlag(ScreenshotActions.Print)) PrintScreenshot(image);
            if (path != null && actions.HasFlag(ScreenshotActions.ShowFile)) SystemService.Reveal(path);

            var message = path != null
                ? (copyImage ? "Снимок сохранён и скопирован · " : "Снимок сохранён · ") + Path.GetFileName(path)
                : copyImage ? "Снимок скопирован"
                : text != null ? "Текст скопирован"
                : actions.HasFlag(ScreenshotActions.ScanQr) ? "QR-код не найден"
                : actions.HasFlag(ScreenshotActions.ExtractText) ? "Текст не найден" : "Снимок обработан";
            c.Notify(note == null ? message : note + " · " + message);
        }
        finally { owner.selectionBusy = false; }
    }

    private Task OpenScreenshotEditorAsync()
    {
        var dialog = new OpenFileDialog { Filter = CaptureService.OpenFilter, Title = "Открыть изображение" };
        if (Directory.Exists(c.Settings.CaptureFolder)) dialog.InitialDirectory = c.Settings.CaptureFolder;
        return dialog.ShowDialog() == true ? OpenScreenshotEditorAsync(dialog.FileName) : Task.CompletedTask;
    }

    private Task OpenScreenshotEditorAsync(string path) => OpenScreenshotEditorAsync(CaptureService.LoadScreenshot(path));

    private async Task OpenScreenshotEditorAsync(BitmapSource source)
    {
        var owner = mirrorOwner ?? this;
        owner.selectionBusy = true;
        BitmapSource? edited;
        try
        {
            var editor = new ScreenshotEditorWindow(source, c.Error);
            edited = editor.ShowDialog() == true ? editor.Result : null;
        }
        finally { owner.selectionBusy = false; }
        if (edited != null)
            await CompleteScreenshotAsync(edited, selectedActions: ScreenshotActions.SaveAs);
    }

    private async Task<string?> SaveScreenshotAsAsync(BitmapSource image)
    {
        var format = ScreenshotPreferences.Format;
        var dialog = new SaveFileDialog
        {
            Filter = CaptureService.SaveFilter,
            DefaultExt = CaptureService.Extension(format),
            FilterIndex = (int)format + 1,
            FileName = Path.GetFileName(c.Capture.NewPath(CaptureService.Extension(format))),
            AddExtension = true
        };
        if (Directory.Exists(c.Settings.CaptureFolder)) dialog.InitialDirectory = c.Settings.CaptureFolder;
        return dialog.ShowDialog() == true
            ? await CaptureService.WriteScreenshotAsync(image, dialog.FileName, CaptureService.FormatForPath(dialog.FileName), overwrite: true)
            : null;
    }

    private static void PrintScreenshot(BitmapSource bitmap)
    {
        var dialog = new PrintDialog();
        if (dialog.ShowDialog() != true) return;
        var scale = Math.Min(dialog.PrintableAreaWidth / bitmap.PixelWidth, dialog.PrintableAreaHeight / bitmap.PixelHeight);
        var size = new Size(bitmap.PixelWidth * scale, bitmap.PixelHeight * scale);
        var image = new Image { Source = bitmap, Width = size.Width, Height = size.Height, Stretch = Stretch.Fill };
        image.Measure(size);
        image.Arrange(new Rect(size));
        dialog.PrintVisual(image, "Quiet Island · Снимок");
    }
}
