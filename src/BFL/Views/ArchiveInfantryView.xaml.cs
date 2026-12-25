using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using BFL.Models;
using BFL.Services;

namespace BFL.Views;

/// <summary>步兵档案：兵种配装卡片网格 + 槽位分层与官方武器数值只读详情。</summary>
public sealed partial class ArchiveInfantryView : UserControl
{
    private IReadOnlyList<Bf5KitInfo> _kits = [];
    private Bf5PlayerStats? _player;
    private OfficialCatalog? _catalog;
    private string? _selectedKey;
    private StackPanel? _host;
    private StackPanel? _detailHost;
    private TextBox? _search;

    public ArchiveInfantryView()
    {
        InitializeComponent();
    }

    public void Bind(Bf5PlayerStats? player, IReadOnlyList<Bf5KitInfo> kits, OfficialCatalog? catalog)
    {
        _player = player;
        _kits = kits;
        _catalog = catalog;
        _selectedKey = kits.FirstOrDefault()?.Key;
        Root.Children.Clear();

        var weaponItems = player?.Items.Where(i => i.Category == Bf5ItemCategory.Weapon).ToList() ?? [];
        var weaponKills = weaponItems.Sum(i => i.Kills);
        var classes = kits.Select(k => k.ClassName).Where(s => !string.IsNullOrWhiteSpace(s))
            .Distinct(StringComparer.OrdinalIgnoreCase).Count();
        ArchiveUi.SectionHeader(Root, "步兵档案 · 兵种配装 · 武器槽位",
            $"{kits.Count} 套配装 · {classes}/4 兵种 · 步兵武器 {weaponKills} 击杀");

        if (kits.Count == 0)
        {
            ArchiveUi.AddEmpty(Root, "暂无步兵配装记录",
                "在 BF5 离线连队工作台保存配装后，preset.txt 会记录 WK / SK / KK / SPK / CK 等条目，此处将按兵种与槽位展示。");
            return;
        }

        _host = new StackPanel();
        Root.Children.Add(_host);
        Render();
    }

    private void Render()
    {
        if (_host is null) return;
        _host.Children.Clear();
        var filtered = _kits.Where(k => ArchiveUi.Matches(_search,
            k.Key, k.ClassName, k.CombatRole, k.Faction, k.Skin)).ToList();
        _host.Children.Add(ArchiveUi.FilterRow("兵种配装（槽位总览）",
            "搜索兵种、战斗角色或阵营...", $"{filtered.Count} / {_kits.Count} 套", out _search));
        if (_search is not null) _search.TextChanged += (_, _) => RenderCardsOnly();

        var grid = ArchiveUi.CardGrid(4, 14);
        AddCards(grid, filtered);
        _host.Children.Add(grid);

        var detail = new StackPanel();
        _detailHost = detail;
        RenderDetail(detail);
        var card = ArchiveUi.Card(16, 12);
        card.Child = detail;
        _host.Children.Add(card);
    }

    private void RenderCardsOnly()
    {
        if (_host is null) return;
        var grid = _host.Children.OfType<UniformGrid>().FirstOrDefault();
        if (grid is null) return;
        grid.Children.Clear();
        var filtered = _kits.Where(k => ArchiveUi.Matches(_search,
            k.Key, k.ClassName, k.CombatRole, k.Faction, k.Skin)).ToList();
        AddCards(grid, filtered);
    }

    private void AddCards(UniformGrid grid, IReadOnlyList<Bf5KitInfo> kits)
    {
        if (_selectedKey is null || !kits.Any(k => k.Key == _selectedKey))
            _selectedKey = kits.FirstOrDefault()?.Key;
        foreach (var kit in kits)
        {
            var key = kit.Key;
            var factionShort = kit.Faction.Split('·').LastOrDefault()?.Trim() ?? kit.Faction;
            grid.Children.Add(ArchiveUi.ItemCard(
                $"{kit.ClassName} · {kit.CombatRole}", $"{kit.Key} · {factionShort}",
                key == _selectedKey, $"{kit.Slots.Count} 槽",
                () => { _selectedKey = key; RenderCardsOnly(); RenderDetail(); }));
        }
    }

    private void RenderDetail(StackPanel? target = null)
    {
        var stack = target ?? _detailHost;
        if (stack is null) return;
        stack.Children.Clear();
        var kit = _kits.FirstOrDefault(k => k.Key == _selectedKey);
        if (kit is null) return;

        var extras = new List<string>();
        if (!string.IsNullOrWhiteSpace(kit.Skin)) extras.Add($"涂装：{kit.Skin}");
        if (kit.CombatRoleNumber is not null) extras.Add($"战斗角色编号 {kit.CombatRoleNumber}");
        ArchiveUi.DetailHeader(stack, $"{kit.ClassName} · {kit.CombatRole}",
            string.Join(" · ", extras), ArchiveUi.Badge(kit.Faction));

        var divider = new Border
        {
            BorderThickness = new Thickness(0, 1, 0, 0),
            Margin = new Thickness(0, 2, 0, 10),
        };
        divider.SetResourceReference(Border.BorderBrushProperty, "CardBorder");
        stack.Children.Add(divider);

        if (kit.Slots.Count == 0)
        {
            stack.Children.Add(ArchiveUi.Text("该配装暂无武器槽位记录。", 11.5, "TextSecondary"));
            return;
        }

        ArchiveUi.SubHeader(stack, "分部位槽位（官方数值只读预览）",
            ArchiveUi.Text($"{kit.Slots.Count} 个槽位", 11.5, "TextSecondary"));
        foreach (var slot in kit.Slots)
        {
            var official = _catalog.FindWeapon(slot.WeaponKey)
                ?? _catalog.FindByDisplayName(slot.DisplayName);
            var eff = Bf5OfficialCatalogService.PreviewStats(official);
            var tier = new Border
            {
                Padding = new Thickness(0, 8, 0, 8),
                Margin = new Thickness(0, 0, 0, 6),
                BorderThickness = new Thickness(0, 0, 0, 1),
            };
            tier.SetResourceReference(Border.BorderBrushProperty, "CardBorder");
            var inner = new StackPanel();
            var line = ArchiveUi.TwoColumn(
                ArchiveUi.Text($"{slot.SlotName} · {slot.DisplayName}", 12.5, "TextPrimary", bold: true),
                ArchiveUi.Badge(slot.Slot.ToString(CultureInfo.InvariantCulture), "CardBg", "TextSecondary"));
            inner.Children.Add(line);
            var sub = new List<string>();
            if (!string.IsNullOrWhiteSpace(slot.Sight)) sub.Add($"瞄具：{slot.Sight}");
            if (!string.IsNullOrWhiteSpace(slot.Skin)) sub.Add($"涂装：{slot.Skin}");
            if (slot.Specializations.Count > 0) sub.Add($"专精 {slot.Specializations.Count} 项");
            if (sub.Count > 0)
                inner.Children.Add(ArchiveUi.Text(string.Join(" · ", sub), 10.5, "TextSecondary",
                    wrap: TextWrapping.Wrap, margin: new Thickness(0, 3, 0, 0)));
            if (eff is not null)
            {
                inner.Children.Add(ArchiveUi.StatBar("伤害", $"{Math.Round(eff.Damage)}", eff.Damage,
                    gold: true, top: 6));
                inner.Children.Add(ArchiveUi.StatBar("精准 / 控制",
                    $"{Math.Round(eff.Accuracy)} / {Math.Round(eff.Control)}", eff.Accuracy, top: 4));
                inner.Children.Add(ArchiveUi.StatBar("射速 / 弹匣",
                    $"{Math.Round(eff.Rpm)} RPM · {Math.Round(eff.AmmoMag)} 发", eff.Rpm / 12.0, top: 4));
                var mastery = _player?.Items.FirstOrDefault(i =>
                    i.RawKey.Equals(slot.WeaponKey, StringComparison.OrdinalIgnoreCase));
                if (mastery is not null)
                    inner.Children.Add(ArchiveUi.StatBar("档案击杀",
                        $"{mastery.Kills} 击杀 · {mastery.RankLabel}", Math.Min(100, mastery.Kills),
                        gold: true, top: 4));
            }
            tier.Child = inner;
            stack.Children.Add(tier);
        }
    }
}
