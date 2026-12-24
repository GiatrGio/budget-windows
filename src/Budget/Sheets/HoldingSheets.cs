using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Budget.Look;
using Budget.Models;

namespace Budget.Sheets;

/// <summary>A few big buttons to choose between, side by side.</summary>
internal static class BigChoice
{
    public static UIElement Make<T>(IEnumerable<(T Value, string Title, string? Symbol, Color Tint)> options, T selected, Action<T> pick) => Ui.Row(8, options.Select(option =>
    {
        var on = EqualityComparer<T>.Default.Equals(option.Value, selected);
        var ink = on ? Colors.White : Theme.InkMuted;
        UIElement title = Ui.Shrinking(Ui.Label(option.Title, 12, ink, FontWeights.Bold), HorizontalAlignment.Center);
        var content = option.Symbol is { } symbol ? Ui.Column(5, new Icon(symbol, 16, ink).Align(HorizontalAlignment.Center), title) : Ui.Row(6, Ui.Dot(on ? Colors.White : option.Tint), title).Middle();
        return Ui.Tap(Ui.Box(content, on ? option.Tint : Theme.Sunken, Theme.Radius.Tile, 6, 11), () => pick(option.Value), option.Title).Grow();
    }));

    /// <summary>The large amount field the entry sheets open on, with its currency in front.</summary>
    public static UIElement Amount(Field field, string currency)
    {
        var box = Ui.Box(Ui.Row(8, Ui.Display(Money.Symbol(currency), 28, Theme.InkMuted), field.Quiet().Grow()), Theme.Surface, Theme.Radius.Tile, 16, 10, Theme.Line);
        box.MouseLeftButtonDown += (_, _) => field.Box.Focus();
        return box;
    }
}

/// <summary>
/// Create or edit a savings or stocks account. A new one can start with what is
/// in it today, so the chart has something to begin from.
/// </summary>
internal sealed class HoldingEditor : Sheet
{
    private readonly Holding? _editing;
    private readonly HoldingKind _kind;
    private readonly Field _name, _institution, _value, _invested;
    private string _color, _symbol;
    private DateTime _date = DateTime.Now;
    private bool _isSaving;

    private static Money? Parse(Field field) => Money.ParseUserInput(field.Text, Model.PrimaryCurrency)?.Absolute;
    /// <summary>Empty is fine; something that is not a number is not.</summary>
    private static bool IsBad(Field field) => field.Text.Trim().Length > 0 && Parse(field) is null;
    private bool CanSave => _name.Text.Trim().Length > 0 && !IsBad(_value) && !IsBad(_invested) && !_isSaving;
    protected override Action? DefaultAction => CanSave ? () => Ui.Run(Save()) : null;

    public HoldingEditor(Holding? editing, HoldingKind kind)
    {
        (_editing, _kind, SheetWidth, SheetHeight) = (editing, kind, 480, 700);
        var savings = kind == HoldingKind.Savings;
        _symbol = editing?.SymbolName ?? kind.AccountSymbols()[0];
        // A colour no other account is using, so the lines on the charts can be told apart.
        var used = Model.Holdings.Select(h => h.ColorHex).ToList();
        var preferred = savings ? "#34A853" : "#5856D6";
        _color = editing?.ColorHex ?? (used.Contains(preferred, StringComparer.OrdinalIgnoreCase) ? Palette.Unused(used) : preferred);
        _name = new Field(savings ? "Savings account, Emergency fund, Holiday…" : "DEGIRO, Trading 212, Index fund…", editing?.Name ?? "");
        _institution = new Field(savings ? "ING, ABN AMRO, Revolut…" : "DEGIRO, Interactive Brokers, Meesman…", editing?.Institution ?? "");
        _value = new Field(0m.ToString("0.00"), "", 15, FontWeights.SemiBold);
        _invested = new Field(0m.ToString("0.00"), "", 15, FontWeights.SemiBold);
        foreach (var field in new[] { _name, _institution, _value, _invested }) field.Edited += Update;

        UIElement? starting = editing is not null ? null : Ui.Column(12, Ui.Section("Starting point (optional)"),
            Ui.Row(10, Field.Labelled(savings ? "Balance today" : "Worth today", _value, section: false).Grow(), savings ? null : Field.Labelled("Put in so far", _invested, section: false).Grow()),
            Ui.Row(8, Ui.Muted("As of", 12), Field.Date(_date, date => _date = date, latest: DateTime.Now)),
            Ui.Muted(savings ? "Counted as money you put in, so only later growth shows as interest."
                : "Leave “Put in so far” empty to count today's worth as what you put in — returns are then measured from today.", 10, wrap: true));
        Compose(
            Header(editing is not null ? "Edit account" : savings ? "New savings account" : "New stocks account",
                savings ? "Kept by hand for now: record what you put in and the balance now and then." : "Kept by hand for now: record what you put in and what it is worth now and then.", 22),
            Body(20, Part(Preview), Field.Labelled("Name", _name), Field.Labelled("Held at (optional)", _institution), starting,
                Part(() => Choosers.Colors(_color, hex => { _color = hex; Update(); })),
                Part(() => Ui.Column(9, Ui.Section("Icon"), Choosers.Symbols(_kind.AccountSymbols(), _symbol, Theme.Hex(_color), symbol => { _symbol = symbol; Update(); })))),
            Footer);
    }

    private UIElement Preview()
    {
        _value.IsInvalid = IsBad(_value);
        _invested.IsInvalid = IsBad(_invested);
        var (name, institution) = (_name.Text.Trim(), _institution.Text.Trim());
        return Ui.Card(Ui.Row(12, Ui.Badge(_symbol, Theme.Hex(_color), 40),
            Ui.Column(2, Ui.Label(name.Length == 0 ? "Account name" : name, 14, name.Length == 0 ? Theme.InkMuted : Theme.Ink, FontWeights.SemiBold), Ui.Muted(institution.Length == 0 ? _kind.Title() : institution)).Align(y: VerticalAlignment.Center).Grow()));
    }

    private UIElement Footer() => Ui.Row(8, _editing is { } holding ? Ui.Quiet("Delete", () => Ui.Run(Delete(holding)), Theme.Alert) : null, Ui.Spacer(), Cancel(),
        Ui.Loud(_editing is null ? "Create account" : "Save", Theme.Hex(_color), () => Ui.Run(Save()), enabled: CanSave));

    private async Task Delete(Holding holding)
    {
        if (await Question.Confirm($"Delete “{holding.Name}”?", $"The account and all {Model.EntriesOf(holding).Count} of its entries are removed. This cannot be undone.", "Delete account")) await SaveAndClose(Model.DeleteHolding(holding));
    }

    private async Task Save()
    {
        if (!CanSave) return;
        _isSaving = true;
        var name = _name.Text.Trim();
        var institution = _institution.Text.Trim() is { Length: > 0 } typed ? typed : null;
        if (_editing is { } existing) await SaveAndClose(Model.UpdateHolding(existing with { Name = name, Institution = institution, ColorHex = _color, SymbolName = _symbol }));
        else
        {
            var holding = new Holding
            {
                Kind = _kind, Name = name, Institution = institution, Currency = Model.PrimaryCurrency, ColorHex = _color, SymbolName = _symbol,
                SortOrder = Model.HoldingsOf(_kind).Select(h => h.SortOrder).DefaultIfEmpty(0).Max() + 1
            };
            await SaveAndClose(Model.CreateHolding(holding, Opening(holding)));
        }
        _isSaving = false;
    }

    /// <summary>
    /// Savings start from a balance, which counts as money put in. A portfolio
    /// can say both what went in and what it is worth, so its return is right
    /// from day one.
    /// </summary>
    private List<HoldingEntry> Opening(Holding holding)
    {
        HoldingEntry Entry(HoldingEntryKind kind, Money amount, string note) => new() { HoldingId = holding.Id, Kind = kind, Date = _date, Amount = amount, Note = note };
        return (Parse(_value), Parse(_invested)) switch
        {
            ({ } value, { } invested) => [Entry(HoldingEntryKind.Contribution, invested, "Put in before tracking"), Entry(HoldingEntryKind.Valuation, value, "Starting value")],
            ({ } value, null) => [Entry(HoldingEntryKind.Contribution, value, _kind == HoldingKind.Savings ? "Opening balance" : "Starting value")],
            (null, { } invested) => [Entry(HoldingEntryKind.Contribution, invested, "Put in before tracking")],
            _ => []
        };
    }
}

/// <summary>Record money going in or out, or what the account is worth now.</summary>
internal sealed class HoldingEntryEditor : Sheet
{
    private enum Act { PutIn, TakeOut, Update }

    private readonly HoldingEntry? _editing;
    private readonly Holding _holding;
    private readonly Field _amount, _note;
    private Act _act;
    private DateTime _date;
    private bool _isSaving;

    private Color Tint => Theme.Hex(_holding.ColorHex);
    private bool IsSavings => _holding.Kind == HoldingKind.Savings;
    protected override Action? DefaultAction => Draft is null || _isSaving ? null : () => Ui.Run(Save());

    public HoldingEntryEditor(HoldingEntry? editing, Holding holding)
    {
        (_editing, _holding, SheetWidth, SheetHeight) = (editing, holding, 460, 620);
        // Savings mostly get deposits; a portfolio mostly gets a new value.
        _act = editing is null ? holding.Kind == HoldingKind.Savings ? Act.PutIn : Act.Update
            : editing.Kind == HoldingEntryKind.Valuation ? Act.Update : editing.Amount.MinorUnits >= 0 ? Act.PutIn : Act.TakeOut;
        _date = editing?.Date ?? DateTime.Now;
        _amount = new Field(0m.ToString("0.00"), editing?.Amount.Absolute.DecimalValue.ToString("0.00") ?? "", 28, FontWeights.Black, Theme.Display, Tint, 0, 0);
        _note = new Field("Optional — monthly transfer, dividend, bonus…", editing?.Note ?? "");
        _amount.Edited += Update;
        _note.Edited += Update;
        var amountBox = (Border)BigChoice.Amount(_amount, holding.Currency);
        Compose(Header(editing is null ? "New entry" : "Edit entry", holding.Name, 22, Ui.Badge(holding.SymbolName, Tint, 40).Top()),
            Body(18, Part(ActPicker),
                Ui.Column(7, Part(() => Ui.Section(_act == Act.Update ? _holding.Kind.ValueLabel() : "Amount")), amountBox, Part(() =>
                {
                    var bad = _amount.Text.Trim().Length > 0 && Parsed is null;
                    amountBox.BorderBrush = (bad ? Theme.Alert : Theme.Line).Brush();
                    return bad ? Ui.Label($"Enter an amount, for example {1250m:N2}", 10, Theme.Alert) : null;
                })),
                // A value you cannot know yet would sit ahead of "now" in every chart.
                Field.Labelled("Date", Field.Date(_date, date => { _date = date; Update(); }, latest: DateTime.Now)),
                Field.Labelled("Note", _note), Part(Outcome)), Footer);
    }

    private Money? Parsed => Money.ParseUserInput(_amount.Text, _holding.Currency) is { } money && (money.MinorUnits != 0 || _act == Act.Update) ? money.Absolute : null;

    /// <summary>The entry as it would be saved, for the preview and for saving.</summary>
    private HoldingEntry? Draft => Parsed is not { } amount ? null
        : (_editing ?? new HoldingEntry { HoldingId = _holding.Id, Kind = HoldingEntryKind.Contribution, Date = _date, Amount = amount }) with
        {
            Kind = _act == Act.Update ? HoldingEntryKind.Valuation : HoldingEntryKind.Contribution, Date = _date,
            Amount = _act == Act.TakeOut ? new Money(-amount.MinorUnits, amount.Currency) : amount, Note = _note.Text.Trim() is { Length: > 0 } note ? note : null
        };

    private UIElement ActPicker() => Ui.Column(8,
        BigChoice.Make([
            (Act.PutIn, IsSavings ? "Deposit" : "Put in", "arrow.down.circle.fill", Tint), (Act.TakeOut, IsSavings ? "Withdraw" : "Took out", "arrow.up.circle.fill", Theme.InkMuted),
            (Act.Update, IsSavings ? "New balance" : "New value", "equal.circle.fill", Tint)], _act, act => { _act = act; Update(); }),
        Ui.Muted((_act, IsSavings) switch
        {
            (Act.PutIn, true) => "Money you moved into this account.",
            (Act.PutIn, false) => "Money you invested — a deposit, or shares bought with new money.",
            (Act.TakeOut, _) => "Money you took out. It lowers both the balance and what counts as put in.",
            (_, true) => "The balance as your bank shows it now. Anything above what you put in counts as interest.",
            _ => "What the whole account is worth now, from your broker. The difference from what you put in is your return."
        }, wrap: true));

    /// <summary>Where the account stands on that day once this is in, so a typo shows up before it is saved rather than as a spike in the chart.</summary>
    private UIElement? Outcome()
    {
        if (Draft is not { } draft) return null;
        var timeline = HoldingMath.Timeline(Model.EntriesOf(_holding).Where(e => e.Id != draft.Id).Append(draft));
        if (HoldingMath.PositionAsOf(draft.Date, timeline) is not { } position) return null;
        string Show(long amount) => new Money(amount, _holding.Currency).Formatted();
        return Ui.Box(Ui.Row(10, new Icon("arrow.turn.down.right", 11, Theme.InkMuted),
            Ui.Rich($"{_holding.Kind.ValueLabel()} on {draft.Date.DayMonth()}: **{Show(position.Value)}** · put in {Show(position.Invested)}", 12, Theme.InkMuted).Grow()), Theme.Sunken.Fade(.7), Theme.Radius.Row, 12, 12);
    }

    private UIElement Footer() => Ui.Row(8, _editing is { } entry ? Ui.Quiet("Delete", () => Ui.Run(Delete(entry)), Theme.Alert) : null, Ui.Spacer(), Cancel(),
        Ui.Loud(_editing is null ? "Add entry" : "Save", Tint, () => Ui.Run(Save()), enabled: DefaultAction is not null));

    private async Task Delete(HoldingEntry entry)
    {
        if (await Question.Confirm("Delete this entry?", $"It is removed from {_holding.Name}'s history and the charts.", "Delete")) await SaveAndClose(Model.DeleteHoldingEntry(entry));
    }

    private async Task Save()
    {
        if (Draft is not { } draft || _isSaving) return;
        _isSaving = true;
        await SaveAndClose(Model.SaveHoldingEntry(draft));
        _isSaving = false;
    }
}
