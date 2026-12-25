using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using BFL.Models;
using BFL.Services;

namespace BFL.Views;

/// <summary>步兵 / 载具配装编辑器共用的分段按钮、素材卡片、数值条与操作栏构件。</summary>
internal static class LoadoutUi
{
    public static Border Seg(string text, bool selected, Action onClick, double? minWidth = null)
    {
        var border = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(11, 5, 11, 5),
            Margin = new Thickness(0, 0, 6, 0),
            Cursor = Cursors.Hand,
            Child = ArchiveUi.Text(text, 11.5, selected ? "Accent" : "TextSecondary", bold: selected),
        };
        if (minWidth is { } w) border.MinWidth = w;
        border.SetResourceReference(Border.BackgroundProperty, selected ? "AccentSoft" : "CardBg");
        border.SetResourceReference(Border.BorderBrushProperty, selected ? "Accent" : "CardBorder");
        border.BorderThickness = new Thickness(selected ? 1.3 : 1);
        border.MouseLeftButtonUp += (_, _) => onClick();
        border.MouseEnter += (_, _) => { if (!selected) border.SetResourceReference(Border.BorderBrushProperty, "Accent"); };
        border.MouseLeave += (_, _) => { if (!selected) border.SetResourceReference(Border.BorderBrushProperty, "CardBorder"); };
        return border;
    }

    public static Border SectionBox(string title, string? right = null, double top = 0)
    {
        var card = ArchiveUi.Card(14, 12);
        card.Margin = new Thickness(0, top, 0, 12);
        var stack = new StackPanel();
        ArchiveUi.SubHeader(stack, title,
            string.IsNullOrWhiteSpace(right) ? null : ArchiveUi.Text(right, 11, "TextSecondary"), top: 0);
        card.Child = stack;
        return card;
    }

    public static StackPanel Body(Border section) => (StackPanel)section.Child;

    public static TextBox Search(string placeholder, double width = 360)
    {
        var box = new TextBox
        {
            Tag = placeholder,
            Height = 28,
            Width = width,
            Padding = new Thickness(9, 4, 9, 4),
            FontSize = 11.5,
            VerticalContentAlignment = VerticalAlignment.Center,
            BorderThickness = new Thickness(1),
        };
        box.SetResourceReference(Control.BackgroundProperty, "CardBg");
        box.SetResourceReference(Control.BorderBrushProperty, "CardBorder");
        box.SetResourceReference(Control.ForegroundProperty, "TextPrimary");
        return box;
    }

    public static Border Icon(string? url, double width = 140, double height = 44,
        string fallback = "—", string? skinKey = null)
    {
        var src = skinKey is null
            ? OfflineCompanyStateService.LoadImage(url)
            : OfflineCompanyStateService.LoadSkinIcon(skinKey, url);
        return IconBorder(src, width, height, fallback);
    }

    private static Border IconBorder(ImageSource? src, double width, double height, string fallback)
    {
        var border = new Border
        {
            Width = width,
            Height = height,
            CornerRadius = new CornerRadius(6),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (src is not null)
        {
            border.Child = new Image
            {
                Source = src,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 3, 6, 3),
            };
        }
        else
        {
            border.Child = ArchiveUi.Text(fallback, 11, "TextSecondary",
                horizontal: HorizontalAlignment.Center, vertical: VerticalAlignment.Center);
        }
        return border;
    }

    public static Border Tile(string title, string? subtitle, string? imageUrl,
        bool selected, Action onClick, bool locked = false, double tileWidth = 118, double tileHeight = 74,
        double iconWidth = 84, double iconHeight = 34, string? tooltip = null,
        bool wrapSubtitle = false, double titleSize = 11, double subtitleSize = 9.5,
        bool fillWidth = false, string? skinKey = null)
    {
        var border = new Border
        {
            Height = tileHeight,
            CornerRadius = new CornerRadius(7),
            Margin = fillWidth ? new Thickness(5, 0, 5, 0) : new Thickness(0, 0, 8, 8),
            Padding = new Thickness(5, 5, 5, 5),
            Cursor = locked ? null : Cursors.Hand,
            Opacity = locked ? 0.45 : 1,
            ToolTip = tooltip,
        };
        if (fillWidth) border.HorizontalAlignment = HorizontalAlignment.Stretch;
        else border.Width = tileWidth;
        border.SetResourceReference(Border.BackgroundProperty, selected ? "AccentSoft" : "CardBg");
        border.SetResourceReference(Border.BorderBrushProperty, selected ? "Accent" : "CardBorder");
        border.BorderThickness = new Thickness(selected ? 1.4 : 1);

        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        if (!string.IsNullOrWhiteSpace(imageUrl) || !string.IsNullOrWhiteSpace(skinKey))
            stack.Children.Add(Icon(imageUrl, iconWidth, iconHeight, skinKey: skinKey));
        var name = ArchiveUi.Text(title, titleSize, selected ? "Accent" : "TextPrimary", bold: selected,
            horizontal: HorizontalAlignment.Center, margin: new Thickness(0, 3, 0, 0));
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        stack.Children.Add(name);
        if (!string.IsNullOrWhiteSpace(subtitle))
        {
            var sub = ArchiveUi.Text(subtitle, subtitleSize, "TextSecondary",
                wrap: wrapSubtitle ? TextWrapping.Wrap : TextWrapping.NoWrap,
                horizontal: HorizontalAlignment.Center, margin: new Thickness(0, 3, 0, 0));
            sub.TextTrimming = TextTrimming.CharacterEllipsis;
            if (wrapSubtitle) sub.MaxHeight = subtitleSize * 2.8;
            stack.Children.Add(sub);
        }
        border.Child = stack;
        if (!locked)
        {
            border.MouseLeftButtonUp += (_, _) => onClick();
            border.MouseEnter += (_, _) => { if (!selected) border.SetResourceReference(Border.BorderBrushProperty, "Accent"); };
            border.MouseLeave += (_, _) => { if (!selected) border.SetResourceReference(Border.BorderBrushProperty, "CardBorder"); };
        }
        return border;
    }

    /// <summary>专长树层行：层级标签 + N 个等宽列容器，保证多路线上下对齐并铺满可用宽度。</summary>
    public static Grid SpecTierRow(int cols, string? label)
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, 4) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MinWidth = 54 });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        if (!string.IsNullOrWhiteSpace(label))
            row.Children.Add(ArchiveUi.Text(label, 11, "TextSecondary", bold: true,
                vertical: VerticalAlignment.Center, margin: new Thickness(0, 0, 14, 0)));
        var cells = new Grid();
        for (var c = 0; c < cols; c++)
            cells.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(cells, 1);
        row.Children.Add(cells);
        return row;
    }

    /// <summary>
    /// 按 parents 在两层之间绘制古典曲线连线：两端竖直直线 + 三次贝塞尔 S 弯。
    /// 已选中的父子路径用 Accent 实线，其余用浅色实线。
    /// </summary>
    public static UIElement SpecConnectors(
        int cols,
        IEnumerable<(int ChildIndex, int ChildCol, IReadOnlyList<int> Parents)> children,
        IReadOnlyDictionary<int, int> colByIndex,
        Func<int, bool> isSelected,
        double height = 36)
    {
        const double unit = 100;
        var row = new Grid { Height = height };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MinWidth = 54 });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var canvas = new Canvas { Width = cols * unit, Height = height };
        var inactive = new List<Path>();
        var activePaths = new List<Path>();
        foreach (var (childIndex, childCol, parents) in children)
        {
            var x2 = (Math.Clamp(childCol, 0, cols - 1) + 0.5) * unit;
            foreach (var parentIdx in parents)
            {
                if (!colByIndex.TryGetValue(parentIdx, out var parentCol)) continue;
                var active = isSelected(parentIdx) && isSelected(childIndex);
                var x1 = (Math.Clamp(parentCol, 0, cols - 1) + 0.5) * unit;

                var figure = new PathFigure { StartPoint = new Point(x1, 0) };
                if (Math.Abs(x1 - x2) < 0.5)
                    figure.Segments.Add(new LineSegment(new Point(x2, height), true));
                else
                {
                    figure.Segments.Add(new LineSegment(new Point(x1, 8), true));
                    figure.Segments.Add(new BezierSegment(
                        new Point(x1, height * 0.62),
                        new Point(x2, height * 0.38),
                        new Point(x2, height - 8), true));
                    figure.Segments.Add(new LineSegment(new Point(x2, height), true));
                }
                var path = new Path
                {
                    Data = new PathGeometry { Figures = { figure } },
                    StrokeThickness = active ? 2.0 : 1.4,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    Opacity = active ? 0.95 : 0.38,
                };
                path.SetResourceReference(Shape.StrokeProperty, active ? "Accent" : "TextSecondary");
                (active ? activePaths : inactive).Add(path);
            }
        }
        foreach (var p in inactive) canvas.Children.Add(p);
        foreach (var p in activePaths) canvas.Children.Add(p);
        var view = new Viewbox { Stretch = Stretch.Fill, Child = canvas };
        Grid.SetColumn(view, 1);
        row.Children.Add(view);
        return row;
    }

    public static Button ActionButton(string text, bool primary, Action onClick)
    {
        var btn = new Button
        {
            Content = text,
            Style = (Style)Application.Current.FindResource(primary ? "PrimaryButton" : "SubtleButton"),
            Margin = new Thickness(8, 0, 0, 0),
            MinWidth = 108,
        };
        btn.Click += (_, _) => onClick();
        return btn;
    }

    public static StackPanel StatBars(OfflineWeaponStats baseStats, OfflineWeaponStats effStats)
    {
        var panel = new StackPanel();
        panel.Children.Add(Bar("伤害", baseStats.Damage, effStats.Damage, 100, gold: true));
        panel.Children.Add(Bar("精准度", baseStats.Accuracy, effStats.Accuracy, 100));
        panel.Children.Add(Bar("腰射", baseStats.HipFire, effStats.HipFire, 100));
        panel.Children.Add(Bar("控制", baseStats.Control, effStats.Control, 100));
        panel.Children.Add(Bar("射速", baseStats.Rpm, effStats.Rpm, 1200, suffix: " RPM"));
        panel.Children.Add(Bar("弹匣 / 备弹", baseStats.AmmoMag, effStats.AmmoMag, 100,
            suffix: $" / {effStats.AmmoTotal:0}", gold: true));
        return panel;
    }

    private static Grid Bar(string label, double baseVal, double effVal, double max,
        string suffix = "", bool gold = false)
    {
        var delta = Math.Round((effVal - baseVal) * 10) / 10;
        var deltaStr = delta == 0 ? null : $"{(delta > 0 ? "+" : "")}{delta:0.#}";
        return ArchiveUi.StatBar(label, $"{effVal:0.#}{suffix}",
            Math.Clamp(effVal / max * 100, 2, 100), gold: gold, delta: deltaStr, top: 2);
    }
}
