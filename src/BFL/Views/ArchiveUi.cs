using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace BFL.Views;

/// <summary>
/// 档案各分区共用的只读卡片与文本构件。版式与离线连队工作台一致：
/// 标题行 · 筛选行 · 四列白色卡片网格 · 详情属性条 · 分层区块，全部走主题 DynamicResource。
/// </summary>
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

    /// <summary>为档案分区绑定悬浮「返回顶部」圆形按钮：向下滚动后出现，点击回到顶部。</summary>
    public static void AttachScrollToTop(ScrollViewer scroll, Button button)
    {
        void Update() => button.Visibility = scroll.VerticalOffset > 60 ? Visibility.Visible : Visibility.Collapsed;
        scroll.ScrollChanged += (_, _) => Update();
        button.Click += (_, _) => scroll.ScrollToTop();
        Update();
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

    public static void AddTitle(StackPanel root, string title, string? right = null) =>
        SectionHeader(root, title, right);

    /// <summary>只显示简洁标题；说明文字放在鼠标悬停提示中。</summary>
    public static void SectionHeaderTip(StackPanel root, string title, string? tooltip = null)
    {
        var head = Text(title, 14.5, "TextPrimary", bold: true, margin: new Thickness(0, 0, 0, 10));
        if (!string.IsNullOrWhiteSpace(tooltip)) head.ToolTip = tooltip;
        root.Children.Add(head);
    }

    public static void AddTitleTip(StackPanel root, string title, string? tooltip = null) =>
        SectionHeaderTip(root, title, tooltip);

    /// <summary>粗体标题 + 右侧灰色说明，对应截图顶行。</summary>
    public static void SectionHeader(StackPanel root, string title, string? right = null)
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        grid.Children.Add(Text(title, 14.5, "TextPrimary", bold: true));
        if (!string.IsNullOrWhiteSpace(right))
        {
            var hint = Text(right, 11.5, "TextSecondary", maxWidth: 560,
                horizontal: HorizontalAlignment.Right, vertical: VerticalAlignment.Center,
                textAlignment: TextAlignment.Right);
            grid.Children.Add(hint);
        }
        root.Children.Add(grid);
    }

    /// <summary>小节标题行，用于详情区与分层区块。</summary>
    public static void SubHeader(StackPanel root, string title, FrameworkElement? right = null,
        double top = 0)
    {
        var grid = new Grid { Margin = new Thickness(0, top, 0, 8) };
        grid.Children.Add(Text(title, 13, "TextPrimary", bold: true, vertical: VerticalAlignment.Center));
        if (right is not null)
        {
            right.HorizontalAlignment = HorizontalAlignment.Right;
            right.VerticalAlignment = VerticalAlignment.Center;
            grid.Children.Add(right);
        }
        root.Children.Add(grid);
    }

    /// <summary>筛选/搜索行：左标签、可选搜索框、右侧计数。</summary>
    public static Grid FilterRow(string label, string? placeholder, string count,
        out TextBox? searchBox, double top = 0)
    {
        var grid = new Grid { Margin = new Thickness(0, top, 0, 10) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        grid.Children.Add(Text(label, 12.5, "TextPrimary", bold: true,
            vertical: VerticalAlignment.Center, margin: new Thickness(0, 0, 12, 0)));

        searchBox = null;
        if (!string.IsNullOrWhiteSpace(placeholder))
        {
            var box = new TextBox
            {
                Text = string.Empty,
                Tag = placeholder,
                Height = 28,
                MaxWidth = 420,
                Margin = new Thickness(0, 0, 12, 0),
                Padding = new Thickness(9, 4, 9, 4),
                FontSize = 11.5,
                VerticalContentAlignment = VerticalAlignment.Center,
                BorderThickness = new Thickness(1),
                Background = new SolidColorBrush(ThemeService.ColorFromHex("#FFFFFF")),
                BorderBrush = new SolidColorBrush(ThemeService.ColorFromHex("#E4E7EC")),
            };
            box.SetResourceReference(Control.BackgroundProperty, "CardBg");
            box.SetResourceReference(Control.BorderBrushProperty, "CardBorder");
            box.SetResourceReference(Control.ForegroundProperty, "TextPrimary");
            box.GotFocus += (_, _) => { if (box.Text == placeholder) box.Text = string.Empty; };
            box.LostFocus += (_, _) => { if (string.IsNullOrWhiteSpace(box.Text)) box.Text = placeholder; };
            searchBox = box;
            Grid.SetColumn(box, 1);
            grid.Children.Add(box);
        }

        var countText = Text(count, 11.5, "TextSecondary", vertical: VerticalAlignment.Center);
        Grid.SetColumn(countText, 2);
        grid.Children.Add(countText);
        return grid;
    }

    /// <summary>四列卡片网格（截图中的武器卡片阵列）。</summary>
    public static UniformGrid CardGrid(int columns = 4, double bottom = 14)
    {
        return new UniformGrid
        {
            Columns = columns,
            Margin = new Thickness(0, 0, 0, bottom),
        };
    }

    public static Border ItemCard(string title, string subtitle, bool selected = false,
        string? badge = null, Action? onClick = null, double bottom = 9,
        double right = 9)
    {
        var card = new Border
        {
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(11, 10, 11, 10),
            Margin = new Thickness(0, 0, right, bottom),
            MinHeight = 58,
            Cursor = onClick is null ? null : Cursors.Hand,
        };
        card.SetResourceReference(Border.BackgroundProperty, selected ? "AccentSoft" : "CardBg");
        card.SetResourceReference(Border.BorderBrushProperty, selected ? "Accent" : "CardBorder");
        card.BorderThickness = new Thickness(selected ? 1.4 : 1);

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var hasBadge = !string.IsNullOrWhiteSpace(badge);
        if (hasBadge) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var titleTb = Text(title, 12.5, selected ? "Accent" : "TextPrimary", bold: true,
            wrap: TextWrapping.NoWrap);
        titleTb.TextTrimming = TextTrimming.CharacterEllipsis;
        stack.Children.Add(titleTb);
        var subTb = Text(subtitle, 10.5, "TextSecondary",
            wrap: TextWrapping.NoWrap, margin: new Thickness(0, 3, 0, 0));
        subTb.TextTrimming = TextTrimming.CharacterEllipsis;
        stack.Children.Add(subTb);
        grid.Children.Add(stack);

        if (hasBadge)
        {
            var b = Badge(badge!, "CardBg", "TextSecondary", new Thickness(6, 0, 0, 0));
            b.Padding = new Thickness(5, 2, 5, 2);
            ((TextBlock)b.Child).FontSize = 10.5;
            Grid.SetColumn(b, 1);
            grid.Children.Add(b);
        }
        card.Child = grid;

        if (onClick is not null)
        {
            card.MouseLeftButtonUp += (_, _) => onClick();
            card.MouseEnter += (_, _) =>
            {
                if (!selected) card.SetResourceReference(Border.BorderBrushProperty, "Accent");
            };
            card.MouseLeave += (_, _) =>
            {
                if (!selected) card.SetResourceReference(Border.BorderBrushProperty, "CardBorder");
            };
        }
        return card;
    }

    /// <summary>详情区横向数值条：左标签、中圆角条、右数值（可选变化量）。</summary>
    public static Grid StatBar(string label, string value, double ratio, bool gold = false,
        string? delta = null, double top = 0)
    {
        var grid = new Grid { Margin = new Thickness(0, top, 0, 0), Height = 20 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(84) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92) });

        grid.Children.Add(Text(label, 11.5, "TextSecondary", vertical: VerticalAlignment.Center));

        var track = new Border
        {
            Height = 6,
            CornerRadius = new CornerRadius(3),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 14, 0),
        };
        track.SetResourceReference(Border.BackgroundProperty, "CardBorder");
        var barLayer = new Grid { Margin = track.Margin, VerticalAlignment = VerticalAlignment.Center, Height = 6 };
        var bar = new Border
        {
            Height = 6,
            CornerRadius = new CornerRadius(3),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            RenderTransformOrigin = new Point(0, 0.5),
            RenderTransform = new ScaleTransform(Math.Max(0, Math.Min(100, ratio)) / 100.0, 1),
        };
        bar.SetResourceReference(Border.BackgroundProperty, gold ? "Warn" : "Accent");
        barLayer.Children.Add(bar);
        grid.Children.Add(barLayer);
        Grid.SetColumn(barLayer, 1);

        var right = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        right.Children.Add(Text(value, 11.5, "TextPrimary", bold: true));
        if (!string.IsNullOrWhiteSpace(delta))
            right.Children.Add(Text(delta, 10.5, "Success", bold: true, margin: new Thickness(5, 0, 0, 0)));
        Grid.SetColumn(right, 2);
        grid.Children.Add(right);
        return grid;
    }

    /// <summary>详情大标题与描述（截图中的「斯登冲锋枪」+ 描述段）。</summary>
    public static void DetailHeader(StackPanel root, string title, string? description,
        FrameworkElement? right = null)
    {
        SubHeader(root, title, right, top: 0);
        if (!string.IsNullOrWhiteSpace(description))
        {
            root.Children.Add(Text(description, 11.5, "TextSecondary",
                wrap: TextWrapping.Wrap, margin: new Thickness(0, 0, 0, 10)));
        }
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

    /// <summary>根据关键词给卡片网格绑定过滤文本。</summary>
    public static bool Matches(TextBox? search, params string?[] fields)
    {
        if (search is null) return true;
        var q = search.Text.Trim();
        if (string.IsNullOrWhiteSpace(q) || q == (search.Tag as string)) return true;
        return fields.Any(f => !string.IsNullOrWhiteSpace(f)
                              && f.Contains(q, StringComparison.OrdinalIgnoreCase));
    }
}
