using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using Budget.Look;
using Budget.Models;
using Budget.Screens;
using Budget.Sheets;

namespace Budget.Shell;

internal enum Section { Overview, Activity, Insights, Budgets, Savings, Stocks, Mortgage, Categories, Banks, Settings }

/// <summary>
/// The window: sidebar, the page picked in it, messages along the bottom, and
/// open sheets over the lot. The sidebar carries the app's name, so there is no
/// title bar, only the usual three buttons in the corner.
/// </summary>
internal sealed partial class MainWindow : Window
{
    private const double CaptionHeight = 34;

    private static AppModel Model => App.Model;
    private readonly Grid _root = new();
    private readonly SheetStack _sheets = new();
    private Border _page = new();
    private Sidebar _sidebar = null!;
    private Border _maximize = null!;
    private Guid? _shownLedger;
    private bool _hasOfferedGuide;

    public Section Section { get; private set; } = Section.Overview;
    public Sheet? TopSheet => _sheets.Top;

    public MainWindow()
    {
        Title = "Budget";
        // A small laptop, or a large text size, can leave less room than the app would like.
        var room = SystemParameters.WorkArea;
        (MinWidth, MinHeight) = (Math.Min(1000, room.Width), Math.Min(660, room.Height));
        (Width, Height) = (Math.Min(1180, room.Width), Math.Min(780, room.Height));
        Background = Brushes.Transparent;
        FontFamily = Theme.Text;
        UseLayoutRounding = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
        Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/Budget;component/Assets/Budget.ico"));
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = CaptionHeight, GlassFrameThickness = new Thickness(-1), ResizeBorderThickness = new Thickness(6), UseAeroCaptionButtons = false, CornerRadius = new CornerRadius(0)
        });
        RestorePlacement();
        Content = _root;
        Rebuild();

        Model.Changed += OnModelChanged;
        Theme.Changed += () => { _sheets.CloseAll(); ApplyFrame(); Rebuild(); };
        Loaded += (_, _) => Ui.Run(Model.Bootstrap());
        // Coming back to the app after a while syncs too, not only starting it.
        Activated += (_, _) => { if (Model.Status == AppStatus.Ready) Ui.Run(Model.SyncIfDue()); };
        StateChanged += (_, _) => FitToState();
        Closing += (_, _) => SavePlacement();
        SourceInitialized += (_, _) =>
        {
            HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)!.AddHook(OnMessage);
            ApplyFrame();
            FitToState();
        };
    }

    // Layout

    private void Rebuild()
    {
        _shownLedger = Model.CurrentLedgerId;
        _root.Children.Clear();
        _root.RowDefinitions.Clear();
        _root.RowDefinitions.Add(new RowDefinition());
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        _sidebar = new Sidebar(this);
        _page = new Border { Child = BuildPage() };
        var side = new Border { Child = _sidebar, Width = 216, Background = (HasMica ? Theme.Canvas.Fade(Theme.IsDark ? .45 : .55) : Theme.Sunken).Brush() };
        var divider = new Border { Width = 1, Background = Theme.Line.Brush() };
        var detail = new Border { Child = _page, Background = Wash.Over(Theme.Canvas) };
        var layout = new DockPanel();
        DockPanel.SetDock(side, Dock.Left);
        DockPanel.SetDock(divider, Dock.Left);
        Ui.Fill(layout, [side, divider, detail]);
        _root.Children.Add(layout);
        _root.Children.Add(_sheets);
        _root.Children.Add(CaptionButtons());
        var banners = new Banners();
        Grid.SetRow(banners, 1);
        _root.Children.Add(banners);
    }

    private UIElement BuildPage() => Model.Status switch
    {
        AppStatus.Loading => Ui.Column(12, Ui.Spinner().Align(HorizontalAlignment.Center), Ui.Muted("Opening your ledger…", 12)).Middle(),
        AppStatus.Failed => Page.Empty("exclamationmark.triangle.fill", Theme.Alert, "Something went sideways", Model.StatusMessage ?? ""),
        _ => Section switch
        {
            Section.Overview => new OverviewPage(),
            Section.Activity => new ActivityPage(),
            Section.Insights => new InsightsPage(),
            Section.Budgets => new BudgetsPage(),
            Section.Savings => new HoldingsPage(HoldingKind.Savings),
            Section.Stocks => new HoldingsPage(HoldingKind.Stocks),
            Section.Mortgage => new MortgagePage(),
            Section.Categories => new CategoriesPage(),
            Section.Banks => new BanksPage(),
            _ => new SettingsPage()
        }
    };

    public void Show(Section section)
    {
        if (section == Section && _page.Child is Page) return;
        Section = section;
        _page.Child = BuildPage();
        _sidebar.Redraw();
    }

    public Task Present(Sheet sheet) => _sheets.Present(sheet);

    private void OnModelChanged(Slice slice)
    {
        // Each budget gets fresh pages: month pickers, searches and open rows
        // belong to the budget they were set in.
        if ((slice & Slice.Status) != 0 || Model.CurrentLedgerId != _shownLedger)
        {
            _shownLedger = Model.CurrentLedgerId;
            _page.Child = BuildPage();
        }
        if ((slice & Slice.Status) != 0 && Model.Status == AppStatus.Ready && !_hasOfferedGuide)
        {
            _hasOfferedGuide = true;
            if (!Model.IsCredentialsConfigured && !Model.Settings.SetupGuideDone && Model.Accounts.Count == 0) Ui.Run(Present(new SetupGuide()));
        }
    }

    // Keyboard

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        var control = Keyboard.Modifiers == ModifierKeys.Control;
        if (_sheets.Top is { } sheet)
        {
            // An open drop-down or calendar has first call on these keys.
            var isInPopup = Keyboard.FocusedElement is ComboBox { IsDropDownOpen: true } or ComboBoxItem or MenuItem or System.Windows.Controls.Primitives.CalendarDayButton;
            if (e.Key == Key.Escape && !isInPopup) { e.Handled = true; sheet.Close(); }
            else if (e.Key == Key.Enter && !isInPopup && Keyboard.FocusedElement is not (System.Windows.Controls.Primitives.ButtonBase or TextBox { AcceptsReturn: true })) { e.Handled = true; sheet.RunDefault(); }
            return;
        }
        if ((control && e.Key == Key.R) || e.Key == Key.F5) { e.Handled = true; Ui.Run(Model.Sync()); }
        else if (control && e.Key == Key.F && Section == Section.Activity && _page.Child is ActivityPage activity) { e.Handled = true; activity.FocusSearch(); }
    }

    // Placement

    private void RestorePlacement()
    {
        var saved = Model.Settings;
        if (saved is not { WindowLeft: { } left, WindowTop: { } top, WindowWidth: { } width, WindowHeight: { } height }) return;
        var desktop = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        // The monitor it was on may be gone.
        if (!desktop.Contains(new Point(left + 80, top + 20))) return;
        WindowStartupLocation = WindowStartupLocation.Manual;
        (Left, Top, Width, Height) = (left, top, Math.Max(MinWidth, width), Math.Max(MinHeight, height));
        if (saved.WindowMaximized) WindowState = WindowState.Maximized;
    }

    private void SavePlacement()
    {
        var bounds = RestoreBounds;
        if (bounds.IsEmpty) return;
        var settings = Model.Settings;
        (settings.WindowLeft, settings.WindowTop, settings.WindowWidth, settings.WindowHeight) = (bounds.Left, bounds.Top, bounds.Width, bounds.Height);
        settings.WindowMaximized = WindowState == WindowState.Maximized;
        settings.Save();
    }

    public void BringForward()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        SetForegroundWindow(new WindowInteropHelper(this).Handle);
    }

    // Frame

    private static bool HasMica => Environment.OSVersion.Version.Build >= 22621 && !SystemParameters.HighContrast;

    private void ApplyFrame()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == 0) return;
        if (HwndSource.FromHwnd(handle) is { CompositionTarget: { } target }) target.BackgroundColor = Colors.Transparent;
        Set(20, Theme.IsDark ? 1 : 0); // DWMWA_USE_IMMERSIVE_DARK_MODE
        if (HasMica) Set(38, 2); // DWMWA_SYSTEMBACKDROP_TYPE: Mica
        void Set(int attribute, int value) => _ = DwmSetWindowAttribute(handle, attribute, ref value, sizeof(int));
    }

    /// <summary>A maximised window without a system frame hangs over the screen's edges by the width of that frame.</summary>
    private void FitToState()
    {
        var maximized = WindowState == WindowState.Maximized;
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        _root.Margin = new Thickness(maximized ? (GetSystemMetrics(32) + GetSystemMetrics(92)) / scale : 0);
        DrawMaximize(false);
    }

    private const string MinimizeGlyph = "\uE921", MaximizeGlyph = "\uE922", RestoreGlyph = "\uE923", CloseGlyph = "\uE8BB";

    private UIElement CaptionButtons()
    {
        _maximize = CaptionButton(MaximizeGlyph, "Maximize", Theme.Ink.Fade(.08), null, () => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized);
        var row = Ui.Row(0,
            CaptionButton(MinimizeGlyph, "Minimize", Theme.Ink.Fade(.08), null, () => WindowState = WindowState.Minimized),
            _maximize,
            CaptionButton(CloseGlyph, "Close", Color.FromRgb(0xC4, 0x2B, 0x1C), Colors.White, Close));
        DrawMaximize(false);
        return row.Align(HorizontalAlignment.Right, VerticalAlignment.Top);
    }

    private static Border CaptionButton(string glyph, string name, Color hover, Color? hoverInk, Action action)
    {
        var text = new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 10, Foreground = Theme.Ink.Brush() }.Middle();
        var box = new Border { Child = text, Background = Brushes.Transparent, Width = 46, Height = CaptionHeight - 2 };
        var button = Ui.Tap(box, action, name);
        button.Focusable = false;
        box.MouseEnter += (_, _) => { box.Background = hover.Brush(); if (hoverInk is { } ink) text.Foreground = ink.Brush(); };
        box.MouseLeave += (_, _) => { box.Background = Brushes.Transparent; text.Foreground = Theme.Ink.Brush(); };
        var holder = new Border { Child = button };
        WindowChrome.SetIsHitTestVisibleInChrome(holder, true);
        return holder;
    }

    private void DrawMaximize(bool isHovered)
    {
        if (_maximize?.Child is not Button { Content: Border { Child: TextBlock text } box }) return;
        text.Text = WindowState == WindowState.Maximized ? RestoreGlyph : MaximizeGlyph;
        box.Background = isHovered ? Theme.Ink.Fade(.08).Brush() : Brushes.Transparent;
    }

    /// <summary>
    /// Tells Windows where the maximise button is, which is what makes the snap
    /// layouts appear over it. The button then gets its clicks from Windows
    /// rather than from WPF.
    /// </summary>
    private nint OnMessage(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        const int hitTest = 0x84, frameMove = 0xA0, frameLeave = 0x2A2, frameDown = 0xA1, frameUp = 0xA2, maximizeHit = 9;
        switch (message)
        {
            case hitTest when IsOverMaximize(lParam):
                handled = true;
                return maximizeHit;
            case frameMove: DrawMaximize(wParam == maximizeHit); break;
            case frameLeave: DrawMaximize(false); break;
            case frameDown when wParam == maximizeHit: handled = true; break;
            case frameUp when wParam == maximizeHit:
                handled = true;
                WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
                break;
        }
        return 0;
    }

    private bool IsOverMaximize(nint position)
    {
        if (_maximize is not { IsVisible: true } || Environment.OSVersion.Version.Build < 22000) return false;
        var screen = new Point((short)(position & 0xFFFF), (short)((position >> 16) & 0xFFFF));
        var local = _maximize.PointFromScreen(screen);
        return new Rect(_maximize.RenderSize).Contains(local) && local.Y > 5;
    }

    [LibraryImport("dwmapi.dll")] private static partial int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
    [LibraryImport("user32.dll")] private static partial int GetSystemMetrics(int index);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetForegroundWindow(nint window);
}

/// <summary>Messages along the bottom of the window: things worth knowing, and things that went wrong.</summary>
internal sealed class Banners : Surface
{
    protected override Slice Watches => Slice.Banner;

    public Banners() => Content = Part(() => Ui.Column(0,
        Model.NoticeMessage is { } notice ? Banner(notice, "info.circle.fill", Theme.Cyan, () => Model.NoticeMessage = null) : null,
        Model.ErrorMessage is { } error ? Banner(error, "exclamationmark.triangle.fill", Theme.Alert, () => Model.ErrorMessage = null) : null));

    private static Border Banner(string message, string symbol, Color tint, Action dismiss)
    {
        var text = Ui.Label(message, 12, wrap: true);
        text.MaxHeight = 52;
        var box = Ui.Box(Ui.Row(10, new Icon(symbol, 12, tint), text.Grow(), Ui.Quiet("Dismiss", dismiss)), Theme.Surface, 0, Theme.Space.Page, 11);
        box.BorderBrush = Theme.Line.Brush();
        box.BorderThickness = new Thickness(0, 1, 0, 0);
        System.Windows.Automation.AutomationProperties.SetLiveSetting(text, System.Windows.Automation.AutomationLiveSetting.Assertive);
        return box;
    }
}
