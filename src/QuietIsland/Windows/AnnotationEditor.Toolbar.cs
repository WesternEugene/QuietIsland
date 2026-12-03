using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using QuietIsland.Controls;
using ShapePath = System.Windows.Shapes.Path;

namespace QuietIsland.Windows;

internal sealed partial class AnnotationEditor
{
    private sealed record ToolDescription(Tool Tool, string Id, string Label, Key Shortcut, string Hint, string Icon, bool CustomIcon = false);

    private static readonly ToolDescription[] ToolDescriptions =
    [
        new(Tool.Capture, "select", "Снимок", Key.None, "Выберите окно или выделите область", "shot"),
        new(Tool.Move, "move", "Выбор и перемещение", Key.V, "Перетащите объект или потяните за маркер. Двойной щелчок редактирует текст", "M3,3 L3,19 L8,15 L11,21 L14,19 L11,13 L19,12 Z", true),
        new(Tool.Rectangle, "box", "Рамка", Key.R, "Потяните, чтобы нарисовать рамку. Shift — квадрат", "M3,5 H21 V19 H3 Z", true),
        new(Tool.Ellipse, "ellipse", "Эллипс", Key.E, "Потяните, чтобы нарисовать эллипс. Shift — круг", "M21,12 A9,7 0 1 1 3,12 A9,7 0 1 1 21,12 Z", true),
        new(Tool.Line, "line", "Линия", Key.L, "Проведите линию. Shift — шаг угла 45°", "M4,20 L20,4", true),
        new(Tool.Arrow, "arrow", "Стрелка", Key.A, "Потяните от начала к острию. Shift — шаг угла 45°", "M4,20 L20,4 M11,4 H20 V13", true),
        new(Tool.Pen, "pen", "Перо", Key.P, "Рисуйте мышью или пером", "pen"),
        new(Tool.Text, "text", "Текст", Key.T, "Щёлкните по снимку, введите подпись и нажмите Enter", "M4,6 H20 M12,6 V20 M8,20 H16 M4,6 V9 M20,6 V9", true),
        new(Tool.Speech, "speech", "Облачко", Key.B, "Щёлкните по снимку, введите текст и нажмите Enter", "M3,4 H21 V16 H11 L6,21 V16 H3 Z M7,9 H17 M7,12 H14", true),
        new(Tool.Step, "step", "Номер шага", Key.N, "Щелчок ставит следующий номер", "M21,12 A9,9 0 1 1 3,12 A9,9 0 1 1 21,12 Z M10,10 L12,8 V16 M9.5,16 H14.5", true),
        new(Tool.Image, "image", "Изображение", Key.I, "Щёлкните по снимку и выберите изображение. Ctrl+V вставляет из буфера", "image"),
        new(Tool.Clone, "clone", "Клонирование", Key.K, "Потяните рамку, чтобы перенести фрагмент. Alt+щелчок задаёт новый источник", "copy"),
        new(Tool.Emoji, "emoji", "Эмодзи", Key.J, "Выберите эмодзи в параметрах и поставьте его щелчком", "M21,12 A9,9 0 1 1 3,12 A9,9 0 1 1 21,12 Z M8.5,9 H9 M15,9 H15.5 M8,13 Q12,18 16,13", true),
        new(Tool.Cursor, "cursor", "Курсор", Key.O, "Щелчок добавляет указатель мыши", "M5,3 L5,19 L10,15 L13,21 L16,19 L13,13 L20,12 Z M18,4 L21,3 M18,8 H22", true),
        new(Tool.Highlight, "highlight", "Маркер", Key.H, "Выделите прямоугольную область полупрозрачным цветом", "M6,14 L15,5 L19,9 L10,18 L6,18 Z M3,21 H12 M13,7 L17,11", true),
        new(Tool.SmartErase, "erase", "Умный ластик", Key.G, "Выделите участок, чтобы заполнить его цветом соседних пикселей", "M13,4 L21,12 L13,20 H8 L3,15 Z M8,10 L16,17 M13,20 H22", true),
        new(Tool.Soften, "soften", "Размытие", Key.S, "Выделите область, чтобы размыть её", "M12,3 C15,8 19,12 19,15 A7,7 0 0 1 5,15 C5,12 9,8 12,3 Z M9,15 Q9,18 12,18", true),
        new(Tool.Pixelate, "pixelate", "Пикселизация", Key.X, "Выделите область, чтобы заменить детали крупными блоками", "M4,4 H20 V20 H4 Z M4,12 H20 M12,4 V20", true),
        new(Tool.Redact, "blur", "Скрыть область", Key.D, "Выделите область, чтобы закрыть её непрозрачным чёрным прямоугольником", "lock"),
        new(Tool.Magnify, "magnify", "Увеличение фрагмента", Key.M, "Выделите область для увеличения её центра", "search"),
        new(Tool.Spotlight, "spotlight", "Прожектор", Key.F, "Выделите участок, чтобы затемнить всё вокруг", "M3,3 H21 V21 H3 Z M8,8 H16 V16 H8 Z M3,3 L6,6 M21,3 L18,6 M3,21 L6,18 M21,21 L18,18", true)
    ];

    private static readonly (Color Color, string Name)[] Swatches =
    [
        (Colors.OrangeRed, "Оранжевый"), (Color.FromRgb(255, 139, 129), "Коралловый"),
        (Colors.Gold, "Жёлтый"), (Color.FromRgb(117, 218, 185), "Мятный"),
        (Color.FromRgb(123, 191, 249), "Голубой"), (Color.FromRgb(185, 162, 246), "Сиреневый"),
        (Colors.White, "Белый"), (Colors.Black, "Чёрный")
    ];

    private static readonly (string Symbol, string Name)[] EmojiChoices =
    [
        ("🙂", "Улыбка"), ("👍", "Нравится"), ("❤️", "Сердце"), ("✅", "Галочка"),
        ("⚠️", "Внимание"), ("❌", "Крестик"), ("🔥", "Огонь"), ("⭐", "Звезда"),
        ("👀", "Глаза"), ("💡", "Идея"), ("🎉", "Праздник"), ("❓", "Вопрос")
    ];

    private readonly Dictionary<Tool, Button> toolButtons = new();
    private Button optionsButton = null!;
    private Button undoButton = null!;
    private Button redoButton = null!;
    private ContextMenu? optionsMenu;

    private static ToolDescription Description(Tool tool) => ToolDescriptions.First(item => item.Tool == tool);

    private MarkStyle StyleFor(Tool tool)
    {
        if (styles.TryGetValue(tool, out var style)) return style;
        var coral = Color.FromRgb(255, 139, 129);
        return tool switch
        {
            Tool.Rectangle or Tool.Ellipse or Tool.Line or Tool.Arrow or Tool.Pen => new MarkStyle(Colors.OrangeRed, 4),
            Tool.Text => new MarkStyle(Colors.White, 22),
            Tool.Speech or Tool.Step => new MarkStyle(coral, tool == Tool.Step ? 36 : 20),
            Tool.Emoji => new MarkStyle(Colors.Black, 40),
            Tool.Cursor => new MarkStyle(Colors.Transparent, 0),
            Tool.Highlight => new MarkStyle(Colors.Gold, 76),
            Tool.Soften => new MarkStyle(Colors.Transparent, 12),
            Tool.Pixelate => new MarkStyle(Colors.Transparent, 14),
            Tool.Magnify => new MarkStyle(coral, 2),
            _ => new MarkStyle(Colors.Black, 1)
        };
    }

    private UIElement BuildToolbar()
    {
        var bar = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        foreach (var item in ToolDescriptions)
        {
            if (item.Tool == Tool.Capture && !captureMode) continue;
            var shortcut = item.Shortcut == Key.None ? captureMode ? " (Tab)" : "" : $" ({item.Shortcut})";
            var tooltip = $"{item.Label}{shortcut}\n{item.Hint}";
            var button = Icons.Button(item.CustomIcon ? "tools" : item.Icon, tooltip, () => SetMode(item.Tool), 30);
            if (item.CustomIcon) button.Content = ToolIcon(item);
            button.Padding = new Thickness(5);
            button.Margin = new Thickness(0, 0, 2, 1);
            AutomationProperties.SetName(button, item.Tool == Tool.Capture ? "Режим: Снимок" : $"Инструмент: {item.Label}");
            if (HasStyleOptions(item.Tool))
            {
                button.PreviewMouseRightButtonDown += (_, e) => e.Handled = true;
                button.PreviewMouseRightButtonUp += (_, e) =>
                {
                    SetMode(item.Tool);
                    OpenOptions(button);
                    e.Handled = true;
                };
            }
            toolButtons.Add(item.Tool, button);
            bar.Children.Add(button);
        }

        optionsButton = Icons.Button("control", "Параметры инструмента", () => OpenOptions(optionsButton), 30);
        undoButton = Icons.Button("undo", "Отменить последнее действие (Ctrl+Z)", Undo, 30);
        redoButton = Icons.Button("redo", "Повторить действие (Ctrl+Y)", Redo, 30);
        bar.Children.Add(optionsButton);
        bar.Children.Add(undoButton);
        bar.Children.Add(redoButton);
        if (captureMode) bar.Children.Add(Icons.Button("close", "Отменить снимок (Esc)", () => CancelRequested?.Invoke(), 30));
        return bar;
    }

    private static UIElement ToolIcon(ToolDescription item)
    {
        var path = new ShapePath
        {
            Data = FrozenGeometry(item.Icon),
            StrokeThickness = 1.65,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            IsHitTestVisible = false
        };
        path.SetResourceReference(Shape.StrokeProperty, "Text");
        var canvas = new Canvas { Width = 24, Height = 24, IsHitTestVisible = false };
        canvas.Children.Add(path);
        return new Viewbox { Width = 19, Height = 19, Child = canvas, IsHitTestVisible = false };
    }

    private void RefreshToolbar()
    {
        var style = StyleFor(Tool.Pen);
        var attributes = ink.DefaultDrawingAttributes;
        if (attributes.Color != style.Color || attributes.Width != style.Size || attributes.Height != style.Size || !attributes.FitToCurve)
        {
            attributes.Color = style.Color;
            attributes.Width = attributes.Height = style.Size;
            attributes.FitToCurve = true;
        }

        foreach (var (tool, button) in toolButtons)
        {
            var active = tool == mode;
            if (active)
            {
                button.SetResourceReference(Control.BackgroundProperty, "Hover");
                button.SetResourceReference(Control.BorderBrushProperty, "Accent");
            }
            else button.Background = button.BorderBrush = Brushes.Transparent;
            AutomationProperties.SetItemStatus(button, active ? "Выбрано" : "");
        }

        if (toolButtons.TryGetValue(Tool.Clone, out var clone) && mode == Tool.Clone)
            clone.ToolTip = $"Клонирование (K)\n{ToolHint}";
        optionsButton.IsEnabled = mode == Tool.Move || HasStyleOptions(mode);
        undoButton.IsEnabled = undo.Count > 0 || HasActiveGesture;
        redoButton.IsEnabled = redo.Count > 0;
    }

    private static bool UsesColor(Tool tool) => tool is Tool.Rectangle or Tool.Ellipse or Tool.Line or Tool.Arrow or Tool.Pen
        or Tool.Text or Tool.Speech or Tool.Step or Tool.Highlight or Tool.Magnify;

    private static bool CanFill(Tool tool) => tool is Tool.Rectangle or Tool.Ellipse or Tool.Text;

    private static bool HasStyleOptions(Tool tool) => UsesColor(tool) || tool is Tool.Soften or Tool.Pixelate or Tool.Emoji or Tool.Cursor;

    private void OpenOptions(FrameworkElement owner)
    {
        if (mode == Tool.Move)
        {
            OpenEditingMenu(owner);
            return;
        }
        var menu = new ContextMenu { Placement = owner == drawing ? PlacementMode.MousePoint : PlacementMode.Bottom, PlacementTarget = owner };
        AddStyleOptions(menu, mode, ActiveStyle, StyleTarget(mode));
        OpenMenu(menu);
    }

    private void OpenEditingMenu(FrameworkElement owner)
    {
        var menu = new ContextMenu { Placement = owner == drawing ? PlacementMode.MousePoint : PlacementMode.Bottom, PlacementTarget = owner };
        if (Selected is { } mark)
        {
            if (HasStyleOptions(mark.Tool))
            {
                AddStyleOptions(menu, mark.Tool, mark.Style, StyleTarget(mark.Tool));
                menu.Items.Add(new Separator());
            }
            if (mark.Tool is Tool.Text or Tool.Speech)
                AddAction(menu, "Изменить текст", null, () => StartText(mark.Bounds.TopLeft, selected));
            AddAction(menu, "Копировать", "Ctrl+C", () => CopySelection());
            AddAction(menu, "Вырезать", "Ctrl+X", () => { if (CopySelection()) DeleteSelection(false); });
            AddAction(menu, "Дублировать", "Ctrl+D", () => DuplicateSelection());
            AddAction(menu, "Удалить", "Delete", () => DeleteSelection(false));
            var order = new MenuItem { Header = "Порядок наложения" };
            AddAction(order, "На передний план", "Home", () => Reorder(marks.Count - 1), selected < marks.Count - 1);
            AddAction(order, "На слой вперёд", "Page Up", () => Reorder(selected + 1), selected < marks.Count - 1);
            AddAction(order, "На слой назад", "Page Down", () => Reorder(selected - 1), selected > 0);
            AddAction(order, "На задний план", "End", () => Reorder(0), selected > 0);
            menu.Items.Add(order);
            menu.Items.Add(new Separator());
        }
        AddAction(menu, "Вставить изображение", "Ctrl+V", () => Paste());
        AddAction(menu, "Добавить изображение из файла", null, () => ChooseImage(Center(ImageFrame)));
        if (!captureMode) AddAction(menu, "Объединить аннотации со снимком", "Ctrl+Shift+F", Flatten, marks.Count > 0);
        AddAction(menu, "Удалить все аннотации", "Shift+Delete", () => DeleteSelection(true), marks.Count > 0);
        OpenMenu(menu);
    }

    private Action<MarkStyle> StyleTarget(Tool tool) => updated =>
    {
        if (mode == Tool.Move && Selected is { } mark)
        {
            if (mark.Style == updated) return;
            var changed = mark with { Style = updated };
            if (mark.Stroke is { } stroke)
            {
                var previous = stroke.GetBounds();
                var next = stroke.Clone();
                next.DrawingAttributes.Color = updated.Color;
                next.DrawingAttributes.Width = next.DrawingAttributes.Height = updated.Size;
                var nextBounds = next.GetBounds();
                var sx = mark.Bounds.Width / previous.Width;
                var sy = mark.Bounds.Height / previous.Height;
                var origin = new Point(mark.Bounds.X + (nextBounds.X - previous.X) * sx, mark.Bounds.Y + (nextBounds.Y - previous.Y) * sy);
                changed = changed with { Stroke = next, Bounds = new Rect(origin, new Size(nextBounds.Width * sx, nextBounds.Height * sy)) };
            }
            else if (mark.Label is { } label && tool is Tool.Text or Tool.Speech && mark.Style.Size != updated.Size)
                changed = changed with { Bounds = LayoutText(tool, label, updated, mark.Bounds.TopLeft) };
            else if (tool == Tool.Cursor && mark.Texture is { } cursor)
            {
                var hotspot = mark.CursorHotspot;
                var point = mark.Bounds.TopLeft + new Vector(mark.Bounds.Width * hotspot.X / cursor.PixelWidth,
                    mark.Bounds.Height * hotspot.Y / cursor.PixelHeight);
                changed = changed with { Bounds = CursorBounds(cursor, hotspot, point, updated.Size) };
            }
            else if (tool is Tool.Step or Tool.Emoji)
            {
                var previous = mark.Bounds;
                var factor = updated.Size / (double)mark.Style.Size;
                var fitted = Math.Min(factor, Math.Min(ImageSize.Width / previous.Width, ImageSize.Height / previous.Height));
                var size = new Size(previous.Width * fitted, previous.Height * fitted);
                var point = Center(previous) - new Vector(size.Width / 2, size.Height / 2);
                changed = changed with { Bounds = new Rect(PositionInside(point, size), size) };
            }
            changed = ApplyEffect(changed, selected);
            Remember();
            marks[selected] = changed;
        }
        else styles[tool] = updated;
        Refresh();
    };

    private void AddStyleOptions(ContextMenu menu, Tool tool, MarkStyle style, Action<MarkStyle> change)
    {
        if (UsesColor(tool))
        {
            var colors = new MenuItem { Header = "Цвет", Icon = ColorDot(style.Color) };
            foreach (var (color, name) in Swatches)
                AddChoice(colors, name, style.Color == color, () => change(style with { Color = color }), ColorDot(color));
            menu.Items.Add(colors);
        }

        var (label, values, unit) = tool switch
        {
            Tool.Text or Tool.Speech => ("Размер текста", new[] { 12, 16, 20, 22, 28, 36, 48, 64 }, " px"),
            Tool.Cursor => ("Размер", new[] { 0, 20, 28, 36, 40, 48, 64, 96 }, " px"),
            Tool.Step or Tool.Emoji => ("Размер", new[] { 20, 28, 36, 40, 48, 64, 96 }, " px"),
            Tool.Highlight => ("Непрозрачность", new[] { 40, 76, 110, 153, 191, 224 }, "%"),
            Tool.Soften => ("Радиус размытия", new[] { 3, 6, 12, 20, 32, 48 }, " px"),
            Tool.Pixelate => ("Размер блока", new[] { 4, 8, 14, 24, 40, 64 }, " px"),
            Tool.Magnify => ("Увеличение", new[] { 2, 3, 4, 6, 8 }, "×"),
            _ => ("Толщина", new[] { 1, 2, 4, 6, 8, 12, 18, 24 }, " px")
        };
        string Format(int value) => tool == Tool.Cursor && value == 0 ? "Как в Windows" :
            (tool == Tool.Highlight ? (int)Math.Round(value * 100d / 255) : value) + unit;
        var sizes = new MenuItem { Header = label, InputGestureText = Format(style.Size) };
        foreach (var value in values)
            AddChoice(sizes, Format(value), value == style.Size, () => change(style with { Size = value }));
        menu.Items.Add(sizes);

        if (CanFill(tool))
        {
            var fill = new MenuItem { Header = tool == Tool.Text ? "Подложка" : "Заливка", IsCheckable = true, IsChecked = style.Filled };
            fill.Click += (_, _) => change(style with { Filled = fill.IsChecked });
            menu.Items.Add(fill);
        }
        if (tool == Tool.Emoji)
        {
            var choices = new MenuItem { Header = "Эмодзи" };
            var current = mode == Tool.Move ? Selected?.Label : emoji;
            foreach (var (symbol, name) in EmojiChoices)
            {
                AddChoice(choices, $"{symbol}  {name}", current == symbol, () =>
                {
                    if (mode == Tool.Move && Selected is { } mark && mark.Label != symbol)
                    {
                        Remember();
                        marks[selected] = mark with { Label = symbol };
                        Refresh();
                    }
                    else emoji = symbol;
                });
            }
            menu.Items.Add(choices);
        }
    }

    private void OpenMenu(ContextMenu menu)
    {
        optionsMenu = menu;
        menu.Closed += (_, _) => { if (ReferenceEquals(optionsMenu, menu)) optionsMenu = null; };
        menu.IsOpen = true;
    }

    private static void AddAction(ItemsControl parent, string label, string? shortcut, Action action, bool enabled = true)
    {
        var item = new MenuItem { Header = label, InputGestureText = shortcut ?? "", IsEnabled = enabled };
        item.Click += (_, _) => action();
        parent.Items.Add(item);
    }

    private static void AddChoice(ItemsControl parent, string label, bool active, Action action, UIElement? icon = null)
    {
        var item = new MenuItem { Header = label, IsCheckable = true, IsChecked = active, Icon = icon };
        item.Click += (_, _) => action();
        parent.Items.Add(item);
    }

    private static UIElement ColorDot(Color color) => new Ellipse
    {
        Fill = Solid(color), Stroke = Brushes.Gray, StrokeThickness = 1, Width = 12, Height = 12
    };
}
