using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using BFL.Models;
using BFL.Services;

namespace BFL.Views;

/// <summary>版本概览：快捷文件夹、启动摘要与启动配置（无需独立「设置」页）。</summary>
public partial class VersionOverviewPage : UserControl
{
    private readonly GameFamily _family;
    private readonly GameProfile _profile;
    private readonly Action<GameProfile> _onSave;
    private readonly Action _openVersionSelect;

    public VersionOverviewPage(GameFamily family, string familyName, GameProfile profile,
        Action<GameProfile> onSave, Action openVersionSelect)
    {
        InitializeComponent();
        _family = family;
        _profile = profile;
        _onSave = onSave;
        _openVersionSelect = openVersionSelect;

        if (family == GameFamily.BF4)
        {
            TitleText.Text = "战地 4 · 展示占位";
            SubtitleText.Text = "该游戏目前仅作展示占位，暂不提供概览与启动配置。";
            ConfigCard.Visibility = Visibility.Collapsed;
            LastLaunchText.Visibility = Visibility.Collapsed;
            return;
        }

        var report = VersionScanner.Detect(profile);
        TitleText.Text = $"{familyName} · 概览";
        SubtitleText.Text = report.Game.State == CheckState.Ready
            ? "游戏本体已就绪，可通过下方快捷方式直达常用目录；安装与底座路径请到「版本选择」调整。"
            : "尚未检测到游戏本体，请先到「版本选择」完成目录检测与导入。";
        LastLaunchText.Text = profile.LastLaunchedAt is { } last
            ? $"上次启动：{last.LocalDateTime:yyyy-MM-dd HH:mm:ss}"
            : "上次启动：暂无记录";

        ArgsBox.Text = profile.LaunchArguments;
        WorkDirBox.Text = profile.WorkingDirectory;
        BaseExeBox.Text = profile.BaseExecutable;
        BaseArgsBox.Text = profile.BaseLaunchArguments;
        LaunchGameWithBotCheck.IsChecked = profile.LaunchGameWithBot;
        SaveBox.Text = profile.SavePath;
        NotesBox.Text = profile.Notes;

        if (family == GameFamily.BF5)
        {
            Bf5RulesCard.Visibility = Visibility.Visible;
            BuildRulesUi();
            LoadRulesUi(profile);

            BaseExeLabel.Text = "DISPATCH 启动程序（BF5 直启会自动使用 DISPATCH 拉起游戏；留空则自动检测）";
            var savedIsDispatch = !string.IsNullOrWhiteSpace(profile.BaseExecutable) &&
                                  File.Exists(profile.BaseExecutable) &&
                                  string.Equals(Path.GetFileName(profile.BaseExecutable), "Dispatch.exe", StringComparison.OrdinalIgnoreCase);
            if (!savedIsDispatch)
            {
                var dispatch = DispatchLocator.ResolveExecutable(profile);
                if (dispatch is not null)
                {
                    BaseExeBox.Text = dispatch;
                    BaseDetectHint.Text = $"已自动检测到 DISPATCH：{dispatch}";
                }
            }
        }
    }

    private void OpenVersionSelect_Click(object sender, RoutedEventArgs e) => _openVersionSelect();

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        _profile.LaunchArguments = ArgsBox.Text.Trim();
        _profile.WorkingDirectory = WorkDirBox.Text.Trim();
        _profile.BaseExecutable = BaseExeBox.Text.Trim();
        _profile.BaseLaunchArguments = BaseArgsBox.Text.Trim();
        _profile.LaunchGameWithBot = LaunchGameWithBotCheck.IsChecked == true;
        _profile.SavePath = SaveBox.Text.Trim();
        _profile.Notes = NotesBox.Text.Trim();
        if (_family == GameFamily.BF5)
        {
            ApplyRulesToProfile();
        }
        _onSave(_profile);
        SaveHint.Text = _family == GameFamily.BF5 ? "已保存（含 BF5 规则）" : "已保存";
    }

    // ---------- BF5 规则页 ----------

    private readonly Dictionary<Bf5RuleDefinition, CheckBox> _ruleToggles = [];
    private readonly Dictionary<Bf5RuleDefinition, (Slider Slider, TextBlock Text)> _ruleScales = [];
    private TextBox? _attackerTicketsBox;

    private void BuildRulesUi()
    {
        RulesPanel.Children.Clear();
        _ruleToggles.Clear();
        _ruleScales.Clear();

        foreach (var group in new[] { Bf5RuleGroup.Misc, Bf5RuleGroup.Scale, Bf5RuleGroup.Weapons, Bf5RuleGroup.Vehicles, Bf5RuleGroup.Kits })
        {
            var rules = Bf5RulesCatalog.ByGroup(group).ToList();
            if (rules.Count == 0)
            {
                continue;
            }
            RulesPanel.Children.Add(new TextBlock
            {
                Text = Bf5RulesCatalog.GroupTitle(group),
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 16, 0, 6),
                Foreground = BrushOf("TextPrimary", "#1D2430"),
            });
            if (group == Bf5RuleGroup.Scale)
            {
                RulesPanel.Children.Add(new TextBlock
                {
                    Text = "倍率 1.00 表示默认；0 = 地图默认（回合时间）。标「下一回合」的项在下一回合完全生效。",
                    FontSize = 11.5,
                    Margin = new Thickness(0, 0, 0, 8),
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = BrushOf("TextSecondary", "#6B7280"),
                });
            }
            foreach (var rule in rules)
            {
                if (rule.Kind == Bf5RuleKind.Toggle)
                {
                    var check = new CheckBox
                    {
                        Content = rule.Label,
                        FontSize = 12.5,
                        Margin = new Thickness(0, 0, 0, 7),
                        Foreground = BrushOf("TextPrimary", "#1D2430"),
                    };
                    _ruleToggles[rule] = check;
                    RulesPanel.Children.Add(check);
                }
                else
                {
                    var row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
                    var label = new TextBlock
                    {
                        Text = rule.NextRound ? $"{rule.Label}（下一回合）" : rule.Label,
                        FontSize = 12.5,
                        VerticalAlignment = VerticalAlignment.Center,
                        Foreground = BrushOf("TextSecondary", "#6B7280"),
                    };
                    var slider = new Slider
                    {
                        Minimum = rule.Min,
                        Maximum = rule.Max,
                        TickFrequency = rule.Step,
                        IsSnapToTickEnabled = true,
                        Value = rule.DefaultScale,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(8, 0, 8, 0),
                    };
                    var valueText = new TextBlock
                    {
                        Text = rule.DefaultScale.ToString("0.00"),
                        FontSize = 12.5,
                        VerticalAlignment = VerticalAlignment.Center,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Foreground = BrushOf("TextPrimary", "#1D2430"),
                    };
                    slider.ValueChanged += (_, _) => valueText.Text = slider.Value.ToString("0.00");
                    Grid.SetColumn(label, 0);
                    Grid.SetColumn(slider, 1);
                    Grid.SetColumn(valueText, 2);
                    row.Children.Add(label);
                    row.Children.Add(slider);
                    row.Children.Add(valueText);
                    RulesPanel.Children.Add(row);
                    _ruleScales[rule] = (slider, valueText);
                }
            }
        }

        RulesPanel.Children.Add(new TextBlock
        {
            Text = "说明：「禁用观战延迟」项经实测当前游戏版本控制台拒绝写入（true/false 均无效），已省略；其余 40 项均实测可写。「禁用队伍平衡」默认开启（与游戏默认一致）。",
            FontSize = 11.5,
            Margin = new Thickness(0, 10, 0, 0),
            TextWrapping = TextWrapping.Wrap,
            Foreground = BrushOf("TextSecondary", "#6B7280"),
        });

        // 突破模式进攻方兵力（实验性）
        RulesPanel.Children.Add(new TextBlock
        {
            Text = "突破模式进攻方兵力（实验性）",
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 16, 0, 6),
            Foreground = BrushOf("TextPrimary", "#1D2430"),
        });
        RulesPanel.Children.Add(new TextBlock
        {
            Text = "实测游戏与 Tonga 暂未开放进攻方兵力的写入接口（只有读取接口），该项先保存设置，待验证可行方案后再接入下发。0 = 游戏默认。",
            FontSize = 11.5,
            Margin = new Thickness(0, 0, 0, 8),
            TextWrapping = TextWrapping.Wrap,
            Foreground = BrushOf("TextSecondary", "#6B7280"),
        });
        var attackerRow = new StackPanel { Orientation = Orientation.Horizontal };
        attackerRow.Children.Add(new TextBlock
        {
            Text = "进攻方兵力",
            FontSize = 12.5,
            Width = 160,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = BrushOf("TextSecondary", "#6B7280"),
        });
        _attackerTicketsBox = new TextBox
        {
            Width = 90,
            Height = 30,
            FontSize = 12.5,
            Padding = new Thickness(6, 4, 6, 4),
            VerticalContentAlignment = VerticalAlignment.Center,
            Text = "0",
            Background = TryFindResource("CardBg") as Brush,
            Foreground = BrushOf("TextPrimary", "#1D2430"),
            BorderBrush = TryFindResource("CardBorder") as Brush,
            BorderThickness = new Thickness(1),
        };
        attackerRow.Children.Add(_attackerTicketsBox);
        attackerRow.Children.Add(new TextBlock
        {
            Text = "  人（0 = 不修改）",
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = BrushOf("TextSecondary", "#6B7280"),
        });
        RulesPanel.Children.Add(attackerRow);
    }

    private void LoadRulesUi(GameProfile profile)
    {
        var rules = profile.Bf5Rules ?? new Bf5RulesState();
        foreach (var (rule, check) in _ruleToggles)
        {
            check.IsChecked = rules.GetToggle(rule);
        }
        foreach (var (rule, control) in _ruleScales)
        {
            var value = Math.Clamp(rules.GetScale(rule), rule.Min, rule.Max);
            control.Slider.Value = value;
            control.Text.Text = value.ToString("0.00");
        }
        if (_attackerTicketsBox is not null)
        {
            _attackerTicketsBox.Text = Math.Max(0, profile.Bf5Server?.AttackerTickets ?? 0).ToString();
        }
    }

    private void ApplyRulesToProfile()
    {
        if (_family != GameFamily.BF5)
        {
            return;
        }
        var rules = _profile.Bf5Rules ??= new Bf5RulesState();
        foreach (var (rule, check) in _ruleToggles)
        {
            rules.SetToggle(rule, check.IsChecked == true);
        }
        foreach (var (rule, control) in _ruleScales)
        {
            rules.SetScale(rule, Math.Round(control.Slider.Value, 2));
        }
        if (_attackerTicketsBox is not null && int.TryParse(_attackerTicketsBox.Text.Trim(), out var attacker))
        {
            _profile.Bf5Server ??= new Bf5ServerConfig();
            _profile.Bf5Server.AttackerTickets = Math.Clamp(attacker, 0, 9999);
        }
    }

    private async void ApplyRules_Click(object sender, RoutedEventArgs e)
    {
        ApplyRulesToProfile();
        _onSave(_profile);
        if (!Bf5Session.IsConnected)
        {
            RulesHint.Text = "规则已保存。当前未连接服务器：点击「启动游戏」自动开局时会一并下发。";
            return;
        }
        ApplyRulesButton.IsEnabled = false;
        try
        {
            var (sent, failed) = await Bf5Session.ApplyRulesAsync(_profile.Bf5Rules,
                text => Dispatcher.BeginInvoke(new Action(() => RulesHint.Text = $"正在下发：{text}")));
            RulesHint.Text = $"已下发 {sent} 项，失败 {failed} 项（票数与回合时间在下一回合完全生效）。";
        }
        catch (Exception ex)
        {
            RulesHint.Text = $"下发失败：{ex.Message}";
        }
        finally
        {
            ApplyRulesButton.IsEnabled = true;
        }
    }

    private Brush BrushOf(string key, string fallbackHex)
    {
        return TryFindResource(key) as Brush ?? new SolidColorBrush(ThemeService.ColorFromHex(fallbackHex));
    }

    private void BrowseWorkDir_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = "选择启动工作目录（仅登记路径）",
            UseDescriptionForTitle = true,
        };
        if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
        {
            WorkDirBox.Text = dialog.SelectedPath;
        }
    }

    private void BrowseBaseExe_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择离线底座启动程序（仅登记路径）",
            Filter = "可执行文件 (*.exe)|*.exe|批处理脚本 (*.bat;*.cmd)|*.bat;*.cmd",
            CheckFileExists = true,
        };
        if (!string.IsNullOrWhiteSpace(BaseExeBox.Text) && File.Exists(BaseExeBox.Text))
        {
            dialog.InitialDirectory = Path.GetDirectoryName(BaseExeBox.Text);
        }
        if (dialog.ShowDialog() == true)
        {
            BaseExeBox.Text = dialog.FileName;
        }
    }

    private void DetectBaseLauncher_Click(object sender, RoutedEventArgs e)
    {
        BaseCandidatesPanel.Children.Clear();
        if (_family == GameFamily.BF5)
        {
            var dispatch = DispatchLocator.ResolveExecutable(_profile);
            if (dispatch is null)
            {
                BaseDetectHint.Text = "未检测到 DISPATCH（默认安装于 %LOCALAPPDATA%\\Programs\\Dispatch\\Dispatch.exe），请点「浏览…」手动指定。";
                return;
            }
            BaseExeBox.Text = dispatch;
            BaseDetectHint.Text = $"已检测到 DISPATCH：{dispatch}";
            return;
        }
        var baseDir = !string.IsNullOrWhiteSpace(_profile.BaseDirectory) && Directory.Exists(_profile.BaseDirectory)
            ? _profile.BaseDirectory
            : VersionScanner.Detect(_profile).Base.Path;

        if (string.IsNullOrWhiteSpace(baseDir) || !Directory.Exists(baseDir))
        {
            BaseDetectHint.Text = "尚未检测到离线底座目录，请先到「版本选择」导入本地底座（仅登记路径）。";
            return;
        }

        var gameDir = Path.GetDirectoryName(_profile.GameExecutable);
        var candidates = VersionScanner.ScanBaseLaunchersForFamily(_profile.Family, baseDir, gameDir);
        if (candidates.Count == 0)
        {
            BaseDetectHint.Text = "已识别底座目录及其一层子目录内未发现 exe / bat / cmd 启动程序，请点「浏览…」手动指定。";
            return;
        }
        if (candidates.Count == 1)
        {
            BaseExeBox.Text = candidates[0];
            BaseDetectHint.Text = $"已自动填入唯一候选：{Path.GetFileName(candidates[0])}";
            return;
        }

        BaseDetectHint.Text = $"发现 {candidates.Count} 个候选启动程序，点选以填入（最多显示 12 个；exe 优先于 bat/cmd）：";
        var buttonStyle = Application.Current?.TryFindResource("SubtleButton") as Style;
        var shown = candidates.Take(12).ToList();
        var duplicateNames = shown
            .GroupBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var candidate in shown)
        {
            var path = candidate;
            var fileName = Path.GetFileName(path);
            var folder = Path.GetFileName(Path.GetDirectoryName(path) ?? string.Empty);
            var button = new Button
            {
                Content = duplicateNames.Contains(fileName) ? $"{fileName}（{folder}）" : fileName,
                Style = buttonStyle,
                Margin = new Thickness(0, 0, 6, 6),
                ToolTip = path,
            };
            button.Click += (_, _) =>
            {
                BaseExeBox.Text = path;
                BaseDetectHint.Text = $"已选择：{path}";
            };
            BaseCandidatesPanel.Children.Add(button);
        }
    }

    private void BrowseSave_Click(object sender, RoutedEventArgs e)
    {
        var start = !string.IsNullOrWhiteSpace(SaveBox.Text) ? SaveBox.Text : string.Empty;
        if (_family == GameFamily.BF1)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "选择 BF1 存档文件",
                Filter = "存档文件|bf1stats_v2.bin;*.bin;所有文件 (*.*)|*.*",
                CheckFileExists = true,
            };
            if (!string.IsNullOrWhiteSpace(start) && File.Exists(start))
            {
                dialog.InitialDirectory = Path.GetDirectoryName(start);
            }
            if (dialog.ShowDialog() == true)
            {
                SaveBox.Text = dialog.FileName;
            }
            return;
        }

        var folder = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = "选择存档目录（仅登记路径）",
            UseDescriptionForTitle = true,
        };
        if (!string.IsNullOrWhiteSpace(start) && Directory.Exists(start))
        {
            folder.InitialDirectory = start;
        }
        if (folder.ShowDialog() == System.Windows.Forms.DialogResult.OK)
        {
            SaveBox.Text = folder.SelectedPath;
        }
    }

    private void OpenGameDir_Click(object sender, RoutedEventArgs e) =>
        OpenDir(Path.GetDirectoryName(_profile.GameExecutable));

    private void OpenBaseDir_Click(object sender, RoutedEventArgs e) => OpenDir(_profile.BaseDirectory);

    private void OpenSaveDir_Click(object sender, RoutedEventArgs e)
    {
        var save = _profile.SavePath;
        if (string.IsNullOrWhiteSpace(save))
        {
            var detected = VersionScanner.ProbeSaveData(_profile.Family, null,
                Path.GetDirectoryName(_profile.GameExecutable));
            save = detected.Path;
        }
        OpenDir(File.Exists(save) ? Path.GetDirectoryName(save) : save);
    }

    private void OpenModDir_Click(object sender, RoutedEventArgs e) =>
        OpenDir(ModPaths.DefaultModDirectory(_profile));

    private static void OpenDir(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch
        {
            // 无资源管理器或路径被占用时忽略
        }
    }
}
