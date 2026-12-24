using System.Security.Cryptography;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Budget.Look;
using Budget.Models;
using Budget.Persistence;
using Budget.Screens;
using Budget.Sheets;
using Budget.Shell;

namespace Budget.Tests;

/// <summary>
/// Opens the real app on made-up data, goes through every page and sheet, presses
/// the buttons that matter and keeps a picture of each. Windows only:
/// <c>Budget.Screens &lt;folder for pictures&gt; first|sample|dark</c>
/// </summary>
internal static class Program
{
    private static string _pictures = "";
    private static int _failures;
    private static int _number;
    private static MainWindow Window => App.Window;
    private static AppModel Model => App.Model;

    [STAThread]
    private static int Main(string[] arguments)
    {
        var (output, act) = (arguments[0], arguments[1]);
        _pictures = Directory.CreateDirectory(Path.Combine(output, act)).FullName;
        var data = Directory.CreateTempSubdirectory("budget-screens-").FullName;
        if (act != "first")
        {
            using var store = new LedgerStore(Path.Combine(data, "budget.sqlite"));
            Sample.Fill(store);
        }
        var secrets = new MemorySecrets();
        if (act != "first")
        {
            using var key = RSA.Create(2048);
            secrets.Set(Banking.Secret.ApplicationId, "0f3c1a2b-1111-2222-3333-abcdefabcdef");
            secrets.Set(Banking.Secret.PrivateKeyPem, key.ExportPkcs8PrivateKeyPem());
        }
        var bank = new PretendBank();
        var app = App.Create(data, secrets, url =>
        {
            Model.HandleAuthCallback(new Uri($"budgetapp://auth?code=abc&state={bank.State}"));
            return true;
        }, new HttpClient(bank));
        app.DispatcherUnhandledException += (_, e) => { Fail($"unhandled: {e.Exception}"); e.Handled = true; };
        Window.Loaded += async (_, _) =>
        {
            try
            {
                await Until(() => Model.Status == AppStatus.Ready, "the database opens");
                if (act == "dark") Theme.Set(app, true);
                await (act == "first" ? FirstStart(data) : act == "dark" ? Dark() : Everything());
                Expect(Icon.Missing.Count == 0, $"every icon exists; missing: {string.Join(", ", Icon.Missing)}");
                var stored = Model.Categories.Select(c => c.SymbolName).Where(s => !Icon.Exists(s)).ToList();
                Expect(stored.Count == 0, $"every stored icon exists; missing: {string.Join(", ", stored)}");
            }
            catch (Exception e) { Fail($"stopped: {e}"); await Shot("where-it-stopped"); }
            app.Shutdown();
        };
        // The build machine has a small screen; the pictures are of the usual size.
        (Window.Width, Window.Height) = (1180, 780);
        Window.Show();
        app.Run();
        Console.WriteLine($"{act}: {_number} pictures, {_failures} failures");
        return _failures == 0 ? 0 : 1;
    }

    // What happens the first time

    private static async Task FirstStart(string data)
    {
        var file = Path.Combine(data, "credentials.dat");
        new Services.ProtectedSecrets(file).Set(Banking.Secret.PrivateKeyPem, "a key nobody may read");
        Expect(new Services.ProtectedSecrets(file).Get(Banking.Secret.PrivateKeyPem) == "a key nobody may read", "the key comes back from Windows' protected storage");
        Expect(!System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(file)).Contains("nobody"), "and is not readable in the file");

        await Until(() => Window.TopSheet is SetupGuide, "the setup guide opens by itself");
        var guide = (SetupGuide)Window.TopSheet!;
        await Shot("guide-welcome");
        await Press("Let's start");
        await Shot("guide-account");
        await Press("Continue");
        await Shot("guide-register", scroll: true);
        guide.Close();
        await Settle();
        guide = new SetupGuide();
        Ui.Run(Window.Present(guide));
        await Settle();
        Button("Open API applications");
        await Press("Continue");
        await Shot("guide-key");
        Expect(!Button("Continue").IsEnabled, "no going on without a key");

        using var key = RSA.Create(2048);
        string Write(string name, string text) { var path = Path.Combine(data, name); File.WriteAllText(path, text); return path; }
        guide.Read(Write("wrong.pem", key.ExportSubjectPublicKeyInfoPem()));
        await Shot("guide-key-wrong");
        Expect(!Model.IsCredentialsConfigured, "a public key is not taken");
        guide.Read(Write("renamed.pem", key.ExportPkcs8PrivateKeyPem()));
        await Shot("guide-key-renamed");
        guide.Read(Write("0f3c1a2b-1111-2222-3333-abcdefabcdef.pem", key.ExportPkcs8PrivateKeyPem()));
        await Shot("guide-key-saved");
        Expect(Model.IsCredentialsConfigured, "the downloaded file is all it needs");

        await Press("Continue");
        await Shot("guide-link");
        await Press("Continue");
        await Shot("guide-connect");
        await Press("Choose your bank");
        await Until(() => Window.TopSheet is ConnectBankSheet, "the list of banks opens");
        await Settle(600);
        await Shot("connect-bank");
        await Press("Connect");
        await Until(() => Window.TopSheet is SetupGuide && Model.Connections.Count == 1, "connecting brings the guide back");
        Expect(Model.Transactions.Count == 2, $"the transactions arrived: {Model.Transactions.Count}");
        await Shot("guide-connected");
        await Press("Done");
        Expect(Window.TopSheet is null, "the guide closes");
        Expect(AppSettings.Load(Path.Combine(data, "settings.json")).SetupGuideDone, "and does not come back by itself");
        await Shot("overview-after-setup");
        foreach (var section in Enum.GetValues<Section>().Where(s => s != Section.Overview)) await Page(section, $"nearly-empty-{section}", 250, scroll: false);
    }

    // Everything, on a year of entries

    private static async Task Pages()
    {
        foreach (var section in Enum.GetValues<Section>()) await Page(section, section.ToString(), 500, scroll: true);
    }

    private static async Task Dark()
    {
        await Pages();
        await Sheet("dark-entry", () => new TransactionEditor(null), () => Dropped("Category: Uncategorised", "dark-categories"));
        await Sheet("dark-plan", () => new MortgagePlanSheet(Model.Mortgages[0]), scroll: true);
    }

    /// <summary>Each page's other tabs, and the menus.</summary>
    private static async Task Corners()
    {
        async Task Tab(Section section, string button)
        {
            try
            {
                Window.Show(section);
                await Settle(300);
                await Press(button);
                await Settle(400);
                await Shot($"{section}-{button}", scroll: true);
            }
            catch (Exception e) { Fail($"{section} {button}: {e}"); }
        }
        await Tab(Section.Insights, "Trends");
        await Tab(Section.Mortgage, "Repayments");
        await Tab(Section.Mortgage, "Schedule");
        await Tab(Section.Savings, "By account");
        await Tab(Section.Overview, "By account");
        await Tab(Section.Budgets, "Income");
        await Tab(Section.Activity, "Needs a category");
        await Model.SetFilter(new());
        Window.Show(Section.Activity);
        await Settle(300);
        await Dropped("More", "entry-menu");
        await Dropped("Budget: Personal", "budget-menu");
    }

    /// <summary>Opens a menu. It is a window of its own to WPF, so it gets a picture of its own.</summary>
    private static async Task Dropped(string button, string name)
    {
        try
        {
            await Press(button);
            await Settle(300);
            var open = PresentationSource.CurrentSources.OfType<System.Windows.Interop.HwndSource>()
                .Where(s => s.RootVisual is FrameworkElement { IsVisible: true, ActualWidth: > 0 } and not MainWindow).Select(s => (FrameworkElement)s.RootVisual).ToList();
            Expect(open.Count > 0, $"{name} opens");
            _number++;
            foreach (var menu in open) Draw($"{_number:00}-{name}", menu);
            foreach (var menu in open.Select(m => m.Parent as System.Windows.Controls.Primitives.Popup ?? LogicalTreeHelper.GetParent(m) as System.Windows.Controls.Primitives.Popup)) if (menu is not null) menu.IsOpen = false;
            foreach (var menu in open.SelectMany(Below).OfType<ContextMenu>()) menu.IsOpen = false;
            await Settle();
        }
        catch (Exception e) { Fail($"{name}: {e}"); }
    }

    private static async Task Everything()
    {
        await Pages();
        await Corners();
        Transaction Entry(string name) => Model.Transactions.First(t => t.CounterpartyName == name);

        Window.Show(Section.Activity);
        await Settle();
        await Sheet("new-entry", () => new TransactionEditor(null), async () =>
        {
            await Type("0,00|0.00", "12.50"); await Type("", "Corner shop", second: true);
            await Shot("new-entry-filled");
        });
        await Sheet("edit-entry", () => new TransactionEditor(Entry("Coolblue")));
        await Sheet("combine", () => new CombineSheet(Entry("Coolblue")));
        var source = Entry("Lidl");
        if (await Model.SimilarTo(source with { }, Model.Categories.First(c => c.Name == "Shopping").Id) is { } proposal) await Sheet("similar", () => new SimilarSheet(proposal));
        else Fail("nothing similar was proposed");
        await Sheet("new-category", () => new CategoryEditor(null, CategoryKind.Expense), scroll: true);
        await Sheet("edit-category", () => new CategoryEditor(Model.Categories[0], CategoryKind.Expense), scroll: true);
        await Sheet("new-budget", () => new LedgerEditor(null), scroll: true);
        await Sheet("connect-bank", () => new ConnectBankSheet());
        var (savings, stocks) = (Model.HoldingsOf(HoldingKind.Savings)[0], Model.HoldingsOf(HoldingKind.Stocks)[0]);
        await Sheet("new-savings", () => new HoldingEditor(null, HoldingKind.Savings), scroll: true);
        await Sheet("edit-stocks", () => new HoldingEditor(stocks, HoldingKind.Stocks), scroll: true);
        await Sheet("new-holding-entry", () => new HoldingEntryEditor(null, savings));
        await Sheet("edit-holding-entry", () => new HoldingEntryEditor(Model.EntriesOf(stocks)[^1], stocks));
        var home = Model.Mortgages[0];
        await Sheet("mortgage-plan", () => new MortgagePlanSheet(home), scroll: true);
        await Sheet("new-mortgage", () => new MortgagePlanSheet(null), scroll: true);
        await Sheet("repayment", () => new RepaymentSheet(null, home));
        await Sheet("planned-extra", () => new PlannedExtraSheet(null, home));

        // An entry typed in and saved with the button people press.
        var before = Model.Transactions.Count;
        Ui.Run(Window.Present(new TransactionEditor(null)));
        await Settle();
        await Type("0,00|0.00", "12.50");
        await Type("", "Corner shop", second: true);
        await Press("Add entry");
        await Until(() => Window.TopSheet is null, "saving closes the sheet");
        Expect(Model.Transactions.Count == before + 1, "the entry was added");
        Expect(Model.Transactions.Any(t => t.CounterpartyName == "Corner shop" && t.Amount.MinorUnits == -1250), "with its name and as money out");

        // The other budget is empty: every page's first impression.
        await Model.SwitchLedger(Model.Ledgers[1]);
        foreach (var section in Enum.GetValues<Section>()) await Page(section, $"empty-{section}", 250, scroll: false);
        await Model.SwitchLedger(Model.Ledgers[0]);

        Model.ErrorMessage = "Could not reach the bank API: the connection was closed.";
        Window.Show(Section.Overview);
        await Settle(400);
        await Shot("banner");
        Model.ErrorMessage = null;

        (Window.MinWidth, Window.MinHeight, Window.Width, Window.Height) = (900, 520, 1000, 660);
        foreach (var section in Enum.GetValues<Section>()) await Page(section, $"smallest-{section}", 300, scroll: false);
        // A 1366 by 768 laptop at 150%.
        (Window.Width, Window.Height) = (910, 520);
        Window.Show(Section.Overview);
        await Settle(300);
        await Shot("tiny-overview");
        await Sheet("tiny-guide", () => new SetupGuide(2));
        await Sheet("tiny-entry", () => new TransactionEditor(null));
    }

    // One that fails does not keep the rest from being looked at.

    private static async Task Page(Section section, string name, int wait, bool scroll)
    {
        try
        {
            Window.Show(section);
            await Settle(wait);
            await Shot(name, scroll);
        }
        catch (Exception e) { Fail($"{name}: {e}"); }
    }

    private static async Task Sheet(string name, Func<Sheet> make, Func<Task>? then = null, bool scroll = false)
    {
        try
        {
            var sheet = make();
            Ui.Run(Window.Present(sheet));
            await Settle(500);
            await Shot(name, scroll);
            if (then is not null) await then();
            sheet.Close();
            await Settle(80);
            Expect(Window.TopSheet is null, $"{name} closes");
        }
        catch (Exception e) { Fail($"{name}: {e}"); }
    }

    // Hands and eyes

    private static async Task Settle(int milliseconds = 250)
    {
        await Task.Delay(milliseconds);
        await Window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
    }

    private static async Task Until(Func<bool> done, string what)
    {
        for (var i = 0; i < 100 && !done(); i++) await Task.Delay(100);
        Expect(done(), what);
        await Settle();
    }

    private static void Expect(bool holds, string what) { if (!holds) Fail(what); }
    private static void Fail(string what) { _failures++; Console.WriteLine($"FAIL {what}"); }

    private static IEnumerable<DependencyObject> Below(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            yield return child;
            foreach (var deeper in Below(child)) yield return deeper;
        }
    }

    /// <summary>What can be reached now: the open sheet, or else the window.</summary>
    private static DependencyObject InFront => Window.TopSheet is { } sheet ? sheet : (DependencyObject)Window.Content;

    private static Button Button(string name) => Below(InFront).OfType<Button>().FirstOrDefault(b => b.IsVisible && AutomationProperties.GetName(b) == name)
        ?? throw new InvalidOperationException($"There is no button “{name}”. There are: {string.Join(", ", Below(InFront).OfType<Button>().Select(AutomationProperties.GetName))}");

    private static async Task Press(string name)
    {
        ((IInvokeProvider)new ButtonAutomationPeer(Button(name)).GetPattern(PatternInterface.Invoke)).Invoke();
        await Settle();
    }

    private static async Task Type(string prompts, string text, bool second = false)
    {
        var fields = Below(InFront).OfType<TextBox>().Where(f => f.IsVisible && !f.IsReadOnly).ToList();
        var field = second ? fields[1] : fields.First(f => prompts.Split('|').Contains(AutomationProperties.GetName(f)));
        field.Text = text;
        await Settle(120);
    }

    private static async Task Shot(string name, bool scroll = false)
    {
        await Settle(60);
        _number++;
        Draw($"{_number:00}-{name}");
        if (!scroll) return;
        var scroller = Below(InFront).OfType<ScrollViewer>().Where(s => s.IsVisible && s.ScrollableHeight > 1 && s.ActualHeight > 200).MaxBy(s => s.ActualHeight);
        if (scroller is null) return;
        for (var part = 2; part < 9 && scroller.VerticalOffset < scroller.ScrollableHeight - 1; part++)
        {
            scroller.ScrollToVerticalOffset(scroller.VerticalOffset + scroller.ViewportHeight - 60);
            await Settle(200);
            Draw($"{_number:00}-{name}-{part}");
        }
        scroller.ScrollToTop();
        await Settle(60);
    }

    private static void Draw(string name, FrameworkElement? what = null)
    {
        const double scale = 1.25;
        var content = what ?? (FrameworkElement)Window.Content;
        var bounds = new Rect(0, 0, content.ActualWidth, content.ActualHeight);
        var picture = new RenderTargetBitmap((int)(bounds.Width * scale), (int)(bounds.Height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        var ground = new DrawingVisual();
        using (var context = ground.RenderOpen()) context.DrawRectangle(Theme.Sunken.Brush(), null, bounds);
        picture.Render(ground);
        picture.Render(content);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(picture));
        using var file = File.Create(Path.Combine(_pictures, name + ".png"));
        encoder.Save(file);
    }
}
