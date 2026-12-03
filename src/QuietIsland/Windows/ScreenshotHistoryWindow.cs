using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using QuietIsland.Controls;
using QuietIsland.Services;

namespace QuietIsland.Windows;

internal sealed class ScreenshotHistoryWindow : Window
{
    internal ScreenshotHistoryWindow(string folder, Func<string, Task> edit, Action<Exception> error)
    {
        ScreenshotTaskOptions.ConfigureWindow(this, "История снимков", 753, 475);
        MinWidth = Math.Min(460, Width);
        MinHeight = Math.Min(310, Height);
        string[] formats = [".png", ".jpg", ".jpeg", ".bmp", ".tif", ".tiff"];
        var files = Directory.Exists(folder)
            ? new DirectoryInfo(folder).EnumerateFiles().Where(file => formats.Contains(file.Extension, StringComparer.OrdinalIgnoreCase))
                .OrderByDescending(file => file.LastWriteTimeUtc).Take(300).ToArray()
            : [];
        var list = new ListBox { ItemsSource = files, DisplayMemberPath = "Name", Margin = new Thickness(0, 0, 12, 0) };
        var preview = new Image { Stretch = Stretch.Uniform };
        var open = Ui.Button("Открыть", () => Run(path => SystemService.Open(path)));
        var modify = Ui.AsyncButton("Редактировать", EditAsync, error);
        var copy = Ui.AsyncButton("Скопировать", async () =>
        {
            if (list.SelectedItem is FileInfo item)
                await CaptureService.CopyImageAsync(CaptureService.LoadScreenshot(item.FullName));
        }, error);
        var reveal = Ui.Button("Показать в папке", () => Run(SystemService.Reveal));
        var footer = Ui.Row(open, modify, copy, reveal);
        var columns = new Grid();
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4, GridUnitType.Star) });
        columns.Children.Add(list);
        var content = Ui.Card(preview);
        Grid.SetColumn(content, 1);
        columns.Children.Add(content);
        var layout = new DockPanel { Margin = new Thickness(14) };
        DockPanel.SetDock(footer, Dock.Bottom);
        layout.Children.Add(footer);
        if (files.Length == 0)
        {
            var empty = Ui.Text("В папке снимков пока нет изображений.", 13, "Muted");
            empty.Margin = new Thickness(0, 0, 0, 12);
            DockPanel.SetDock(empty, Dock.Top);
            layout.Children.Add(empty);
        }
        layout.Children.Add(columns);
        Content = layout;

        list.SelectionChanged += (_, _) => RefreshSelection();
        list.MouseDoubleClick += async (_, e) =>
        {
            if (e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(list, source) != null)
                try { await EditAsync(); } catch (Exception failure) { error(failure); }
        };
        list.SelectedIndex = files.Length > 0 ? 0 : -1;
        RefreshSelection();

        void RefreshSelection()
        {
            var item = list.SelectedItem as FileInfo;
            open.IsEnabled = modify.IsEnabled = copy.IsEnabled = reveal.IsEnabled = item != null;
            preview.Source = null;
            if (item == null) return;
            try { preview.Source = CaptureService.LoadScreenshot(item.FullName, 480); }
            catch (Exception failure) { Log.Write("Screenshot preview", failure); }
        }

        Task EditAsync() => list.SelectedItem is FileInfo item ? edit(item.FullName) : Task.CompletedTask;

        void Run(Action<string> action)
        {
            if (list.SelectedItem is not FileInfo item) return;
            try { action(item.FullName); }
            catch (Exception failure) { error(failure); }
        }
    }
}
