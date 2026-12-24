using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using BFL.Models;

namespace BFL.Views;

public sealed partial class ArchiveWeaponMasteryView : UserControl
{
    private IReadOnlyList<Bf5MasteryItem> _items = [];
    private string _filter = "全部";
    private StackPanel? _listHost;
    private StackPanel? _filterBar;

    public ArchiveWeaponMasteryView()
    {
        InitializeComponent();
    }

    public void Bind(Bf5PlayerStats? player)
    {
        Root.Children.Clear();
        _items = player?.Items.Where(i => i.Category == Bf5ItemCategory.Weapon).ToList() ?? [];
        ArchiveUi.AddTitle(Root, "武器精通", "来自 mastery.txt · U_ 武器与配备击杀 / 爆头 / 精通等级");

        if (player is null || _items.Count == 0)
        {
            ArchiveUi.AddEmpty(Root, "暂无武器精通记录", "读取到包含 U_ 条目的 mastery.txt 后将在此按击杀数展示精通进度。");
            return;
        }

        var kills = _items.Sum(i => i.Kills);
        var headshots = _items.Sum(i => i.Headshots);
        var maxed = _items.Count(i => i.Rank >= i.MaxRank && i.MaxRank > 0);
        var metrics = new UniformGrid { Columns = 4, Margin = new Thickness(0, 0, 0, 12) };
        AddMetric(metrics, "武器击杀", kills.ToString(CultureInfo.InvariantCulture));
        AddMetric(metrics, "爆头率", kills > 0 ? (headshots * 100.0 / kills).ToString("0.0", CultureInfo.InvariantCulture) + "%" : "0.0%");
        AddMetric(metrics, "精通条目", _items.Count.ToString(CultureInfo.InvariantCulture));
        AddMetric(metrics, "满级精通", maxed.ToString(CultureInfo.InvariantCulture));
        Root.Children.Add(metrics);

        _filterBar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
        foreach (var option in new[] { "全部", "主战武器", "配备 / 支援" })
        {
            var btn = new Button
            {
                Content = option,
                Style = (Style)Application.Current.FindResource("SubtleButton"),
                Padding = new Thickness(10, 5, 10, 5),
                FontSize = 11.5,
                Margin = new Thickness(0, 0, 8, 0),
            };
            var captured = option;
            btn.Click += (_, _) => { _filter = captured; RenderList(); };
            _filterBar.Children.Add(btn);
        }
        Root.Children.Add(_filterBar);

        _listHost = new StackPanel();
        Root.Children.Add(_listHost);
        RenderList();
    }

    private void RenderList()
    {
        if (_listHost is null) return;
        _listHost.Children.Clear();
        if (_filterBar is not null)
        {
            foreach (var child in _filterBar.Children.OfType<Button>())
            {
                child.Style = (Style)Application.Current.FindResource(
                    child.Content as string == _filter ? "PrimaryButton" : "SubtleButton");
            }
        }
        var items = _filter switch
        {
            "主战武器" => _items.Where(i => !i.RawKey.Contains("Reinforcements", StringComparison.OrdinalIgnoreCase)
                                          && !i.RawKey.Contains("Grenade", StringComparison.OrdinalIgnoreCase)
                                          && !i.RawKey.Contains("Knife", StringComparison.OrdinalIgnoreCase)
                                          && !i.RawKey.Contains("Stick", StringComparison.OrdinalIgnoreCase)).ToList(),
            "配备 / 支援" => _items.Where(i => i.RawKey.Contains("Reinforcements", StringComparison.OrdinalIgnoreCase)
                                            || i.RawKey.Contains("Grenade", StringComparison.OrdinalIgnoreCase)
                                            || i.RawKey.Contains("Knife", StringComparison.OrdinalIgnoreCase)
                                            || i.RawKey.Contains("Stick", StringComparison.OrdinalIgnoreCase)).ToList(),
            _ => _items.ToList(),
        };
        var card = ArchiveUi.Card(16, 0);
        var stack = new StackPanel();
        stack.Children.Add(ArchiveUi.Text($"按击杀数排序 · 共 {items.Count} 项", 11.5, "TextSecondary"));

        foreach (var item in items)
        {
            var row = new Border
            {
                Padding = new Thickness(0, 9, 0, 9),
                BorderThickness = new Thickness(0, 0, 0, 1),
            };
            row.SetResourceReference(Border.BorderBrushProperty, "CardBorder");
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var left = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
            left.Children.Add(ArchiveUi.Text(item.DisplayName, 13, "TextPrimary", bold: true));
            left.Children.Add(ArchiveUi.Text(item.RawKey, 10.5, "TextSecondary", margin: new Thickness(0, 2, 0, 0)));
            Grid.SetColumn(left, 0);
            Grid.SetRow(left, 0);
            grid.Children.Add(left);

            var rank = ArchiveUi.Badge(item.RankLabel);
            Grid.SetColumn(rank, 1);
            Grid.SetRow(rank, 0);
            grid.Children.Add(rank);

            var nums = ArchiveUi.Text(
                $"{item.Kills} 击杀 · {item.Headshots} 爆头（{item.HeadshotRate:0.0}%）",
                11.5, "TextSecondary", maxWidth: 220, margin: new Thickness(14, 0, 0, 0),
                vertical: VerticalAlignment.Center, textAlignment: TextAlignment.Right);
            Grid.SetColumn(nums, 2);
            Grid.SetRow(nums, 0);
            grid.Children.Add(nums);

            var progress = new Grid { Margin = new Thickness(0, 7, 0, 0), Height = 4 };
            var track = new Border { CornerRadius = new CornerRadius(2) };
            track.SetResourceReference(Border.BackgroundProperty, "CardBorder");
            progress.Children.Add(track);
            var fill = new Border
            {
                CornerRadius = new CornerRadius(2),
                HorizontalAlignment = HorizontalAlignment.Left,
                Width = Math.Max(0, Math.Round(item.ProgressPct * 6.2, 0)),
            };
            fill.SetResourceReference(Border.BackgroundProperty, item.Rank >= item.MaxRank && item.MaxRank > 0 ? "Success" : "Accent");
            progress.Children.Add(fill);
            Grid.SetRow(progress, 1);
            Grid.SetColumnSpan(progress, 3);
            grid.Children.Add(progress);

            row.Child = grid;
            stack.Children.Add(row);
        }
        card.Child = stack;
        _listHost.Children.Add(card);
    }

    private static void AddMetric(UniformGrid grid, string label, string value)
    {
        var host = new Border { Margin = new Thickness(0, 0, 9, 0) };
        host.Child = ArchiveUi.MetricCard(label, value);
        grid.Children.Add(host);
    }
}
