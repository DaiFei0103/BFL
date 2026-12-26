using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using BFL.Models;
using BFL.Services;

namespace BFL.Views;

/// <summary>功勋成绩：只汇总离线连队文件中真实存在的成绩条目，不虚构游戏内勋章。</summary>
public sealed partial class ArchiveHonoursView : UserControl
{
    private IReadOnlyList<Bf5HonourItem> _honours = [];
    private Bf5PlayerStats? _player;
    private int _selectedIndex;
    private StackPanel? _host;

    public ArchiveHonoursView()
    {
        InitializeComponent();
        ArchiveUi.AttachScrollToTop(PageScroll, ToTopButton);
    }

    public void Bind(Bf5PlayerStats? player, IReadOnlyList<Bf5KitInfo> kits, Bf5ArchiveSnapshot? snapshot)
    {
        _player = player;
        _honours = player is null ? [] : Bf5ArchiveService.BuildHonours(player, kits);
        _selectedIndex = 0;
        Root.Children.Clear();

        ArchiveUi.SectionHeaderTip(Root, "功勋成绩",
            "仅取自离线连队存档已有字段 · 不生成虚构奖章");

        if (player is null || _honours.Count == 0)
        {
            ArchiveUi.AddEmpty(Root, "暂无成绩记录", "读取到 BF5 离线连队档案后将展示真实存在的成绩条目。");
            return;
        }

        _host = new StackPanel();
        Root.Children.Add(_host);
        Render(snapshot);
    }

    private void Render(Bf5ArchiveSnapshot? snapshot)
    {
        if (_host is null) return;
        _host.Children.Clear();
        var grid = ArchiveUi.CardGrid(4, 14);
        grid.ToolTip = $"成绩条目 · {_honours.Count} 项";
        for (var i = 0; i < _honours.Count; i++)
        {
            var honour = _honours[i];
            var idx = i;
            grid.Children.Add(ArchiveUi.ItemCard(honour.Title, honour.Badge, i == _selectedIndex,
                honour.Value.ToString(CultureInfo.InvariantCulture),
                () => { _selectedIndex = idx; Render(snapshot); }));
        }
        _host.Children.Add(grid);

        var honourItem = _honours[Math.Min(_selectedIndex, _honours.Count - 1)];
        var detail = new StackPanel();
        ArchiveUi.DetailHeader(detail, honourItem.Title, honourItem.Detail,
            ArchiveUi.Badge(honourItem.Badge));
        foreach (var h in _honours)
        {
            detail.Children.Add(ArchiveUi.StatBar(h.Title,
                $"{h.Value} · {h.Badge}", h.Ratio,
                gold: h == honourItem, top: 4));
        }
        var card = ArchiveUi.Card(16, 12);
        card.Child = detail;
        _host.Children.Add(card);

    }
}
