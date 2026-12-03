using System.Windows.Controls;
using QuietIsland.Services;
using Screen = System.Windows.Forms.Screen;

namespace QuietIsland.Views;

internal static class ScreenshotMenu
{
    internal static ContextMenu Create(MainWindow window)
    {
        var menu = new ContextMenu();
        menu.Items.Add(Action("Все экраны", ScreenshotMode.Desktop));
        menu.Items.Add(Action("Активное окно", ScreenshotMode.ActiveWindow));
        var windows = new MenuItem { Header = "Окно" };
        menu.Opened += (_, _) =>
        {
            windows.Items.Clear();
            foreach (var target in CaptureWindows.SnapshotTargets(withTitles: true).Where(x => x.Title.Length > 0))
            {
                var item = new MenuItem { Header = target.Title.Length <= 70 ? target.Title : target.Title[..67] + "…" };
                item.Click += async (_, _) => await window.TakeScreenshotAsync(ScreenshotMode.ActiveWindow, target: target.Window);
                windows.Items.Add(item);
            }
            windows.IsEnabled = windows.Items.Count > 0;
        };
        menu.Items.Add(windows);
        var monitors = new MenuItem { Header = "Монитор" };
        menu.Opened += (_, _) =>
        {
            monitors.Items.Clear();
            monitors.Items.Add(Action("Активный монитор", ScreenshotMode.ActiveMonitor));
            var screens = Screen.AllScreens;
            for (var index = 0; index < screens.Length; index++)
            {
                var screen = screens[index];
                var bounds = screen.Bounds;
                var primary = screen.Primary ? " · основной" : "";
                var item = new MenuItem { Header = $"{index + 1} · {bounds.Width} × {bounds.Height}{primary}" };
                item.Click += async (_, _) => await window.TakeScreenshotAsync(ScreenshotMode.Monitor, bounds);
                monitors.Items.Add(item);
            }
        };
        menu.Items.Add(monitors);
        menu.Items.Add(Action("Область", ScreenshotMode.Region));
        menu.Items.Add(Action("Прозрачная область", ScreenshotMode.TransparentRegion));
        menu.Items.Add(Action("Последняя область", ScreenshotMode.LastRegion));
        menu.Items.Add(Action("Фиксированная область", ScreenshotMode.CustomRegion));
        menu.Items.Add(Action("Задать фиксированную область…", ScreenshotMode.SetCustomRegion));
        menu.Items.Add(Action("Снимок с прокруткой", ScreenshotMode.Scrolling));
        var automatic = Action("Автосъёмка…", ScreenshotMode.Automatic);
        menu.Opened += (_, _) => automatic.Header = window.IsAutomaticScreenshotRunning ? "Остановить автосъёмку" : "Автосъёмка…";
        menu.Items.Add(automatic);
        menu.Items.Add(new Separator());
        menu.Items.Add(Action("Редактор изображений…", ScreenshotMode.ImageEditor));
        menu.Items.Add(Action("Редактировать изображение из буфера", ScreenshotMode.ClipboardEditor));
        menu.Items.Add(Action("Настройки снимков…", ScreenshotMode.Settings));
        menu.Items.Add(Action("История снимков…", ScreenshotMode.History));
        return menu;

        MenuItem Action(string text, ScreenshotMode mode)
        {
            var item = new MenuItem { Header = text };
            item.Click += async (_, _) => await window.TakeScreenshotAsync(mode);
            return item;
        }
    }
}
