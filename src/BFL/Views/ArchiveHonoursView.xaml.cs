using System.Windows;
using System.Windows.Controls;
using BFL.Models;
using BFL.Services;

namespace BFL.Views;

public sealed partial class ArchiveHonoursView : UserControl
{
    public ArchiveHonoursView()
    {
        InitializeComponent();
    }

    public void Bind(Bf5PlayerStats? player, IReadOnlyList<Bf5KitInfo> kits, Bf5ArchiveSnapshot? snapshot)
    {
        Root.Children.Clear();
        ArchiveUi.AddTitle(Root, "功勋成绩", "只汇总离线连队文件中真实存在的成就条目");
        if (player is null)
        {
            ArchiveUi.AddEmpty(Root, "暂无成绩记录", "读取到 BF5 离线连队档案后，将展示狗牌授予、满级精通、兵种覆盖与关键战绩。");
            return;
        }

        var honours = Bf5ArchiveService.BuildHonours(player, kits);
        var card = ArchiveUi.Card(16, 12);
        var stack = new StackPanel();
        stack.Children.Add(ArchiveUi.Text("成绩汇总", 13.5, "TextPrimary", bold: true));
        foreach (var honour in honours)
        {
            var row = new Border
            {
                Padding = new Thickness(0, 10, 0, 10),
                BorderThickness = new Thickness(0, 0, 0, 1),
                Margin = new Thickness(0, 2, 0, 0),
            };
            row.SetResourceReference(Border.BorderBrushProperty, "CardBorder");
            var grid = ArchiveUi.TwoColumn(
                new StackPanel
                {
                    Children =
                    {
                        ArchiveUi.Text(honour.Title, 12.5, "TextPrimary", bold: true),
                        ArchiveUi.Text(honour.Detail, 11.5, "TextSecondary", wrap: TextWrapping.Wrap,
                            margin: new Thickness(0, 3, 0, 0)),
                    },
                },
                ArchiveUi.Badge(honour.Badge));
            row.Child = grid;
            stack.Children.Add(row);
        }
        card.Child = stack;
        Root.Children.Add(card);

        var bits = new List<string>();
        if (!string.IsNullOrWhiteSpace(snapshot?.StatusPlayer)) bits.Add($"最近角色：{snapshot.StatusPlayer}");
        if (!string.IsNullOrWhiteSpace(snapshot?.StatusVersion)) bits.Add($"离线连队工作台 v{snapshot.StatusVersion}");
        if (!string.IsNullOrWhiteSpace(snapshot?.StatusMap)) bits.Add($"当前地图：{snapshot.StatusMap}");
        if (snapshot?.MasteryModifiedAt is { } mt) bits.Add($"精通更新 {mt:MM-dd HH:mm}");
        ArchiveUi.AddEmpty(Root, "数据来源与边界",
            (bits.Count > 0 ? string.Join(" · ", bits) + "。" : string.Empty)
            + "BF5 离线连队存档不包含游戏内勋章 / 任务 / 连队经验字段，因此这里不生成虚构的奖章；"
            + "游戏里有什么数据，这里就展示什么。BF1 的 awards 成绩会在 BF1 档案解析时按同一分区接入。");
    }
}
