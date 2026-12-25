using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using BFL.Models;
using BFL.Services;

namespace BFL.Views;

/// <summary>
/// 武器精通：卡片阵列 + 真实击杀/爆头/精通进度 + 官方数值条只读预览。
/// 专精树已在「配装修改」中提供，此处不再重复展示。
/// </summary>
public sealed partial class ArchiveWeaponMasteryView : UserControl
{
    private IReadOnlyList<Bf5MasteryItem> _items = [];
    private OfficialCatalog? _catalog;
    private string _filter = "全部";
    private string? _selectedKey;
    private StackPanel? _listHost;
    private StackPanel? _detailHost;

    public ArchiveWeaponMasteryView()
    {
        InitializeComponent();
        ArchiveUi.AttachScrollToTop(PageScroll, ToTopButton);
    }

    public void Bind(Bf5PlayerStats? player, OfficialCatalog? catalog)
    {
        _catalog = catalog;
        _items = player?.Items.Where(i => i.Category == Bf5ItemCategory.Weapon)
            .OrderByDescending(i => i.Kills).ToList() ?? [];
        _selectedKey = _items.FirstOrDefault()?.RawKey;
        Root.Children.Clear();

        ArchiveUi.SectionHeaderTip(Root, "武器精通",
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
        var grid = ArchiveUi.CardGrid(4, 14);
        grid.ToolTip = $"武器（按击杀排序） · {filtered.Count} / {_items.Count} 把";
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
        var eff = Bf5OfficialCatalogService.PreviewStats(official, []);

        var right = ArchiveUi.Badge(item.RankLabel);
        ArchiveUi.DetailHeader(stack, item.DisplayName, official?.Description, right);

        if (eff is not null)
        {
            AddOfficialStatBars(stack, eff);
        }
        else
        {
            stack.Children.Add(ArchiveUi.Text(
                IsSupport(item.RawKey)
                    ? "该条目为配备 / 支援类，无官方主武器六维数值。"
                    : "官方数值表暂未收录该武器，下方展示真实精通战绩。",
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

    private IReadOnlyList<Bf5MasteryItem> FilteredItems()
    {
        IEnumerable<Bf5MasteryItem> list = _items;
        if (_filter == "主战武器")
            list = list.Where(i => !IsSupport(i.RawKey));
        else if (_filter == "配备 / 支援")
            list = list.Where(i => IsSupport(i.RawKey));
        return list.ToList();
    }

    private static bool IsSupport(string rawKey) =>
        rawKey.Contains("Reinforcements", StringComparison.OrdinalIgnoreCase)
        || rawKey.Contains("Grenade", StringComparison.OrdinalIgnoreCase)
        || rawKey.Contains("Knife", StringComparison.OrdinalIgnoreCase)
        || rawKey.Contains("Stick", StringComparison.OrdinalIgnoreCase);
}
