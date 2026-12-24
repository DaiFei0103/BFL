using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using BFL.Models;
using BFL.Services;

namespace BFL.Views;

/// <summary>按游戏系列展示本体目录、离线底座、寒霜管理器与就绪摘要，并提供检测与本地导入交互。</summary>
public partial class GameDetailPage : UserControl
{
    private static readonly SolidColorBrush MutedDot = ThemeService.BrushFor("#9AA4B5");

    private readonly GameFamily _family;
    private readonly GameProfile _profile;
    private readonly Action<GameProfile> _onProfileChanged;
    private CardView? _gameCard;
    private CardView? _baseCard;
    private CardView? _frostyCard;

    public GameDetailPage(GameFamily family, GameProfile profile, Action<GameProfile> onProfileChanged)
    {
        InitializeComponent();
        _family = family;
        _profile = profile;
        _onProfileChanged = onProfileChanged;
        Refresh();
    }

    private void Refresh()
    {
        Cards.Children.Clear();
        _gameCard = null;
        _baseCard = null;
        _frostyCard = null;

        if (_family == GameFamily.BF4)
        {
            AddPlaceholderCard();
            return;
        }

        var report = VersionScanner.Detect(_profile);
        _gameCard = AddStatusCard(
            "游戏本体安装目录",
            report.Game,
            _profile.GamePathManual ? "手动指定" : "自动检测",
            ["自动查找", "浏览…"]);
        Wire(_gameCard, "自动查找", AutoFindGame_Click);
        Wire(_gameCard, "浏览…", BrowseGame_Click);

        _baseCard = AddStatusCard(
            "离线底座",
            report.Base,
            _profile.BasePathManual ? "手动导入" : "自动检测",
            report.Base.State == CheckState.Missing ? ["导入本地底座", "下载"] : ["重新检测", "更改目录"],
            downloadDisabled: true);
        Wire(_baseCard, "导入本地底座", ImportBase_Click);
        Wire(_baseCard, "重新检测", RescanBase_Click);
        Wire(_baseCard, "更改目录", ImportBase_Click);

        _frostyCard = AddStatusCard(
            "寒霜 Mod 管理器",
            report.Frosty,
            _profile.FrostyPathManual ? "手动指定" : "自动检测",
            report.Frosty.State == CheckState.Missing ? ["导入本地程序", "下载"] : ["重新检测", "更改路径"],
            downloadDisabled: true);
        Wire(_frostyCard, "导入本地程序", ImportFrosty_Click);
        Wire(_frostyCard, "重新检测", RescanFrosty_Click);
        Wire(_frostyCard, "更改路径", ImportFrosty_Click);

        AddSummaryCard(report);
    }

    private void Commit()
    {
        _onProfileChanged(_profile);
        Refresh();
    }

    private void AutoFindGame_Click(object? sender, RoutedEventArgs e)
    {
        var candidates = VersionScanner.ScanGameCandidates(_family);
        if (_gameCard is null)
        {
            return;
        }
        if (candidates.Count == 0)
        {
            ShowNotice(_gameCard, "未自动找到游戏本体，请点「浏览…」手动指定安装目录。");
            return;
        }
        _profile.GameExecutable = candidates[0];
        _profile.GamePathManual = false;
        Commit();
        ShowNotice(_gameCard, candidates.Count == 1
            ? "已自动选中游戏目录。"
            : $"自动找到 {candidates.Count} 个候选，当前选第一项；可点下方切换：");
        if (candidates.Count > 1)
        {
            ShowCandidates(_gameCard!, candidates, path =>
            {
                _profile.GameExecutable = path;
                _profile.GamePathManual = false;
                Commit();
                ShowNotice(_gameCard!, "已切换到所选候选目录。");
            });
        }
    }

    private void BrowseGame_Click(object? sender, RoutedEventArgs e)
    {
        var exe = GameExeName(_family);
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择游戏主程序",
            Filter = $"游戏主程序 ({exe})|{exe};可执行文件 (*.exe)|*.exe",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog() != true || _gameCard is null)
        {
            return;
        }
        _profile.GameExecutable = dialog.FileName;
        _profile.GamePathManual = true;
        Commit();
        var check = VersionScanner.ValidateExecutable(dialog.FileName, "游戏本体");
        ShowNotice(_gameCard, check.State == CheckState.Ready
            ? "已手动指定游戏目录。"
            : $"已记录该路径，但{check.Message}。");
    }

    private void ImportBase_Click(object? sender, RoutedEventArgs e)
    {
        var dialog = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = "选择本地已安装的离线底座目录（仅登记路径，不复制文件）",
            UseDescriptionForTitle = true,
        };
        var start = !string.IsNullOrWhiteSpace(_profile.GameExecutable)
            ? Path.GetDirectoryName(_profile.GameExecutable)
            : null;
        if (!string.IsNullOrWhiteSpace(start) && Directory.Exists(start))
        {
            dialog.InitialDirectory = start;
        }
        if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK || _baseCard is null)
        {
            return;
        }
        _profile.BaseDirectory = dialog.SelectedPath;
        _profile.BasePathManual = true;
        Commit();
        var check = VersionScanner.ValidateBase(dialog.SelectedPath, _family);
        ShowNotice(_baseCard, check.State == CheckState.Ready
            ? "已导入本地底座（仅登记路径，不修改任何文件）。"
            : $"已记录该路径，但{check.Message}。");
    }

    private void RescanBase_Click(object? sender, RoutedEventArgs e)
    {
        if (_baseCard is null)
        {
            return;
        }
        if (_profile.BasePathManual)
        {
            Commit();
            ShowNotice(_baseCard, "当前为手动导入路径，重新检测不会覆盖；如需更换请点「更改目录」。");
            return;
        }
        _profile.BaseDirectory = string.Empty;
        Commit();
        var candidates = VersionScanner.ScanBaseCandidates(_family,
            Path.GetDirectoryName(_profile.GameExecutable));
        if (candidates.Count > 1)
        {
            ShowNotice(_baseCard, $"自动找到 {candidates.Count} 个底座候选，可点下方切换：");
            ShowCandidates(_baseCard, candidates, path =>
            {
                _profile.BaseDirectory = path;
                _profile.BasePathManual = false;
                Commit();
            });
        }
        else
        {
            ShowNotice(_baseCard, "已重新检测离线底座；若仍未找到，可导入本地底座或等待下载模块开放。");
        }
    }

    private void ImportFrosty_Click(object? sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择寒霜 Mod 管理器主程序（仅登记路径，不复制文件）",
            Filter = "寒霜 Mod 管理器|FrostyModManager.exe;FrostyEditor.exe;可执行文件 (*.exe)|*.exe",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog() != true || _frostyCard is null)
        {
            return;
        }
        _profile.FrostyPath = dialog.FileName;
        _profile.FrostyPathManual = true;
        Commit();
        var check = VersionScanner.ValidateFrosty(dialog.FileName);
        ShowNotice(_frostyCard, check.State == CheckState.Ready
            ? "已登记寒霜 Mod 管理器路径。"
            : $"已记录该路径，但{check.Message}。");
    }

    private void RescanFrosty_Click(object? sender, RoutedEventArgs e)
    {
        if (_frostyCard is null)
        {
            return;
        }
        if (_profile.FrostyPathManual)
        {
            Commit();
            ShowNotice(_frostyCard, "当前为手动指定路径，重新检测不会覆盖；如需更换请点「更改路径」。");
            return;
        }
        _profile.FrostyPath = string.Empty;
        Commit();
        var candidates = VersionScanner.ScanFrostyCandidates(
            Path.GetDirectoryName(_profile.GameExecutable));
        if (candidates.Count > 1)
        {
            ShowNotice(_frostyCard, $"自动找到 {candidates.Count} 个寒霜管理器候选，可点下方切换：");
            ShowCandidates(_frostyCard, candidates, path =>
            {
                _profile.FrostyPath = path;
                _profile.FrostyPathManual = false;
                Commit();
            });
        }
        else
        {
            ShowNotice(_frostyCard, "已重新检测寒霜 Mod 管理器。");
        }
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

    private CardView AddStatusCard(string title, CheckResult result, string source, string[] actions,
        bool downloadDisabled = false)
    {
        var (stack, buttons, notice, candidates) = AddCard(title, result.State, result.Message, result.Path,
            actions, downloadDisabled);
        var sourceText = new TextBlock
        {
            Text = $"来源：{source}",
            FontSize = 11.5,
            Margin = new Thickness(0, 8, 0, 0),
        };
        sourceText.SetResourceReference(ForegroundProperty, "TextSecondary");
        stack.Children.Insert(stack.Children.Count - 3, sourceText);
        return new CardView(stack, buttons, notice, candidates);
    }

    private void AddSummaryCard(GameCheckReport report)
    {
        var (stack, _, _, _) = AddCard("就绪摘要与启动配置", null, SummaryMessage(report), null, []);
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
            Text = $"启动参数：{(string.IsNullOrWhiteSpace(_profile.LaunchArguments) ? "（默认）" : _profile.LaunchArguments)}",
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

    private static void Wire(CardView card, string label, RoutedEventHandler handler)
    {
        foreach (var button in card.Buttons.Children.OfType<Button>())
        {
            if (button.Content as string == label)
            {
                button.Click += handler;
                return;
            }
        }
    }

    private static void ShowNotice(CardView card, string text)
    {
        card.Notice.Text = text;
        card.Notice.Visibility = Visibility.Visible;
    }

    private static void ShowCandidates(CardView card, IReadOnlyList<string> paths, Action<string> onPicked)
    {
        card.Candidates.Children.Clear();
        foreach (var path in paths.Take(6))
        {
            var button = new Button
            {
                Content = new TextBlock
                {
                    Text = path,
                    MaxWidth = 460,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                },
                Style = (Style)card.Candidates.FindResource("SubtleButton"),
                Margin = new Thickness(0, 0, 8, 6),
                ToolTip = path,
            };
            var picked = path;
            button.Click += (_, _) => onPicked(picked);
            card.Candidates.Children.Add(button);
        }
        card.Candidates.Visibility = Visibility.Visible;
    }

    private (StackPanel Stack, WrapPanel Buttons, TextBlock Notice, WrapPanel Candidates) AddCard(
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
            var dot = new System.Windows.Shapes.Ellipse
            {
                Width = 8,
                Height = 8,
                VerticalAlignment = VerticalAlignment.Center,
            };
            if (state == CheckState.Ready)
            {
                dot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Success");
            }
            else if (state == CheckState.Unrecognized)
            {
                dot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Warn");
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

        var notice = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 0),
            Visibility = Visibility.Collapsed,
        };
        notice.SetResourceReference(ForegroundProperty, "TextSecondary");
        stack.Children.Add(notice);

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
                ToolTip = isDownload && downloadDisabled ? "下载模块暂未开放，请先使用导入" : null,
            };
            buttons.Children.Add(button);
        }
        if (buttons.Children.Count > 0)
        {
            stack.Children.Add(buttons);
        }

        var candidates = new WrapPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 2, 0, 0) };
        stack.Children.Add(candidates);

        card.Child = stack;
        Cards.Children.Add(card);
        return (stack, buttons, notice, candidates);
    }

    private static string GameExeName(GameFamily family) => family switch
    {
        GameFamily.BF1 => "bf1.exe",
        GameFamily.BF5 => "bfv.exe",
        _ => "*.exe",
    };

    private sealed class CardView(
        StackPanel stack, WrapPanel buttons, TextBlock notice, WrapPanel candidates)
    {
        public StackPanel Stack { get; } = stack;
        public WrapPanel Buttons { get; } = buttons;
        public TextBlock Notice { get; } = notice;
        public WrapPanel Candidates { get; } = candidates;
    }
}
