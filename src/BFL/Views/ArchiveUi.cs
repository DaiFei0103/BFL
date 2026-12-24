using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace BFL.Views;

/// <summary>档案各分区共用的只读卡片与文本构件，保持与 C 区现有风格一致。</summary>
internal static class ArchiveUi
{
    public static Border Card(double padding = 16, double bottom = 12)
    {
        var card = new Border
        {
            Style = (Style)Application.Current.FindResource("Card"),
            Padding = new Thickness(padding),
            Margin = new Thickness(0, 0, 0, bottom),
        };
        return card;
    }

    public static TextBlock Text(string text, double size = 12.5, string brush = "TextPrimary",
        bool bold = false, TextWrapping wrap = TextWrapping.NoWrap, double? maxWidth = null,
        Thickness? margin = null, HorizontalAlignment horizontal = HorizontalAlignment.Left,
        VerticalAlignment vertical = VerticalAlignment.Stretch, TextAlignment textAlignment = TextAlignment.Left)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontSize = size,
            TextWrapping = wrap,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            HorizontalAlignment = horizontal,
            VerticalAlignment = vertical,
            TextAlignment = textAlignment,
        };
        if (margin is { } m) tb.Margin = m;
        tb.SetResourceReference(TextBlock.ForegroundProperty, brush);
        if (maxWidth is { } w) tb.MaxWidth = w;
        return tb;
    }

    public static void AddTitle(StackPanel root, string title, string? right = null)
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        grid.Children.Add(Text(title, 14, "TextPrimary", bold: true));
        if (!string.IsNullOrWhiteSpace(right))
        {
            grid.Children.Add(Text(right, 11, "TextSecondary", maxWidth: 420));
            var rightTb = (TextBlock)grid.Children[^1];
            rightTb.HorizontalAlignment = HorizontalAlignment.Right;
            rightTb.TextAlignment = TextAlignment.Right;
        }
        root.Children.Add(grid);
    }

    public static void AddEmpty(StackPanel root, string title, string hint)
    {
        var card = Card(20, 12);
        var stack = new StackPanel();
        stack.Children.Add(Text(title, 14, "TextPrimary", bold: true));
        stack.Children.Add(Text(hint, 12, "TextSecondary", wrap: TextWrapping.Wrap, margin: new Thickness(0, 6, 0, 0)));
        card.Child = stack;
        root.Children.Add(card);
    }

    public static Border Badge(string text, string background = "AccentSoft", string foreground = "Accent",
        Thickness? margin = null)
    {
        var badge = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(8, 3, 8, 3),
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (margin is { } m) badge.Margin = m;
        badge.SetResourceReference(Border.BackgroundProperty, background);
        var tb = Text(text, 11.5, foreground, bold: true);
        badge.Child = tb;
        return badge;
    }

    public static Grid TwoColumn(FrameworkElement left, FrameworkElement right)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(left, 0);
        Grid.SetColumn(right, 1);
        grid.Children.Add(left);
        grid.Children.Add(right);
        return grid;
    }

    public static Border MetricCard(string label, string value)
    {
        var stack = new StackPanel();
        stack.Children.Add(Text(label, 11.5, "TextSecondary"));
        stack.Children.Add(Text(value, 21, "TextPrimary", bold: true, margin: new Thickness(0, 4, 0, 0)));
        var card = Card(14, 0);
        card.Child = stack;
        return card;
    }
}
