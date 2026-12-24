using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Budget.Banking;
using Budget.Look;
using Budget.Screens;
using Microsoft.Win32;

namespace Budget.Sheets;

/// <summary>
/// Opens by itself the first time, and from Settings after that: how to get from
/// a fresh install to transactions coming in. The names of buttons and fields on
/// Enable Banking's pages are quoted as they are there, checked in December 2026.
/// </summary>
internal sealed class SetupGuide : Sheet
{
    private const string SignIn = "https://enablebanking.com/sign-in/";
    private const string Applications = "https://enablebanking.com/cp/applications";
    private const string Privacy = "https://github.com/GiatrGio/budget-windows/blob/main/docs/PRIVACY.md";
    private const string Terms = "https://github.com/GiatrGio/budget-windows/blob/main/docs/TERMS.md";

    private static readonly string[] Steps = ["Welcome", "Your account", "Register Budget", "The key file", "Link your bank", "Connect"];

    private readonly Field _id = new("00000000-0000-0000-0000-000000000000", size: 12, family: new FontFamily("Cascadia Mono, Consolas"));
    private readonly ScrollViewer _scroller;
    private int _step;
    /// <summary>A key file that was renamed, waiting for the ID its name used to hold.</summary>
    private string? _namelessKey;
    private string? _problem;
    private bool _isDropping;

    protected override Slice Watches => Slice.Credentials | Slice.Accounts;
    private static bool HasKey => Model.IsCredentialsConfigured;
    private static bool HasBank => Model.Connections.Count > 0;
    private bool CanContinue => _step != 3 || HasKey;
    protected override Action? DefaultAction => CanContinue ? Next : null;

    /// <param name="step">Where to open; by default where it was left, or at the end once a bank is connected.</param>
    public SetupGuide(int? step = null)
    {
        _step = step ?? (HasBank ? Steps.Length - 1 : Math.Clamp(Model.Settings.SetupGuideStep, 0, HasKey ? Steps.Length - 1 : 3));
        (SheetWidth, SheetHeight) = (640, 720);
        _id.Edited += Update;
        _scroller = Ui.Scroll(Part(Body).Pad(Theme.Space.Page, 4, Theme.Space.Page, Theme.Space.Page));
        Compose(Ui.Column(0, Header("Set up Budget", "Connect your bank once, and your transactions come in by themselves."), Part(Progress).Pad(Theme.Space.Page, 0, Theme.Space.Page, 14)), _scroller, Footer, scrolls: false);
        AllowDrop = true;
        DragOver += (_, e) => { e.Effects = Dropped(e) is null ? DragDropEffects.None : DragDropEffects.Copy; e.Handled = true; Hover(Dropped(e) is not null); };
        DragLeave += (_, _) => Hover(false);
        Drop += (_, e) => { Hover(false); if (Dropped(e) is { } path) Read(path); };
        Ui.Run(PutAway());
    }

    /// <summary>However it is closed, it does not open by itself again.</summary>
    private async Task PutAway()
    {
        await WhenClosed;
        Model.Settings.SetupGuideDone = true;
        Model.Settings.Save();
    }

    // Moving through it

    private void Go(int step)
    {
        _step = step;
        Model.Settings.SetupGuideStep = step;
        Model.Settings.Save();
        _problem = null;
        _scroller.ScrollToTop();
        Update();
    }

    private void Next()
    {
        if (_step == Steps.Length - 1) Close(); else Go(_step + 1);
    }

    private UIElement Progress() => Ui.Row(6, Steps.Select((title, i) =>
    {
        var (now, past) = (i == _step, i < _step);
        var bar = Ui.Box(null, now || past ? Theme.Violet.Fade(now ? 1 : .45) : Theme.Sunken, 2).Size(height: 4);
        // Only back to what has been seen: skipping ahead of the key leads nowhere.
        return Ui.Tap(Ui.Box(Ui.Column(6, bar, Ui.Label(title, 10, now ? Theme.Ink : Theme.InkMuted, now ? FontWeights.Bold : FontWeights.Medium)), padY: 4), () => { if (i < _step || HasKey) Go(i); }, $"Step {i + 1}: {title}").Grow();
    }));

    private UIElement Footer() => Ui.Row(8,
        _step == 0 ? Ui.Quiet("Not now", Close, Theme.InkMuted).Tip("Budget works without a bank too. The guide stays in Settings.") : Ui.Quiet("Back", () => Go(_step - 1), Theme.InkMuted),
        Ui.Spacer(), Ui.Muted(_step == 3 && !HasKey ? "Choose the key file to go on" : null),
        Ui.Loud(_step == 0 ? "Let's start" : _step == Steps.Length - 1 ? HasBank ? "Done" : "Close" : "Continue", Theme.Violet, Next, enabled: CanContinue));

    private UIElement Body() => _step switch { 0 => Welcome(), 1 => Account(), 2 => Register(), 3 => Key(), 4 => Link(), _ => Connect() };

    // Pieces

    private static UIElement Title(string symbol, Color tint, string title, string text) => Ui.Row(14, Ui.Badge(symbol, tint, 46).Top(),
        Ui.Column(5, Ui.Heading(title, 18), Ui.Label(text, 13, Theme.InkMuted, wrap: true)).Grow());

    private static UIElement Numbered(int number, string text, UIElement? below = null) => Ui.Row(12,
        Ui.Box(Ui.Label($"{number}", 11, Theme.Surface, FontWeights.Bold).Middle(), Theme.Ink, 11).Size(22, 22).Top(),
        Ui.Column(9, Ui.Rich(text, 13), below).Grow());

    private void Open(string address)
    {
        if (App.OpenInBrowser(new Uri(address))) return;
        _problem = $"Your browser did not open. Go to {address} yourself.";
        Update();
    }

    private UIElement OpenPage(string title, string address) => Ui.Loud(title, Theme.Ink, () => Open(address), "arrow.up.right").Left();

    private UIElement? Problem() => _problem is null ? null : Ui.Box(Ui.Row(9, new Icon("exclamationmark.triangle.fill", 13, Theme.Alert).Top(), Ui.Label(_problem, 12, wrap: true).Grow()), Theme.Alert.Fade(.1), Theme.Radius.Row, 12, 11);

    // The steps

    private static UIElement Welcome()
    {
        UIElement Line(string symbol, Color tint, string title, string text) => Ui.Row(12, Ui.Badge(symbol, tint, 34).Top(),
            Ui.Column(2, Ui.Label(title, 13, weight: FontWeights.SemiBold), Ui.Muted(text, 12, wrap: true)).Grow());
        return Ui.Column(18,
            Title("building.columns.fill", Theme.Violet, "Your bank, in Budget", "It takes about fifteen minutes, once. You need your email and the way you normally log in to your bank."),
            Ui.Card(Ui.Column(16,
                Line("link", Theme.Cyan, "How it connects", "Banks only share data through licensed companies. Budget uses one called Enable Banking, which is free for your own personal accounts. You make your own free account there, so nobody else is in between."),
                Line("lock.fill", Theme.Mint, "It can only look", "You log in on your bank's own page. Budget never sees your password, and it cannot move money."),
                Line("laptopcomputer", Theme.Pink, "It stays on this PC", "Your transactions are kept on this PC and nowhere else. There is no Budget server."))),
            Ui.Notice("No rush: you can look around first and add entries by hand. This guide stays in Settings, and picks up where you left off."));
    }

    private UIElement Account() => Ui.Column(20,
        Title("person.fill", Theme.Cyan, "Make your Enable Banking account", "There is no password to think of: you log in with a link they email you."),
        Ui.Card(Ui.Column(18,
            Numbered(1, "Open their sign-in page.", OpenPage("Open Enable Banking", SignIn)),
            Numbered(2, "Type your email address and send it. This makes your account if you do not have one yet."),
            Numbered(3, "Open the email you get, and click the link in it. You are now in their **Control Panel**."))),
        Problem(),
        Ui.Notice("No email after a few minutes? Look in your spam folder."));

    private UIElement Register()
    {
        UIElement Fill(string field, UIElement value) => Ui.Row(12, Ui.Label(field, 12, weight: FontWeights.SemiBold, wrap: true).Size(170), value.Grow()).Pad(0, 7);
        UIElement Say(string text) => Ui.Rich(text, 12, Theme.InkMuted);
        return Ui.Column(20,
            Title("key.fill", Theme.Violet, "Register Budget", "This tells Enable Banking that Budget on this PC is yours, and gives you a key file for it."),
            Ui.Card(Ui.Column(18,
                Numbered(1, "Open **API applications** in the Control Panel.", OpenPage("Open API applications", Applications)),
                Numbered(2, "Fill in the form for a new application like this. Copy what has a Copy button exactly.", Ui.Lined([
                    Fill("Environment", Say("Choose **Production**, not Sandbox")),
                    Fill("Private key", Say("Leave it on **Generate in the browser**")),
                    Fill("Application name", new CopyBox("Budget")),
                    Fill("Allowed redirect URLs", new CopyBox(BankAuthCoordinator.RedirectUrl)),
                    Fill("Description", new CopyBox("Reads my own accounts for my personal budget")),
                    Fill("Email for data protection matters", Say("Your own email address")),
                    Fill("Privacy policy URL", new CopyBox(Privacy)),
                    Fill("Terms of service URL", new CopyBox(Terms))])),
                Numbered(3, "Press **Register**. Your browser downloads a file with a long name ending in **.pem**. That is your key; you need it in the next step."))),
            Problem(),
            Ui.Notice("The key file is offered only once. If it gets lost, register Budget again and use the new file.", tint: Theme.Amber));
    }

    // The key

    private UIElement Key()
    {
        UIElement zone;
        if (HasKey && _namelessKey is null)
            zone = Ui.Box(Ui.Column(8, Ui.Badge("checkmark.seal.fill", Theme.Mint, 48), Ui.Heading("Budget has your key", 16).Middle(),
                Ui.Label("It is encrypted by Windows, for your account on this PC only. You can delete the downloaded file now.", 12, Theme.InkMuted, wrap: true).Centered(),
                Ui.Quiet("Use another file", Choose, Theme.InkMuted).Middle().Pad(0, 6, 0, 0)), Theme.Mint.Fade(.08), Theme.Radius.Card, 28, 26, Theme.Mint.Fade(.4));
        else if (_namelessKey is not null)
            zone = Ui.Card(Ui.Column(12, Ui.Label("The key is fine, but the file was renamed, so the application's ID is missing.", 13, weight: FontWeights.SemiBold, wrap: true),
                Ui.Muted("Find Budget under API applications in the Control Panel and copy its Application ID.", 12, wrap: true), Detach(_id),
                Ui.Row(8, Ui.Quiet("Choose another file", Choose, Theme.InkMuted), Ui.Spacer(), Ui.Loud("Save", Theme.Violet, () => Store(_id.Text.Trim(), _namelessKey), enabled: KeyFile.ApplicationIdIn(_id.Text) is not null))));
        else
            zone = Ui.Box(Ui.Column(10, Ui.Badge("arrow.down.circle.fill", Theme.Violet, 48), Ui.Heading("Drop the key file here", 16).Middle(),
                Ui.Label("Or choose it yourself. It is most likely in your Downloads folder.", 12, Theme.InkMuted, wrap: true).Centered(),
                Ui.Loud("Choose the file", Theme.Violet, Choose).Middle().Pad(0, 6, 0, 0)), _isDropping ? Theme.Violet.Fade(.14) : Theme.Surface, Theme.Radius.Card, 28, 32, _isDropping ? Theme.Violet : Theme.Line, _isDropping ? 2 : 1);
        return Ui.Column(20,
            Title("key.fill", Theme.Violet, "Give Budget the key file", "It is the file your browser just downloaded, with a long name ending in .pem."), zone, Problem());
    }

    private static UIElement Detach(FrameworkElement element)
    {
        (element.Parent as Panel)?.Children.Remove(element);
        return element;
    }

    private void Hover(bool over)
    {
        if (_isDropping == over) return;
        _isDropping = over;
        Update();
    }

    private string? Dropped(DragEventArgs e) => _step == 3 && e.Data.GetData(DataFormats.FileDrop) is string[] { Length: 1 } files ? files[0] : null;

    private void Choose()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Choose the key file", Filter = "Key file (*.pem)|*.pem|All files|*.*",
            InitialDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads")
        };
        if (dialog.ShowDialog(App.Window) == true) Read(dialog.FileName);
    }

    /// <summary>Everything is in the one file: the key inside, and the application's ID in its name.</summary>
    internal void Read(string path)
    {
        (_problem, _namelessKey) = (null, null);
        try
        {
            // A key is a few kilobytes; anything big is some other file.
            var key = new FileInfo(path).Length > 100_000 ? "" : File.ReadAllText(path);
            _problem = KeyFile.ProblemWith(key);
            if (_problem is null)
            {
                if (KeyFile.ApplicationIdIn(Path.GetFileName(path)) is { } id) Store(id, key);
                else _namelessKey = key;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _problem = $"The file could not be read: {e.Message}"; }
        Update();
    }

    private void Store(string id, string key)
    {
        id = KeyFile.ApplicationIdIn(id) ?? id;
        if (Model.SaveCredentials(id, key)) { _namelessKey = null; _id.Text = ""; }
        else (_problem, Model.ErrorMessage) = (Model.ErrorMessage, null);
        Update();
    }

    // The bank

    private UIElement Link() => Ui.Column(20,
        Title("link", Theme.Cyan, "Tell Enable Banking which accounts are yours", "The free plan only works with accounts you have linked there yourself. This step also switches Budget on."),
        Ui.Card(Ui.Column(18,
            Numbered(1, "Go back to **API applications** and find Budget. It says **Inactive**.", OpenPage("Open API applications", Applications)),
            Numbered(2, "Press **Activate by linking accounts**, and choose your country and bank."),
            Numbered(3, "Log in at your bank and approve. Tick every account you want to see in Budget."),
            Numbered(4, "Budget now says **Active** and **Restricted**. That is right: restricted to your own accounts."))),
        Problem(),
        Ui.Notice("Do you use more than one bank? Link each of them now, with Link accounts on the same page. A bank that is not linked there comes back empty in Budget."));

    private UIElement Connect()
    {
        if (HasBank)
            return Ui.Column(20, Title("checkmark.seal.fill", Theme.Mint, "You are connected", $"{string.Join(", ", Model.Connections.Select(c => c.AspspName))} now {(Model.Connections.Count == 1 ? "feeds" : "feed")} into {Model.CurrentLedger?.Name ?? "your budget"}."),
                Ui.Card(Ui.Column(16,
                    Tip("arrow.clockwise", Theme.Cyan, "It keeps itself up to date", "Budget checks your bank when you open it, and again after two hours. Sync now is there for in between."),
                    Tip("tag.fill", Theme.Violet, "File a few by hand", "Open Activity and give some transactions a category. Budget remembers each shop and files the next ones by itself."),
                    Tip("clock", Theme.Amber, "Banks ask again twice a year", "Most let you share for 180 days at a time. Banks shows how long is left; connect again when it runs out."))),
                Ui.Quiet("Connect another bank", OpenBanks, symbol: "plus").Left());
        return Ui.Column(20,
            Title("building.columns.fill", Theme.Pink, "Connect your bank to Budget", "Last step. Your bank asks you to approve once more, this time for Budget itself."),
            Ui.Card(Ui.Column(18,
                Numbered(1, "Choose your country and your bank.", Ui.Loud("Choose your bank", Theme.Pink, OpenBanks, enabled: HasKey).Left()),
                Numbered(2, "Your browser opens at your bank. Log in and approve."),
                Numbered(3, "If your browser asks whether it may open Budget, say yes. Your transactions arrive within a minute or so."))),
            Problem(),
            HasKey ? Ui.Notice("The bank says it shared no accounts? Then it is not linked yet: go back one step and link it.") : Ui.Notice("Budget needs its key file first: go back to that step.", tint: Theme.Amber));
    }

    private static UIElement Tip(string symbol, Color tint, string title, string text) => Ui.Row(12, Ui.Badge(symbol, tint, 34).Top(),
        Ui.Column(2, Ui.Label(title, 13, weight: FontWeights.SemiBold), Ui.Muted(text, 12, wrap: true)).Grow());

    private static void OpenBanks() => Ui.Run(App.Window.Present(new ConnectBankSheet()));
}
