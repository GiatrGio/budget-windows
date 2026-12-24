using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;

namespace Budget.Look;

/// <summary>A one-line text box in the sheets' style: white, rounded, with a prompt while it is empty.</summary>
internal sealed class Field : Border
{
    private static readonly ControlTemplate Plain = (ControlTemplate)XamlReader.Parse(
        """<ControlTemplate TargetType="TextBox" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"><ScrollViewer Name="PART_ContentHost" Focusable="False" Padding="0" HorizontalScrollBarVisibility="Hidden" VerticalScrollBarVisibility="Hidden"/></ControlTemplate>""".Replace("Name=", "xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\" x:Name="));

    private readonly TextBlock _prompt;
    private bool _isInvalid;
    private bool _isQuiet;

    public TextBox Box { get; }
    public event Action? Edited;

    public string Text { get => Box.Text; set => Box.Text = value; }

    public Field(string prompt, string text = "", double size = 13, FontWeight? weight = null, FontFamily? family = null, Color? ink = null, double padX = 12, double padY = 9, double radius = Theme.Radius.Row)
    {
        Box = new TextBox
        {
            Text = text, Template = Plain, FontSize = size, FontWeight = weight ?? FontWeights.Medium, FontFamily = family ?? Theme.Text,
            Foreground = (ink ?? Theme.Ink).Brush(), CaretBrush = Theme.Ink.Brush(), SelectionBrush = Theme.Violet.Brush(), Background = Brushes.Transparent,
            BorderThickness = new Thickness(0), Padding = new Thickness(0), MinHeight = 0, MinWidth = 0, VerticalContentAlignment = VerticalAlignment.Center,
            FocusVisualStyle = null, VerticalAlignment = VerticalAlignment.Center
        };
        _prompt = Ui.Label(prompt, size, Theme.InkMuted.Fade(.7), weight);
        if (family is not null) _prompt.FontFamily = family;
        _prompt.IsHitTestVisible = false;
        // The text host insets what is typed by two units; this takes them back.
        Box.Margin = new Thickness(-2, 0, 0, 0);
        Child = Ui.Fill(new Grid(), [_prompt, Box]);
        Background = Theme.Surface.Brush();
        CornerRadius = new CornerRadius(radius);
        Padding = new Thickness(padX, padY, padX, padY);
        BorderThickness = new Thickness(1);
        Cursor = Cursors.IBeam;
        Box.Named(prompt);
        Box.TextChanged += (_, _) => { Redraw(); Edited?.Invoke(); };
        Box.IsKeyboardFocusedChanged += (_, _) => Redraw();
        MouseLeftButtonDown += (_, e) => { Box.Focus(); e.Handled = true; };
        Redraw();
    }

    public bool IsInvalid { get => _isInvalid; set { _isInvalid = value; Redraw(); } }

    public string Prompt { set => _prompt.Text = value; }

    public Color InkColor { set => Box.Foreground = value.Brush(); }

    /// <summary>No box of its own, for inside another one.</summary>
    public Field Quiet()
    {
        _isQuiet = true;
        Background = Brushes.Transparent;
        BorderThickness = new Thickness(0);
        return this;
    }

    private void Redraw()
    {
        _prompt.Visibility = Box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (!_isQuiet) BorderBrush = (_isInvalid ? Theme.Alert : Box.IsKeyboardFocused ? Theme.Violet : Theme.Line).Brush();
    }

    /// <summary>A label above a control.</summary>
    public static Stack Labelled(string label, UIElement control, bool section = true) =>
        Ui.Column(section ? 7 : 5, section ? Ui.Section(label) : Ui.Label(label, 11, Theme.InkMuted, FontWeights.SemiBold), control);

    public static DatePicker Date(DateTime value, Action<DateTime> changed, DateTime? earliest = null, DateTime? latest = null)
    {
        var picker = new DatePicker
        {
            SelectedDate = value, DisplayDateStart = earliest, DisplayDateEnd = latest, FirstDayOfWeek = System.Globalization.CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek,
            FontFamily = Theme.Text, FontSize = 13, MinWidth = 170, HorizontalAlignment = HorizontalAlignment.Left, IsTodayHighlighted = true, Language = XmlLanguage.GetLanguage(System.Globalization.CultureInfo.CurrentCulture.Name)
        };
        picker.SelectedDateChanged += (_, _) => { if (picker.SelectedDate is { } date) changed(DateTime.SpecifyKind(date, DateTimeKind.Local)); };
        return picker;
    }

    /// <summary>A drop-down of a few values.</summary>
    public static ComboBox Choice<T>(string name, IReadOnlyList<T> options, T selected, Func<T, string> title, Action<T> pick)
    {
        var box = new ComboBox { ItemsSource = options.Select(title).ToList(), SelectedIndex = options.ToList().IndexOf(selected), FontFamily = Theme.Text, FontSize = 13, MinWidth = 100, HorizontalAlignment = HorizontalAlignment.Left };
        box.SelectionChanged += (_, _) => { if (box.SelectedIndex >= 0) pick(options[box.SelectedIndex]); };
        return box.Named(name);
    }

    /// <summary>The search box in a page's header. Tells once typing has settled.</summary>
    public static Border Search(string text, Action<string> settled)
    {
        var field = new Field("Search", text, 12, padX: 0, padY: 0).Quiet().Size(150);
        var clear = Ui.Tap(new Icon("xmark.circle.fill", 11, Theme.InkMuted), () => field.Text = "", "Clear search");
        void ShowClear() => clear.Visibility = field.Text.Length == 0 ? Visibility.Hidden : Visibility.Visible;
        ShowClear();
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
        timer.Tick += (_, _) => { timer.Stop(); settled(field.Text); };
        field.Edited += () => { ShowClear(); timer.Stop(); timer.Start(); };
        var capsule = Ui.Capsule(Ui.Row(6, new Icon("magnifyingglass", 11, Theme.InkMuted), field, clear), Theme.Sunken, 11, 6).Align(y: VerticalAlignment.Center);
        capsule.MouseLeftButtonDown += (_, _) => field.Box.Focus();
        return capsule;
    }
}

/// <summary>An on/off switch, the way Windows 11 draws one.</summary>
internal sealed class Switch : Border
{
    public Switch(bool isOn, Action<bool> changed, string name)
    {
        var state = isOn;
        var knob = new System.Windows.Shapes.Ellipse { Width = 12, Height = 12, Margin = new Thickness(4, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
        var track = Ui.Box(knob, radius: 10, border: Theme.InkMuted).Size(40, 20);
        void Draw()
        {
            knob.HorizontalAlignment = state ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            knob.Fill = (state ? Theme.Surface : Theme.InkMuted).Brush();
            track.Background = (state ? Theme.Violet : Colors.Transparent).Brush();
            track.BorderBrush = (state ? Theme.Violet : Theme.InkMuted).Brush();
        }
        Draw();
        var toggle = new System.Windows.Controls.Primitives.ToggleButton
        {
            IsChecked = isOn, Content = track, Cursor = Cursors.Arrow,
            Template = new ControlTemplate(typeof(System.Windows.Controls.Primitives.ToggleButton)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) }
        };
        toggle.Named(name);
        toggle.Click += (_, _) => { state = toggle.IsChecked == true; Draw(); changed(state); };
        VerticalAlignment = VerticalAlignment.Center;
        Child = toggle;
    }
}
