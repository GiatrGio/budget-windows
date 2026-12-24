using System.Windows;
using Budget.Look;
using Budget.Models;
using Budget.Sheets;

namespace Budget.Screens;

internal sealed class BanksPage : Page
{
    protected override Slice Watches => Slice.Ledger | Slice.Credentials | Slice.Ledgers;

    private static string BudgetName => Model.CurrentLedger?.Name ?? "this budget";

    public BanksPage()
    {
        var scroller = ScrollingPart(() => Ui.Column(Theme.Space.Stack, Model.Connections.Select(ConnectionCard)));
        Compose("Banks",
            () => Model.Connections.Count == 0 ? "Nothing connected yet" : $"{Ui.Plural(Model.Connections.Count, "bank")} · {Ui.Plural(Model.Accounts.Count, "account")}",
            () =>
            {
                var ready = Model.IsCredentialsConfigured;
                return ready || Model.Connections.Count > 0
                    ? Ui.Loud("Connect a bank", Theme.Pink, Connect, enabled: ready).Tip(ready ? "Authorise a new bank" : "Finish the setup guide in Settings first")
                    : null;
            },
            Part(() => Model.Connections.Count > 0 ? scroller
                : Model.IsCredentialsConfigured
                    ? Empty("building.columns.fill", Theme.Pink, "No banks connected", $"Connect a Dutch or Greek bank and its transactions start flowing into {BudgetName}. You log in at your own bank — this app never sees your credentials.", "Connect a bank", Connect)
                    : Empty("building.columns.fill", Theme.Pink, "No banks connected", "Connecting a bank takes a one-time setup. The guide walks you through it, step by step.", "Open the setup guide", () => Ui.Run(App.Window.Present(new SetupGuide())))));
    }

    private static void Connect() => Ui.Run(App.Window.Present(new ConnectBankSheet()));

    private static UIElement ConnectionCard(BankConnection connection, int index)
    {
        var tint = Theme.Carousel(index);
        var isShared = Model.SharedConnectionIds.Contains(connection.Id);
        var country = Countries.NameOf(connection.AspspCountry);
        var days = $"{connection.DaysUntilExpiry}d left";
        // Consent lapses on a fixed schedule, so the countdown is always on
        // screen rather than only warning once syncing has already broken.
        var consent = connection.IsExpired ? Ui.Chip("Consent expired", Theme.Alert, "exclamationmark", filled: true)
            : connection.NeedsReauthSoon ? Ui.Chip(days, Theme.Amber, "clock", filled: true) : Ui.Chip(days, Theme.Mint, "checkmark");
        var header = Ui.Row(13, Ui.Badge("building.columns.fill", tint, 40),
            Ui.Column(3, Ui.Heading(connection.AspspName), Ui.Muted(isShared ? $"{country} · also used by another budget" : country)
                .Tip(isShared ? "One login shared accounts that belong to different budgets. Each budget only shows its own." : null)).Align(y: VerticalAlignment.Center).Grow(),
            consent.Tip("Banks ask for your permission again when this runs out. Connect the bank again to renew it."), Ui.Quiet("Disconnect", () => Ui.Run(Disconnect(connection)), Theme.InkMuted)).Pad(Theme.Space.Card, Theme.Space.Card);
        var accounts = Model.Accounts.Where(a => a.ConnectionId == connection.Id).ToList();
        return Ui.Card(accounts.Count == 0 ? header : Ui.Column(0, header, Ui.Divider(), Ui.Lined(accounts.Select(a => AccountRow(a, tint)), 58)), 0);
    }

    private static UIElement AccountRow(BankAccount account, System.Windows.Media.Color tint)
    {
        var others = Model.Ledgers.Where(l => l.Id != Model.CurrentLedgerId).ToList();
        return Ui.Row(12,
            Ui.Box(new Icon("creditcard.fill", 12, tint), tint.Fade(.16), 7).Size(30, 30).Align(y: VerticalAlignment.Center).Pad(4, 0, 0, 0),
            Ui.Column(2, Ui.Label(account.Name, 12, weight: FontWeights.SemiBold), account.MaskedIban is { } iban ? Ui.Figure(iban, 10, Theme.InkMuted, FontWeights.Medium) : null).Align(y: VerticalAlignment.Center).Grow(),
            Ui.Muted(account.LastSyncedAt is { } synced ? "Synced " + Ui.Ago(synced) : "Never synced"),
            Ui.Chip(account.Currency, Theme.InkMuted),
            others.Count == 0 ? null : Ui.MenuButton(Ui.Box(new Icon("arrow.right.arrow.left", 10, Theme.InkMuted), Theme.Sunken, 12).Size(24, 24),
                () => [new Ui.MenuEntry("Move to budget", null, Enabled: false), .. others.Select(ledger => new Ui.MenuEntry(ledger.Name, () => Ui.Run(Move(account, ledger)), ledger.SymbolName))],
                "Move this account to another budget").Tip("Move this account to another budget")).Pad(Theme.Space.Card, 11);
    }

    private static async Task Disconnect(BankConnection connection)
    {
        var message = Model.SharedConnectionIds.Contains(connection.Id)
            ? $"This removes its accounts in {BudgetName} and their transactions. The same login also feeds another budget, so those accounts stay and keep syncing."
            : "This removes the bank's accounts and their transactions from this PC. You can reconnect at any time.";
        if (await Question.Confirm($"Disconnect {connection.AspspName}?", message, "Disconnect")) await Model.Disconnect(connection);
    }

    private static async Task Move(BankAccount account, Ledger destination)
    {
        if (await Question.Confirm($"Move “{account.Name}” to {destination.Name}?",
            $"Its whole history goes with it and leaves {BudgetName}. Categories carry over where {destination.Name} has one with the same name; the rest become uncategorised.", "Move account", destructive: false))
            await Model.MoveAccount(account, destination);
    }
}
