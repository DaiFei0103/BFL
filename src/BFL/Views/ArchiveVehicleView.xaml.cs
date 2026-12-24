using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using BFL.Models;
using BFL.Services;

namespace BFL.Views;

public sealed partial class ArchiveVehicleView : UserControl
{
    public ArchiveVehicleView()
    {
        InitializeComponent();
    }

    public void Bind(Bf5PlayerStats? player, IReadOnlyDictionary<string, int> catalogCounts)
    {
        Root.Children.Clear();
        ArchiveUi.AddTitle(Root, "载具档案", "来自 mastery.txt 载具击杀与 company_catalog.json 可用载具");
        if (player is null)
        {
            ArchiveUi.AddEmpty(Root, "暂无载具记录", "读取到 BF5 离线连队档案后，将按装甲车辆、战机、固定武备与拖曳火炮分类展示。");
            return;
        }

        var vehicles = player.Items.Where(i => i.Category == Bf5ItemCategory.Vehicle).ToList();
        var totalKills = vehicles.Sum(i => i.Kills);
        var categories = vehicles.GroupBy(i => Bf5ArchiveService.VehicleCategory(i.RawKey))
            .OrderByDescending(g => g.Sum(i => i.Kills)).ToList();

        var metrics = new UniformGrid { Columns = 4, Margin = new Thickness(0, 0, 0, 12) };
        AddMetric(metrics, "载具击杀总数", totalKills.ToString(CultureInfo.InvariantCulture));
        AddMetric(metrics, "载具条目", vehicles.Count.ToString(CultureInfo.InvariantCulture));
        AddMetric(metrics, "载具分类", categories.Count.ToString(CultureInfo.InvariantCulture));
        AddMetric(metrics, "满级精通", vehicles.Count(i => i.Rank >= i.MaxRank && i.MaxRank > 0).ToString(CultureInfo.InvariantCulture));
        Root.Children.Add(metrics);

        if (catalogCounts.Count > 0)
        {
            var catalog = ArchiveUi.Card(16, 12);
            var stack = new StackPanel();
            stack.Children.Add(ArchiveUi.Text("连队可用载具目录", 13.5, "TextPrimary", bold: true));
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
            foreach (var kv in catalogCounts.OrderBy(k => k.Key))
            {
                row.Children.Add(ArchiveUi.Badge($"阵营 {kv.Key}：{kv.Value} 款", "CardBorder", "TextPrimary",
                    margin: new Thickness(0, 0, 8, 0)));
            }
            stack.Children.Add(row);
            catalog.Child = stack;
            Root.Children.Add(catalog);
        }

        if (vehicles.Count == 0)
        {
            ArchiveUi.AddEmpty(Root, "暂无载具击杀", "当前档案 mastery.txt 中没有 VEH_ 载具击杀记录。");
            return;
        }

        foreach (var group in categories)
        {
            var card = ArchiveUi.Card(16, 12);
            var stack = new StackPanel();
            stack.Children.Add(ArchiveUi.TwoColumn(
                ArchiveUi.Text(group.Key, 13.5, "TextPrimary", bold: true),
                ArchiveUi.Badge($"{group.Sum(i => i.Kills)} 击杀")));
            stack.Children.Add(new Border
            {
                BorderThickness = new Thickness(0, 1, 0, 0),
                Margin = new Thickness(0, 10, 0, 0),
                BorderBrush = (Brush)Application.Current.FindResource("CardBorder"),
            });
            foreach (var item in group.OrderByDescending(i => i.Kills))
            {
                var row = new Grid { Margin = new Thickness(0, 9, 0, 0) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var left = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
                left.Children.Add(ArchiveUi.Text(item.DisplayName, 12.5, "TextPrimary", bold: true));
                left.Children.Add(ArchiveUi.Text(item.RawKey, 10.5, "TextSecondary", margin: new Thickness(0, 2, 0, 0)));
                Grid.SetColumn(left, 0);
                row.Children.Add(left);
                var rank = ArchiveUi.Badge(item.RankLabel);
                Grid.SetColumn(rank, 1);
                row.Children.Add(rank);
                var nums = ArchiveUi.Text($"{item.Kills} 击杀", 11.5, "TextSecondary", maxWidth: 120,
                    margin: new Thickness(14, 0, 0, 0),
                    vertical: VerticalAlignment.Center, textAlignment: TextAlignment.Right);
                Grid.SetColumn(nums, 2);
                row.Children.Add(nums);
                stack.Children.Add(row);
            }
            card.Child = stack;
            Root.Children.Add(card);
        }
    }

    private static void AddMetric(UniformGrid grid, string label, string value)
    {
        var host = new Border { Margin = new Thickness(0, 0, 9, 0) };
        host.Child = ArchiveUi.MetricCard(label, value);
        grid.Children.Add(host);
    }
}
