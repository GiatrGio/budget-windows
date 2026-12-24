using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Budget.Look;
using Budget.Models;
using Budget.Sheets;

namespace Budget.Screens;

/// <summary>Every transaction, by day, newest first: the shape people read a statement in.</summary>
internal sealed class ActivityPage : Page
{
    /// <summary>Showing what was left out of the budget, instead of the budget itself.</summary>
    private bool _showsHidden;
    private readonly HashSet<Guid> _expanded = [];
    private readonly Border _search;
    private readonly Border _body = new();
    private readonly TransactionList _list;

    public ActivityPage()
    {
        _search = Field.Search(Model.Filter.SearchText ?? "", text => Ui.Run(Model.SetFilter(Model.Filter with { SearchText = text.Length == 0 ? null : text })));
        _list = new TransactionList(this);
        Compose("Activity", Subtitle, Controls, _body);
        ShowBody();
    }

    public void FocusSearch() => _search.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));

    protected override void ModelChanged(Slice slice)
    {
        ShowBody();
        Update();
    }

    private string Subtitle() => _showsHidden
        ? $"{Model.HiddenTransactions.Count} hidden · not counted anywhere"
        : Ui.Plural(Model.Transactions.Count, "transaction");

    private UIElement Controls()
    {
        // The box being typed in stays; what is around it is rebuilt.
        (_search.Parent as Panel)?.Children.Remove(_search);
        var needsCategory = Model.Filter.UncategorizedOnly;
        return Ui.Row(8,
            _search,
            _showsHidden ? null : Ui.Tap(Ui.Chip("Needs a category", needsCategory ? Theme.Amber : Theme.InkMuted, "questionmark", needsCategory),
                () => Ui.Run(Model.SetFilter(Model.Filter with { UncategorizedOnly = !needsCategory })), "Needs a category").Tip("Show only transactions with no category yet"),
            _showsHidden || Model.HiddenTransactions.Count > 0
                ? Ui.Tap(Ui.Chip(_showsHidden ? "Hidden" : $"{Model.HiddenTransactions.Count}", Theme.InkMuted, "eye.slash", _showsHidden),
                    () => { _showsHidden = !_showsHidden; ShowBody(); Update(); }, "Hidden transactions").Tip(_showsHidden ? "Back to your activity" : "Show the transactions hidden from this budget")
                : null,
            Ui.Loud("New entry", Theme.Cyan, () => Ui.Run(App.Window.Present(new TransactionEditor(null)))).Tip("Add a transaction by hand: cash, income, anything your banks do not cover"));
    }

    private void ShowBody()
    {
        if (_showsHidden) _body.Child = Hidden();
        else if (Model.Transactions.Count == 0) _body.Child = Nothing();
        else
        {
            _list.Fill(_expanded);
            _body.Child = _list;
        }
    }

    private static UIElement Nothing()
    {
        var isNew = Model.Accounts.Count == 0;
        return isNew
            ? Empty("building.columns.fill", Theme.Pink, "No banks yet", "Connect a bank to pull transactions automatically, or add them by hand.", "Add one by hand", () => Ui.Run(App.Window.Present(new TransactionEditor(null))))
            : Empty("magnifyingglass", Theme.Cyan, "Nothing here", "Nothing matches what you are looking for. Try a different search or clear the filter.");
    }

    // What can be done to a transaction

    public void Toggle(Guid id)
    {
        if (!_expanded.Remove(id)) _expanded.Add(id);
        _list.Fill(_expanded);
    }

    public static async Task Edit(Transaction transaction)
    {
        var editor = new TransactionEditor(transaction);
        await App.Window.Present(editor);
        if (editor.Similar is { } proposal) await App.Window.Present(new SimilarSheet(proposal));
    }

    /// <summary>The same for the right-click menu and the row's own, so the two can never drift apart.</summary>
    public static IEnumerable<Ui.MenuEntry?> Actions(Transaction transaction)
    {
        var rule = Model.ProposedHideRule(transaction);
        return
        [
            new("Edit…", () => Ui.Run(Edit(transaction)), "pencil"),
            new("Combine with…", () => Ui.Run(App.Window.Present(new CombineSheet(transaction))), "link"),
            Model.Linked(transaction).Count > 0 ? new("Separate combined entries", () => Ui.Run(Model.SeparateAll(transaction)), "scissors") : null,
            Ui.MenuEntry.Divider,
            new("Hide from budget", () => Ui.Run(Model.SetHidden(true, transaction)), "eye.slash"),
            rule is null ? null : new($"Always hide “{(rule.Label.Length > 32 ? rule.Label[..31] + "…" : rule.Label)}”…", () => Ui.Run(AlwaysHide(rule)), "eye.slash.circle")
        ];
    }

    /// <summary>Files the transaction, then offers the others from the same place. Clearing a category offers nothing.</summary>
    private static async Task Categorize(Transaction transaction, Guid? category)
    {
        Model.ErrorMessage = null;
        await Model.SetCategory(category, transaction);
        if (category is { } id && Model.ErrorMessage is null && await Model.SimilarTo(transaction, id) is { } proposal)
            await App.Window.Present(new SimilarSheet(proposal));
    }

    /// <summary>Counts first, so the question can say exactly what will happen.</summary>
    private static async Task AlwaysHide(HideRule rule)
    {
        var count = await Model.VisibleCount(rule);
        var what = count == 1 ? "the 1 transaction" : $"all {count} transactions";
        var which = rule.CounterpartyIban is { } iban ? $"to or from account •••• {iban[^Math.Min(4, iban.Length)..]}" : $"with “{rule.Label}”";
        if (await Question.Confirm($"Always hide “{rule.Label}”?",
            $"This hides {what} {which} in this budget, and any that arrive later. They stop counting towards anything. You can bring them back under Hidden in Activity.",
            count == 1 ? "Always hide" : $"Hide all {count}", destructive: false)) await Model.AddHideRule(rule);
    }

    // Rows

    public static string? AccountName(Transaction t) => Model.Accounts.FirstOrDefault(a => a.Id == t.AccountId)?.Name;

    /// <summary>The account, plus the payment reference when it adds something the title does not already say.</summary>
    public static string Detail(Transaction t, string? first = null, string? instead = null) => string.Join(" · ",
        new[] { first, AccountName(t), instead ?? (t.RemittanceInfo != t.DisplayName ? t.RemittanceInfo : null) }.Where(s => !string.IsNullOrEmpty(s)));

    private static Color AmountColor(Money amount) => amount.MinorUnits > 0 ? Theme.Positive : Theme.Ink;

    public UIElement Row(Transaction transaction, bool isExpanded)
    {
        var category = Model.CategoryById(transaction.CategoryId);
        var parts = Model.Linked(transaction);
        var net = Model.NetAmount(transaction);

        var title = Ui.Row(6,
            Ui.Label(transaction.DisplayName, 13, weight: FontWeights.SemiBold),
            transaction.Status == TransactionStatus.Pending ? Ui.Chip("Pending", Theme.Amber, scale: .85) : null,
            AppModel.IsManual(transaction) ? Ui.Chip("Manual", Theme.VioletSoft, scale: .85) : null,
            parts.Count > 0 ? Ui.Tap(Ui.Chip($"{parts.Count}", Theme.Cyan, isExpanded ? "chevron.up" : "link", scale: .85), () => Toggle(transaction.Id), "Combined entries")
                .Tip(isExpanded ? "Hide the combined entries" : "Show what is combined into this") : null);
        var chip = Ui.MenuButton(category is null ? Ui.Chip("Add category", Theme.Amber, "plus") : Ui.Chip(category.Name, category.Tint()), () => CategoryChoices(transaction),
            category is null ? "Add category" : $"Category: {category.Name}").Faded(category is null ? 1 : .65);
        var hoverButtons = Ui.Row(4,
            Ui.MenuButton(Ui.Box(new Icon("ellipsis", 10, Theme.InkMuted), Theme.Sunken, 11).Size(22, 22), () => Actions(transaction), "More").Tip("Hide, combine and more"),
            Ui.RoundButton("pencil", "Edit this transaction", () => Ui.Run(Edit(transaction)))).Faded(0);
        var amount = Ui.Figure(net.Formatted(), 14, AmountColor(net), FontWeights.Bold).Right();
        var row = Ui.Row(12,
            Ui.Badge(category?.SymbolName ?? (net.IsDebit ? "arrow.up.right" : "arrow.down.left"), category.Tint(), 34),
            Ui.Column(2, title, Detail(transaction, instead: CombinedBreakdown(transaction, net, parts.Count)) is { Length: > 0 } detail ? Ui.Muted(detail) : null).Align(y: VerticalAlignment.Center).Grow(),
            chip, new Border { MinWidth = 96, Child = amount }, hoverButtons);
        var main = Ui.Hovering(Ui.Box(row, radius: 0, padX: 14, padY: 11), Theme.Sunken.Fade(.55), inside =>
        {
            hoverButtons.Opacity = inside ? 1 : 0;
            chip.Opacity = inside || category is null ? 1 : .65;
        }).OnDoubleClick(() => Ui.Run(Edit(transaction)));
        // Reachable by keyboard too, where nothing ever hovers.
        hoverButtons.IsKeyboardFocusWithinChanged += (_, e) => hoverButtons.Opacity = (bool)e.NewValue || main.IsMouseOver ? 1 : 0;
        main.ContextMenu = new ContextMenu();
        main.ContextMenuOpening += (_, _) => main.ContextMenu = Ui.Menu(Actions(transaction));
        return parts.Count == 0 || !isExpanded ? main : Ui.Column(0, main, Ui.Column(0, parts.Select(Part)).Pad(0, 0, 0, 8));
    }

    private static IEnumerable<Ui.MenuEntry?> CategoryChoices(Transaction transaction) =>
    [
        new("Remove category", () => Ui.Run(Categorize(transaction, null)), Enabled: transaction.CategoryId is not null),
        Ui.MenuEntry.Divider,
        .. Model.Categories.Select(c => new Ui.MenuEntry(c.Name, () => Ui.Run(Categorize(transaction, c.Id)), c.SymbolName, Checked: c.Id == transaction.CategoryId))
    ];

    /// <summary>"€40.00 paid, €20.00 back": the sum people want to check at a glance.</summary>
    private static string? CombinedBreakdown(Transaction transaction, Money net, int parts)
    {
        if (parts == 0) return null;
        var (own, others) = (transaction.Amount, net - transaction.Amount);
        if (own.IsDebit == others.IsDebit) return $"{own.Absolute.Formatted()} + {others.Absolute.Formatted()} combined";
        return own.IsDebit ? $"{own.Absolute.Formatted()} paid, {others.Absolute.Formatted()} back" : $"{own.Absolute.Formatted()} in, {others.Absolute.Formatted()} out";
    }

    /// <summary>One entry folded into a combined row, with a way to take it back out.</summary>
    private static UIElement Part(Transaction part)
    {
        var separate = Ui.Quiet("Separate", () => Ui.Run(Model.Separate(part)), Theme.InkMuted).Tip("Take this back out, so it counts on its own again").Faded(0);
        separate.IsKeyboardFocusedChanged += (_, e) => separate.Opacity = (bool)e.NewValue ? 1 : 0;
        return Ui.Hovering(Ui.Box(Ui.Row(12,
            new Icon("arrow.turn.down.right", 10, Theme.InkMuted),
            Ui.Column(1, Ui.Label(part.DisplayName, 12), Ui.Muted(Detail(part, part.BookingDate.DayMonth()), 10)).Align(y: VerticalAlignment.Center).Grow(),
            separate,
            new Border { MinWidth = 96, Child = Ui.Figure(part.Amount.Formatted(), 12, part.Amount.MinorUnits > 0 ? Theme.Positive : Theme.InkMuted).Right() },
            // Keeps the amount in line with the row's above, which has its buttons here.
            Ui.Gap(48)).Pad(60, 3, 14, 3), radius: 0), Theme.Sunken.Fade(.4), inside => separate.Opacity = inside ? 1 : 0);
    }

    // Hidden

    private UIElement Hidden()
    {
        var isSearching = !string.IsNullOrEmpty(Model.Filter.SearchText);
        if (Model.HiddenTransactions.Count == 0 && Model.HideRules.Count == 0)
            return Empty("eye.slash", Theme.InkMuted, isSearching ? "Nothing hidden matches" : "Nothing hidden",
                "Hide transfers between your own accounts, and anything else that is not really spending, from the … menu on a transaction. Hidden entries stay here and can be brought back at any time.");
        return Ui.Scroll(Ui.Column(Theme.Space.Stack,
            Model.HideRules.Count > 0 ? HideRules() : null,
            Model.HiddenTransactions.Count == 0
                ? Ui.Placeholder($"No hidden transactions{(isSearching ? " match your search" : "")}.", 90)
                : Ui.ListCard(Model.HiddenTransactions.Select(HiddenRow), 58)).Pad(Theme.Space.Page, 0, Theme.Space.Page, Theme.Space.Page));
    }

    private static UIElement HiddenRow(Transaction transaction)
    {
        var amount = Ui.Figure(Model.NetAmount(transaction).Formatted(), 14, Theme.InkMuted).Right();
        amount.TextDecorations = [new TextDecoration(TextDecorationLocation.Strikethrough, new Pen(Theme.InkMuted.Fade(.6).Brush(), 1), 0, TextDecorationUnit.FontRecommended, TextDecorationUnit.Pixel)];
        return Ui.Hovering(Ui.Box(Ui.Row(12,
            Ui.Badge(transaction.Amount.IsDebit ? "arrow.up.right" : "arrow.down.left", Theme.InkMuted, 34),
            Ui.Column(2, Ui.Label(transaction.DisplayName, 13, weight: FontWeights.SemiBold), Ui.Muted(Detail(transaction, transaction.BookingDate.DayMonthYear()))).Align(y: VerticalAlignment.Center).Grow(),
            new Border { MinWidth = 96, Child = amount },
            Ui.Quiet("Show", () => Ui.Run(Model.SetHidden(false, transaction))).Tip("Bring this back into your budget")), radius: 0, padX: 14, padY: 11), Theme.Sunken.Fade(.55))
            .OnDoubleClick(() => Ui.Run(Edit(transaction)));
    }

    /// <summary>Standing rules, so a transfer hidden "always" can be un-always'd.</summary>
    private static UIElement HideRules() => Ui.Card(Ui.Column(12,
        Ui.CardHeading("Always hidden", "New transactions matching these arrive hidden."),
        Ui.Lined(Model.HideRules.Select(rule => Ui.Row(11,
            Ui.Badge("eye.slash.fill", Theme.InkMuted, 30),
            Ui.Column(1, Ui.Label(rule.Label, 12, weight: FontWeights.SemiBold),
                Ui.Muted(rule.CounterpartyIban is { } iban ? $"Account •••• {iban[^Math.Min(4, iban.Length)..]}, both directions" : $"Any transaction named “{rule.CounterpartyName ?? rule.Label}”", 10)).Align(y: VerticalAlignment.Center).Grow(),
            Ui.Quiet("Stop", () => Ui.Run(Stop(rule)), Theme.InkMuted)).Pad(0, 8)), 42)));

    private static async Task Stop(HideRule rule)
    {
        var answer = await Question.Ask($"Stop hiding “{rule.Label}”?", "New transactions like these will show up in your budget again either way.",
            new Question.Answer("Stop and show them again", IsMain: true), new Question.Answer("Stop, but keep them hidden"));
        if (answer is { } picked) await Model.RemoveHideRule(rule, restore: picked == 0);
    }
}

/// <summary>
/// The list itself. Thousands of rows, so only the ones in view exist, each
/// drawn as its slice of its day's card; the day being read stays named at the
/// top while its entries scroll by.
/// </summary>
internal sealed class TransactionList : Grid
{
    private abstract record Item;
    private sealed record DayHeader(DateTime Day, Money Total) : Item;
    private sealed record Entry(Transaction Transaction, bool IsFirst, bool IsLast, bool IsExpanded, int Version) : Item;

    private readonly ActivityPage _page;
    private readonly ListBox _box;
    private readonly Border _pinned = new() { VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false };
    private List<Item> _items = [];
    private ScrollViewer? _scroller;
    private DateTime? _pinnedDay;
    private int _version;

    public TransactionList(ActivityPage page)
    {
        _page = page;
        var template = new DataTemplate { VisualTree = new FrameworkElementFactory(typeof(RowHost)) };
        template.VisualTree.SetValue(TagProperty, this);
        // Bare containers: the rows bring their own looks, and there is no selection to show.
        var container = new Style(typeof(ListBoxItem));
        container.Setters.Add(new Setter(Control.TemplateProperty, new ControlTemplate(typeof(ListBoxItem)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) }));
        container.Setters.Add(new Setter(FocusableProperty, false));
        _box = new ListBox
        {
            ItemTemplate = template, ItemContainerStyle = container, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(0), Focusable = false,
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(_box, ScrollBarVisibility.Disabled);
        ScrollViewer.SetCanContentScroll(_box, true);
        VirtualizingPanel.SetIsVirtualizing(_box, true);
        VirtualizingPanel.SetVirtualizationMode(_box, VirtualizationMode.Recycling);
        VirtualizingPanel.SetScrollUnit(_box, ScrollUnit.Pixel);
        VirtualizingPanel.SetCacheLength(_box, new VirtualizationCacheLength(1));
        _box.Loaded += (_, _) => Watch();
        Children.Add(_box);
        Children.Add(_pinned);
    }

    public void Fill(IReadOnlySet<Guid> expanded)
    {
        var model = App.Model;
        _version++;
        List<Item> items = [];
        foreach (var day in model.Transactions.GroupBy(t => t.BookingDate.StartOfDay()).OrderByDescending(g => g.Key))
        {
            // Biggest outlay first; combined entries count at their net amount.
            var rows = day.Select(t => (Transaction: t, Net: model.NetAmount(t))).OrderBy(r => r.Net.MinorUnits).ToList();
            items.Add(new DayHeader(day.Key, new Money(rows.Sum(r => r.Net.MinorUnits), rows[0].Net.Currency)));
            items.AddRange(rows.Select((r, i) => new Entry(r.Transaction, i == 0, i == rows.Count - 1, expanded.Contains(r.Transaction.Id), _version)));
        }
        _items = items;
        var offset = _scroller?.VerticalOffset ?? 0;
        _box.ItemsSource = items;
        _pinnedDay = null;
        if (offset > 0) { _box.UpdateLayout(); _scroller?.ScrollToVerticalOffset(offset); }
        Pin();
    }

    private void Watch()
    {
        if (_scroller is not null) return;
        _scroller = Find(_box);
        if (_scroller is not null) _scroller.ScrollChanged += (_, _) => Pin();

        static ScrollViewer? Find(DependencyObject root)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is ScrollViewer found || (found = Find(child)!) is not null) return found;
            }
            return null;
        }
    }

    /// <summary>Keeps the day at the top of the view named while its own heading has scrolled away.</summary>
    private void Pin()
    {
        DayHeader? current = null;
        if (_scroller is { VerticalOffset: > 0 })
        {
            foreach (var host in Hosts(_box))
            {
                if (host.DataContext is not Item item || !host.IsVisible) continue;
                var top = host.TranslatePoint(new Point(0, 0), _box).Y;
                if (top > 0.5 || top + host.ActualHeight <= 0.5) continue;
                var index = _items.IndexOf(item);
                while (index >= 0 && _items[index] is not DayHeader) index--;
                current = index >= 0 ? (DayHeader)_items[index] : null;
                break;
            }
        }
        if (current?.Day == _pinnedDay) return;
        _pinnedDay = current?.Day;
        _pinned.Child = current is null ? null : Header(current, isPinned: true);
    }

    private static IEnumerable<RowHost> Hosts(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is RowHost host) yield return host;
            else foreach (var inner in Hosts(child)) yield return inner;
        }
    }

    private static UIElement Header(DayHeader header, bool isPinned)
    {
        var today = DateTime.Now.StartOfDay();
        var title = header.Day == today ? "Today" : header.Day == today.AddDays(-1) ? "Yesterday" : header.Day.WeekdayDayMonth();
        var row = Ui.Row(8, Ui.Section(title).Grow(), Ui.Figure(header.Total.Formatted(), 11, Theme.InkMuted)).Pad(4, 7);
        return new Border { Child = row, Margin = new Thickness(Theme.Space.Page, 0, Theme.Space.Page, 0), Background = isPinned ? Theme.Canvas.Fade(.94).Brush() : null };
    }

    private UIElement Slice(Entry entry)
    {
        const double corner = Theme.Radius.Card;
        var corners = new CornerRadius(entry.IsFirst ? corner : 0, entry.IsFirst ? corner : 0, entry.IsLast ? corner : 0, entry.IsLast ? corner : 0);
        var content = _page.Row(entry.Transaction, entry.IsExpanded);
        var card = new Border
        {
            Child = entry.IsFirst ? content : Ui.Column(0, Ui.Divider(58), content),
            Background = Theme.Surface.Brush(), BorderBrush = Theme.Line.Brush(), CornerRadius = corners,
            BorderThickness = new Thickness(1, entry.IsFirst ? 1 : 0, 1, entry.IsLast ? 1 : 0),
            Margin = new Thickness(Theme.Space.Page, 0, Theme.Space.Page, entry.IsLast ? 18 : 0)
        };
        if (entry.IsFirst || entry.IsLast)
        {
            // Rounds the row's own highlight to the corners it touches.
            card.SizeChanged += (_, _) =>
            {
                var inner = card.Child.RenderSize;
                card.Child.Clip = new RectangleGeometry(new Rect(0, entry.IsFirst ? 0 : -corner, inner.Width, inner.Height + (entry.IsFirst ? 0 : corner) + (entry.IsLast ? 0 : corner)), corner - 1, corner - 1);
            };
        }
        return card;
    }

    /// <summary>Builds its row when it is given one, which with recycling is every time it scrolls into view.</summary>
    private sealed class RowHost : Decorator
    {
        public RowHost() => DataContextChanged += (_, e) => Child = Tag is TransactionList list ? e.NewValue switch
        {
            DayHeader header => Header(header, false),
            Entry entry => list.Slice(entry),
            _ => null
        } : null;
    }
}
