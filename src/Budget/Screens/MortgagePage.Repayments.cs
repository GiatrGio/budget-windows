using System.Windows;
using System.Windows.Media;
using Budget.Look;
using Budget.Models;
using Budget.Sheets;

namespace Budget.Screens;

/// <summary>
/// Money put into the mortgage on top of the monthly payment: what went in, who
/// it came from, what it bought, and how much more can go in this year without
/// a penalty.
/// </summary>
internal sealed partial class MortgagePage
{
    private const int RepaymentsShown = 8;
    private bool _showsAllRepayments;

    private IEnumerable<UIElement?> RepaymentCards() =>
        [RepaidEarly(), _snapshot.Allowances.FirstOrDefault(a => a.Year == _snapshot.ThisMonth.Year) is { } allowance ? PenaltyFree(allowance) : null, RepaymentHistory()];

    private UIElement RepaidEarly()
    {
        var count = _snapshot.Repayments.Count;
        var ratio = $"{MortgageMath.Round(Projection.RatioA * 100)}/{MortgageMath.Round(Projection.RatioB * 100)}";
        return Ui.Card(Ui.Column(16,
            Ui.Row(12, Ui.Column(8, Ui.Section("Repaid early"), Ui.Shrinking(Ui.Display(Cash(Projection.ActualExtraTotal), 40))).Grow(),
                Ui.Loud("Log a repayment", MortgageStyle.Tint, () => Ui.Run(App.Window.Present(new RepaymentSheet(null, Mortgage))), "plus").Top()),
            Ui.Row(8, Ui.Chip(count == 0 ? "Nothing logged yet" : Ui.Plural(count, "repayment"), Theme.InkMuted, "list.bullet"),
                _snapshot.LoggedInterestSaved > 1 ? Ui.Chip($"{Cash(_snapshot.LoggedInterestSaved)} interest avoided", Theme.Positive, "arrow.down.right", filled: true) : null,
                _snapshot.LoggedMonthsSaved > 0 ? Ui.Chip($"{MortgageFormat.Duration(_snapshot.LoggedMonthsSaved)} sooner", Theme.InkMuted, "calendar.badge.checkmark") : null),
            Projection.ActualExtraTotal > 0 ? MortgagePieces.SplitBar(Mortgage, Projection.ActualExtraA, Projection.ActualExtraB) : null,
            Ui.Muted($"Money put into the mortgage on top of the monthly payment. It lands in the month it went in: repaid by one of you, all of its equity is theirs; repaid by both, it splits {ratio} like every payment does.", wrap: true)), Theme.Space.Card + 4);
    }

    private UIElement PenaltyFree(MortgageMath.Allowance allowance)
    {
        var over = allowance.Excess > .5;
        var others = _snapshot.Allowances.Where(a => a.Excess > .5 && a.Year != allowance.Year).ToList();
        return Ui.Card(Ui.Column(14,
            Ui.Row(12, Ui.CardHeading($"Penalty-free in {allowance.Year}", $"{MortgageFormat.Rate(Mortgage.PenaltyFreePercent)} of the {Cash(Projection.MortgageAmount)} borrowed can go in early each calendar year without a fee.").Grow(),
                Ui.Figure(over ? $"{Cash(allowance.Excess)} over" : $"{Cash(allowance.Remaining)} left", 18, over ? Theme.Alert : Theme.Positive, FontWeights.Bold).Top()),
            new AllowanceBar(allowance) { Height = 12 },
            Ui.Row(16, Ui.Legend(MortgageStyle.Tint, $"{Cash(allowance.Logged)} logged"), Ui.Legend(MortgageStyle.Tint.Fade(.4), $"{Cash(allowance.Planned)} planned"), Ui.Spacer(), Ui.Figure($"of {Cash(allowance.Limit)}", 11, Theme.InkMuted, FontWeights.Medium)),
            others.Count == 0 ? null : Ui.Box(Ui.Column(6, others.Select(year => OutcomeLine("exclamationmark.triangle.fill", Theme.Alert, $"{year.Year}: {Cash(year.Used)} planned, {Cash(year.Excess)} over the penalty-free {Cash(year.Limit)}."))), Theme.Alert.Fade(.08), Theme.Radius.Row, 12, 12),
            Ui.Muted("Most Dutch lenders allow 10% a year; check your offer and set yours under Edit plan. Past the allowance, the lender can charge boeterente on the rest while the rate is fixed.", wrap: true)));
    }

    /// <summary>An icon, and a sentence that may bold its figures.</summary>
    public static UIElement OutcomeLine(string symbol, Color tint, string text) => Ui.Row(8, new Icon(symbol, 12, tint).Top().Pad(0, 2, 0, 0), Ui.Rich(text).Grow());

    private UIElement RepaymentHistory()
    {
        // Newest first, as a history reads.
        var history = _snapshot.Repayments.OrderByDescending(r => r.Date).ThenByDescending(r => r.CreatedAt).ToList();
        if (history.Count == 0)
        {
            var text = Ui.Muted("Nothing logged yet. Log a repayment and it shows up in the balance, the schedule and who owns what.", 12, wrap: true).Centered();
            text.MaxWidth = 360;
            return Ui.Card(Ui.Column(8, Ui.Section("History"), Ui.Column(10, new Icon("tray", 26, Theme.InkMuted.Fade(.6)).Align(HorizontalAlignment.Center), text).Pad(0, 24)));
        }
        return Ui.Card(Ui.Column(8, Ui.Row(8, Ui.Section("History").Grow(), Ui.Muted($"{history.Count} logged", 10)).Pad(0, 0, 0, 4),
            Ui.Column(0, history.Take(_showsAllRepayments ? int.MaxValue : RepaymentsShown).Select(RepaymentRow)),
            history.Count > RepaymentsShown ? HoldingsPage.More(_showsAllRepayments, history.Count, MortgageStyle.Tint, () => { _showsAllRepayments = !_showsAllRepayments; Update(); }) : null));
    }

    private UIElement RepaymentRow(MortgageRepayment repayment)
    {
        var mortgage = Mortgage;
        void Edit() => Ui.Run(App.Window.Present(new RepaymentSheet(repayment, mortgage)));
        // The payer's colour; both colours for one the two split.
        var marker = Ui.Box(null, MortgageStyle.Of(repayment.Payer), 2).Size(4, 30);
        if (repayment.Payer == Payer.Split) marker.Background = new LinearGradientBrush(MortgageStyle.PartnerA, MortgageStyle.PartnerB, 90);
        var pencil = Ui.RoundButton("pencil", "Edit this repayment", Edit).Faded(0);
        pencil.IsKeyboardFocusedChanged += (_, e) => pencil.Opacity = (bool)e.NewValue ? 1 : 0;
        return Ui.Hovering(Ui.Box(Ui.Row(12, marker,
            Ui.Column(1, Ui.Row(0, Ui.Label(mortgage.NameOf(repayment.Payer), 12, weight: FontWeights.SemiBold), string.IsNullOrEmpty(repayment.Note) ? null : Ui.Muted($" — {repayment.Note}", 12)), Ui.Muted(repayment.Date.DayMonthYear(), 10)).Align(y: VerticalAlignment.Center).Grow(),
            pencil, Ui.Figure(Cash(repayment.Amount.MajorUnits), 13, weight: FontWeights.Bold)), radius: 10, padX: 8, padY: 7), Theme.Sunken.Fade(.55), inside => pencil.Opacity = inside ? 1 : 0).OnDoubleClick(Edit);
    }

    /// <summary>Logged and planned against the year's limit, with a red line where the allowance runs out.</summary>
    private sealed class AllowanceBar(MortgageMath.Allowance allowance) : FrameworkElement
    {
        protected override void OnRender(DrawingContext context)
        {
            var (width, height) = (ActualWidth, ActualHeight);
            var scale = Math.Max(1, Math.Max(allowance.Limit, allowance.Used));
            context.PushClip(new RectangleGeometry(new Rect(0, 0, width, height), height / 2, height / 2));
            context.DrawRectangle(Theme.Sunken.Brush(), null, new Rect(0, 0, width, height));
            var logged = width * allowance.Logged / scale;
            context.DrawRectangle(MortgageStyle.Tint.Brush(), null, new Rect(0, 0, logged, height));
            context.DrawRectangle(MortgageStyle.Tint.Fade(.4).Brush(), null, new Rect(logged, 0, width * allowance.Planned / scale, height));
            if (allowance.Used > allowance.Limit) context.DrawRectangle(Theme.Alert.Brush(), null, new Rect(Math.Max(0, width * allowance.Limit / scale - 1), 0, 2, height));
            context.Pop();
        }
    }
}
