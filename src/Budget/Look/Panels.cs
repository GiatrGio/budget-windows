using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Budget.Look;

/// <summary>
/// Children in a row or a column with even spacing. Children marked to grow
/// share whatever the others leave, in proportion to their weight, and are the
/// ones to give way when there is too little.
/// </summary>
internal sealed class Stack : Panel
{
    public Orientation Orientation { get; init; } = Orientation.Vertical;
    public double Spacing { get; init; }

    private static readonly DependencyProperty GrowProperty =
        DependencyProperty.RegisterAttached("Grow", typeof(double), typeof(Stack), new PropertyMetadata(0.0));

    public static void SetGrow(UIElement element, double weight) => element.SetValue(GrowProperty, weight);
    private static double Grow(UIElement element) => (double)element.GetValue(GrowProperty);

    private bool IsRow => Orientation == Orientation.Horizontal;
    private double Along(Size size) => IsRow ? size.Width : size.Height;
    private double Across(Size size) => IsRow ? size.Height : size.Width;
    private Size Make(double along, double across) => IsRow ? new Size(along, across) : new Size(across, along);

    private List<UIElement> Shown => [.. InternalChildren.Cast<UIElement>().Where(c => c.Visibility != Visibility.Collapsed)];

    protected override Size MeasureOverride(Size available)
    {
        var children = Shown;
        var gaps = Spacing * Math.Max(0, children.Count - 1);
        double used = gaps, across = 0, weights = 0;
        foreach (var child in children)
        {
            if (Grow(child) is > 0 and var weight) { weights += weight; continue; }
            child.Measure(Make(IsRow ? Math.Max(0, Along(available) - used) : double.PositiveInfinity, Across(available)));
            used += Along(child.DesiredSize);
            across = Math.Max(across, Across(child.DesiredSize));
        }
        if (weights > 0)
        {
            var endless = double.IsInfinity(Along(available));
            var left = Math.Max(0, Along(available) - used);
            foreach (var child in children.Where(c => Grow(c) > 0))
            {
                child.Measure(Make(endless ? double.PositiveInfinity : left * Grow(child) / weights, Across(available)));
                used += Along(child.DesiredSize);
                across = Math.Max(across, Across(child.DesiredSize));
            }
        }
        return Make(double.IsInfinity(Along(available)) ? used : Math.Min(used, Along(available)), across);
    }

    protected override Size ArrangeOverride(Size final)
    {
        var children = Shown;
        var gaps = Spacing * Math.Max(0, children.Count - 1);
        var weights = children.Sum(Grow);
        var left = Math.Max(0, Along(final) - gaps - children.Where(c => Grow(c) == 0).Sum(c => Along(c.DesiredSize)));
        double at = 0;
        foreach (var child in children)
        {
            var length = Grow(child) > 0 ? left * Grow(child) / weights : Along(child.DesiredSize);
            child.Arrange(IsRow ? new Rect(at, 0, length, final.Height) : new Rect(0, at, final.Width, length));
            at += length + Spacing;
        }
        return final;
    }
}

/// <summary>Equal cells: a fixed number of columns, or as many as fit at a least width.</summary>
internal sealed class Tiles : Panel
{
    public int Columns { get; init; }
    public double MinCellWidth { get; init; }
    public double Spacing { get; init; } = 8;
    public double RowSpacing { get; init; } = double.NaN;
    /// <summary>Cells as tall as they are wide.</summary>
    public bool Square { get; init; }

    private double Gap => double.IsNaN(RowSpacing) ? Spacing : RowSpacing;

    private int ColumnsFor(double width) =>
        Columns > 0 ? Columns
        : double.IsInfinity(width) ? Math.Max(1, InternalChildren.Count)
        : Math.Max(1, (int)((width + Spacing) / (MinCellWidth + Spacing)));

    protected override Size MeasureOverride(Size available)
    {
        var columns = ColumnsFor(available.Width);
        var width = double.IsInfinity(available.Width) ? MinCellWidth : Math.Max(0, (available.Width - Spacing * (columns - 1)) / columns);
        foreach (UIElement child in InternalChildren) child.Measure(new Size(width, Square ? width : double.PositiveInfinity));
        var rows = RowHeights(columns, width);
        return new Size(width * columns + Spacing * (columns - 1), rows.Sum() + Gap * Math.Max(0, rows.Count - 1));
    }

    protected override Size ArrangeOverride(Size final)
    {
        var columns = ColumnsFor(final.Width);
        var width = Math.Max(0, (final.Width - Spacing * (columns - 1)) / columns);
        var rows = RowHeights(columns, width);
        double y = 0;
        for (var i = 0; i < InternalChildren.Count; i++)
        {
            var height = rows[i / columns];
            InternalChildren[i].Arrange(new Rect(i % columns * (width + Spacing), y, width, height));
            if (i % columns == columns - 1) y += height + Gap;
        }
        return final;
    }

    private List<double> RowHeights(int columns, double width) =>
        [.. InternalChildren.Cast<UIElement>().Chunk(columns).Select(row => Square ? width : row.Max(c => c.DesiredSize.Height))];
}

/// <summary>A border that keeps what is inside it within its rounded corners.</summary>
internal sealed class ClippedBorder : Border
{
    protected override Size ArrangeOverride(Size finalSize)
    {
        var size = base.ArrangeOverride(finalSize);
        if (Child is { } child)
        {
            var radius = Math.Max(0, CornerRadius.TopLeft - BorderThickness.Left);
            child.Clip = new RectangleGeometry(new Rect(child.RenderSize), radius, radius);
        }
        return size;
    }
}

/// <summary>Thick rounded progress bar. Overspend turns it red and fills it, rather than being silently clamped.</summary>
internal sealed class ChunkyProgress : FrameworkElement
{
    private readonly double _value;
    private readonly Color _tint;

    public ChunkyProgress(double value, Color tint, double height = 10)
    {
        (_value, _tint, Height) = (value, tint, height);
        MinWidth = 20;
    }

    protected override void OnRender(DrawingContext context)
    {
        var radius = ActualHeight / 2;
        context.DrawRoundedRectangle(Theme.Sunken.Brush(), null, new Rect(RenderSize), radius, radius);
        if (!(_value > 0)) return;
        var width = Math.Max(ActualHeight, ActualWidth * Math.Min(_value, 1));
        context.DrawRoundedRectangle((_value > 1 ? Theme.Alert : _tint).Brush(), null, new Rect(0, 0, width, ActualHeight), radius, radius);
    }
}
