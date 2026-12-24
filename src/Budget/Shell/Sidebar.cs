using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Budget.Look;
using Budget.Models;
using Budget.Screens;
using Budget.Sheets;

namespace Budget.Shell;

internal sealed class Sidebar : Surface
{
    private readonly MainWindow _window;
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromMinutes(1) };

    protected override Slice Watches => Slice.Ledgers | Slice.Accounts | Slice.Transactions | Slice.Sync | Slice.Status;

    public Sidebar(MainWindow window)
    {
        _window = window;
        var wordmark = Ui.Column(0, Ui.Display("Budget", 23), Ui.Muted("your money, plainly")).Pad(22, 24, 22, 16);
        // Low windows scroll the list rather than lose the end of it.
        var list = Ui.Scroll(Part(() => Ui.Column(4, Enum.GetValues<Section>().Select(NavButton)).Pad(12, 0)));
        Content = Ui.Column(0, wordmark, Part(LedgerSwitcher).Pad(12, 0, 12, 16), list.Grow(), Part(SyncFooter));

        // The app syncs on its own and this line is the only sign of when.
        _clock.Tick += (_, _) => Update();
        Loaded += (_, _) => _clock.Start();
        Unloaded += (_, _) => _clock.Stop();
    }

    public void Redraw() => Update();

    private static (string Title, string Symbol, Color Tint) Describe(Section section) => section switch
    {
        Section.Overview => ("Overview", "chart.pie.fill", Theme.Violet),
        Section.Activity => ("Activity", "arrow.left.arrow.right", Theme.Cyan),
        Section.Insights => ("Insights", "chart.xyaxis.line", Theme.Amber),
        Section.Budgets => ("Budgets", "target", Theme.Mint),
        Section.Savings => ("Savings", HoldingKind.Savings.SidebarSymbol(), HoldingKind.Savings.Tint()),
        Section.Stocks => ("Stocks", HoldingKind.Stocks.SidebarSymbol(), HoldingKind.Stocks.Tint()),
        Section.Mortgage => ("Mortgage", "house.fill", MortgageStyle.Tint),
        Section.Categories => ("Categories", "tag.fill", Theme.VioletSoft),
        Section.Banks => ("Banks", "building.columns.fill", Theme.Pink),
        _ => ("Settings", "gearshape.fill", Theme.InkMuted)
    };

    /// <summary>Nudges worth seeing without opening the page: what is still uncategorised, and bank consents running out.</summary>
    private static int Nudge(Section section) => section switch
    {
        Section.Banks => Model.Connections.Count(c => c.IsExpired || c.NeedsReauthSoon),
        Section.Activity => Model.Transactions.Count(t => t.CategoryId is null),
        _ => 0
    };

    private UIElement NavButton(Section section)
    {
        var (title, symbol, tint) = Describe(section);
        var on = _window.Section == section;
        var nudge = Nudge(section);
        var row = Ui.Row(11,
            new Border { Width = 18, Child = new Icon(symbol, 13, on ? tint : Theme.InkMuted) },
            Ui.Label(title, 13, on ? Theme.Ink : Theme.InkMuted, on ? FontWeights.Bold : FontWeights.Medium).Grow(),
            nudge > 0 ? Ui.Capsule(Ui.Label($"{nudge}", 10, Colors.White, FontWeights.Bold), Theme.Amber, 6, 1.5).Align(y: VerticalAlignment.Center) : null);
        var box = Ui.Box(row, on ? tint.Fade(.14) : null, Theme.Radius.Row, 12, 8);
        if (!on) Ui.Hovering(box, Theme.Sunken.Fade(HoverStrength));
        var button = Ui.Tap(box, () => _window.Show(section), title);
        AutomationProperties.SetItemStatus(button, on ? "Selected" : "");
        return button;
    }

    private static double HoverStrength => Theme.IsDark ? .9 : 1;

    private UIElement LedgerSwitcher()
    {
        var current = Model.CurrentLedger;
        var card = Ui.Box(Ui.Row(10,
            Ui.Badge(current?.SymbolName ?? "person.fill", current is null ? Theme.Violet : Theme.Hex(current.ColorHex), 30),
            Ui.Column(0, Ui.Muted("Budget", 10), Ui.Label(current?.Name ?? "—", 13, weight: FontWeights.Bold)).Grow(),
            new Icon("chevron.up.chevron.down", 9, Theme.InkMuted)), Theme.Surface, Theme.Radius.Row, 10, 8, Theme.Line);
        return Ui.MenuButton(card, () =>
        [
            .. Model.Ledgers.Select(ledger => new Ui.MenuEntry(ledger.Name, () => Ui.Run(Model.SwitchLedger(ledger)), ledger.SymbolName, Checked: ledger.Id == Model.CurrentLedgerId)),
            Ui.MenuEntry.Divider,
            new Ui.MenuEntry("New budget…", () => Ui.Run(_window.Present(new LedgerEditor(null))), "plus"),
            current is null ? null : new Ui.MenuEntry($"Edit “{current.Name}”…", () => Ui.Run(_window.Present(new LedgerEditor(current))), "pencil")
        ], $"Budget: {current?.Name}").Tip("Switch between your budgets");
    }

    private UIElement SyncFooter()
    {
        var button = Ui.Loud(Model.IsSyncing ? "Syncing…" : "Sync now", Theme.Ink, () => Ui.Run(Model.Sync()), "arrow.clockwise", !Model.IsSyncing && Model.Accounts.Count > 0);
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        return Ui.Column(10,
            Ui.Divider(),
            button.Pad(16, 0).Tip("Sync now (Ctrl+R)"),
            Model.LastSyncedAt is { } synced ? Ui.Muted($"Last synced {Ui.Ago(synced)}", 10).Pad(18, 0) : null).Pad(0, 0, 0, 18);
    }
}
