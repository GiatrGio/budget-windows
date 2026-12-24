using System.Windows.Media;
using Budget.Models;

namespace Budget.Look;

/// <summary>How the kinds of things in a budget are named, coloured and drawn.</summary>
internal static class Kinds
{
    /// <summary>Expense / Income / Transfer, shared by Categories and Budgets.</summary>
    public static System.Windows.Controls.Border Switcher(CategoryKind selected, Action<CategoryKind> pick) => Ui.Pills(Enum.GetValues<CategoryKind>(), selected, Title, pick);

    public static string Title(this CategoryKind kind) => kind switch { CategoryKind.Expense => "Expense", CategoryKind.Income => "Income", _ => "Transfer" };

    public static string Explanation(this CategoryKind kind) => kind switch
    {
        CategoryKind.Expense => "Counts against your budgets.",
        CategoryKind.Income => "Money coming in. Shown separately from spending.",
        _ => "Movement between your own accounts. Excluded from totals."
    };

    public static string Title(this HoldingKind kind) => kind == HoldingKind.Savings ? "Savings" : "Stocks";
    public static Color Tint(this HoldingKind kind) => kind == HoldingKind.Savings ? Theme.Mint : Theme.Violet;
    public static string SidebarSymbol(this HoldingKind kind) => kind == HoldingKind.Savings ? "banknote.fill" : "chart.line.uptrend.xyaxis";
    /// <summary>What the running figure is called.</summary>
    public static string ValueLabel(this HoldingKind kind) => kind == HoldingKind.Savings ? "Balance" : "Value";
    /// <summary>What the difference between value and money put in is called.</summary>
    public static string GrowthLabel(this HoldingKind kind) => kind == HoldingKind.Savings ? "Interest" : "Return";
    /// <summary>A savings balance only moves when something happens to it; a portfolio drifts between the values you record.</summary>
    public static Curve Curve(this HoldingKind kind) => kind == HoldingKind.Savings ? Look.Curve.Steps : Look.Curve.Linear;

    public static string[] AccountSymbols(this HoldingKind kind) => kind == HoldingKind.Savings
        ?
        [
            "banknote.fill", "building.columns.fill", "lock.fill", "shield.fill", "house.fill", "airplane", "car.fill", "graduationcap.fill",
            "gift.fill", "heart.fill", "umbrella.fill", "figure.2.and.child.holdinghands", "leaf.fill", "star.fill", "calendar", "eurosign.circle.fill"
        ]
        :
        [
            "chart.line.uptrend.xyaxis", "chart.pie.fill", "chart.bar.fill", "building.2.fill", "building.columns.fill", "briefcase.fill", "globe", "bitcoinsign.circle.fill",
            "dollarsign.circle.fill", "eurosign.circle.fill", "cpu.fill", "bolt.fill", "leaf.fill", "flame.fill", "star.fill", "sparkles"
        ];
}

internal static class Palette
{
    /// <summary>
    /// Thirty swatches, one hue family per row. Every colour sits in the middle
    /// of the lightness range, so it works both as an icon on its own pale badge
    /// and as chip text, in light and dark.
    /// </summary>
    public static readonly string[] Colors =
    [
        "#E0453F", "#FF7A70", "#F2702A", "#E08A15", "#D4A017", "#C9A66B",
        "#7CB82F", "#34A853", "#099073", "#48D1B4", "#1A9E9E", "#8A9A3B",
        "#57E1EA", "#3BCDDF", "#3B9BE0", "#2F6FE4", "#5856D6", "#5E7389",
        "#8F46E5", "#A837F7", "#C880FC", "#C53FB8", "#E05885", "#FF92B6",
        "#F0476B", "#B5654A", "#A0714F", "#8C7B6B", "#7A7B83", "#9AA3AE"
    ];

    /// <summary>A colour not already in use, so a new thing is told apart at a glance.</summary>
    public static string Unused(IEnumerable<string> used) => Colors.Except(used, StringComparer.OrdinalIgnoreCase).FirstOrDefault() ?? Colors[0];

    /// <summary>Icons in groups, so a hundred of them stay findable.</summary>
    public static readonly (string Name, string[] Symbols)[] SymbolGroups =
    [
        ("Food & drink", ["cart.fill", "basket.fill", "fork.knife", "cup.and.saucer.fill", "mug.fill", "wineglass.fill", "takeoutbag.and.cup.and.straw.fill", "birthday.cake.fill", "carrot.fill", "fish.fill", "popcorn.fill", "waterbottle.fill"]),
        ("Home & bills", ["house.fill", "building.2.fill", "bolt.fill", "flame.fill", "drop.fill", "wifi", "phone.fill", "tv.fill", "lightbulb.fill", "sofa.fill", "bed.double.fill", "washer.fill", "hammer.fill", "wrench.and.screwdriver.fill", "key.fill", "trash.fill", "leaf.fill"]),
        ("Getting around", ["car.fill", "tram.fill", "bus.fill", "bicycle", "scooter", "fuelpump.fill", "parkingsign.circle.fill", "airplane", "ferry.fill", "figure.walk", "suitcase.fill", "map.fill"]),
        ("Shopping", ["bag.fill", "handbag.fill", "tshirt.fill", "shoe.fill", "gift.fill", "tag.fill", "shippingbox.fill", "sparkles", "eyeglasses", "scissors", "laptopcomputer", "iphone", "headphones", "camera.fill"]),
        ("Health & fitness", ["cross.case.fill", "pills.fill", "heart.fill", "stethoscope", "bandage.fill", "dumbbell.fill", "figure.run", "figure.yoga", "brain.head.profile", "eye.fill"]),
        ("Going out & hobbies", ["film.fill", "music.note", "ticket.fill", "theatermasks.fill", "book.fill", "books.vertical.fill", "paintpalette.fill", "gamecontroller.fill", "sportscourt.fill", "soccerball", "tennis.racket", "figure.skiing.downhill", "beach.umbrella.fill", "tent.fill", "puzzlepiece.fill", "party.popper.fill"]),
        ("Family & pets", ["figure.2.and.child.holdinghands", "stroller.fill", "graduationcap.fill", "backpack.fill", "pawprint.fill", "dog.fill", "cat.fill", "teddybear.fill", "person.fill", "person.2.fill"]),
        ("Money & work", ["banknote.fill", "creditcard.fill", "eurosign.circle.fill", "dollarsign.circle.fill", "percent", "chart.line.uptrend.xyaxis", "building.columns.fill", "briefcase.fill", "doc.text.fill", "shield.fill", "umbrella.fill", "arrow.down.circle.fill", "arrow.up.circle.fill", "arrow.left.arrow.right", "repeat", "clock.fill", "calendar"]),
        ("Other", ["globe", "star.fill", "flag.fill", "bell.fill", "hand.thumbsup.fill", "questionmark.circle.fill"])
    ];

    public static readonly string[] LedgerSymbols =
    [
        "person.fill", "person.2.fill", "figure.2.and.child.holdinghands", "house.fill", "heart.fill", "briefcase.fill", "building.2.fill", "airplane",
        "car.fill", "graduationcap.fill", "pawprint.fill", "gift.fill", "star.fill", "leaf.fill", "banknote.fill", "sparkles"
    ];
}
