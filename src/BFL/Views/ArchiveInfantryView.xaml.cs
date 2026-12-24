using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using BFL.Models;

namespace BFL.Views;

public sealed partial class ArchiveInfantryView : UserControl
{
    public ArchiveInfantryView()
    {
        InitializeComponent();
    }

    public void Bind(Bf5PlayerStats? player, IReadOnlyList<Bf5KitInfo> kits)
    {
        Root.Children.Clear();
        ArchiveUi.AddTitle(Root, "步兵档案", "来自 preset.txt 兵种配装与 mastery.txt 武器击杀");
        if (player is null || kits.Count == 0)
        {
            ArchiveUi.AddEmpty(Root, "暂无步兵配装记录",
                "在 BF5 离线连队工作台保存配装后，preset.txt 会记录 WK / SK / KK / SPK / CK 等条目，此处将按兵种与槽位展示。");
            return;
        }

        var weaponItems = player.Items.Where(i => i.Category == Bf5ItemCategory.Weapon).ToList();
        var weaponKills = weaponItems.Sum(i => i.Kills);
        var weaponHeadshots = weaponItems.Sum(i => i.Headshots);
        var classes = kits.Select(k => k.ClassName).Where(s => !string.IsNullOrWhiteSpace(s))
            .Distinct(StringComparer.OrdinalIgnoreCase).Count();

        var metrics = new UniformGrid { Columns = 4, Margin = new Thickness(0, 0, 0, 12) };
        AddMetric(metrics, "已配装套数", kits.Count.ToString(CultureInfo.InvariantCulture));
        AddMetric(metrics, "覆盖兵种", $"{classes} / 4");
        AddMetric(metrics, "步兵武器击杀", weaponKills.ToString(CultureInfo.InvariantCulture));
        AddMetric(metrics, "武器爆头率", weaponKills > 0
            ? (weaponHeadshots * 100.0 / weaponKills).ToString("0.0", CultureInfo.InvariantCulture) + "%"
            : "0.0%");
        Root.Children.Add(metrics);

        foreach (var kit in kits)
        {
            var card = ArchiveUi.Card(16, 12);
            var stack = new StackPanel();
            var titleGrid = ArchiveUi.TwoColumn(
                ArchiveUi.Text($"{kit.ClassName} · {kit.CombatRole}", 13.5, "TextPrimary", bold: true),
                ArchiveUi.Badge(kit.Faction, "AccentSoft", "Accent"));
            stack.Children.Add(titleGrid);
            stack.Children.Add(ArchiveUi.Text(
                $"{kit.Key}" + (string.IsNullOrWhiteSpace(kit.Skin) ? string.Empty : $" · 涂装：{kit.Skin}")
                + (kit.CombatRoleNumber is null ? string.Empty : $" · 战斗角色编号 {kit.CombatRoleNumber}"),
                11, "TextSecondary", wrap: TextWrapping.Wrap, margin: new Thickness(0, 5, 0, 0)));

            if (kit.Slots.Count == 0)
            {
                stack.Children.Add(ArchiveUi.Text("该配装暂无武器槽位记录。", 11.5, "TextSecondary",
                    margin: new Thickness(0, 10, 0, 0)));
            }
            else
            {
                var border = new Border { Margin = new Thickness(0, 10, 0, 0) };
                border.SetResourceReference(Border.BorderBrushProperty, "CardBorder");
                border.BorderThickness = new Thickness(0, 1, 0, 0);
                stack.Children.Add(border);
                foreach (var slot in kit.Slots)
                {
                    var row = new Grid { Margin = new Thickness(0, 8, 0, 0) };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    var slotName = ArchiveUi.Text(slot.SlotName, 11.5, "TextSecondary");
                    Grid.SetColumn(slotName, 0);
                    row.Children.Add(slotName);

                    var detail = new StackPanel();
                    detail.Children.Add(ArchiveUi.Text(slot.DisplayName, 12.5, "TextPrimary", bold: true));
                    var extras = new List<string>();
                    if (!string.IsNullOrWhiteSpace(slot.Sight)) extras.Add($"瞄具：{slot.Sight}");
                    if (slot.Specializations.Count > 0) extras.Add($"专精 {slot.Specializations.Count} 项");
                    if (extras.Count > 0)
                    {
                        detail.Children.Add(ArchiveUi.Text(string.Join(" · ", extras), 10.5, "TextSecondary",
                            wrap: TextWrapping.Wrap, margin: new Thickness(0, 2, 0, 0)));
                    }
                    Grid.SetColumn(detail, 1);
                    row.Children.Add(detail);
                    stack.Children.Add(row);
                }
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
