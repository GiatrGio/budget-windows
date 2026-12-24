using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Budget.Look;
using Budget.Models;
using Budget.Persistence;
using Budget.Sheets;

namespace Budget.Screens;

/// <summary>A monthly amount per category: a limit on spending, or what is expected to come in.</summary>
internal sealed class BudgetsPage : Page
{
    private DateTime _month = DateTime.Now.StartOfMonth();
    private CategoryKind _kind = CategoryKind.Expense;
    private List<BudgetLine> _lines = [];
    private List<CategoryTotal> _spending = [], _income = [];
    /// <summary>The rows stay as they are while figures change, so typing in one is never cut off by another being saved.</summary>
    private readonly Border _list = new();
    private List<Row> _rows = [];
    private string _drawn = "";

    private bool IsIncome => _kind == CategoryKind.Income;
    private List<Category> Shown => [.. Model.Categories.Where(c => c.Kind == _kind)];

    public BudgetsPage()
    {
        var body = Ui.Column(Theme.Space.Stack, Part(Summary), _list).Pad(Theme.Space.Page, 0, Theme.Space.Page, Theme.Space.Page);
        var scroller = Ui.Scroll(body);
        Compose("Budgets", () => _month.MonthTitle(), () => Ui.Row(8, Kinds.Switcher(_kind, kind => { _kind = kind; scroller.ScrollToTop(); Update(); }), MonthStepper.Make(_month, month => { _month = month; Ui.Run(Load()); }, allowsFuture: true)), scroller);
        Ui.Run(Load());
    }

    protected override void ModelChanged(Slice slice) => Ui.Run(Load());

    private async Task Load()
    {
        var month = _month;
        var (lines, spending, income) = (await Model.BudgetLines(month), await Model.Spending(month), await Model.Income(month));
        if (month != _month) return;
        (_lines, _spending, _income) = (lines, spending, income);
        Update();
    }

    private void Create() => Ui.Run(App.Window.Present(new CategoryEditor(null, _kind)));

    protected override void Updated()
    {
        var shown = Shown;
        var drawing = $"{_month:yyyyMM}|{_kind}|" + string.Join('|', shown.Select(c => $"{c.Id}{c.Name}{c.SymbolName}{c.ColorHex}"));
        if (drawing != _drawn)
        {
            _drawn = drawing;
            _rows = [.. shown.Select(category => new Row(category, IsIncome, text => Commit(category, text)))];
            _list.Child = shown.Count == 0
                ? Empty("tag.fill", Theme.Violet, $"No {_kind.Title().ToLower()} categories", $"Create one to start {(IsIncome ? "tracking what you expect to earn" : "setting limits")}.", "New category", Create)
                : Ui.Column(Theme.Space.Stack, Ui.ListCard(_rows, 60), Ui.Quiet("New category", Create, Theme.Violet).Right());
        }
        foreach (var row in _rows) row.Show(Actual(row.Category.Id), Target(row.Category.Id));
    }

    // Figures

    /// <summary>What moved in a category this month, as a positive amount.</summary>
    private Money Actual(Guid category) =>
        new(Math.Abs((IsIncome ? _income : _spending).FirstOrDefault(t => t.CategoryId == category)?.Total.MinorUnits ?? 0), Model.PrimaryCurrency);

    private Money? Target(Guid category) => _lines.FirstOrDefault(l => l.CategoryId == category)?.Limit is { MinorUnits: > 0 } limit ? limit : null;

    private UIElement Summary()
    {
        var shown = Shown;
        // Only categories with a target count, so one without cannot make the headline look like an overspend.
        var set = shown.Where(c => Target(c.Id) is not null).Select(c => (Target: Target(c.Id)!.Value.MinorUnits, Actual: Actual(c.Id).MinorUnits)).ToList();
        var target = new Money(set.Sum(s => s.Target), Model.PrimaryCurrency);
        var actual = new Money(set.Sum(s => s.Actual), Model.PrimaryCurrency);
        var remaining = target - actual;
        var none = target.MinorUnits == 0;
        var headline = none ? "Nothing planned yet" : IsIncome ? remaining.MinorUnits > 0 ? "Still expected" : "Ahead of plan by" : remaining.IsDebit ? "Over budget by" : "Left to spend";
        var color = none ? Theme.Ink : IsIncome ? remaining.MinorUnits > 0 ? Theme.Ink : Theme.Positive : remaining.IsDebit ? Theme.Alert : Theme.Ink;
        var over = set.Count(s => s.Actual > s.Target);
        var under = set.Count(s => s.Actual < s.Target);
        return Ui.Card(Ui.Row(Theme.Space.Card,
            Ui.Column(7, Ui.Section(headline), Ui.Shrinking(Ui.Display(remaining.Absolute.Formatted(), 40, color)),
                Ui.Muted(IsIncome ? $"{actual.Formatted()} received of {target.Formatted()} expected" : $"{actual.Formatted()} spent of {target.Formatted()} planned", 12)).Grow(),
            Ui.Column(9, Ui.Chip($"{set.Count} of {shown.Count} set", Theme.Mint, "target").Right(),
                !IsIncome && over > 0 ? Ui.Chip($"{over} over", Theme.Alert, "exclamationmark", filled: true).Right() : null,
                IsIncome && under > 0 ? Ui.Chip($"{under} short", Theme.Amber, "arrow.down", filled: true).Right() : null).Align(y: VerticalAlignment.Center)), Theme.Space.Card + 4);
    }

    /// <summary>An emptied field clears the target. False when what was typed is not an amount.</summary>
    private bool Commit(Category category, string text)
    {
        if ((text.Trim().Length == 0 ? Money.Zero(Model.PrimaryCurrency) : Money.ParseUserInput(text, Model.PrimaryCurrency)) is not { } amount) return false;
        var existing = _lines.FirstOrDefault(l => l.CategoryId == category.Id);
        if ((existing?.Limit.MinorUnits ?? 0) == amount.Absolute.MinorUnits) return true;
        async Task Save()
        {
            await Model.SaveBudgetLine((existing ?? new BudgetLine { CategoryId = category.Id, Month = _month, Limit = amount }) with { Month = _month, Limit = amount.Absolute });
            await Load();
        }
        Ui.Run(Save());
        return true;
    }

    private sealed class Row : Border
    {
        private readonly bool _isIncome;
        private readonly Decorator _middle = new();
        private readonly Field _field;
        private Money? _target;

        public Category Category { get; }

        public Row(Category category, bool isIncome, Func<string, bool> commit)
        {
            (Category, _isIncome) = (category, isIncome);
            _field = new Field("—", "", 13, FontWeights.SemiBold, padX: 0, padY: 0).Quiet();
            _field.Box.TextAlignment = TextAlignment.Right;
            _field.Box.Named($"{category.Name}: {(isIncome ? "expected" : "limit")} a month");
            var capsule = Ui.Capsule(_field, Theme.Sunken, 11, 7, Theme.Line).Size(98).Align(y: VerticalAlignment.Center);
            capsule.MouseLeftButtonDown += (_, _) => _field.Box.Focus();

            void Finish()
            {
                if (commit(_field.Text)) return;
                Put();
            }
            _field.Box.IsKeyboardFocusedChanged += (_, e) =>
            {
                var focused = (bool)e.NewValue;
                capsule.Background = (focused ? Theme.Surface : Theme.Sunken).Brush();
                capsule.BorderBrush = (focused ? category.Tint() : Theme.Line).Brush();
                // Leaving the field saves it too, so a typed target is never lost by clicking away.
                if (focused) _field.Box.SelectAll(); else Finish();
            };
            _field.Box.PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter) { Finish(); e.Handled = true; }
                else if (e.Key == Key.Escape) { Put(); e.Handled = true; }
            };
            var box = Ui.Box(Ui.Row(13, Ui.Badge(category.SymbolName, category.Tint(), 34), _middle.Grow(), capsule), radius: 0, padX: 15, padY: 12);
            Child = Ui.Hovering(box, Theme.Sunken.Fade(.4));
        }

        private void Put() => _field.Text = _target?.DecimalValue.ToString("0.##") ?? "";

        public void Show(Money actual, Money? target)
        {
            _target = target;
            if (!_field.Box.IsKeyboardFocused) Put();
            var progress = target is { } set ? (double)actual.MinorUnits / set.MinorUnits : 0;
            // Spending is flagged when over, income when under, and that only once something has come in.
            var flagged = target is { } limit && (_isIncome ? actual.MinorUnits > 0 && actual.MinorUnits < limit.MinorUnits : progress > 1);
            var bar = new ChunkyProgress(progress, _isIncome ? Theme.Positive : Category.Tint(), 7);
            _middle.Child = Ui.Column(5,
                Ui.Row(6, Ui.Label(Category.Name, 13, weight: FontWeights.SemiBold), flagged ? Ui.Chip(_isIncome ? "Short" : "Over", _isIncome ? Theme.Amber : Theme.Alert, scale: .85) : null),
                new Grid { ColumnDefinitions = { new ColumnDefinition { MaxWidth = 300 } }, Children = { bar } },
                Ui.Label(Detail(actual, target), 11, flagged && !_isIncome ? Theme.Alert : Theme.InkMuted)).Align(y: VerticalAlignment.Center);
        }

        private string Detail(Money actual, Money? target)
        {
            if (target is not { } set) return actual.MinorUnits == 0 ? "No target set" : $"{actual.Formatted()} {(_isIncome ? "received" : "spent")} · no target set";
            var delta = set.MinorUnits - actual.MinorUnits;
            var amount = new Money(Math.Abs(delta), set.Currency).Formatted();
            if (_isIncome) return delta > 0 ? $"{amount} still expected of {set.Formatted()}" : $"{amount} above {set.Formatted()}";
            return delta >= 0 ? $"{amount} left of {set.Formatted()}" : $"{amount} over {set.Formatted()}";
        }
    }
}
