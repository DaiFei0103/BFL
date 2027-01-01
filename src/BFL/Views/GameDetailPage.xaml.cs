using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using BFL.Models;
using BFL.Services;

namespace BFL.Views;

/// <summary>版本选择：按游戏系列展示本体目录、离线底座与（仅 BF5）Mod 管理器，紧凑行内完成检测与导入。</summary>
public partial class GameDetailPage : UserControl
{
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

        string familyName = _family switch
        {
            GameFamily.BF1 => "战地 1",
            GameFamily.BF5 => "战地 5",
            _ => "战地 2042",
        };
        var header = new TextBlock { Text = $"版本选择 · {familyName}", Style = (Style)FindResource("PageTitle"), Margin = new Thickness(0, 0, 0, 14) };
        Cards.Children.Add(header);

        if (_family == GameFamily.BF2042)
        {
            Cards.Children.Add(new Bf2042PatchView(_profile, _onProfileChanged));
            return;
        }

        var report = VersionScanner.Detect(_profile);
        if (report.Game.State != CheckState.Ready || report.Base.State != CheckState.Ready)
        {
            var warn = new TextBlock
            {
                Text = SummaryMessage(report),
                FontSize = 12.5,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 12),
            };
            warn.SetResourceReference(ForegroundProperty, "Warn");
            Cards.Children.Add(warn);
        }

        var card = new Border { Style = (Style)FindResource("Card"), Padding = new Thickness(18, 6, 18, 6) };
        var list = new StackPanel();
        card.Child = list;
        Cards.Children.Add(card);

        _gameCard = AddStatusRow(list, "游戏本体", report.Game,
            _profile.GamePathManual ? "手动指定" : "自动检测", ["自动查找", "浏览…"],
            BrowseGame_Click, isFirst: true);
        Wire(_gameCard, "自动查找", AutoFindGame_Click);
        Wire(_gameCard, "浏览…", BrowseGame_Click);

        _baseCard = AddStatusRow(list, "离线底座", report.Base,
            _profile.BasePathManual ? "手动导入" : "自动检测",
            report.Base.State == CheckState.Missing ? ["导入本地底座"] : ["重新检测", "更改目录"],
            ImportBase_Click, isFirst: false);
        Wire(_baseCard, "导入本地底座", ImportBase_Click);
        Wire(_baseCard, "重新检测", RescanBase_Click);
        Wire(_baseCard, "更改目录", ImportBase_Click);

        // BF1 自有模组由 BFL 内嵌构建器构建，不依赖 Frosty；只在 BF5 显示寒霜管理器
        if (_family != GameFamily.BF1)
        {
            _frostyCard = AddStatusRow(list, "Mod 管理器（Frosty）", report.Frosty,
                _profile.FrostyPathManual ? "手动指定" : "自动检测",
                report.Frosty.State == CheckState.Missing ? ["导入本地程序"] : ["重新检测", "更改路径"],
                ImportFrosty_Click, isFirst: false);
            Wire(_frostyCard, "导入本地程序", ImportFrosty_Click);
            Wire(_frostyCard, "重新检测", RescanFrosty_Click);
            Wire(_frostyCard, "更改路径", ImportFrosty_Click);
        }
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
            : $"自动找到 {candidates.Count} 个候选，当前选第一项；可切换：");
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
            ShowNotice(_baseCard, $"自动找到 {candidates.Count} 个底座候选，可切换：");
            ShowCandidates(_baseCard, candidates, path =>
            {
                _profile.BaseDirectory = path;
                _profile.BasePathManual = false;
                Commit();
            });
        }
        else
        {
            ShowNotice(_baseCard, "已重新检测离线底座；若仍未找到，可导入本地底座。");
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
            ShowNotice(_frostyCard, $"自动找到 {candidates.Count} 个寒霜管理器候选，可切换：");
            ShowCandidates(_frostyCard, candidates, path =>
            {
                _profile.FrostyPath = path;
                _profile.FrostyPathManual = false;
                Commit();
            });
        }
        else
        {
            ShowNotice(_frostyCard, "已重新检测 Mod 管理器。");
        }
    }

    private static string SummaryMessage(GameCheckReport report)
    {
        if (report.Game.State != CheckState.Ready)
        {
            return "未检测到游戏本体：请先自动查找或手动指定安装目录。";
        }
        if (report.Base.State == CheckState.Missing)
        {
            return "缺少离线底座：可导入本地已安装的底座目录。";
        }
        if (report.Base.State == CheckState.Unrecognized)
        {
            return "底座目录未识别：请确认所选目录是否为对应游戏的离线底座。";
        }
        return "";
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

    private void ShowCandidates(CardView card, IReadOnlyList<string> paths, Action<string> onPicked)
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
                Style = (Style)FindResource("SubtleButton"),
                Margin = new Thickness(0, 0, 8, 6),
                ToolTip = path,
            };
            var picked = path;
            button.Click += (_, _) => onPicked(picked);
            card.Candidates.Children.Add(button);
        }
        card.Candidates.Visibility = Visibility.Visible;
    }

    private static bool IsInsideButton(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is Button) return true;
            source = VisualTreeHelper.GetParent(source);
        }
        return false;
    }

    private CardView AddStatusRow(Panel parent, string title, CheckResult result, string source,
        string[] actions, RoutedEventHandler rowBrowseAction, bool isFirst)
    {
        var wrapper = new Border
        {
            BorderBrush = (Brush)FindResource("CardBorder"),
            BorderThickness = isFirst ? new Thickness(0) : new Thickness(0, 1, 0, 0),
            Padding = new Thickness(0, 14, 0, 14),
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            ToolTip = "点击空白处可直接选择路径",
        };

        var outer = new StackPanel();
        wrapper.Child = outer;
        wrapper.MouseLeftButtonUp += (_, e) =>
        {
            if (IsInsideButton(e.OriginalSource as DependencyObject)) return;
            rowBrowseAction(wrapper, new RoutedEventArgs());
        };

        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        outer.Children.Add(row);

        var info = new StackPanel { Margin = new Thickness(0, 0, 14, 0) };
        row.Children.Add(info);

        var titleRow = new StackPanel { Orientation = Orientation.Horizontal };
        titleRow.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextPrimary"),
        });
        titleRow.Children.Add(new TextBlock
        {
            Text = source,
            FontSize = 11.5,
            Margin = new Thickness(10, 1, 0, 0),
            Foreground = (Brush)FindResource("TextSecondary"),
        });
        info.Children.Add(titleRow);

        // 状态只留异常用醒目色，正常状态用简短灰字「已就绪 / 已识别」，不每行贴绿点绿标
        var stateLine = new TextBlock
        {
            Text = result.State == CheckState.Ready ? "已就绪" : result.Message,
            FontSize = 12,
            Margin = new Thickness(0, 5, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        stateLine.SetResourceReference(ForegroundProperty, result.State == CheckState.Ready ? "TextSecondary" : "Warn");
        info.Children.Add(stateLine);

        if (!string.IsNullOrWhiteSpace(result.Path))
        {
            var pathText = new TextBlock
            {
                Text = result.Path,
                FontSize = 11.5,
                Margin = new Thickness(0, 3, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            pathText.SetResourceReference(ForegroundProperty, "TextSecondary");
            pathText.ToolTip = result.Path;
            info.Children.Add(pathText);
        }

        var buttons = new WrapPanel
        {
            Margin = new Thickness(0, 6, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        foreach (var action in actions)
        {
            buttons.Children.Add(new Button
            {
                Content = action,
                Style = (Style)FindResource("SubtleButton"),
                Padding = new Thickness(10, 5, 10, 5),
                FontSize = 12,
                Margin = new Thickness(8, 0, 0, 0),
            });
        }
        Grid.SetColumn(buttons, 1);
        row.Children.Add(buttons);

        var notice = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 0),
            Visibility = Visibility.Collapsed,
        };
        notice.SetResourceReference(ForegroundProperty, "TextSecondary");
        outer.Children.Add(notice);

        var candidates = new WrapPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 4, 0, 0) };
        outer.Children.Add(candidates);

        parent.Children.Add(wrapper);
        return new CardView(outer, buttons, notice, candidates);
    }

    private static string GameExeName(GameFamily family) => family switch
    {
        GameFamily.BF1 => "bf1.exe",
        GameFamily.BF5 => "bfv.exe",
        GameFamily.BF2042 => "bf2042.exe",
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
