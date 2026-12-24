using System.IO;
using System.Windows;
using System.Windows.Media;

namespace Budget.Look;

/// <summary>
/// One of the app's icons, by the name the database stores for it. Drawn from
/// Microsoft's Fluent UI System Icons; see tools/make-icons.py.
/// </summary>
internal sealed class Icon : FrameworkElement
{
    private static readonly Dictionary<string, (double Size, string Path)> Paths = ReadPaths();
    private static readonly Dictionary<string, Geometry> Shapes = [];

    /// <summary>Signs Fluent has no icon for: strokes on a 20-unit grid, cut out of a disc or drawn as they are.</summary>
    private static readonly Dictionary<string, (bool OnDisc, string Strokes)> Drawn = new()
    {
        ["eurosign.circle.fill"] = (true, "M 13.2 6.9 A 4.1 4.1 0 1 0 13.2 13.1 M 5.7 9 H 11 M 5.7 11 H 10.5"),
        ["dollarsign.circle.fill"] = (true, "M 12.6 7.6 C 12.2 6.5 11.2 6 10 6 C 8.4 6 7.4 6.8 7.4 7.9 C 7.4 10.6 12.7 9.3 12.7 12.1 C 12.7 13.3 11.6 14 10 14 C 8.8 14 7.7 13.5 7.3 12.4 M 10 4.6 V 15.4"),
        ["bitcoinsign.circle.fill"] = (true, "M 8 6 H 10.8 A 2 2 0 0 1 10.8 10 H 8 M 10.8 10 H 11.2 A 2 2 0 0 1 11.2 14 H 8 V 6 M 9 4.5 V 6 M 11 4.5 V 6 M 9 14 V 15.5 M 11 14 V 15.5"),
        ["parkingsign.circle.fill"] = (true, "M 8.2 14.4 V 5.8 H 10.8 A 2.6 2.6 0 0 1 10.8 11 H 8.2"),
        ["percent"] = (false, "M 5 15 L 15 5 M 6.4 4.2 A 2.2 2.2 0 1 0 6.41 4.2 M 13.6 11.4 A 2.2 2.2 0 1 0 13.61 11.4"),
        ["chart.xyaxis.line"] = (false, "M 2.8 3 V 16.8 H 17.4 M 6 12.8 L 9 8.6 L 12 11.2 L 16.6 5.4"),
        ["circle"] = (false, "M 10 2.8 A 7.2 7.2 0 1 0 10.01 2.8"),
        ["exclamationmark"] = (false, "M 10 3.5 V 11.5 M 10 15.6 V 15.7")
    };

    public string Symbol { get; }
    public Color Color { get; }

    /// <param name="size">The font size the Mac app draws the symbol at. The box is a little larger, as SF Symbols are.</param>
    public Icon(string symbol, double size, Color color)
    {
        (Symbol, Color) = (symbol, color);
        Width = Height = Math.Round(size * 1.35);
        IsHitTestVisible = false;
        VerticalAlignment = VerticalAlignment.Center;
        HorizontalAlignment = HorizontalAlignment.Center;
    }

    /// <summary>Names asked for that there is no icon for. The screen test expects none.</summary>
    internal static readonly HashSet<string> Missing = [];

    public static bool Exists(string symbol) => Paths.ContainsKey(symbol) || Drawn.ContainsKey(symbol);

    protected override void OnRender(DrawingContext context)
    {
        context.PushTransform(new ScaleTransform(ActualWidth, ActualHeight));
        context.DrawGeometry(Color.Brush(), null, Shape(Symbol));
        context.Pop();
    }

    /// <summary>The icon's outline in a one-by-one box.</summary>
    private static Geometry Shape(string symbol)
    {
        if (Shapes.TryGetValue(symbol, out var shape)) return shape;
        double size = 20;
        if (Drawn.TryGetValue(symbol, out var drawn))
        {
            var pen = new Pen(Brushes.Black, drawn.OnDisc ? 1.5 : 1.8) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            Geometry strokes = Geometry.Parse(drawn.Strokes).GetWidenedPathGeometry(pen, 0.01, ToleranceType.Absolute);
            shape = drawn.OnDisc
                ? new CombinedGeometry(GeometryCombineMode.Exclude, new EllipseGeometry(new Point(10, 10), 8, 8), strokes)
                : strokes.Clone();
        }
        else
        {
            // An icon from a newer database still shows as something.
            if (!Paths.TryGetValue(symbol, out var found)) { Missing.Add(symbol); found = Paths["tag.fill"]; }
            (size, var path) = found;
            shape = Geometry.Parse("F1 " + path).Clone();
        }
        shape.Transform = new ScaleTransform(1 / size, 1 / size);
        shape.Freeze();
        return Shapes[symbol] = shape;
    }

    private static Dictionary<string, (double, string)> ReadPaths()
    {
        using var stream = typeof(Icon).Assembly.GetManifestResourceStream("icons.txt")!;
        using var reader = new StreamReader(stream);
        var paths = new Dictionary<string, (double, string)>();
        while (reader.ReadLine() is { } line)
        {
            var parts = line.Split('|');
            paths[parts[0]] = (double.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture), parts[2]);
        }
        return paths;
    }
}
