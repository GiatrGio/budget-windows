using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Budget.Look;
using Budget.Models;

namespace Budget.Sheets;

/// <summary>The colour and icon choosers the editors share.</summary>
internal static class Choosers
{
    public static UIElement Colors(string selected, Action<string> pick) => Ui.Column(9, Ui.Section("Colour"),
        Ui.Fill(new Tiles { Columns = 6, Spacing = 8 }, Palette.Colors.Select(hex =>
        {
            var on = string.Equals(hex, selected, StringComparison.OrdinalIgnoreCase);
            return Ui.Tap(Ui.Fill(new Grid { Height = 30 }, [Ui.Dot(Theme.Hex(hex), 30), on ? new Icon("checkmark", 12, System.Windows.Media.Colors.White) : null]), () => pick(hex), "Colour " + hex);
        })));

    public static UIElement Symbols(IEnumerable<string> symbols, string selected, Color tint, Action<string> pick) =>
        Ui.Fill(new Tiles { Columns = 8, Spacing = 8 }, symbols.Select(symbol =>
        {
            var on = symbol == selected;
            var box = Ui.Box(new Icon(symbol, 13, on ? System.Windows.Media.Colors.White : Theme.InkMuted), on ? tint : Theme.Sunken, 9).Size(34, 30);
            return Ui.Tap(box, () => pick(symbol), symbol.Replace(".fill", "").Replace('.', ' ')).Align(HorizontalAlignment.Center);
        }));
}

/// <summary>Create or rename a category, pick its colour and icon.</summary>
internal sealed class CategoryEditor : Sheet
{
    private readonly Category? _editing;
    private readonly Field _name;
    private CategoryKind _kind;
    private string _color, _symbol;

    public Category? Saved { get; private set; }
    private bool CanSave => _name.Text.Trim().Length > 0;
    protected override Action? DefaultAction => CanSave ? () => Ui.Run(Save()) : null;

    public CategoryEditor(Category? editing, CategoryKind kind)
    {
        _editing = editing;
        SheetHeight = 720;
        _kind = editing?.Kind ?? kind;
        _color = editing?.ColorHex ?? Palette.Unused(Model.Categories.Select(c => c.ColorHex));
        _symbol = editing?.SymbolName ?? "tag.fill";
        _name = new Field("Groceries, Rent, Side project…", editing?.Name ?? "");
        _name.Edited += Update;
        Compose(Header(editing is null ? "New category" : "Edit category", null, 22),
            Body(20, Part(Preview), Field.Labelled("Name", _name), Part(KindPicker), Part(() => Choosers.Colors(_color, hex => { _color = hex; Update(); })), Part(Symbols)), Footer);
    }

    /// <summary>The row as it will appear in lists, so the choice can be judged in context.</summary>
    private UIElement Preview()
    {
        var name = _name.Text.Trim();
        return Ui.Card(Ui.Row(12, Ui.Badge(_symbol, Theme.Hex(_color), 40),
            Ui.Column(2, Ui.Label(name.Length == 0 ? "Category name" : name, 14, name.Length == 0 ? Theme.InkMuted : Theme.Ink, FontWeights.SemiBold), Ui.Muted(_kind.Title())).Align(y: VerticalAlignment.Center).Grow(),
            new ChunkyProgress(.6, Theme.Hex(_color), 7).Size(70)));
    }

    private UIElement KindPicker() => Ui.Column(7, Ui.Section("Type"),
        Ui.Row(8, Enum.GetValues<CategoryKind>().Select(kind =>
        {
            var on = kind == _kind;
            return Ui.Tap(Ui.Box(Ui.Label(kind.Title(), 12, on ? Theme.Surface : Theme.InkMuted, on ? FontWeights.Bold : FontWeights.Medium).Centered(), on ? Theme.Ink : Theme.Sunken, Theme.Radius.Row, 0, 8), () => { _kind = kind; Update(); }, kind.Title()).Grow();
        })),
        Ui.Muted(_kind.Explanation(), 10));

    private UIElement Symbols() => Ui.Column(12, [Ui.Section("Icon"), .. Palette.SymbolGroups.Select(group =>
        Ui.Column(6, Ui.Label(group.Name, 10, Theme.InkMuted, FontWeights.SemiBold), Choosers.Symbols(group.Symbols, _symbol, Theme.Hex(_color), symbol => { _symbol = symbol; Update(); })))]);

    private UIElement Footer() => Ui.Row(8,
        _editing is { } category ? Ui.Quiet("Delete", () => Ui.Run(Delete(category)), Theme.Alert) : null,
        Ui.Spacer(), Cancel(), Ui.Loud(_editing is null ? "Create" : "Save", Theme.Hex(_color), () => Ui.Run(Save()), enabled: CanSave));

    private async Task Delete(Category category)
    {
        if (await Question.Confirm($"Delete “{category.Name}”?", "Transactions in this category keep their history but become uncategorised.", "Delete")) await SaveAndClose(Model.DeleteCategory(category));
    }

    private async Task Save()
    {
        var category = (_editing ?? new Category { Name = "", SortOrder = Model.Categories.Select(c => c.SortOrder).DefaultIfEmpty(0).Max() + 1 })
            with { Name = _name.Text.Trim(), Kind = _kind, ColorHex = _color, SymbolName = _symbol };
        Model.ErrorMessage = null;
        await Model.SaveCategory(category);
        if (Model.ErrorMessage is not null) return;
        Saved = category;
        Close();
    }
}

/// <summary>
/// Create, rename or delete a budget. A budget is a whole separate world, so
/// creating one is cheap and deleting one is spelled out before it happens.
/// </summary>
internal sealed class LedgerEditor : Sheet
{
    private readonly Ledger? _editing;
    private readonly Field _name;
    private string _color, _symbol;
    private bool _isSaving;

    private bool CanSave => _name.Text.Trim().Length > 0 && !_isSaving;
    protected override Action? DefaultAction => CanSave ? () => Ui.Run(Save()) : null;

    public LedgerEditor(Ledger? editing)
    {
        _editing = editing;
        (SheetWidth, SheetHeight) = (440, 620);
        // A second budget is most often a shared one.
        _symbol = editing?.SymbolName ?? "person.2.fill";
        _color = editing?.ColorHex ?? Palette.Unused(Model.Ledgers.Select(l => l.ColorHex));
        _name = new Field("Personal, Shared, Holiday house…", editing?.Name ?? "");
        _name.Edited += Update;
        Compose(Header(editing is null ? "New budget" : "Edit budget", editing is null ? "A separate set of banks, categories and plans, for a household, a partner, a side business." : "Rename it or change how it looks in the sidebar.", 22),
            Body(20, Part(Preview), Field.Labelled("Name", _name), Part(() => Choosers.Colors(_color, hex => { _color = hex; Update(); })),
                Part(() => Ui.Column(9, Ui.Section("Icon"), Choosers.Symbols(Palette.LedgerSymbols, _symbol, Theme.Hex(_color), symbol => { _symbol = symbol; Update(); }))),
                editing is null ? Ui.Notice("It starts with the default categories and no banks. Connect the accounts that belong to it from Banks once you have switched to it.") : null), Footer);
    }

    private UIElement Preview()
    {
        var name = _name.Text.Trim();
        return Ui.Card(Ui.Row(10, Ui.Badge(_symbol, Theme.Hex(_color), 34), Ui.Column(0, Ui.Muted("Budget", 10), Ui.Label(name.Length == 0 ? "Budget name" : name, 14, name.Length == 0 ? Theme.InkMuted : Theme.Ink, FontWeights.Bold)).Grow()));
    }

    private UIElement Footer()
    {
        var canDelete = Model.Ledgers.Count > 1;
        var delete = _editing is { } ledger ? Ui.Quiet("Delete", () => Ui.Run(Delete(ledger)), Theme.Alert, enabled: canDelete).Tip(canDelete ? "Delete this budget and everything in it" : "Your only budget cannot be deleted") : null;
        if (delete is not null) ToolTipService.SetShowOnDisabled(delete, true);
        return Ui.Row(8, delete, Ui.Spacer(), Cancel(), Ui.Loud(_editing is null ? "Create budget" : "Save", Theme.Hex(_color), () => Ui.Run(Save()), enabled: CanSave));
    }

    private async Task Delete(Ledger ledger)
    {
        if (await Question.Confirm($"Delete “{ledger.Name}”?",
            "Everything in this budget goes: its accounts and their transactions, categories, plans and hide rules. Banks connected only here are disconnected. Your other budgets are not touched.", "Delete budget"))
            await SaveAndClose(Model.DeleteLedger(ledger));
    }

    private async Task Save()
    {
        _isSaving = true;
        var name = _name.Text.Trim();
        await SaveAndClose(_editing is { } ledger ? Model.UpdateLedger(ledger with { Name = name, ColorHex = _color, SymbolName = _symbol }) : Model.CreateLedger(name, _symbol, _color));
        _isSaving = false;
    }
}
