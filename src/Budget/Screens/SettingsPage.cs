using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Budget.Banking;
using Budget.Look;
using Budget.Sheets;

namespace Budget.Screens;

internal sealed class SettingsPage : Page
{
    protected override Slice Watches => Slice.Ledger | Slice.Credentials | Slice.Sync;

    private static readonly FontFamily Mono = new("Cascadia Mono, Consolas");
    private readonly Field _applicationId = new("00000000-0000-0000-0000-000000000000", size: 12, family: Mono);
    private readonly TextBox _key;
    private readonly UIElement _form;
    private bool _pastesOwnKey;

    public SettingsPage()
    {
        _key = new TextBox
        {
            AcceptsReturn = true, FontFamily = Mono, FontSize = 11, Height = 130, Padding = new Thickness(8), VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            TextWrapping = TextWrapping.NoWrap, Background = Theme.Sunken.Brush(), Foreground = Theme.Ink.Brush(), VerticalContentAlignment = VerticalAlignment.Top
        }.Named("Private key");
        _applicationId.Edited += Update;
        _key.TextChanged += (_, _) => Update();
        _form = Ui.Column(14,
            Field.Labelled("Application ID", _applicationId),
            Ui.Column(6, Ui.Section("Private key"), _key,
                Ui.Muted("Paste the whole PEM file, BEGIN and END lines included. Both key formats work. It is encrypted by Windows for your account and never leaves this PC.", 10, wrap: true)),
            Part(() => Ui.Loud("Save credentials", Theme.Violet, Save, enabled: _applicationId.Text.Trim().Length > 0 && _key.Text.Trim().Length > 0).Right()));
        Compose("Settings", () => "Bank connection and storage", null,
            Ui.Scroll(Ui.Column(Theme.Space.Stack, Part(Connection), Part(Storage)).Pad(Theme.Space.Page, 0, Theme.Space.Page, Theme.Space.Page)));
    }

    private static void OpenGuide() => Ui.Run(App.Window.Present(new SetupGuide()));

    // Bank connection

    private UIElement Connection()
    {
        (_form is FrameworkElement { Parent: Panel holder } ? holder : null)?.Children.Remove(_form);
        var ready = Model.IsCredentialsConfigured;
        var heading = Ui.Row(12, Ui.Badge(ready ? "checkmark.seal.fill" : "key.fill", ready ? Theme.Mint : Theme.Violet, 40),
            Ui.Column(2, Ui.Heading("Bank connection"), Ui.Muted(ready ? "Ready to connect banks" : "Not set up yet")).Align(y: VerticalAlignment.Center).Grow(),
            ready ? Ui.Quiet("Setup guide", OpenGuide, Theme.InkMuted) : null, ready ? Ui.Quiet("Replace", () => Ui.Run(Replace()), Theme.Alert) : null);
        if (ready) return Ui.Card(heading);
        return Ui.Card(Ui.Column(16, heading, Ui.Divider(),
            Ui.Row(12, Ui.Label("Budget reads your bank through Enable Banking, a licensed service that is free for your own accounts. The guide sets it up with you, step by step.", 12, Theme.InkMuted, wrap: true).Grow(), Ui.Loud("Open the setup guide", Theme.Violet, OpenGuide)),
            Ui.Tap(Ui.Row(6, new Icon(_pastesOwnKey ? "chevron.down" : "chevron.right", 9, Theme.InkMuted), Ui.Label("I already have an application ID and a private key", 12, Theme.InkMuted, FontWeights.SemiBold)),
                () => { _pastesOwnKey = !_pastesOwnKey; Update(); }, "I already have an application ID and a private key").Left(),
            _pastesOwnKey ? Ui.Column(14, Steps(), _form) : null));
    }

    /// <summary>The setup is fiddly and easy to get subtly wrong, so the order is spelled out.</summary>
    private static UIElement Steps() => Ui.Box(Ui.Column(9,
        Step(1, "Register an application at enablebanking.com, in the Production environment."),
        Step(2, "Press Activate by linking accounts there, and link each bank you want to use — free, and limited to accounts you link yourself."),
        Step(3, "Register this exact redirect URL, trailing slash included:"),
        new CopyBox(BankAuthCoordinator.RedirectUrl),
        Step(4, "Paste the application ID and private key below.")), Theme.Sunken.Fade(.6), Theme.Radius.Tile, 14, 14);

    private static UIElement Step(int number, string text) => Ui.Row(9,
        Ui.Box(Ui.Label($"{number}", 10, Theme.Surface, FontWeights.Bold).Middle(), Theme.Ink, 8.5).Size(17, 17).Top(), Ui.Muted(text, 11, wrap: true).Grow());

    private void Save()
    {
        if (!Model.SaveCredentials(_applicationId.Text.Trim(), _key.Text)) return;
        _applicationId.Text = "";
        _key.Text = "";
    }

    private static async Task Replace()
    {
        if (await Question.Confirm("Replace the bank connection?", "This forgets the application ID and its private key on this PC. Your transactions stay, but nothing syncs until you set it up again.", "Forget them")) Model.ClearCredentials();
    }

    // Storage

    private static UIElement Storage()
    {
        UIElement Stat(string value, string label, Color tint) =>
            Ui.Box(Ui.Column(3, Ui.Shrinking(Ui.Display(value, 22, tint)), Ui.Muted(label, 10)), tint.Fade(.1), Theme.Radius.Tile, 13, 13).Grow();
        var path = new TextBox { Text = Model.DatabasePath, IsReadOnly = true, FontFamily = Mono, FontSize = 11, Foreground = Theme.InkMuted.Brush(), Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(0), TextWrapping = TextWrapping.Wrap }.Named("Ledger file");
        return Ui.Card(Ui.Column(14,
            Ui.Section("On this PC"),
            Ui.Row(10, Stat($"{Model.Accounts.Count}", "Accounts", Theme.Pink), Stat($"{Model.Transactions.Count}", "Loaded", Theme.Cyan), Stat($"{Model.Categories.Count}", "Categories", Theme.Violet),
                Stat(Model.LastSyncReport is { } report ? $"{report.TotalInserted}" : "—", "New last sync", Theme.Mint)),
            Ui.Divider(),
            Ui.Column(8, Ui.Section("Re-import history"),
                Ui.Muted("Pulls everything your banks still hold, instead of just the last few days. Your categories, notes and manual entries are kept — only details the bank has since corrected get refreshed.", wrap: true),
                Ui.Quiet(Model.IsSyncing ? "Re-importing…" : "Re-import everything", () => Ui.Run(Model.ResyncFullHistory()), enabled: !Model.IsSyncing && Model.Accounts.Count > 0).Left()),
            Ui.Divider(),
            Ui.Row(12, Ui.Column(4, Ui.Section("Ledger file"), path).Grow(), Ui.Quiet("Show in folder", ShowFile, Theme.InkMuted)),
            Ui.Divider(),
            Ui.Muted($"Budget {typeof(SettingsPage).Assembly.GetName().Version?.ToString(3)} for Windows", 11)));
    }

    private static void ShowFile()
    {
        try { using var _ = Process.Start("explorer.exe", $"/select,\"{Model.DatabasePath}\""); }
        catch (System.ComponentModel.Win32Exception e) { Model.ErrorMessage = e.Message; }
    }
}

/// <summary>
/// A value to paste somewhere else exactly as it is. A one-character mismatch,
/// a missing trailing slash most likely, is rejected with an unhelpful error.
/// </summary>
internal sealed class CopyBox : Border
{
    public CopyBox(string value)
    {
        var text = new TextBox { Text = value, IsReadOnly = true, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 11, Foreground = Theme.Ink.Brush(), Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(0), MinHeight = 0, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        var button = new Decorator { VerticalAlignment = VerticalAlignment.Center };
        void Show(bool copied) => button.Child = Ui.Quiet(copied ? "Copied" : "Copy", () => Ui.Run(Copy()), copied ? Theme.Mint : Theme.InkMuted);
        async Task Copy()
        {
            // Another program can be holding the clipboard for a moment.
            try { Clipboard.SetDataObject(value, true); }
            catch (System.Runtime.InteropServices.COMException) { return; }
            Show(true);
            await Task.Delay(2000);
            Show(false);
        }
        Show(false);
        Background = Theme.Surface.Brush();
        BorderBrush = Theme.Line.Brush();
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(Theme.Radius.Row);
        Padding = new Thickness(10, 7, 7, 7);
        Child = Ui.Row(8, text.Grow(), button);
    }
}
