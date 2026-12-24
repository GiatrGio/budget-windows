using System.Windows;
using System.Windows.Controls;
using Budget.Look;
using Budget.Models;

namespace Budget.Sheets;

/// <summary>
/// Add or edit a transaction by hand. Direction is a toggle rather than a minus
/// sign: people think "I spent 12", not "negative twelve".
/// </summary>
internal sealed class TransactionEditor : Sheet
{
    private readonly Transaction? _editing;
    private readonly Field _amount, _payee, _note;
    private bool _isIncome;
    private DateTime _date;
    private Guid? _category;
    private bool _isSaving;

    /// <summary>The others from the same place, when the category was changed: offered once this has closed.</summary>
    public SimilarProposal? Similar { get; private set; }

    private Color Tint => _isIncome ? Theme.Mint : Theme.Violet;
    private Money? Parsed => Money.ParseUserInput(_amount.Text, _editing?.Amount.Currency ?? Model.PrimaryCurrency) is { MinorUnits: not 0 } money ? money : null;
    protected override Action? DefaultAction => Parsed is null || _isSaving ? null : () => Ui.Run(Save());

    public TransactionEditor(Transaction? editing)
    {
        _editing = editing;
        _isIncome = editing?.Amount.MinorUnits > 0;
        _date = editing?.BookingDate ?? DateTime.Now;
        _category = editing?.CategoryId;
        _amount = new Field(0m.ToString("0.00"), editing?.Amount.Absolute.DecimalValue.ToString("0.00") ?? "", 28, FontWeights.Black, Theme.Display, Tint, 0, 0).Quiet();
        _payee = new Field("", editing?.CounterpartyName ?? "");
        _note = new Field("Optional", editing?.RemittanceInfo ?? "");
        _amount.Edited += Update;

        var amountBox = Ui.Box(Ui.Row(8, Ui.Display(Money.Symbol(editing?.Amount.Currency ?? Model.PrimaryCurrency), 28, Theme.InkMuted), _amount.Grow()), Theme.Surface, Theme.Radius.Tile, 16, 10, Theme.Line);
        Compose(
            Header(editing is null ? "New entry" : "Edit entry", editing is null ? "Anything your banks do not cover: cash, a loan repaid, a side gig." : "Change the details and save."),
            Body(18,
                Part(DirectionToggle),
                Ui.Column(7, Ui.Section("Amount"), amountBox, Part(() =>
                {
                    var isBad = _amount.Text.Length > 0 && Parsed is null;
                    amountBox.BorderBrush = (isBad ? Theme.Alert : Theme.Line).Brush();
                    return isBad ? Ui.Label("Enter a number, for example 12.50", 10, Theme.Alert) : null;
                })),
                Ui.Column(7, Part(() => Ui.Section(_isIncome ? "From" : "Paid to")), _payee),
                Field.Labelled("Date", Field.Date(_date, date => _date = date)),
                Ui.Column(7, Ui.Section("Category"), Part(() => CategorySelect.Make(_category, _isIncome ? CategoryKind.Income : CategoryKind.Expense, id => { _category = id; Update(); }))),
                Field.Labelled("Note", _note),
                Part(Combined)),
            Footer);
    }

    private UIElement DirectionToggle()
    {
        _payee.Prompt = _isIncome ? "Employer, client, friend…" : "Shop, landlord, café…";
        _amount.InkColor = Tint;
        Button Choice(string title, string symbol, Color tint, bool income)
        {
            var on = _isIncome == income;
            var ink = on ? System.Windows.Media.Colors.White : Theme.InkMuted;
            return Ui.Tap(Ui.Box(Ui.Row(7, new Icon(symbol, 12, ink), Ui.Label(title, 13, ink, FontWeights.Bold)).Middle(), on ? tint : Theme.Sunken, Theme.Radius.Tile, 0, 11), () =>
            {
                _isIncome = income;
                // An expense category should not be left on income.
                if (Model.CategoryById(_category) is { Kind: not CategoryKind.Transfer } category && category.Kind != (income ? CategoryKind.Income : CategoryKind.Expense)) _category = null;
                Update();
            }, title);
        }
        return Ui.Row(8, Choice("Spent", "arrow.up.right", Theme.Violet, false).Grow(), Choice("Received", "arrow.down.left", Theme.Mint, true).Grow());
    }

    /// <summary>What has been folded into this entry. The amount above stays this entry's own; these come on top of it.</summary>
    private UIElement? Combined()
    {
        if (_editing is null || Model.Linked(_editing) is not { Count: > 0 } parts) return null;
        var rows = parts.Select(part => (UIElement)Ui.Row(10,
            Ui.Column(1, Ui.Label(part.DisplayName, 12, weight: FontWeights.SemiBold), Ui.Muted(part.BookingDate.DayMonthYear(), 10)).Grow(),
            Ui.Figure(part.Amount.Formatted(), 12, part.Amount.MinorUnits > 0 ? Theme.Positive : Theme.Ink),
            Ui.Quiet("Separate", () => Ui.Run(Model.Separate(part)), Theme.InkMuted)).Pad(0, 7))
            .Append(Ui.Row(8, Ui.Label("Counts as", 12, Theme.InkMuted, FontWeights.SemiBold).Grow(), Ui.Figure(Model.NetAmount(_editing).Formatted(), 13, weight: FontWeights.Bold)).Pad(0, 9));
        return Ui.Column(7, Ui.Section("Combined with"), Ui.Box(Ui.Lined(rows), Theme.Surface, Theme.Radius.Row, 12, 2, Theme.Line));
    }

    private UIElement Footer() => Ui.Row(8,
        _editing is { } entry && AppModel.IsManual(entry) ? Ui.Quiet("Delete", () => Ui.Run(Delete(entry)), Theme.Alert) : null,
        _editing is { } shown ? Ui.Quiet(shown.IsExcluded ? "Show in budget" : "Hide", () => Ui.Run(SaveAndClose(Model.SetHidden(!shown.IsExcluded, shown))), Theme.InkMuted)
            .Tip(shown.IsExcluded ? "Bring this back into your budget" : "Leave this out of the budget entirely, for transfers between your own accounts") : null,
        Ui.Spacer(), Cancel(),
        Ui.Loud(_editing is null ? "Add entry" : "Save", Tint, () => Ui.Run(Save()), enabled: DefaultAction is not null));

    private async Task Delete(Transaction entry)
    {
        if (await Question.Confirm("Delete this transaction?", "This removes it from your ledger permanently.", "Delete")) await SaveAndClose(Model.DeleteTransaction(entry));
    }

    private async Task Save()
    {
        if (Parsed is not { } amount || _isSaving) return;
        _isSaving = true;
        Update();
        var (payee, note) = (_payee.Text.Trim(), _note.Text.Trim());
        try
        {
            if (_editing is not { } existing)
            {
                await SaveAndClose(Model.AddManualTransaction(amount, _isIncome, _date, payee, note.Length == 0 ? null : note, _category, null));
                return;
            }
            var changed = existing with
            {
                Amount = new Money(_isIncome ? Math.Abs(amount.MinorUnits) : -Math.Abs(amount.MinorUnits), amount.Currency), BookingDate = _date,
                CounterpartyName = payee.Length == 0 ? null : payee, RemittanceInfo = note.Length == 0 ? null : note,
                CategoryId = _category, IsCategoryManual = _category is not null
            };
            Model.ErrorMessage = null;
            await Model.UpdateTransaction(changed);
            if (Model.ErrorMessage is not null) return;
            if (_category is { } id && id != existing.CategoryId) Similar = await Model.SimilarTo(changed, id);
            Close();
        }
        finally { _isSaving = false; if (!IsClosed) Update(); }
    }
}

/// <summary>Category chooser that offers to create one inline, so a missing category never blocks recording a transaction.</summary>
internal static class CategorySelect
{
    public static UIElement Make(Guid? selected, CategoryKind kind, Action<Guid?> pick)
    {
        var category = App.Model.CategoryById(selected);
        var box = Ui.SelectBox(Ui.Badge(category?.SymbolName ?? "questionmark", category.Tint(), 24), Ui.Label(category?.Name ?? "Uncategorised", 13, category is null ? Theme.InkMuted : Theme.Ink));
        var menu = Ui.MenuButton(box, () =>
        [
            new Ui.MenuEntry("None", () => pick(null), Checked: selected is null), Ui.MenuEntry.Divider,
            .. App.Model.Categories.Where(c => c.Kind == kind || c.Kind == CategoryKind.Transfer).Select(c => new Ui.MenuEntry(c.Name, () => pick(c.Id), c.SymbolName, Checked: c.Id == selected))
        ], $"Category: {category?.Name ?? "Uncategorised"}");
        async Task Create()
        {
            var editor = new CategoryEditor(null, kind);
            await App.Window.Present(editor);
            if (editor.Saved is { } created) pick(created.Id);
        }
        return Ui.Row(8, menu.Grow(), Ui.Quiet(null, () => Ui.Run(Create()), symbol: "plus").Named("Create a new category").Tip("Create a new category"));
    }
}
