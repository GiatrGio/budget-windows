using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Budget.Look;
using Budget.Models;
using Budget.Persistence;

namespace Budget.Screens;

/// <summary>Categories as shares of a month. Uncategorised entries count as a category of their own, with no id.</summary>
internal static class Shares
{
    /// <summary>Biggest first. A category whose refunds outweigh what was spent in it cost nothing this month and is left out.</summary>
    public static List<Share> Spending(IEnumerable<CategoryTotal> totals) =>
        Make([.. totals.Where(t => t.Total.MinorUnits < 0).OrderBy(t => t.Total.MinorUnits)]);

    public static List<Share> Income(IEnumerable<CategoryTotal> totals) =>
        Make([.. totals.Where(t => t.Total.MinorUnits > 0).OrderByDescending(t => t.Total.MinorUnits)]);

    private static List<Share> Make(List<CategoryTotal> totals)
    {
        var whole = totals.Sum(t => Math.Abs(t.Total.MinorUnits));
        return [.. totals.Select(total =>
        {
            var category = App.Model.CategoryById(total.CategoryId);
            return new Share(total.CategoryId, category?.Name ?? "Uncategorised", category?.SymbolName ?? "questionmark", category.Tint(),
                total.Total.Absolute, whole > 0 ? (double)Math.Abs(total.Total.MinorUnits) / whole : 0);
        })];
    }

    public static Money Sum(this IEnumerable<Share> shares, string currency) => new(shares.Sum(s => s.Total.MinorUnits), currency);
}

/// <summary>
/// A category's line in a breakdown. Clicking it unfolds the entries behind its
/// total for the month, which add up to exactly that total.
/// </summary>
internal sealed class BreakdownRow : Border
{
    private readonly Border _line;
    private readonly Decorator _entries = new();
    private readonly Icon _chevron;
    private readonly Share _share;
    private readonly DateTime _month;
    private bool _isOpen;

    public Share Share => _share;

    public BreakdownRow(Share share, DateTime month, double largest, bool isOpen, Action<bool> toggled, bool showsPart = false, Action<bool>? hovered = null)
    {
        (_share, _month) = (share, month);
        _chevron = new Icon("chevron.right", 9, Theme.InkMuted) { RenderTransformOrigin = new Point(.5, .5) };
        var name = Ui.Row(6,
            Ui.Label(share.Name, 12, weight: FontWeights.SemiBold), _chevron, Ui.Spacer(),
            showsPart ? Ui.Figure(share.PartText, 11, Theme.InkMuted, FontWeights.Medium) : null, Ui.Figure(share.Total.Formatted(), 12));
        _line = Ui.Box(Ui.Row(11, Ui.Badge(share.Symbol, share.Color, 30),
            Ui.Column(5, name, new ChunkyProgress(largest > 0 ? share.Value / largest : 0, share.Color, 7)).Grow().Align(y: VerticalAlignment.Center)), radius: 12, padX: 8, padY: 6);
        var button = Ui.Tap(_line, () => { Open(!_isOpen); toggled(_isOpen); }, $"{share.Name}, {share.Total.Formatted()}");
        if (hovered is not null)
        {
            button.MouseEnter += (_, _) => hovered(true);
            button.MouseLeave += (_, _) => hovered(false);
        }
        Child = Ui.Column(0, button, _entries.Pad(49, 0, 8, 0));
        Open(isOpen);
    }

    public bool IsHighlighted { set => _line.Background = (value ? Theme.Sunken : Colors.Transparent).Brush(); }

    public void Open(bool open)
    {
        _isOpen = open;
        _chevron.RenderTransform = new RotateTransform(open ? 90 : 0);
        _line.Tip(open ? "Hide the entries" : $"Show what makes up {_share.Name}");
        if (open) Ui.Run(Load());
        else _entries.Child = null;
    }

    private async Task Load()
    {
        var entries = await App.Model.EntriesIn(_share.Id, _month);
        if (!_isOpen) return;
        _entries.Child = Ui.Box(Ui.Lined(entries.Select(Line)), Theme.Sunken.Fade(.7), 12).Pad(0, 2, 0, 8);
    }

    /// <summary>One entry: when, where, how much. Spending reads as positive, like the total above it.</summary>
    private static UIElement Line(CategoryEntry entry) => Ui.Row(10,
        Ui.Figure(entry.BookingDate.DayMonth(), 11, Theme.InkMuted, FontWeights.Medium).Size(46),
        Ui.Row(6, Ui.Label(entry.Name, 12), entry.IsCombined ? new Icon("link", 9, Theme.InkMuted) : null).Grow()
            .Tip(entry.IsCombined ? "Combined with the paybacks for it, and shown at what it cost you in the end" : null),
        Ui.Figure(entry.Amount.IsDebit ? entry.Amount.Absolute.Formatted() : "+" + entry.Amount.Formatted(), 12, entry.Amount.IsDebit ? Theme.Ink : Theme.Positive)).Pad(10, 6);
}

/// <summary>Month navigation shared by Overview and Budgets.</summary>
internal static class MonthStepper
{
    public static bool IsCurrent(DateTime month) => month >= DateTime.Now.StartOfMonth();

    public static UIElement Make(DateTime month, Action<DateTime> pick, bool allowsFuture = false) => Ui.Row(6,
        Ui.Quiet(null, () => pick(month.AddMonths(-1)), symbol: "chevron.left").Named("Previous month"),
        Ui.Quiet("Today", () => pick(DateTime.Now.StartOfMonth()), enabled: month != DateTime.Now.StartOfMonth()),
        Ui.Quiet(null, () => pick(month.AddMonths(1)), symbol: "chevron.right", enabled: allowsFuture || !IsCurrent(month)).Named("Next month"));

    /// <summary>Shows the month it is on; the label doubles as the way back to the current one.</summary>
    public static UIElement Inline(DateTime month, DateTime? earliest, Action<DateTime> pick)
    {
        var name = Ui.Label(month.CompactMonth(), 12, weight: FontWeights.SemiBold).Centered();
        name.MinWidth = 66;
        var back = Ui.Tap(name, () => pick(DateTime.Now.StartOfMonth()), "Back to this month").Tip("Back to this month");
        back.IsHitTestVisible = !IsCurrent(month);
        Button Step(int by, string symbol, bool enabled, string tip)
        {
            var button = Ui.Tap(new Border { Child = new Icon(symbol, 10, Theme.Ink), Width = 22, Height = 22, Background = Brushes.Transparent }, () => pick(month.AddMonths(by)), tip).Tip(tip);
            button.IsEnabled = enabled;
            return button;
        }
        return Ui.Capsule(Ui.Row(1, Step(-1, "chevron.left", earliest is not { } first || month > first, "Previous month"), back, Step(1, "chevron.right", !IsCurrent(month), "Next month")), Theme.Sunken, 3, 3)
            .Align(y: VerticalAlignment.Center);
    }
}

/// <summary>
/// The month as a calendar, one square per day with what was spent on it, shaded
/// so the heavy days stand out. The shading follows a log scale: a single
/// €20,000 day would otherwise wash every ordinary lunch out to nothing.
/// </summary>
internal static class SpendingCalendar
{
    /// <summary>Past this the cells turn into tiles and the grid stops reading as a calendar.</summary>
    private const double MaxGridWidth = 540;

    public static UIElement Make(DateTime month, IReadOnlyList<DayTotal> days, string currency, Action<DateTime> pick)
    {
        var format = System.Globalization.CultureInfo.CurrentCulture.DateTimeFormat;
        var first = (int)format.FirstDayOfWeek;

        Button Arrow(string symbol, int by, string tip, bool enabled)
        {
            var button = Ui.Tap(new Border { Child = new Icon(symbol, 14, Theme.Ink), Width = 30, Height = 30, Background = Brushes.Transparent }, () => pick(month.AddMonths(by)), tip).Tip(tip);
            button.IsEnabled = enabled;
            return button;
        }
        var header = Ui.Row(8, Arrow("chevron.left", -1, "Previous month", true), Ui.Label(month.MonthTitle(), 21, weight: FontWeights.SemiBold).Centered().Grow(),
            Arrow("chevron.right", 1, "Next month", !MonthStepper.IsCurrent(month)));

        var weekdays = Ui.Fill(new Tiles { Columns = 7, Spacing = 8 }, Enumerable.Range(0, 7).Select(i =>
            Ui.Label(format.AbbreviatedDayNames[(first + i) % 7].ToUpper(), 11, Theme.InkMuted.Fade(.75), FontWeights.SemiBold).Centered()));

        var totals = days.GroupBy(d => d.Day.StartOfDay()).ToDictionary(g => g.Key, g => g.First());
        var busiest = days.Count == 0 ? 0 : days.Max(d => d.Spent.MinorUnits) / 100.0;
        var blanks = ((int)month.DayOfWeek - first + 7) % 7;
        var cells = Enumerable.Range(0, blanks).Select(_ => (UIElement)new Border())
            .Concat(Enumerable.Range(0, DateTime.DaysInMonth(month.Year, month.Month)).Select(i =>
            {
                var date = month.AddDays(i);
                return Cell(date, totals.GetValueOrDefault(date), currency, busiest);
            }));
        var grid = Ui.Fill(new Tiles { Columns = 7, Spacing = 8, Square = true }, cells);

        var column = Ui.Column(18, header, Ui.Column(12, weekdays, grid));
        column.MaxWidth = MaxGridWidth;
        return Ui.Card(column.Top());
    }

    private static UIElement Cell(DateTime date, DayTotal? total, string currency, double busiest)
    {
        var isFuture = date > DateTime.Now;
        var isToday = date == DateTime.Now.StartOfDay();
        var spent = total?.Spent.MinorUnits ?? 0;
        var received = total?.Received is { MinorUnits: > 0 } money ? money : (Money?)null;
        var strength = spent > 0 && busiest > 0 ? Math.Min(1, Math.Log(1 + spent / 100.0) / Math.Log(1 + busiest)) : 0;

        var ink = isFuture ? Theme.InkMuted.Fade(.45) : spent > 0 ? Theme.Ink : Theme.InkMuted.Fade(.8);
        var amount = (total?.Spent ?? Money.Zero(currency)).Compact();
        var number = Ui.Label($"{date.Day}", 15, isFuture ? Theme.InkMuted.Fade(.6) : spent > 0 ? Theme.Ink.Fade(.75) : Theme.InkMuted, isToday ? FontWeights.Bold : FontWeights.Normal).Middle();
        // Segoe's own line spacing is too roomy for a cell this small.
        TextBlock Tight(TextBlock text, double height)
        {
            (text.LineHeight, text.LineStackingStrategy) = (height, LineStackingStrategy.BlockLineHeight);
            return text;
        }
        // The date keeps its size in every cell; only the amounts give way.
        var content = Ui.Column(0, Tight(number, 18),
            received is { } income ? Ui.Shrinking(Tight(Ui.Figure("+" + income.Compact(), 9.5, Theme.Positive), 11.5), HorizontalAlignment.Center) : null,
            Ui.Shrinking(Tight(Ui.Figure(amount, received is null ? 14 : 9.5, ink, received is null ? FontWeights.Bold : FontWeights.SemiBold), received is null ? 17.5 : 11.5), HorizontalAlignment.Center));
        var box = Ui.Box(Ui.Shrinking(content, HorizontalAlignment.Center), isFuture ? Theme.Surface : spent > 0 ? Theme.Violet.Fade(.10 + .34 * strength) : Theme.Sunken, 12, 2, 2, isFuture ? Theme.Line : null, 1.5);

        var day = date.WeekdayDayMonth();
        var said = total is null
            ? isFuture ? day : $"{day}: nothing spent"
            : $"{day}: spent {total.Spent.Formatted()}" + (received is { } r ? $", received {r.Formatted()}" : "");
        return box.Tip(said).Named(said);
    }
}
