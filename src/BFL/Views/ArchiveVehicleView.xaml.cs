using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using BFL.Models;
using BFL.Services;

namespace BFL.Views;

/// <summary>载具档案：载具击杀条目卡片网格 + 分类分层与官方载具数值只读详情。</summary>
public sealed partial class ArchiveVehicleView : UserControl
{
    private IReadOnlyList<Bf5MasteryItem> _vehicles = [];
    private IReadOnlyDictionary<string, int> _catalogCounts = new Dictionary<string, int>();
    private OfficialCatalog? _catalog;
    private string? _selectedKey;
    private StackPanel? _host;
    private StackPanel? _detailHost;
    private TextBox? _search;

    public ArchiveVehicleView()
    {
        InitializeComponent();
    }

    public void Bind(Bf5PlayerStats? player, IReadOnlyDictionary<string, int> catalogCounts,
        OfficialCatalog? catalog)
    {
        _catalog = catalog;
        _catalogCounts = catalogCounts;
        _vehicles = player?.Items.Where(i => i.Category == Bf5ItemCategory.Vehicle)
            .OrderByDescending(i => i.Kills).ToList() ?? [];
        _selectedKey = _vehicles.FirstOrDefault()?.RawKey;
        Root.Children.Clear();

        var totalKills = _vehicles.Sum(i => i.Kills);
        ArchiveUi.SectionHeader(Root, "载具档案 · 击杀统计 · 官方属性",
            $"{_vehicles.Count} 条目 · {totalKills} 击杀 · 来自 mastery.txt");

        if (_vehicles.Count == 0)
        {
            ArchiveUi.AddEmpty(Root, "暂无载具击杀", "当前档案 mastery.txt 中没有 VEH_ 载具击杀记录。");
            if (_catalogCounts.Count > 0) AddCatalogSummary(Root);
            return;
        }

        _host = new StackPanel();
        Root.Children.Add(_host);
        Render();
        AddCatalogSummary(Root);
    }

    private void Render()
    {
        if (_host is null) return;
        _host.Children.Clear();
        var filtered = _vehicles.Where(i => ArchiveUi.Matches(_search, i.DisplayName, i.RawKey)).ToList();
        _host.Children.Add(ArchiveUi.FilterRow("载具（按击杀排序）",
            "搜索载具中文名或代号（如 谢尔曼、零式）...",
            $"{filtered.Count} / {_vehicles.Count} 款", out _search));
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
        AddCards(grid, _vehicles.Where(i => ArchiveUi.Matches(_search, i.DisplayName, i.RawKey)).ToList());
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
                () => { _selectedKey = key; RenderCardsOnly(); RenderDetail(); }));
        }
    }

    private void RenderDetail(StackPanel? target = null)
    {
        var stack = target ?? _detailHost;
        if (stack is null) return;
        stack.Children.Clear();
        var item = _vehicles.FirstOrDefault(i => i.RawKey == _selectedKey);
        if (item is null) return;

        var official = _catalog.FindVehicle(item.RawKey);
        ArchiveUi.DetailHeader(stack, item.DisplayName,
            $"分类：{Bf5ArchiveService.VehicleCategory(item.RawKey)} · {item.RawKey}",
            ArchiveUi.Badge(item.RankLabel));

        stack.Children.Add(ArchiveUi.StatBar("击杀",
            item.Kills.ToString(CultureInfo.InvariantCulture), Math.Min(100, item.Kills), gold: true));
        stack.Children.Add(ArchiveUi.StatBar("爆头",
            item.Headshots.ToString(CultureInfo.InvariantCulture), Math.Min(100, item.Headshots * 2), top: 4));
        stack.Children.Add(ArchiveUi.StatBar("精通进度",
            $"{item.ProgressPct:0.0}%", item.ProgressPct, top: 4));

        if (official is not null)
        {
            var divider = new Border
            {
                Height = 1,
                BorderThickness = new Thickness(0, 1, 0, 0),
                Margin = new Thickness(0, 10, 0, 8),
            };
            divider.SetResourceReference(Border.BorderBrushProperty, "CardBorder");
            stack.Children.Add(divider);
            ArchiveUi.SubHeader(stack, "官方载具属性（只读）");
            stack.Children.Add(ArchiveUi.StatBar("加速", $"{official.Acceleration}", official.Acceleration));
            stack.Children.Add(ArchiveUi.StatBar("防护", $"{official.Defense}", official.Defense, top: 4));
            stack.Children.Add(ArchiveUi.StatBar("火力", $"{official.Offense}", official.Offense, gold: true, top: 4));
            stack.Children.Add(ArchiveUi.StatBar("载员", $"{official.Seats} 人", official.Seats * 20, top: 4));
            if (!string.IsNullOrWhiteSpace(official.Description))
            {
                stack.Children.Add(ArchiveUi.Text(official.Description, 11.5, "TextSecondary",
                    wrap: TextWrapping.Wrap, margin: new Thickness(0, 8, 0, 0)));
            }
        }

        // 分类分层汇总
        var groups = _vehicles.GroupBy(i => Bf5ArchiveService.VehicleCategory(i.RawKey))
            .OrderByDescending(g => g.Sum(i => i.Kills)).ToList();
        ArchiveUi.SubHeader(stack, "分类击杀构成", top: 14);
        var maxGroup = groups.Max(g => g.Sum(i => i.Kills));
        foreach (var g in groups)
        {
            var kills = g.Sum(i => i.Kills);
            stack.Children.Add(ArchiveUi.StatBar(g.Key,
                $"{kills} 击杀 · {g.Count()} 款", maxGroup > 0 ? kills * 100.0 / maxGroup : 0,
                gold: g == groups[0], top: 4));
        }
    }

    private void AddCatalogSummary(StackPanel root)
    {
        if (root.Children.OfType<Border>().Any(b => b.Tag as string == "CatalogSummary")) return;
        var card = ArchiveUi.Card(16, 12);
        card.Tag = "CatalogSummary";
        var stack = new StackPanel();
        stack.Children.Add(ArchiveUi.Text("连队可用载具目录", 13, "TextPrimary", bold: true));
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        foreach (var kv in _catalogCounts.OrderBy(k => k.Key))
            row.Children.Add(ArchiveUi.Badge($"阵营 {kv.Key}：{kv.Value} 款", "CardBg", "TextSecondary",
                new Thickness(0, 0, 8, 0)));
        stack.Children.Add(row);
        card.Child = stack;
        root.Children.Add(card);
    }
}
