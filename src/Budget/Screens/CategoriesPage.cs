using System.Windows;
using Budget.Look;
using Budget.Models;
using Budget.Sheets;

namespace Budget.Screens;

internal sealed class CategoriesPage : Page
{
    private CategoryKind _kind = CategoryKind.Expense;
    private List<Category> Shown => [.. Model.Categories.Where(c => c.Kind == _kind)];

    public CategoriesPage()
    {
        var scroller = ScrollingPart(List);
        Compose("Categories", () => Ui.Plural(Shown.Count, $"{_kind.Title().ToLower()} category", $"{_kind.Title().ToLower()} categories"),
            () => Ui.Row(8, Kinds.Switcher(_kind, kind => { _kind = kind; scroller.ScrollToTop(); Update(); }), Ui.Loud("New category", Theme.Violet, Create)),
            Part(() => Shown.Count > 0 ? scroller
                : Empty("tag.fill", Theme.Violet, $"No {_kind.Title().ToLower()} categories", "Create one and it becomes available everywhere — on transactions, budgets and every chart.", "New category", Create)));
    }

    private void Create() => Ui.Run(App.Window.Present(new CategoryEditor(null, _kind)));

    private UIElement List()
    {
        // How much is actually filed in each, so unused ones are easy to spot.
        var used = Model.Transactions.GroupBy(t => t.CategoryId ?? Guid.Empty).ToDictionary(g => g.Key, g => g.Count());
        return Ui.ListCard(Shown.Select(category =>
        {
            void Edit() => Ui.Run(App.Window.Present(new CategoryEditor(category, category.Kind)));
            var edit = Ui.Quiet("Edit", Edit, Theme.InkMuted).Faded(.5);
            var count = used.GetValueOrDefault(category.Id);
            return Ui.Hovering(Ui.Box(Ui.Row(13, Ui.Badge(category.SymbolName, category.Tint(), 36),
                Ui.Column(2, Ui.Label(category.Name, 13, weight: FontWeights.SemiBold), Ui.Muted(count == 0 ? "Not used yet" : Ui.Plural(count, "loaded transaction"))).Align(y: VerticalAlignment.Center).Grow(), edit),
                radius: 0, padX: 16, padY: 12), Theme.Sunken.Fade(.45), inside => edit.Opacity = inside ? 1 : .5).OnDoubleClick(Edit);
        }), 62);
    }
}
