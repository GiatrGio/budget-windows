using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;

namespace Budget.Look;

/// <summary>
/// Something to fill in or decide on, shown over the window with the rest
/// dimmed, as Windows' own content dialogs are. Escape closes it; Enter does
/// its main action.
/// </summary>
internal abstract class Sheet : Surface
{
    private readonly TaskCompletionSource _closed = new();

    public double SheetWidth { get; protected init; } = 460;
    public double SheetHeight { get; protected init; } = 620;

    /// <summary>What Enter does; null while it cannot be done yet.</summary>
    protected virtual Action? DefaultAction => null;
    public void RunDefault() => DefaultAction?.Invoke();

    public Task WhenClosed => _closed.Task;
    public event Action<Sheet>? CloseRequested;
    public bool IsClosed => _closed.Task.IsCompleted;

    public void Close()
    {
        if (IsClosed) return;
        CloseRequested?.Invoke(this);
        _closed.TrySetResult();
    }

    /// <summary>A live part for a piece several sheets share.</summary>
    public Live Live(Func<UIElement?> build) => Part(build);

    /// <summary>Header, scrolling body and a footer bar, the shape every sheet has.</summary>
    protected void Compose(UIElement header, UIElement body, Func<UIElement> footer, bool scrolls = true)
    {
        var bar = Ui.Box(Part(footer), Theme.Surface.Fade(.6), 0, Theme.Space.Page, 18);
        bar.BorderBrush = Theme.Line.Brush();
        bar.BorderThickness = new Thickness(0, 1, 0, 0);
        var middle = scrolls ? Ui.Scroll(body) : body;
        Content = Ui.Column(0, header, middle.Grow(), bar);
    }

    protected Stack Header(string title, string? explanation, double size = 24, UIElement? badge = null) =>
        Ui.Row(14, badge,
            Ui.Column(3, Ui.Display(title, size), explanation is null ? null : Ui.Muted(explanation, 11, wrap: true)).Grow().Top(),
            Ui.CloseButton(Close)).Pad(Theme.Space.Page, 22, Theme.Space.Page, 14);

    protected static Stack Body(double spacing, params IEnumerable<UIElement?> children) =>
        Ui.Column(spacing, children).Pad(Theme.Space.Page, 6, Theme.Space.Page, Theme.Space.Page);

    protected Button Cancel(string title = "Cancel") => Ui.Quiet(title, Close, Theme.InkMuted);

    /// <summary>Runs a save and closes, unless it could not be done, in which case the banner says why.</summary>
    protected async Task SaveAndClose(Task work)
    {
        Model.ErrorMessage = null;
        await work;
        if (Model.ErrorMessage is null) Close();
    }
}

/// <summary>A question with a few answers.</summary>
internal sealed class Question : Sheet
{
    protected override Slice Watches => Slice.None;
    private readonly Action? _default;
    protected override Action? DefaultAction => _default;

    public sealed record Answer(string Title, bool IsMain = false, bool IsDestructive = false);

    public int? Picked { get; private set; }

    private Question(string title, string message, Answer[] answers)
    {
        SheetWidth = 440;
        SheetHeight = double.NaN;
        void Pick(int index) { Picked = index; Close(); }
        var buttons = answers.Select((answer, i) =>
            answer.IsMain ? Ui.Loud(answer.Title, answer.IsDestructive ? Theme.Alert : Theme.Ink, () => Pick(i)) : Ui.Quiet(answer.Title, () => Pick(i)));
        // Enter never deletes anything.
        if (Array.FindIndex(answers, a => a is { IsMain: true, IsDestructive: false }) is >= 0 and var main) _default = () => Pick(main);
        var bar = Ui.Box(answers.Length > 1
            ? Ui.Column(8, buttons.Append(Cancel()).Select(b => b.Align(HorizontalAlignment.Stretch)))
            : Ui.Row(8, [Ui.Spacer(), Cancel(), .. buttons]), Theme.Surface.Fade(.6), 0, 24, 18);
        bar.BorderBrush = Theme.Line.Brush();
        bar.BorderThickness = new Thickness(0, 1, 0, 0);
        var heading = Ui.Label(title, 18, weight: FontWeights.Bold, wrap: true);
        Content = Ui.Column(0, Ui.Column(8, heading, Ui.Label(message, 13, Theme.InkMuted, wrap: true)).Pad(24, 22), bar);
    }

    /// <summary>Which answer was picked, or null for none of them.</summary>
    public static async Task<int?> Ask(string title, string message, params Answer[] answers)
    {
        var question = new Question(title, message, answers);
        await App.Window.Present(question);
        return question.Picked;
    }

    public static async Task<bool> Confirm(string title, string message, string action, bool destructive = true) =>
        await Ask(title, message, new Answer(action, IsMain: true, IsDestructive: destructive)) is not null;
}

/// <summary>Holds the open sheets, one over the other.</summary>
internal sealed class SheetStack : Grid
{
    private sealed record Layer(Sheet Sheet, Grid Element, IInputElement? FocusBefore);
    private readonly List<Layer> _layers = [];

    public Sheet? Top => _layers.LastOrDefault()?.Sheet;

    public Task Present(Sheet sheet)
    {
        var card = new ClippedBorder
        {
            Child = sheet, CornerRadius = new CornerRadius(12), Background = Wash.Over(Theme.Canvas), BorderBrush = Theme.Line.Brush(), BorderThickness = new Thickness(1)
        };
        // The shadow sits on a plate of its own: on the card it would blur the text.
        var plate = new Border { CornerRadius = new CornerRadius(12), Background = Theme.Canvas.Brush(), Effect = new DropShadowEffect { BlurRadius = 42, ShadowDepth = 10, Direction = 270, Opacity = .28 } };
        var holder = Ui.Fill(new Grid { Width = sheet.SheetWidth, Margin = new Thickness(0, 40, 0, 24), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = double.IsNaN(sheet.SheetHeight) ? VerticalAlignment.Center : VerticalAlignment.Stretch }, [plate, card]);
        if (!double.IsNaN(sheet.SheetHeight)) holder.MaxHeight = sheet.SheetHeight;
        var smoke = new Border { Background = Colors.Black.Fade(Theme.IsDark ? .5 : .3).Brush() };
        var layer = Ui.Fill(new Grid(), [smoke, holder]);
        KeyboardNavigation.SetTabNavigation(holder, KeyboardNavigationMode.Cycle);
        KeyboardNavigation.SetControlTabNavigation(holder, KeyboardNavigationMode.Cycle);
        KeyboardNavigation.SetDirectionalNavigation(holder, KeyboardNavigationMode.Contained);

        var entry = new Layer(sheet, layer, Keyboard.FocusedElement);
        _layers.Add(entry);
        Children.Add(layer);
        sheet.CloseRequested += _ => Remove(entry);
        if (SystemParameters.ClientAreaAnimation) layer.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120)));
        // Once laid out: the first field, or failing that whatever can take the keyboard.
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () =>
        {
            if (FirstField(sheet) is { } field) { field.Focus(); field.SelectAll(); }
            else sheet.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        });
        return sheet.WhenClosed;
    }

    /// <summary>Everything closes when the screens behind are rebuilt.</summary>
    public void CloseAll()
    {
        foreach (var layer in _layers.ToArray().Reverse()) layer.Sheet.Close();
    }

    private void Remove(Layer layer)
    {
        _layers.Remove(layer);
        Children.Remove(layer.Element);
        layer.FocusBefore?.Focus();
    }

    private static TextBox? FirstField(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is TextBox { IsVisible: true, IsReadOnly: false } box) return box;
            if (FirstField(child) is { } found) return found;
        }
        return null;
    }
}

/// <summary>The soft wash behind everything: Budget's is a mint bloom from the top.</summary>
internal static class Wash
{
    public static Brush Over(Color canvas)
    {
        var bloom = new RadialGradientBrush(Blend(canvas, Theme.Bloom, .9), canvas)
        {
            MappingMode = BrushMappingMode.RelativeToBoundingBox, Center = new Point(.5, 0), GradientOrigin = new Point(.5, 0), RadiusX = .62, RadiusY = .8
        };
        bloom.Freeze();
        return bloom;
    }

    private static Color Blend(Color under, Color over, double amount) => Color.FromRgb(
        (byte)(under.R + (over.R - under.R) * amount), (byte)(under.G + (over.G - under.G) * amount), (byte)(under.B + (over.B - under.B) * amount));
}
