using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using BFL.Models;
using BFL.Services;

namespace BFL.Views;

/// <summary>
/// 武器精通：卡片阵列 + 官方数值条 + 4 层专精树只读预览（与离线连队工作台同版式）。
/// 选择专精节点只改变上方数值预览，不写入任何游戏文件或第三方底座。
/// </summary>
public sealed partial class ArchiveWeaponMasteryView : UserControl
{
    private IReadOnlyList<Bf5MasteryItem> _items = [];
    private OfficialCatalog? _catalog;
    private string _filter = "全部";
    private string? _selectedKey;
    private readonly Dictionary<int, string> _previewSpecs = [];
    private StackPanel? _listHost;
    private StackPanel? _detailHost;
    private TextBox? _search;

    public ArchiveWeaponMasteryView()
    {
        InitializeComponent();
    }

    public void Bind(Bf5PlayerStats? player, OfficialCatalog? catalog)
    {
        _catalog = catalog;
        _items = player?.Items.Where(i => i.Category == Bf5ItemCategory.Weapon)
            .OrderByDescending(i => i.Kills).ToList() ?? [];
        _previewSpecs.Clear();
        _selectedKey = _items.FirstOrDefault()?.RawKey;
        Root.Children.Clear();

        ArchiveUi.SectionHeader(Root, "武器精通 · 专精树 · 官方数值预览",
            "来自 mastery.txt 与 official_db.json · 只读预览");

        if (_items.Count == 0)
        {
            ArchiveUi.AddEmpty(Root, "暂无武器精通记录",
                "读取到包含 U_ 条目的 mastery.txt 后将在此按击杀数展示精通进度与官方数值。");
            return;
        }

        var filterBar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
        foreach (var option in new[] { "全部", "主战武器", "配备 / 支援" })
        {
            var btn = new Button
            {
                Content = option,
                Style = (Style)Application.Current.FindResource(option == _filter ? "PrimaryButton" : "SubtleButton"),
                Padding = new Thickness(10, 5, 10, 5),
                FontSize = 11.5,
                Margin = new Thickness(0, 0, 8, 0),
            };
            var captured = option;
            btn.Click += (_, _) =>
            {
                _filter = captured;
                foreach (var b in filterBar.Children.OfType<Button>())
                    b.Style = (Style)Application.Current.FindResource(
                        b.Content as string == _filter ? "PrimaryButton" : "SubtleButton");
                Render();
            };
            filterBar.Children.Add(btn);
        }
        Root.Children.Add(filterBar);

        _listHost = new StackPanel();
        Root.Children.Add(_listHost);
        Render();
    }

    private void Render()
    {
        if (_listHost is null) return;
        _listHost.Children.Clear();
        var filtered = FilteredItems();
        _listHost.Children.Add(ArchiveUi.FilterRow(
            "武器（按击杀排序）", "搜索武器中文名或代号（如 斯登、MP40、九九式）...",
            $"{filtered.Count} / {_items.Count} 把", out _search));
        if (_search is not null) _search.TextChanged += (_, _) => RenderCardsOnly();

        var grid = ArchiveUi.CardGrid(4, 14);
        grid.Name = "WeaponCardGrid";
        AddCards(grid, filtered);
        _listHost.Children.Add(grid);

        var detail = new StackPanel();
        _detailHost = detail;
        RenderDetail(detail);
        var detailCard = ArchiveUi.Card(16, 12);
        detailCard.Child = detail;
        _listHost.Children.Add(detailCard);
    }

    private void RenderCardsOnly()
    {
        if (_listHost is null) return;
        var grid = _listHost.Children.OfType<UniformGrid>().FirstOrDefault();
        if (grid is null) return;
        grid.Children.Clear();
        AddCards(grid, FilteredItems());
    }

    private void AddCards(UniformGrid grid, IReadOnlyList<Bf5MasteryItem> items)
    {
        if (_selectedKey is null || !items.Any(i => i.RawKey == _selectedKey))
            _selectedKey = items.FirstOrDefault()?.RawKey;
        foreach (var item in items)
        {
            var key = item.RawKey;
            grid.Children.Add(ArchiveUi.ItemCard(
                item.DisplayName, item.RawKey, key == _selectedKey, $"{item.Kills} 击杀",
                () =>
                {
                    _selectedKey = key;
                    _previewSpecs.Clear();
                    RenderCardsOnly();
                    RenderDetail();
                }));
        }
    }

    private void RenderDetail(StackPanel? target = null)
    {
        var stack = target ?? _detailHost;
        if (stack is null) return;
        stack.Children.Clear();
        var item = _items.FirstOrDefault(i => i.RawKey == _selectedKey);
        if (item is null) return;

        var official = _catalog.FindWeapon(item.RawKey);
        var selectedGuids = _previewSpecs.Values.ToList();
        var eff = Bf5OfficialCatalogService.PreviewStats(official, selectedGuids);

        var right = ArchiveUi.Badge(item.RankLabel);
        ArchiveUi.DetailHeader(stack, item.DisplayName,
            !string.IsNullOrWhiteSpace(official?.Description) ? official.Description
                : "本条目暂无官方描述；下方为官方武器属性与精通战绩只读预览。", right);

        if (eff is not null)
        {
            AddOfficialStatBars(stack, eff);
        }
        else
        {
            stack.Children.Add(ArchiveUi.Text(
                IsSupport(item.RawKey)
                    ? "该条目为配备 / 支援类，无官方主武器六维数值。"
                    : "官方数值表暂未收录该武器，下方展示真实精通战绩与官方专精树。",
                11.5, "TextSecondary", margin: new Thickness(0, 0, 0, 10)));
        }

        // 真实精通战绩
        var divider = new Border
        {
            Height = 1,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Margin = new Thickness(0, 4, 0, 10),
        };
        divider.SetResourceReference(Border.BorderBrushProperty, "CardBorder");
        stack.Children.Add(divider);
        stack.Children.Add(ArchiveUi.StatBar("击杀 / 爆头",
            $"{item.Kills} / {item.Headshots}", Math.Min(100, item.Kills * 1.0), gold: true));
        stack.Children.Add(ArchiveUi.StatBar("爆头率",
            $"{item.HeadshotRate:0.0}%", Math.Min(100, item.HeadshotRate), top: 4));
        stack.Children.Add(ArchiveUi.StatBar("精通等级",
            $"{item.Rank} / {item.MaxRank}", Math.Min(100, item.ProgressPct), top: 4));

        if (official?.SpecTree.Count > 0)
        {
            RenderSpecTree(stack, official);
        }
    }

    private static void AddOfficialStatBars(StackPanel stack, OfficialEffectiveStats eff)
    {
        Func<double, string> fmt = v => Math.Round(v, 1).ToString(CultureInfo.InvariantCulture);
        Func<double, string?> delta = d =>
        {
            var r = Math.Round(d, 1);
            return r == 0 ? null : (r > 0 ? $"+{r:0.#}" : r.ToString("0.#", CultureInfo.InvariantCulture));
        };
        stack.Children.Add(ArchiveUi.StatBar("伤害", fmt(eff.Damage), eff.Damage, gold: true, delta(eff.DamageDelta)));
        stack.Children.Add(ArchiveUi.StatBar("精准度", fmt(eff.Accuracy), eff.Accuracy, delta: delta(eff.AccuracyDelta), top: 4));
        stack.Children.Add(ArchiveUi.StatBar("腰射", fmt(eff.HipFire), eff.HipFire, delta: delta(eff.HipFireDelta), top: 4));
        stack.Children.Add(ArchiveUi.StatBar("控制", fmt(eff.Control), eff.Control, delta: delta(eff.ControlDelta), top: 4));
        stack.Children.Add(ArchiveUi.StatBar("射速", $"{Math.Round(eff.Rpm)} RPM", eff.Rpm / 12.0,
            delta: delta(eff.RpmDelta), top: 4));
        stack.Children.Add(ArchiveUi.StatBar("弹匣 / 备弹",
            $"{Math.Round(eff.AmmoMag)} / {Math.Round(eff.AmmoTotal)}", Math.Round(eff.AmmoMag),
            gold: true, delta(eff.AmmoMagDelta), top: 4));
    }

    private void RenderSpecTree(StackPanel stack, OfficialWeaponInfo official)
    {
        var tiers = official.SpecTree.GroupBy(n => n.Tier).OrderBy(g => g.Key).ToList();
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        right.Children.Add(ArchiveUi.Text($"已选 {_previewSpecs.Count} / {tiers.Count} 层", 11.5, "Accent", bold: true,
            margin: new Thickness(0, 0, 8, 0)));
        var reset = new Button
        {
            Content = "重置预览",
            Style = (Style)Application.Current.FindResource("SubtleButton"),
            Padding = new Thickness(9, 4, 9, 4),
            FontSize = 11,
        };
        reset.Click += (_, _) => { _previewSpecs.Clear(); RenderDetail(); };
        right.Children.Add(reset);
        ArchiveUi.SubHeader(stack,
            $"{tiers.Count} 层武器专精树（每层可选 1 项，上方数值条实时预览变化）", right, top: 14);

        foreach (var tier in tiers)
        {
            var tierBox = new Border
            {
                Padding = new Thickness(0, 8, 0, 8),
                Margin = new Thickness(0, 0, 0, 6),
            };
            tierBox.SetResourceReference(Border.BorderBrushProperty, "CardBorder");
            tierBox.BorderThickness = new Thickness(0, 0, 0, 1);
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(68) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.Children.Add(ArchiveUi.Text($"第 {tier.Key + 1} 层", 11.5, "TextSecondary",
                vertical: VerticalAlignment.Center));

            var options = ArchiveUi.CardGrid(2, 0);
            options.Margin = new Thickness(0);
            foreach (var node in tier.OrderBy(n => n.Col))
            {
                var chosen = _previewSpecs.TryGetValue(tier.Key, out var guid) && guid == node.UnlockGuid;
                var desc = string.IsNullOrWhiteSpace(node.Description) ? node.DebugId : node.Description;
                options.Children.Add(ArchiveUi.ItemCard(
                    node.DisplayName, desc, chosen, null,
                    () =>
                    {
                        _previewSpecs[tier.Key] = node.UnlockGuid;
                        RenderDetail();
                    }, bottom: 0, right: 8));
            }
            Grid.SetColumn(options, 1);
            row.Children.Add(options);
            tierBox.Child = row;
            stack.Children.Add(tierBox);
        }
        stack.Children.Add(ArchiveUi.Text(
            "说明：专精树与数值条为官方资料只读预览，点击仅切换预览，不会改动游戏配装或存档。",
            10.5, "TextSecondary", margin: new Thickness(0, 6, 0, 0)));
    }

    private IReadOnlyList<Bf5MasteryItem> FilteredItems()
    {
        IEnumerable<Bf5MasteryItem> list = _items;
        if (_filter == "主战武器")
            list = list.Where(i => !IsSupport(i.RawKey));
        else if (_filter == "配备 / 支援")
            list = list.Where(i => IsSupport(i.RawKey));
        var filtered = list.ToList();
        if (_search is not null && !string.IsNullOrWhiteSpace(_search.Text)
            && _search.Text != (_search.Tag as string))
        {
            var q = _search.Text.Trim();
            filtered = filtered.Where(i =>
                i.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase)
                || i.RawKey.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
        }
        return filtered;
    }

    private static bool IsSupport(string rawKey) =>
        rawKey.Contains("Reinforcements", StringComparison.OrdinalIgnoreCase)
        || rawKey.Contains("Grenade", StringComparison.OrdinalIgnoreCase)
        || rawKey.Contains("Knife", StringComparison.OrdinalIgnoreCase)
        || rawKey.Contains("Stick", StringComparison.OrdinalIgnoreCase);
}
