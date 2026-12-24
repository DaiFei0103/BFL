using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using BFL.Models;
using BFL.Services;

namespace BFL.Views;

/// <summary>按游戏系列展示本体目录、离线底座、寒霜管理器与就绪摘要。</summary>
public partial class GameDetailPage : UserControl
{
    private static readonly SolidColorBrush MutedDot = ThemeService.BrushFor("#9AA4B5");

    public GameDetailPage(GameFamily family, GameProfile profile)
    {
        InitializeComponent();
        if (family == GameFamily.BF4)
        {
            AddPlaceholderCard();
            return;
        }
        var report = VersionScanner.Detect(profile);
        AddStatusCard(
            "游戏本体安装目录",
            report.Game,
            profile.GamePathManual ? "手动指定" : "自动检测",
            ["自动查找", "浏览…"]);
        AddStatusCard(
            "离线底座",
            report.Base,
            profile.BasePathManual ? "手动导入" : "自动检测",
            report.Base.State == CheckState.Missing ? ["导入本地底座", "下载"] : ["重新检测", "更改目录"],
            downloadDisabled: true);
        AddStatusCard(
            "寒霜 Mod 管理器",
            report.Frosty,
            profile.FrostyPathManual ? "手动指定" : "自动检测",
            report.Frosty.State == CheckState.Missing ? ["导入本地程序", "下载"] : ["重新检测", "更改路径"],
            downloadDisabled: true);
        AddSummaryCard(report, profile);
    }

    private void AddPlaceholderCard()
    {
        AddCard("战地 4 · 展示占位", null, null, null, []);
        var tip = new TextBlock
        {
            Text = "该游戏目前仅作展示占位，暂不执行目录扫描与配置。",
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 10, 0, 0),
        };
        tip.SetResourceReference(ForegroundProperty, "TextSecondary");
        ((StackPanel)((Border)Cards.Children[^1]).Child).Children.Add(tip);
    }

    private void AddStatusCard(string title, CheckResult result, string source, string[] actions,
        bool downloadDisabled = false)
    {
        var (stack, buttons) = AddCard(title, result.State, result.Message, result.Path, actions, downloadDisabled);
        var sourceText = new TextBlock
        {
            Text = $"来源：{source}",
            FontSize = 11.5,
            Margin = new Thickness(0, 8, 0, 0),
        };
        sourceText.SetResourceReference(ForegroundProperty, "TextSecondary");
        stack.Children.Insert(stack.Children.Count - 1, sourceText);
    }

    private void AddSummaryCard(GameCheckReport report, GameProfile profile)
    {
        var (stack, _) = AddCard("就绪摘要与启动配置", null, SummaryMessage(report), null, []);
        var saveLine = new TextBlock
        {
            Text = report.SaveData.State == CheckState.Ready
                ? $"存档位置：{report.SaveData.Path}"
                : "存档位置：未检测到",
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 10, 0, 0),
        };
        saveLine.SetResourceReference(ForegroundProperty, "TextSecondary");
        stack.Children.Add(saveLine);

        var argsLine = new TextBlock
        {
            Text = $"启动参数：{(string.IsNullOrWhiteSpace(profile.LaunchArguments) ? "（默认）" : profile.LaunchArguments)}",
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 5, 0, 0),
        };
        argsLine.SetResourceReference(ForegroundProperty, "TextSecondary");
        stack.Children.Add(argsLine);
    }

    private static string SummaryMessage(GameCheckReport report)
    {
        if (report.Game.State != CheckState.Ready)
        {
            return "未检测到游戏本体：请先自动查找或手动指定安装目录。";
        }
        if (report.Base.State == CheckState.Missing)
        {
            return "游戏本体已就绪，缺少离线底座：可导入本地已安装的底座，或等待下载模块开放。";
        }
        if (report.Base.State == CheckState.Unrecognized)
        {
            return "底座目录未识别：请确认所选目录是否为对应游戏的离线底座。";
        }
        return "核心组件已就绪，可继续配置启动参数。";
    }

    private (StackPanel Stack, WrapPanel Buttons) AddCard(
        string title, CheckState? state, string? status, string? path,
        string[] actions, bool downloadDisabled = false)
    {
        var card = new Border { Style = (Style)FindResource("Card"), Margin = new Thickness(0, 0, 0, 14) };
        var stack = new StackPanel();
        var titleText = new TextBlock
        {
            Text = title,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
        };
        titleText.SetResourceReference(ForegroundProperty, "TextPrimary");
        stack.Children.Add(titleText);

        if (state is not null)
        {
            var statusRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
            var dot = new Ellipse { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center };
            if (state == CheckState.Ready)
            {
                dot.SetResourceReference(Shape.FillProperty, "Success");
            }
            else if (state == CheckState.Unrecognized)
            {
                dot.SetResourceReference(Shape.FillProperty, "Warn");
            }
            else
            {
                dot.Fill = MutedDot;
            }
            statusRow.Children.Add(dot);
            var statusText = new TextBlock
            {
                Text = status ?? string.Empty,
                FontSize = 12.5,
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            statusText.SetResourceReference(ForegroundProperty, "TextPrimary");
            statusRow.Children.Add(statusText);
            stack.Children.Add(statusRow);
        }

        if (!string.IsNullOrWhiteSpace(path))
        {
            var pathText = new TextBlock
            {
                Text = path,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 8, 0, 0),
            };
            pathText.SetResourceReference(ForegroundProperty, "TextSecondary");
            stack.Children.Add(pathText);
        }

        var buttons = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        foreach (var action in actions)
        {
            var isDownload = action == "下载";
            var button = new Button
            {
                Content = action,
                Style = (Style)FindResource("SubtleButton"),
                Margin = new Thickness(0, 0, 8, 6),
                IsEnabled = !isDownload || !downloadDisabled,
                ToolTip = isDownload && downloadDisabled ? "下载模块暂未开放，请先使用导入" : "第 4 步接入交互",
            };
            buttons.Children.Add(button);
        }
        if (buttons.Children.Count > 0)
        {
            stack.Children.Add(buttons);
        }

        card.Child = stack;
        Cards.Children.Add(card);
        return (stack, buttons);
    }
}
