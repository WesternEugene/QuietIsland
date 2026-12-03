using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QuietIsland.Controls;
using QuietIsland.Models;
using QuietIsland.Services;

namespace QuietIsland.Windows;

internal static class ScreenshotTaskOptions
{
    internal static readonly (ScreenshotActions Value, string Label)[] All =
    [
        (ScreenshotActions.Edit, "Открыть редактор"),
        (ScreenshotActions.CopyImage, "Скопировать изображение"),
        (ScreenshotActions.Save, "Сохранить в папку снимков"),
        (ScreenshotActions.SaveAs, "Сохранить как…"),
        (ScreenshotActions.Thumbnail, "Сохранить миниатюру"),
        (ScreenshotActions.CopyFile, "Скопировать файл"),
        (ScreenshotActions.CopyPath, "Скопировать путь к файлу"),
        (ScreenshotActions.ShowFile, "Показать файл в проводнике"),
        (ScreenshotActions.Pin, "Закрепить на экране"),
        (ScreenshotActions.Print, "Отправить на печать"),
        (ScreenshotActions.ExtractText, "Распознать и скопировать текст"),
        (ScreenshotActions.ScanQr, "Распознать и скопировать QR-код")
    ];

    internal static CheckBox Check(string label, bool initial, Action<bool>? changed = null)
    {
        var check = new CheckBox { Content = label, IsChecked = initial, Margin = new Thickness(0, 4, 0, 4) };
        if (changed != null) check.Click += (_, _) => changed(check.IsChecked == true);
        return check;
    }

    internal static void ConfigureWindow(Window window, string title, double width, double height, bool modal = true)
    {
        window.Title = title;
        var area = SystemParameters.WorkArea;
        window.Width = Math.Min(width, Math.Max(1, area.Width - 16));
        window.Height = Math.Min(height, Math.Max(1, area.Height - 16));
        window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        window.SetResourceReference(Control.BackgroundProperty, "Surface");
        window.SetResourceReference(Control.ForegroundProperty, "Text");
        window.SourceInitialized += (_, _) => Native.MatchTitleBarToBackground(window);
        if (modal) window.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            window.DialogResult = false;
            e.Handled = true;
        };
    }
}

internal sealed class ScreenshotSettingsWindow : Window
{
    internal ScreenshotSettingsWindow(DesktopState state)
    {
        var settings = state.Data.Settings.Screenshots;
        ScreenshotTaskOptions.ConfigureWindow(this, "Настройки снимков", 540, 675);
        MinHeight = Math.Min(440, Height);
        MinWidth = Math.Min(390, Width);

        CheckBox Check(string label, bool selected, Action<bool> change) =>
            ScreenshotTaskOptions.Check(label, selected, value => { change(value); state.Touch(); });
        var format = new ComboBox { ItemsSource = new[] { "PNG", "JPEG", "BMP", "TIFF" }, SelectedIndex = Math.Clamp((int)settings.Format, 0, 3) };
        format.SelectionChanged += (_, _) =>
        {
            if (format.SelectedIndex < 0) return;
            settings.Format = (ScreenshotFormat)format.SelectedIndex;
            state.Touch();
        };
        var delay = Duration("Задержка снимка", settings.DelayMilliseconds, 0, 60_000, value => settings.DelayMilliseconds = value);
        var scrollDelay = Duration("Пауза между кадрами прокрутки", settings.ScrollDelayMilliseconds, 80, 5_000,
            value => settings.ScrollDelayMilliseconds = value);

        var capture = Ui.Card(Ui.Stack(Ui.Heading("Захват"), Ui.Field("Формат", format), delay, scrollDelay,
            Check("Быстрый захват при отпускании кнопки", settings.QuickCapture, value => settings.QuickCapture = value),
            Check("Лупа", settings.ShowMagnifier, value => settings.ShowMagnifier = value),
            Check("Координаты и размер области", settings.ShowInfo, value => settings.ShowInfo = value),
            Check("Добавлять курсор на снимок", settings.IncludeCursor, value => settings.IncludeCursor = value)));

        void ChangeAction(ScreenshotActions action, bool enabled)
        {
            settings.AfterCapture = enabled ? settings.AfterCapture | action : settings.AfterCapture & ~action;
        }
        var actions = Ui.Stack(Ui.Heading("После захвата"),
            Check("Показать меню действий", settings.AfterCapture.HasFlag(ScreenshotActions.Ask),
                value => ChangeAction(ScreenshotActions.Ask, value)));
        foreach (var (value, label) in ScreenshotTaskOptions.All)
            actions.Children.Add(Check(label, settings.AfterCapture.HasFlag(value), enabled => ChangeAction(value, enabled)));

        var done = Ui.Button("Готово", () => DialogResult = true, true);
        var layout = new DockPanel { Margin = new Thickness(16), LastChildFill = true };
        DockPanel.SetDock(done, Dock.Bottom);
        done.HorizontalAlignment = HorizontalAlignment.Right;
        layout.Children.Add(done);
        layout.Children.Add(Ui.Scroll(Ui.Stack(capture, Ui.Card(actions))));
        Content = layout;

        FrameworkElement Duration(string label, int milliseconds, int minimum, int maximum, Action<int> change)
        {
            var valueText = Ui.Text("", 11, "Muted");
            var field = new Slider { Minimum = minimum, Maximum = maximum, TickFrequency = minimum > 0 ? 50 : 250, Value = Math.Clamp(milliseconds, minimum, maximum) };
            string Text(double value) => value < 1000 ? $"{value:0} мс" : $"{value / 1000:0.##} с";
            valueText.Text = Text(field.Value);
            field.ValueChanged += (_, _) => { change((int)field.Value); valueText.Text = Text(field.Value); state.Touch(); };
            System.Windows.Automation.AutomationProperties.SetName(field, label);
            return (FrameworkElement)Ui.Field(label, Ui.Stack(field, valueText));
        }
    }
}

internal sealed class ScreenshotActionWindow : Window
{
    internal ScreenshotActions Actions { get; private set; }

    internal ScreenshotActionWindow(BitmapSource image, ScreenshotActions selected, string? note)
    {
        ScreenshotTaskOptions.ConfigureWindow(this, "Действия после снимка", 520, 670);
        MinWidth = Math.Min(380, Width);
        MinHeight = Math.Min(400, Height);
        Actions = selected & ~ScreenshotActions.Ask;
        var preview = new Image { Source = image, MaxHeight = 156, Stretch = Stretch.Uniform };
        var body = Ui.Stack(preview, Ui.Text($"{image.PixelWidth} × {image.PixelHeight} px", 11, "Muted"));
        if (note != null) body.Children.Add(Ui.Text(note, 12, "Muted"));
        foreach (var (value, label) in ScreenshotTaskOptions.All)
            body.Children.Add(ScreenshotTaskOptions.Check(label, Actions.HasFlag(value), enabled =>
                Actions = enabled ? Actions | value : Actions & ~value));
        var apply = Ui.Button("Выполнить", () => DialogResult = true, true);
        apply.IsDefault = true;
        var footer = Ui.Row(apply, Ui.Button("Отмена", () => DialogResult = false));
        var layout = new DockPanel { Margin = new Thickness(16) };
        DockPanel.SetDock(footer, Dock.Bottom);
        layout.Children.Add(footer);
        layout.Children.Add(Ui.Scroll(body));
        Content = layout;
    }
}

internal sealed class AutomaticScreenshotWindow : Window
{
    internal bool UseRegion { get; private set; }
    internal TimeSpan Interval { get; private set; }
    internal int Count { get; private set; }

    internal AutomaticScreenshotWindow()
    {
        ScreenshotTaskOptions.ConfigureWindow(this, "Автосъёмка", 385, 340);
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        var region = ScreenshotTaskOptions.Check("Выбрать область экрана", false);
        var seconds = Ui.Input("Секунды", "3");
        var count = Ui.Input("Количество снимков", "10");
        var message = Ui.Text("Снимки сохраняются в папку захвата.", 12, "Muted");
        message.TextWrapping = TextWrapping.Wrap;
        var start = Ui.Button("Запустить", () =>
        {
            if (!int.TryParse(seconds.Text, out var period) || period is < 1 or > 3600 ||
                !int.TryParse(count.Text, out var limit) || limit is < 1 or > 1000)
            {
                message.Text = "Интервал от 1 до 3600 секунд. Количество от 1 до 1000.";
                return;
            }
            UseRegion = region.IsChecked == true;
            Interval = TimeSpan.FromSeconds(period);
            Count = limit;
            DialogResult = true;
        }, true);
        start.IsDefault = true;
        Content = Ui.Card(Ui.Stack(region, Ui.Field("Интервал в секундах", seconds),
            Ui.Field("Количество снимков", count), message, Ui.Row(start, Ui.Button("Отмена", () => DialogResult = false))), 18);
    }
}

internal sealed class PinnedScreenshotWindow : Window
{
    internal PinnedScreenshotWindow(BitmapSource image)
    {
        var factor = Math.Min(1, Math.Min(560d / image.PixelWidth, 420d / image.PixelHeight));
        ScreenshotTaskOptions.ConfigureWindow(this, "Закреплённый снимок", image.PixelWidth * factor, image.PixelHeight * factor, modal: false);
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        Topmost = true;
        ShowInTaskbar = false;
        Content = new Image { Source = image, Stretch = Stretch.Uniform };
        var copy = new MenuItem { Header = "Скопировать" };
        copy.Click += async (_, _) => await CopyAsync();
        var close = new MenuItem { Header = "Открепить" };
        close.Click += (_, _) => Close();
        ContextMenu = new ContextMenu { Items = { copy, close } };
        MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };
        PreviewKeyDown += async (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
            else if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control) await CopyAsync();
        };

        async Task CopyAsync()
        {
            try { await CaptureService.CopyImageAsync(image); }
            catch (Exception error) { Log.Write("Pinned screenshot", error); }
        }
    }
}
