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
    }

    public void Bind(Bf5PlayerStats? player, IReadOnlyList<Bf5KitInfo> kits, Bf5ArchiveSnapshot? snapshot)
    {
        _player = player;
        _honours = player is null ? [] : Bf5ArchiveService.BuildHonours(player, kits);
        _selectedIndex = 0;
        Root.Children.Clear();

        ArchiveUi.SectionHeader(Root, "功勋成绩 · 真实成就汇总",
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
        _host.Children.Add(ArchiveUi.FilterRow("成绩条目", null,
            $"{_honours.Count} 项", out _));

        var grid = ArchiveUi.CardGrid(4, 14);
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
        var max = _honours.Max(h => h.Value);
        foreach (var h in _honours)
        {
            detail.Children.Add(ArchiveUi.StatBar(h.Title,
                $"{h.Value} · {h.Badge}", max > 0 ? h.Value * 100.0 / max : 0,
                gold: h == honourItem, top: 4));
        }
        var card = ArchiveUi.Card(16, 12);
        card.Child = detail;
        _host.Children.Add(card);

        var bits = new List<string>();
        if (!string.IsNullOrWhiteSpace(snapshot?.StatusPlayer)) bits.Add($"最近角色：{snapshot.StatusPlayer}");
        if (!string.IsNullOrWhiteSpace(snapshot?.StatusVersion)) bits.Add($"工作台 v{snapshot.StatusVersion}");
        if (!string.IsNullOrWhiteSpace(snapshot?.StatusMap)) bits.Add($"当前地图：{snapshot.StatusMap}");
        if (snapshot?.MasteryModifiedAt is { } mt) bits.Add($"精通更新 {mt:MM-dd HH:mm}");
        var boundary = ArchiveUi.Card(16, 0);
        var stack = new StackPanel();
        stack.Children.Add(ArchiveUi.Text("数据来源与边界", 13, "TextPrimary", bold: true));
        stack.Children.Add(ArchiveUi.Text(
            (bits.Count > 0 ? string.Join(" · ", bits) + "。" : string.Empty)
            + "BF5 离线连队存档不包含游戏内勋章 / 任务 / 连队经验字段，因此这里只展示真实存在的击杀、精通与配装成绩；"
            + "BF1 的 awards 成绩将在 BF1 档案解析时按同一分区接入。",
            11.5, "TextSecondary", wrap: TextWrapping.Wrap, margin: new Thickness(0, 8, 0, 0)));
        boundary.Child = stack;
        _host.Children.Add(boundary);
    }
}
