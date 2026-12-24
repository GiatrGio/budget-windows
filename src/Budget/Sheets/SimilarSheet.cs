using System.Windows;
using System.Windows.Media;
using Budget.Look;
using Budget.Models;
using Budget.Screens;

namespace Budget.Sheets;

/// <summary>
/// Offered straight after a transaction is filed: the others from the same
/// place, to file the same way in one go. Nothing is ticked to begin with; a
/// shop that is groceries most of the time can still be the odd present.
/// </summary>
internal sealed class SimilarSheet : Sheet
{
    private readonly SimilarProposal _proposal;
    private readonly HashSet<Guid> _selected = [];
    private bool _isSaving;

    private Category? Category => Model.CategoryById(_proposal.CategoryId);
    private string CategoryName => Category?.Name ?? "this category";
    private Color Tint => Category is null ? Theme.Violet : Category.Tint();
    private int Total => _proposal.Candidates.Count;
    protected override Action? DefaultAction => _selected.Count == 0 || _isSaving ? null : () => Ui.Run(Save());

    public SimilarSheet(SimilarProposal proposal)
    {
        _proposal = proposal;
        (SheetWidth, SheetHeight) = (560, 640);
        var others = Total == 1 ? "1 other transaction looks" : $"{Total} other transactions look";
        Compose(
            Header("File these too?", $"“{MerchantName.Display(proposal.Source)}” is now in {CategoryName}. {others} like the same place. Tick the ones that belong there too.", 22, Ui.Badge(Category?.SymbolName ?? "tag.fill", Tint, 42).Top()),
            Ui.Column(10, Part(SelectAll).Pad(Theme.Space.Page, 0), Ui.Scroll(Part(List).Pad(Theme.Space.Page, 0, Theme.Space.Page, 14)).Grow()),
            Footer, scrolls: false);
    }

    private UIElement SelectAll()
    {
        // Empty, partly ticked, or all ticked: the usual three-state box.
        var symbol = _selected.Count == 0 ? "circle" : _selected.Count == Total ? "checkmark.circle.fill" : "minus.circle.fill";
        return Ui.Row(10,
            Ui.Tap(Ui.Row(12, new Icon(symbol, 16, _selected.Count == 0 ? Theme.InkMuted.Fade(.55) : Tint), Ui.Label("Select all", 13, weight: FontWeights.SemiBold)), () =>
            {
                if (_selected.Count == Total) _selected.Clear();
                else foreach (var candidate in _proposal.Candidates) _selected.Add(candidate.Transaction.Id);
                Update();
            }, "Select all").Pad(14, 0, 0, 0),
            Ui.Muted($"{_selected.Count} of {Total} selected").Grow(),
            _proposal.AlreadyFiled > 0 ? Ui.Muted($"{_proposal.AlreadyFiled} already in {CategoryName}") : null);
    }

    private UIElement List() => Ui.ListCard(_proposal.Candidates.Select(candidate =>
    {
        var t = candidate.Transaction;
        var detail = ActivityPage.Detail(t, t.BookingDate.DayMonthYear(), candidate.Match == MerchantMatch.Similar ? "similar name" : "");
        // Where it is filed now, so moving it out of another category is a decision rather than a surprise.
        var current = Model.CategoryById(t.CategoryId) is { } filed ? Ui.Chip(filed.Name, filed.Tint(), scale: .85).Tip($"Currently in {filed.Name}") : null;
        return PickRow.Make(MerchantName.Display(t), detail, Model.NetAmount(t), Tint, _selected.Contains(t.Id), () =>
        {
            if (!_selected.Remove(t.Id)) _selected.Add(t.Id);
            Update();
        }, current);
    }), 46);

    private UIElement Footer() => Ui.Row(12, Ui.Spacer(), Cancel("Not now"),
        Ui.Loud(_selected.Count == 0 ? $"Add to {CategoryName}" : $"Add {_selected.Count} to {CategoryName}", Tint, () => Ui.Run(Save()), enabled: DefaultAction is not null));

    private async Task Save()
    {
        _isSaving = true;
        await SaveAndClose(Model.SetCategory(_proposal.CategoryId, [.. _proposal.Candidates.Select(c => c.Transaction).Where(t => _selected.Contains(t.Id))]));
        _isSaving = false;
    }
}

/// <summary>A transaction with a tick in front of it.</summary>
internal static class PickRow
{
    public static UIElement Make(string name, string detail, Money amount, Color tint, bool on, Action toggle, UIElement? extra = null)
    {
        var box = Ui.Box(Ui.Row(12,
            new Icon(on ? "checkmark.circle.fill" : "circle", 16, on ? tint : Theme.InkMuted.Fade(.55)),
            Ui.Column(2, Ui.Label(name, 13, weight: FontWeights.SemiBold), Ui.Muted(detail)).Align(y: VerticalAlignment.Center).Grow(),
            extra,
            new System.Windows.Controls.Border { MinWidth = 84, Child = Ui.Figure(amount.Formatted(), 13, amount.MinorUnits > 0 ? Theme.Positive : Theme.Ink, FontWeights.Bold).Right() }), on ? tint.Fade(.08) : null, 0, 14, 10);
        if (!on) Ui.Hovering(box, Theme.Sunken.Fade(.5));
        var button = Ui.Tap(box, toggle, $"{name}, {amount.Formatted()}");
        System.Windows.Automation.AutomationProperties.SetItemStatus(button, on ? "Selected" : "Not selected");
        return button;
    }
}
