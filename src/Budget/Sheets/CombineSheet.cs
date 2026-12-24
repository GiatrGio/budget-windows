using System.Windows;
using Budget.Look;
using Budget.Models;
using Budget.Screens;

namespace Budget.Sheets;

/// <summary>
/// Pick the entries to fold into one: the paybacks friends sent for a dinner
/// you paid, a refund against the purchase it refunds. It offers money moving
/// the other way within a couple of months; a search reaches further.
/// </summary>
internal sealed class CombineSheet : Sheet
{
    private readonly Transaction _anchor;
    private readonly Dictionary<Guid, Transaction> _selected = [];
    private List<Transaction>? _candidates;
    private string _search = "";
    private bool _showsBoth;
    private bool _isSaving;

    protected override Action? DefaultAction => _selected.Count == 0 || _isSaving ? null : () => Ui.Run(Save());

    public CombineSheet(Transaction anchor)
    {
        _anchor = anchor;
        (SheetWidth, SheetHeight) = (560, 660);
        var search = Field.Search("", text => { _search = text; Ui.Run(Load()); });
        var anchorCard = Ui.Card(Ui.Row(12, Ui.Badge("link", Theme.Cyan, 34),
            Ui.Column(2, Ui.Label(anchor.DisplayName, 13, weight: FontWeights.SemiBold), Ui.Muted(DetailOf(anchor))).Align(y: VerticalAlignment.Center).Grow(),
            Ui.Figure(Model.NetAmount(anchor).Formatted(), 14, anchor.Amount.MinorUnits > 0 ? Theme.Positive : Theme.Ink, FontWeights.Bold)), 14, Theme.Radius.Tile);
        var direction = Part(() => Ui.Pills([false, true], _showsBoth, both => both ? "Everything" : _anchor.Amount.IsDebit ? "Money in" : "Money out", both => { _showsBoth = both; Update(); }));
        Compose(
            Header("Combine", $"Offset paybacks against what you paid. The combined entry counts once, at the net amount: a {new Money(4000, "EUR").Whole()} dinner with {new Money(2000, "EUR").Whole()} of paybacks against it is {new Money(2000, "EUR").Whole()} of eating out."),
            Ui.Column(12, anchorCard.Pad(Theme.Space.Page, 0), Ui.Row(8, direction, Ui.Spacer(), search).Pad(Theme.Space.Page, 0), Ui.Scroll(Part(List).Pad(Theme.Space.Page, 0, Theme.Space.Page, 14)).Grow()),
            Footer, scrolls: false);
        Ui.Run(Load());
    }

    private async Task Load()
    {
        var search = _search;
        var found = await Model.CombineCandidates(_anchor, search.Length == 0 ? null : search);
        if (search != _search) return;
        _candidates = found;
        Update();
    }

    /// <summary>
    /// Nearest in time first. Anything already ticked stays listed even when a
    /// new search would drop it, so a choice can always be seen and undone.
    /// </summary>
    private List<Transaction> Shown()
    {
        var wanted = (_candidates ?? []).Where(c => _showsBoth || c.Amount.IsDebit != _anchor.Amount.IsDebit).ToList();
        return [.. wanted.Concat(_selected.Values.Where(s => wanted.All(w => w.Id != s.Id))).OrderBy(t => (t.BookingDate - _anchor.BookingDate).Duration())];
    }

    private UIElement List()
    {
        if (_candidates is null) return Ui.Spinner().Pad(0, 60);
        var shown = Shown();
        if (shown.Count == 0) return Ui.Label(_search.Length == 0 ? "Nothing within two months of this one. Search to look further back." : $"Nothing matches “{_search}”.", 12, Theme.InkMuted, wrap: true).Centered().Pad(0, 60);
        return Ui.ListCard(shown.Select(candidate => PickRow.Make(candidate.DisplayName, DetailOf(candidate), Model.NetAmount(candidate), Theme.Cyan, _selected.ContainsKey(candidate.Id), () =>
        {
            if (!_selected.Remove(candidate.Id)) _selected[candidate.Id] = candidate;
            Update();
        })), 46);
    }

    private static string DetailOf(Transaction t)
    {
        var detail = ActivityPage.Detail(t, t.BookingDate.DayMonthYear());
        return Model.Linked(t).Count is > 0 and var parts ? $"{detail} · already combines {parts}" : detail;
    }

    private UIElement Footer()
    {
        List<Transaction> items = [_anchor, .. _selected.Values];
        UIElement summary = Ui.Muted("Tick what belongs with this one.", 12);
        if (_selected.Count > 0 && Model.GroupParent(items) is { } parent)
        {
            var net = items.Select(t => Model.NetAmount(t)).Aggregate((a, b) => a + b);
            var category = Model.CategoryById(parent.CategoryId) is { } filed ? $", in {filed.Name}" : "";
            summary = Ui.Column(2, Ui.Heading($"Counts as {net.Formatted()}", 13, net.MinorUnits > 0 ? Theme.Positive : Theme.Ink), Ui.Muted($"Kept as “{parent.DisplayName}” on {parent.BookingDate.DayMonth()}{category}", 10));
        }
        return Ui.Row(12, summary.Grow(), Cancel(), Ui.Loud(_selected.Count > 1 ? $"Combine {_selected.Count + 1}" : "Combine", Theme.Cyan, () => Ui.Run(Save()), enabled: DefaultAction is not null));
    }

    private async Task Save()
    {
        _isSaving = true;
        await SaveAndClose(Model.Combine([_anchor, .. _selected.Values]));
        _isSaving = false;
    }
}
