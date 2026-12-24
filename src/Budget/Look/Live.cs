using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace Budget.Look;

/// <summary>
/// A part of a screen that is thrown away and built again when something it
/// shows changes. What is around it, a text box being typed in or a scroll
/// position, is left alone.
/// </summary>
internal sealed class Live : Decorator
{
    private readonly Func<UIElement?> _build;

    public Live(Func<UIElement?> build)
    {
        _build = build;
        Refresh();
    }

    public void Refresh() => Child = _build();
}

/// <summary>Something made of live parts that follow the app model: a screen, a sheet, the sidebar.</summary>
internal abstract class Surface : ContentControl
{
    private readonly List<Live> _parts = [];
    private bool _isPending;

    protected static AppModel Model => App.Model;

    /// <summary>The parts of the model this shows.</summary>
    protected virtual Slice Watches => Slice.Ledger;

    protected Surface()
    {
        Focusable = false;
        IsTabStop = false;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        Loaded += (_, _) => { Model.Changed -= OnModelChanged; Model.Changed += OnModelChanged; };
        Unloaded += (_, _) => Model.Changed -= OnModelChanged;
    }

    protected Live Part(Func<UIElement?> build)
    {
        var part = new Live(build);
        _parts.Add(part);
        return part;
    }

    /// <summary>Redraws every live part once, however many things changed in the meantime.</summary>
    protected void Update()
    {
        if (_isPending) return;
        _isPending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
        {
            _isPending = false;
            foreach (var part in _parts) part.Refresh();
            Updated();
        });
    }

    protected virtual void Updated() { }

    /// <summary>The model changed; a screen with figures of its own loads them again here.</summary>
    protected virtual void ModelChanged(Slice slice) => Update();

    private void OnModelChanged(Slice slice)
    {
        if ((slice & Watches) != 0) ModelChanged(slice);
    }
}

/// <summary>
/// A page: a big uppercase title, controls on the right, and a body. Every
/// screen uses it so the rhythm stays identical.
/// </summary>
internal abstract class Page : Surface
{
    protected void Compose(string title, Func<string?> subtitle, Func<UIElement?>? controls, UIElement body)
    {
        var heading = Ui.Column(1, Ui.Display(title, 32), Part(() => subtitle() is { } text ? Ui.Muted(text, 12) : null));
        var header = Ui.Row(12, heading.Grow(), controls is null ? null : Part(controls).Bottom()).Pad(Theme.Space.Page, 34, Theme.Space.Page, 18);
        var grid = new Grid { RowDefinitions = { new RowDefinition { Height = GridLength.Auto }, new RowDefinition() } };
        Grid.SetRow(body, 1);
        grid.Children.Add(header);
        grid.Children.Add(body);
        Content = grid;
    }

    /// <summary>A scrolling body with the page's margins, whose contents are rebuilt as things change.</summary>
    protected ScrollViewer ScrollingPart(Func<UIElement?> build) => Ui.Scroll(Part(build).Pad(Theme.Space.Page, 0, Theme.Space.Page, Theme.Space.Page));

    /// <summary>One empty-state treatment for the whole app, so "nothing here yet" always looks deliberate.</summary>
    public static UIElement Empty(string symbol, Color tint, string title, string message, string? action = null, Action? run = null, string? second = null, Action? runSecond = null)
    {
        var text = Ui.Label(message, 13, Theme.InkMuted, wrap: true).Centered();
        text.MaxWidth = 360;
        return Ui.Column(14,
            Ui.Badge(symbol, tint, 58),
            Ui.Column(6, Ui.Heading(title, 17).Middle(), text),
            action is null ? null : Ui.Loud(action, tint, run!).Middle().Pad(0, 4, 0, 0),
            second is null ? null : Ui.Quiet(second, runSecond!, Theme.InkMuted).Middle()).Middle().Pad(40, 40);
    }
}
