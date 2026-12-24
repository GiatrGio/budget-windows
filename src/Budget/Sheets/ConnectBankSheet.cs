using System.Windows;
using System.Windows.Controls;
using Budget.Banking;
using Budget.Look;

namespace Budget.Sheets;

internal static class Countries
{
    /// <summary>The two this app was made for, one click away.</summary>
    public static readonly (string Code, string Name)[] Main = [("NL", "Netherlands"), ("GR", "Greece")];

    /// <summary>
    /// The rest of the EEA, behind a menu: pan-European banks like Revolut and
    /// Wise tie consent to the country the account was opened in, which is not
    /// always the country you live in.
    /// </summary>
    public static readonly (string Code, string Name)[] Others =
    [
        ("AT", "Austria"), ("BE", "Belgium"), ("BG", "Bulgaria"), ("HR", "Croatia"), ("CY", "Cyprus"), ("DK", "Denmark"), ("EE", "Estonia"), ("FI", "Finland"), ("FR", "France"),
        ("DE", "Germany"), ("HU", "Hungary"), ("IS", "Iceland"), ("IE", "Ireland"), ("IT", "Italy"), ("LV", "Latvia"), ("LI", "Liechtenstein"), ("LT", "Lithuania"), ("LU", "Luxembourg"),
        ("MT", "Malta"), ("NO", "Norway"), ("PL", "Poland"), ("PT", "Portugal"), ("RO", "Romania"), ("SK", "Slovakia"), ("SI", "Slovenia"), ("ES", "Spain"), ("SE", "Sweden")
    ];

    public static string NameOf(string code) => Main.Concat(Others).FirstOrDefault(c => c.Code == code.ToUpperInvariant()).Name ?? code;
}

/// <summary>Pick your bank; the browser opens at its login.</summary>
internal sealed class ConnectBankSheet : Sheet
{
    protected override Slice Watches => Slice.None;

    private string _country = "NL";
    private List<EB.Aspsp>? _banks;
    private string? _problem;
    private string _search = "";
    private EB.Aspsp? _connecting;

    public bool HasConnected { get; private set; }

    public ConnectBankSheet()
    {
        (SheetWidth, SheetHeight) = (560, 640);
        // Start where the person most likely banks.
        var region = System.Globalization.RegionInfo.CurrentRegion.TwoLetterISORegionName;
        if (Countries.Main.Concat(Countries.Others).Any(c => c.Code == region)) _country = region;

        var search = Field.Search("", text => { _search = text.Trim(); Update(); });
        var list = Ui.Scroll(Part(List).Pad(Theme.Space.Page, 0, Theme.Space.Page, Theme.Space.Page));
        Content = Ui.Column(0,
            Header("Connect a bank", "You log in at your own bank. This app only ever sees the transactions you approve."),
            Ui.Row(8, Part(CountryPicker).Grow(), search).Pad(Theme.Space.Page, 0, Theme.Space.Page, 16),
            Part(() => _connecting is null ? null : Waiting()),
            Part(() => _connecting is not null ? null : _banks is null && _problem is null ? Ui.Column(12, Ui.Spinner().Align(HorizontalAlignment.Center), Ui.Muted("Finding banks…", 12).Middle()).Middle() : _problem is not null || Shown.Count == 0 ? Nothing() : list).Grow());
        Ui.Run(Load());
        // Closing it gives up on a login still open in the browser.
        Ui.Run(GiveUp());
    }

    private async Task GiveUp()
    {
        await WhenClosed;
        if (_connecting is not null) Model.CancelAuthorization();
    }

    private List<EB.Aspsp> Shown => [.. (_banks ?? []).Where(b => _search.Length == 0 || b.Name.Contains(_search, StringComparison.CurrentCultureIgnoreCase))];

    private UIElement CountryPicker()
    {
        Button Chip(string code, string name)
        {
            var on = code == _country;
            return Ui.Tap(Ui.Capsule(Ui.Label(name, 12, on ? Theme.Ink : Theme.InkMuted, on ? FontWeights.Bold : FontWeights.Medium), on ? Theme.Surface : null, 14, 8, on ? Theme.Ink.Fade(.18) : Theme.Line), () => Pick(code), name);
        }
        // A country chosen from the menu gets a chip of its own, so the current one is never hidden inside the menu.
        var picked = Countries.Others.FirstOrDefault(c => c.Code == _country);
        return Ui.Row(8, [.. Countries.Main.Select(c => Chip(c.Code, c.Name)), picked.Code is null ? null : Chip(picked.Code, picked.Name),
            Ui.MenuButton(Ui.Capsule(Ui.Row(5, Ui.Muted("Elsewhere", 12), new Icon("chevron.down", 8, Theme.InkMuted)), null, 14, 8, Theme.Line),
                () => Countries.Others.Select(c => new Ui.MenuEntry(c.Name, () => Pick(c.Code), Checked: c.Code == _country)), "Other countries")]);
    }

    private void Pick(string country)
    {
        if (_connecting is not null) return;
        _country = country;
        Ui.Run(Load());
    }

    private async Task Load()
    {
        var country = _country;
        (_banks, _problem) = (null, null);
        Update();
        List<EB.Aspsp>? banks = null;
        string? problem = null;
        try { banks = await Model.AvailableBanks(country); }
        catch (Exception e) { problem = e.Message; }
        if (country != _country) return;
        (_banks, _problem) = (banks, problem);
        Update();
    }

    private UIElement Nothing() => Page.Empty("magnifyingglass", Theme.Cyan, "No banks found",
        _problem ?? (_search.Length > 0 ? $"Nothing matches “{_search}”." : "No institutions came back for this country. Check your credentials in Settings."),
        _problem is null ? null : "Try again", () => Ui.Run(Load()));

    private UIElement List() => Ui.ListCard(Shown.Select((bank, i) =>
    {
        var connect = Ui.Quiet("Connect", () => Ui.Run(Connect(bank))).Faded(.75);
        return Ui.Hovering(Ui.Box(Ui.Row(13, Ui.Badge("building.columns.fill", Theme.Carousel(i), 34),
            Ui.Column(2, Ui.Row(6, Ui.Label(bank.Name, 13, weight: FontWeights.SemiBold), bank.Beta == true ? Ui.Chip("Beta", Theme.Amber, scale: .85) : null),
                Ui.Muted($"Stays connected for {(int)bank.ConsentValidity.TotalDays} days")).Align(y: VerticalAlignment.Center).Grow(), connect),
            radius: 0, padX: 15, padY: 12), Theme.Sunken.Fade(.5), inside => connect.Opacity = inside ? 1 : .75);
    }), 60);

    /// <summary>What is going on while the browser has the person's attention, and a way out of it.</summary>
    private UIElement Waiting() => Ui.Card(Ui.Column(14,
        Ui.Badge("building.columns.fill", Theme.Pink, 48),
        Ui.Heading($"Log in at {_connecting!.Name}", 16).Middle(),
        Ui.Label("Your browser has opened. Approve access there and you are brought back here; the first import can take a minute.", 12, Theme.InkMuted, wrap: true).Centered(),
        Ui.Spinner().Align(HorizontalAlignment.Center),
        Ui.Quiet("Cancel", () => Model.CancelAuthorization(), Theme.InkMuted).Middle())).Pad(Theme.Space.Page, 8, Theme.Space.Page, 0);

    private async Task Connect(EB.Aspsp bank)
    {
        if (_connecting is not null) return;
        _connecting = bank;
        Update();
        Model.ErrorMessage = null;
        HasConnected = await Model.Connect(bank);
        _connecting = null;
        if (IsClosed) return;
        if (HasConnected) Close(); else Update();
    }
}
