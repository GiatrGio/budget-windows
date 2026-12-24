using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Budget.Models;

namespace Budget.Look;

/// <summary>The building blocks every screen is put together from.</summary>
internal static class Ui
{
    // Text

    public static TextBlock Label(string? text, double size = 13, Color? color = null, FontWeight? weight = null, bool wrap = false) => new()
    {
        Text = text ?? "",
        FontFamily = Theme.Text,
        FontSize = size,
        FontWeight = weight ?? FontWeights.Medium,
        Foreground = (color ?? Theme.Ink).Brush(),
        TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
        TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center
    };

    /// <summary>A sentence with its **figures** in bold.</summary>
    public static TextBlock Rich(string text, double size = 12, Color? color = null)
    {
        var block = Label(null, size, color, wrap: true);
        var parts = text.Split("**");
        for (var i = 0; i < parts.Length; i++)
            if (parts[i].Length > 0) block.Inlines.Add(new System.Windows.Documents.Run(parts[i]) { FontWeight = i % 2 == 1 ? FontWeights.Bold : FontWeights.Medium });
        return block;
    }

    public static TextBlock Muted(string? text, double size = 11, bool wrap = false) => Label(text, size, Theme.InkMuted, wrap: wrap);

    /// <summary>Numbers. Segoe UI's digits are all the same width already, so columns line up.</summary>
    public static TextBlock Figure(string text, double size = 13, Color? color = null, FontWeight? weight = null) =>
        Label(text, size, color, weight ?? FontWeights.SemiBold);

    public static TextBlock Heading(string text, double size = 15, Color? color = null) =>
        Label(text, size, color, FontWeights.ExtraBold);

    public static TextBlock Section(string text) => Label(text.ToUpper(), 11, Theme.InkMuted, FontWeights.ExtraBold);

    public static TextBlock Display(string text, double size, Color? color = null)
    {
        var block = Label(text.ToUpper(), size, color, FontWeights.Black);
        block.FontFamily = Theme.Display;
        return block;
    }

    /// <summary>Shrinks rather than cutting off, for a figure that must be read whole.</summary>
    public static FrameworkElement Shrinking(UIElement content, HorizontalAlignment align = HorizontalAlignment.Left) =>
        new Viewbox { Child = content, StretchDirection = StretchDirection.DownOnly, Stretch = Stretch.Uniform, HorizontalAlignment = align, VerticalAlignment = VerticalAlignment.Center };

    // Layout

    public static Stack Column(double spacing, params IEnumerable<UIElement?> children) => Fill(new Stack { Spacing = spacing }, children);

    public static Stack Row(double spacing, params IEnumerable<UIElement?> children) =>
        Fill(new Stack { Spacing = spacing, Orientation = Orientation.Horizontal }, children);

    public static T Fill<T>(T panel, IEnumerable<UIElement?> children) where T : Panel
    {
        foreach (var child in children) if (child is not null) panel.Children.Add(child);
        return panel;
    }

    public static T Grow<T>(this T element, double weight = 1) where T : UIElement { Stack.SetGrow(element, weight); return element; }
    public static UIElement Spacer() => new Border().Grow();
    public static UIElement Gap(double width, double height = 0) => new Border { Width = width, Height = height };

    /// <summary>Space around an element.</summary>
    public static T Pad<T>(this T element, double left, double top, double right, double bottom) where T : FrameworkElement
    { element.Margin = new Thickness(left, top, right, bottom); return element; }
    public static T Pad<T>(this T element, double x, double y) where T : FrameworkElement => element.Pad(x, y, x, y);
    public static T Size<T>(this T element, double? width = null, double? height = null) where T : FrameworkElement
    {
        if (width is { } w) element.Width = w;
        if (height is { } h) element.Height = h;
        return element;
    }
    public static T Align<T>(this T element, HorizontalAlignment? x = null, VerticalAlignment? y = null) where T : FrameworkElement
    {
        if (x is { } h) element.HorizontalAlignment = h;
        if (y is { } v) element.VerticalAlignment = v;
        return element;
    }
    public static T Top<T>(this T element) where T : FrameworkElement => element.Align(y: VerticalAlignment.Top);
    public static T Bottom<T>(this T element) where T : FrameworkElement => element.Align(y: VerticalAlignment.Bottom);
    public static T Left<T>(this T element) where T : FrameworkElement => element.Align(HorizontalAlignment.Left);
    public static T Right<T>(this T element) where T : FrameworkElement => element.Align(HorizontalAlignment.Right);
    public static T Middle<T>(this T element) where T : FrameworkElement => element.Align(HorizontalAlignment.Center, VerticalAlignment.Center);
    public static TextBlock Centered(this TextBlock block) { block.TextAlignment = TextAlignment.Center; return block; }
    public static T Faded<T>(this T element, double opacity) where T : UIElement { element.Opacity = opacity; return element; }
    public static T Tip<T>(this T element, string? text) where T : FrameworkElement { element.ToolTip = text; ToolTipService.SetInitialShowDelay(element, 500); return element; }
    public static T Named<T>(this T element, string name) where T : DependencyObject { AutomationProperties.SetName(element, name); return element; }

    public static Border Divider(double inset = 0) => new() { Height = 1, Background = Theme.Line.Brush(), Margin = new Thickness(inset, 0, 0, 0), SnapsToDevicePixels = true };

    /// <summary>Rows with hairlines between them.</summary>
    public static Stack Lined(IEnumerable<UIElement> rows, double inset = 0) =>
        Column(0, rows.SelectMany((row, i) => i == 0 ? new[] { row } : [Divider(inset), row]));

    public static Border Box(UIElement? child, Color? fill = null, double radius = Theme.Radius.Row, double padX = 0, double padY = 0, Color? border = null, double line = 1) => new()
    {
        Child = child,
        Background = fill?.Brush(),
        CornerRadius = new CornerRadius(radius),
        Padding = new Thickness(padX, padY, padX, padY),
        BorderBrush = border?.Brush(),
        BorderThickness = new Thickness(border is null ? 0 : line),
        SnapsToDevicePixels = true
    };

    public static Border Card(UIElement child, double padding = Theme.Space.Card, double radius = Theme.Radius.Card) =>
        Box(child, Theme.Surface, radius, padding, padding, Theme.Line);

    /// <summary>A card of rows that run to its edges.</summary>
    public static Border ListCard(IEnumerable<UIElement> rows, double inset) => new ClippedBorder
    {
        Child = Lined(rows, inset), Background = Theme.Surface.Brush(), CornerRadius = new CornerRadius(Theme.Radius.Card),
        BorderBrush = Theme.Line.Brush(), BorderThickness = new Thickness(1)
    };

    /// <summary>What a card shows when it has nothing to show.</summary>
    public static Border Placeholder(string text, double minHeight = 176)
    {
        var box = Box(Label(text, 12, Theme.InkMuted, wrap: true).Centered().Middle(), Theme.Sunken, Theme.Radius.Tile, 16, 12);
        box.MinHeight = minHeight;
        return box;
    }

    /// <summary>Space around a capsule: round ends whatever its height.</summary>
    public static Border Capsule(UIElement child, Color? fill, double padX, double padY, Color? border = null)
    {
        var box = Box(child, fill, 0, padX, padY, border);
        box.SizeChanged += (_, e) => box.CornerRadius = new CornerRadius(e.NewSize.Height / 2);
        return box;
    }

    public static Ellipse Dot(Color color, double size = 8) => new() { Fill = color.Brush(), Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };

    /// <summary>A legend for a dashed line.</summary>
    public static FrameworkElement DashedLegend(string label) => Row(5,
        new Line { X2 = 14, Stroke = Theme.InkMuted.Fade(.75).Brush(), StrokeThickness = 1.5, StrokeDashArray = [2, 2], VerticalAlignment = VerticalAlignment.Center }, Muted(label));

    public static FrameworkElement Legend(Color color, string label) => Row(5, Dot(color, 7), Muted(label));

    public static Border Badge(string symbol, Color tint, double size)
    {
        var box = Box(new Icon(symbol, size * .42, tint), tint.Fade(.16), size * .32);
        return box.Size(size, size).Align(HorizontalAlignment.Center, VerticalAlignment.Center);
    }

    public static Border Chip(string text, Color tint, string? symbol = null, bool filled = false, double scale = 1)
    {
        var ink = filled ? Theme.Surface : tint;
        var row = Row(5 * scale, symbol is null ? null : new Icon(symbol, 10 * scale, ink), Label(text, 12 * scale, ink, FontWeights.SemiBold).Grow());
        return Capsule(row, filled ? tint : Colors.Transparent, 11 * scale, 5 * scale, filled ? tint : Theme.Line).Align(HorizontalAlignment.Left, VerticalAlignment.Center);
    }

    /// <summary>A small figure with a caption, in a recessed tile.</summary>
    public static Border FigureTile(string label, string value, string? detail) =>
        Box(Column(2, Muted(label, 10), Shrinking(Figure(value, 15, weight: FontWeights.Bold)), detail is null ? null : Muted(detail, 10, wrap: true)),
            Theme.Sunken.Fade(.7), Theme.Radius.Row, 12, 9);

    /// <summary>A card's heading: the small uppercase label, and a line saying what the card shows.</summary>
    public static Stack CardHeading(string title, string? caption = null) =>
        Column(3, Section(title), caption is null ? null : Muted(caption, 12, wrap: true));

    /// <summary>A sentence set apart with an icon.</summary>
    public static Border Notice(string text, string symbol = "info.circle.fill", Color? tint = null) =>
        Box(Row(9, new Icon(symbol, 12, tint ?? Theme.Cyan).Top().Pad(0, 1, 0, 0), Muted(text, 11, wrap: true).Grow()), Theme.Sunken.Fade(.6), Theme.Radius.Tile, 12, 12);

    // Buttons

    private static readonly Style FocusRing = MakeFocusRing();
    private static readonly Style Bare = MakeBareButton();

    private static Style MakeFocusRing()
    {
        var ring = new FrameworkElementFactory(typeof(Border));
        ring.SetValue(Border.BorderThicknessProperty, new Thickness(2));
        ring.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        ring.SetValue(FrameworkElement.MarginProperty, new Thickness(-3));
        ring.SetResourceReference(Border.BorderBrushProperty, SystemColors.HighlightBrushKey);
        var style = new Style(typeof(Control));
        style.Setters.Add(new Setter(Control.TemplateProperty, new ControlTemplate(typeof(Control)) { VisualTree = ring }));
        return style;
    }

    private static Style MakeBareButton()
    {
        var hit = new FrameworkElementFactory(typeof(Border));
        hit.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        hit.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
        var style = new Style(typeof(Button));
        style.Setters.Add(new Setter(Control.TemplateProperty, new ControlTemplate(typeof(Button)) { VisualTree = hit }));
        style.Setters.Add(new Setter(FrameworkElement.FocusVisualStyleProperty, FocusRing));
        style.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center));
        var pressed = new Trigger { Property = ButtonBase.IsPressedProperty, Value = true };
        pressed.Setters.Add(new Setter(UIElement.OpacityProperty, .7));
        style.Triggers.Add(pressed);
        var disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
        disabled.Setters.Add(new Setter(UIElement.OpacityProperty, .4));
        style.Triggers.Add(disabled);
        return style;
    }

    /// <summary>Anything that can be clicked, drawn as it is given.</summary>
    public static Button Tap(UIElement content, Action action, string? name = null)
    {
        var button = new Button { Content = content, Style = Bare };
        if (name is not null) button.Named(name);
        button.Click += (_, _) => action();
        return button;
    }

    private static Button CapsuleButton(string? text, string? symbol, Color ink, Color fill, Color hover, Color? border, double padX, double padY, FontWeight weight, Action action, string? trailing = null)
    {
        var content = Row(7,
            symbol is null ? null : new Icon(symbol, 11, ink),
            text is null ? null : Label(text, 13, ink, weight), trailing is null ? null : new Icon(trailing, 9, ink)).Align(HorizontalAlignment.Center);
        var capsule = Capsule(content, fill, padX, padY, border);
        var button = Tap(capsule, action, text);
        button.MouseEnter += (_, _) => capsule.Background = hover.Brush();
        button.MouseLeave += (_, _) => capsule.Background = fill.Brush();
        return button;
    }

    public static Button Loud(string text, Color tint, Action action, string? symbol = null, bool enabled = true)
    {
        var button = CapsuleButton(text, symbol, Theme.Surface, tint, tint.Fade(.88), null, 18, 9, FontWeights.Bold, action);
        button.IsEnabled = enabled;
        return button;
    }

    public static Button Quiet(string? text, Action action, Color? tint = null, string? symbol = null, bool enabled = true, string? trailing = null)
    {
        var button = CapsuleButton(text, symbol, tint ?? Theme.Ink, Colors.Transparent, Theme.Sunken, Theme.Line, text is null ? 11 : 15, 7, FontWeights.SemiBold, action, trailing);
        button.IsEnabled = enabled;
        return button;
    }

    /// <summary>A small round button that shows up on a row under the pointer.</summary>
    public static Button RoundButton(string symbol, string tip, Action action) =>
        Tap(Box(new Icon(symbol, 10, Theme.InkMuted), Theme.Sunken, 11).Size(22, 22), action, tip).Tip(tip);

    public static Button CloseButton(Action action) => Quiet(null, action, Theme.InkMuted, "xmark").Named("Close").Top();

    /// <summary>One of several choices in a capsule, all as wide as their bold form so picking one never nudges the others.</summary>
    public static Border Pills<T>(IEnumerable<T> options, T selected, Func<T, string> title, Action<T> pick)
    {
        var row = Row(4, options.Select(option =>
        {
            var on = EqualityComparer<T>.Default.Equals(option, selected);
            var shown = Label(title(option), 12, on ? Theme.Ink : Theme.InkMuted, on ? FontWeights.Bold : FontWeights.Medium).Centered();
            var widest = Label(title(option), 12, weight: FontWeights.Bold);
            widest.Visibility = Visibility.Hidden;
            var button = Tap(Capsule(Fill(new Grid(), [widest, shown]), on ? Theme.Surface : Colors.Transparent, 11, 6), () => pick(option), title(option));
            AutomationProperties.SetItemStatus(button, on ? "Selected" : "");
            return button;
        }));
        return Capsule(row, Theme.Sunken, 3, 3).Align(y: VerticalAlignment.Center);
    }

    /// <summary>Lights up under the pointer.</summary>
    public static Border Hovering(Border border, Color hover, Action<bool>? changed = null)
    {
        var rest = border.Background ?? Brushes.Transparent;
        border.Background = rest;
        border.MouseEnter += (_, _) => { border.Background = hover.Brush(); changed?.Invoke(true); };
        border.MouseLeave += (_, _) => { border.Background = rest; changed?.Invoke(false); };
        return border;
    }

    public static T OnDoubleClick<T>(this T element, Action action) where T : UIElement
    {
        element.MouseLeftButtonDown += (_, e) => { if (e.ClickCount == 2) { e.Handled = true; action(); } };
        return element;
    }

    // Menus

    public sealed record MenuEntry(string Title, Action? Action, string? Symbol = null, Color? Tint = null, bool Checked = false, bool Enabled = true)
    {
        public static readonly MenuEntry Divider = new("-", null);
    }

    public static ContextMenu Menu(IEnumerable<MenuEntry?> entries)
    {
        var menu = new ContextMenu { FontFamily = Theme.Text, FontSize = 13, MaxHeight = 480 };
        foreach (var entry in entries)
        {
            if (entry is null) continue;
            if (ReferenceEquals(entry, MenuEntry.Divider)) { menu.Items.Add(new Separator()); continue; }
            var item = new MenuItem
            {
                // As an element, so an underscore in a name is not read as an access key.
                Header = Label(entry.Title, 13, entry.Tint ?? Theme.Ink, entry.Checked ? FontWeights.Bold : FontWeights.Normal),
                Icon = (entry.Checked ? "checkmark" : entry.Symbol) is { } symbol ? new Icon(symbol, 12, entry.Checked ? Theme.Ink : entry.Tint ?? Theme.InkMuted) { Margin = new Thickness(0, 2, 0, 0) } : null,
                IsEnabled = entry.Enabled
            };
            item.Named(entry.Title);
            item.Click += (_, _) => entry.Action?.Invoke();
            menu.Items.Add(item);
        }
        return menu;
    }

    /// <summary>A button that drops a menu, built when it opens so it is never out of date.</summary>
    public static Button MenuButton(UIElement content, Func<IEnumerable<MenuEntry?>> entries, string name)
    {
        Button button = null!;
        button = Tap(content, () =>
        {
            var menu = Menu(entries());
            (menu.PlacementTarget, menu.Placement, menu.IsOpen) = (button, PlacementMode.Bottom, true);
        }, name);
        return button;
    }

    /// <summary>What a drop-down looks like closed.</summary>
    public static Border SelectBox(params IEnumerable<UIElement?> content) =>
        Box(Row(8, [.. content, Spacer(), new Icon("chevron.up.chevron.down", 9, Theme.InkMuted)]), Theme.Surface, Theme.Radius.Row, 10, 7, Theme.Line);

    // Scrolling

    public static ScrollViewer Scroll(UIElement? content = null) => new()
    {
        Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        Focusable = false, PanningMode = PanningMode.VerticalOnly
    };

    public static FrameworkElement Spinner(double size = 18) => new ProgressBar { IsIndeterminate = true, Width = size * 5, Height = 3, VerticalAlignment = VerticalAlignment.Center };

    // Formatting

    /// <summary>"24 Sep".</summary>
    public static string DayMonth(this DateTime date) => date.ToString("d MMM");
    /// <summary>"24 Sep 2026".</summary>
    public static string DayMonthYear(this DateTime date) => date.ToString("d MMM yyyy");
    /// <summary>"Thursday 24 September".</summary>
    public static string WeekdayDayMonth(this DateTime date) => date.ToString("dddd d MMMM");
    /// <summary>"just now", "5 minutes ago", "yesterday".</summary>
    public static string Ago(DateTime then) => (DateTime.Now - then) switch
    {
        { TotalMinutes: < 1 } => "just now",
        { TotalHours: < 1 } passed => Plural((int)passed.TotalMinutes, "minute") + " ago",
        { TotalDays: < 1 } passed => Plural((int)passed.TotalHours, "hour") + " ago",
        { TotalDays: < 2 } => "yesterday",
        var passed => Plural((int)passed.TotalDays, "day") + " ago"
    };

    public static string Plural(int count, string one, string? many = null) => $"{count} {(count == 1 ? one : many ?? one + "s")}";
    /// <summary>The locale's own percent sign and spacing.</summary>
    public static string Percent(double ratio, int digits = 0) => ratio.ToString("P" + digits);

    /// <summary>Starts work a click asked for. What it could not do is said in the banner.</summary>
    public static async void Run(Task task)
    {
        try { await task; }
        catch (Exception e) { App.Model.ErrorMessage = e.Message; }
    }
}
