using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using BFL.Models;
using BFL.Services;
using BFL.Services.Bf1Ai;

namespace BFL.Views;

/// <summary>
/// 战地 1「版本设置 → 功能调节」：针对 Alpha v0.5.1 原生单人实际生效的参数调节。
/// 字段表来自内嵌 schema，并过滤掉 v0.5.1 已移除的不可用项；写入 BF1BOT_Alpha_Solo\config.txt 与 MapList.txt。
/// </summary>
public partial class Bf1AiPage : UserControl
{
    private static readonly Brush InvalidBrush = new SolidColorBrush(Color.FromRgb(0xD9, 0x53, 0x4F));

    private readonly GameProfile _profile;
    private string _gameDir;
    private Bf1AiCompatInfo _compat;
    private JsonObject _config;
    private readonly Bf1AiNameSettings _names;
    private bool _namesUiLoading;
    private string? _presetId;
    private string? _builtUpstream;
    private List<Bf1AiPreset> _presets = [];
    private readonly List<Bf1AiGroup> _groups = Bf1AiSchema.BuildNativeGroups();
    private readonly List<Action> _refreshers = [];
    private readonly List<Action> _badgeUpdaters = [];
    private readonly DispatcherTimer _saveTimer;
    private bool _loading;
    private bool _suppressPresetEvent;

    public Bf1AiPage(GameProfile profile)
    {
        InitializeComponent();
        _profile = profile;
        _gameDir = ResolveGameDir(profile);
        _config = Bf1AiService.LoadStateConfig(out _presetId);
        _names = Bf1AiNames.Load();
        _compat = Bf1AiCompat.Inspect(_gameDir);
        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        _saveTimer.Tick += (_, _) =>
        {
            _saveTimer.Stop();
            PersistState();
        };

        BuildPresetCombo();
        BuildGroupUi();
        RenderStatus();
        RefreshPresetSelection();
        UpdateNamesUi();
    }

    private static string ResolveGameDir(GameProfile profile)
    {
        try
        {
            // 1) 档案里手选/保存过的主程序所在目录。
            if (!string.IsNullOrWhiteSpace(profile.GameExecutable))
            {
                var dir = Path.GetDirectoryName(profile.GameExecutable);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) return dir;
            }
            // 2) 自动探测：report.Game.Path 是可执行文件（如 …\bf1.exe），必须取它的目录。
            var report = VersionScanner.Detect(profile);
            if (report.Game.State == CheckState.Ready)
            {
                var dir = Path.GetDirectoryName(report.Game.Path);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) return dir;
            }
        }
        catch
        {
            // 忽略检测异常，返回空目录由兼容性检测给出提示。
        }
        return "";
    }

    // ---------------------------------------------------------------- 状态卡

    private void RenderStatus()
    {
        StatusPanel.Children.Clear();
        var ready = _compat.IsAlphaNative && _compat.SoloReady;
        var tooltipLines = new List<string>();
        if (!string.IsNullOrEmpty(_compat.Host)) tooltipLines.Add($"宿主：{_compat.Host}");
        if (_compat.GameDir.Length > 0)
        {
            tooltipLines.Add("游戏目录：" + _compat.GameDir + (_compat.GameBuild.Length > 0 ? $"（版本 {_compat.GameBuild}）" : ""));
        }
        if (!string.IsNullOrEmpty(_compat.Reason))
        {
            tooltipLines.Add("兼容性检查：" + _compat.State + " — " + _compat.Reason);
        }
        if (_compat.SoloReady)
        {
            tooltipLines.Add("单人配置：" + _compat.SoloConfigPath);
        }
        else if (_compat.SoloReason.Length > 0)
        {
            tooltipLines.Add("单人目录：" + _compat.SoloReason);
        }

        CompatDetail.Text = ready
            ? $"{_compat.UpstreamDisplay} · 环境已就绪（详细诊断见悬停提示）"
            : $"{_compat.UpstreamDisplay} · 环境未就绪：" + (_compat.SoloReason.Length > 0 ? _compat.SoloReason : _compat.Reason);
        CompatDetail.ToolTip = string.Join("\n", tooltipLines);
        CompatDetail.SetResourceReference(TextBlock.ForegroundProperty, ready ? "TextSecondary" : "Warn");
    }

    private void Refresh_Click(object sender, RoutedEventArgs e)
    {
        var before = _compat.Upstream;
        _gameDir = ResolveGameDir(_profile);
        _compat = Bf1AiCompat.Inspect(_gameDir);
        if (!string.Equals(before, _compat.Upstream, StringComparison.OrdinalIgnoreCase))
        {
            BuildGroupUi();
        }
        else
        {
            RefreshAllControls();
        }
        RenderStatus();
        SetHint("已重新扫描游戏目录。", ok: null);
    }

    // ---------------------------------------------------------------- 人机呼号名单（原版 / 随机英文名 / 自己导入）

    private void UpdateNamesUi()
    {
        _namesUiLoading = true;
        try
        {
            var mode = Bf1AiNames.NormalizeMode(_names.Mode);
            NamesOriginalRadio.IsChecked = mode == Bf1AiNames.ModeOriginal;
            NamesRandomRadio.IsChecked = mode == Bf1AiNames.ModeRandom;
            NamesCustomRadio.IsChecked = mode == Bf1AiNames.ModeCustom;
            NamesRandomPanel.Visibility = mode == Bf1AiNames.ModeRandom ? Visibility.Visible : Visibility.Collapsed;
            NamesCustomPanel.Visibility = mode == Bf1AiNames.ModeCustom ? Visibility.Visible : Visibility.Collapsed;

            var randomPool = Bf1AiNames.RandomPool;
            NamesRandomInfo.Text = randomPool.Count == 0
                ? "内置英文名池为空（资源缺失）。"
                : $"内置 {randomPool.Count} 个英文呼号（预先生成，每次开局随机抽取其中一部分）。";
            NamesRandomPreview.Text = randomPool.Count == 0
                ? ""
                : "示例：" + string.Join("、", randomPool.Take(6)) + " …";

            var custom = _names.Custom;
            NamesCustomInfo.Text = custom.Count == 0
                ? "尚未导入名单（点击左侧按钮导入 TXT，最多 500 个）。"
                : $"已导入 {custom.Count} 个" + (string.IsNullOrEmpty(_names.CustomSource) ? "" : $"（{_names.CustomSource}）");
            NamesCustomPreview.Text = custom.Count == 0
                ? ""
                : "示例：" + string.Join("、", custom.Take(8)) + " …";

            IReadOnlyList<string> pool = mode switch
            {
                Bf1AiNames.ModeRandom => randomPool,
                Bf1AiNames.ModeCustom => custom,
                _ => [],
            };
            var bots = EffectiveBotsForHint();
            string hint;
            if (mode == Bf1AiNames.ModeOriginal)
            {
                hint = "使用游戏默认人机名称。";
            }
            else if (pool.Count == 0)
            {
                hint = mode == Bf1AiNames.ModeRandom ? "内置英文名池为空。" : "自定义名单为空：请先点「导入名单 TXT…」。";
            }
            else
            {
                var take = Bf1AiNames.TakeCount(bots, pool.Count);
                hint = $"开局按人机数 {bots} 从 {pool.Count} 个呼号中抽取 {take} 个。";
            }
            NamesHint.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
            NamesHint.Text = hint;
        }
        finally
        {
            _namesUiLoading = false;
        }
    }

    private int EffectiveBotsForHint()
    {
        if (_config["mod_config"] is JsonObject mod && Bf1AiData.TryNumber(mod["bots"], out var value) && value > 0)
        {
            return (int)Math.Round(value);
        }
        try
        {
            if (_compat.SoloReady && File.Exists(_compat.SoloConfigPath))
            {
                var doc = Bf1AiGameConfig.Decode(File.ReadAllBytes(_compat.SoloConfigPath));
                var parsed = Bf1AiGameConfig.ParseModConfig(doc.Text);
                if (Bf1AiData.TryNumber(parsed["bots"], out var existing) && existing > 0)
                {
                    return (int)Math.Round(existing);
                }
            }
        }
        catch
        {
            // 读取当前 config.txt 失败时退回默认人机数量。
        }
        return 63;
    }

    private void NamesMode_Checked(object sender, RoutedEventArgs e)
    {
        if (_namesUiLoading || _loading) return;
        var mode = ReferenceEquals(sender, NamesRandomRadio) ? Bf1AiNames.ModeRandom
            : ReferenceEquals(sender, NamesCustomRadio) ? Bf1AiNames.ModeCustom
            : Bf1AiNames.ModeOriginal;
        _names.Mode = mode;
        if (_config["mod_config"] is JsonObject mod)
        {
            mod["RandomBotNames"] = mode != Bf1AiNames.ModeOriginal;
        }
        Bf1AiNames.Save(_names);
        UpdateNamesUi();
        ScheduleSave();
    }

    private void ImportNames_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "导入人机呼号名单（每行一个，最多 500 个）",
            Filter = "文本文件 (*.txt)|*.txt|所有文件 (*.*)|*.*",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            var raw = File.ReadAllBytes(dialog.FileName);
            var text = Bf1AiService.DecodeNames(raw);
            if (!Bf1AiGameConfig.TryNormalizeNames(text, out var all, out var error,
                    Bf1AiNames.PoolLimit, truncate: false) && !error.Contains("最多保留"))
            {
                SetHint("导入失败：" + error, false);
                return;
            }
            if (all.Count == 0)
            {
                SetHint("导入失败：文件里没有可用的呼号。", false);
                return;
            }
            var truncated = all.Count > Bf1AiNames.PoolLimit;
            var names = truncated ? all.Take(Bf1AiNames.PoolLimit).ToList() : all;
            _names.Custom = names;
            _names.CustomSource = Path.GetFileName(dialog.FileName);
            _names.Mode = Bf1AiNames.ModeCustom;
            _names.LastMode = "";
            _names.LastPick = [];
            _names.LastCount = 0;
            Bf1AiNames.Save(_names);
            if (_config["mod_config"] is JsonObject mod)
            {
                mod["RandomBotNames"] = true;
            }
            UpdateNamesUi();
            ScheduleSave();
            SetHint($"已导入 {names.Count} 个呼号（{_names.CustomSource}）"
                    + (truncated ? "；超过 500 个，只保留前 500 个" : "") + "，应用后生效。", true);
        }
        catch (Exception ex)
        {
            SetHint("导入失败：" + ex.Message, false);
        }
    }

    private void OpenSolo_Click(object sender, RoutedEventArgs e) => OpenDirectory(_compat.SoloDir, "单人目录不存在。");

    private void OpenGame_Click(object sender, RoutedEventArgs e) => OpenDirectory(_compat.GameDir, "游戏目录不存在。");

    private void OpenDirectory(string path, string missingMessage)
    {
        if (string.IsNullOrEmpty(path) || !Directory.Exists(path))
        {
            SetHint(missingMessage, ok: false);
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            SetHint("无法打开目录：" + ex.Message, ok: false);
        }
    }

    // ---------------------------------------------------------------- 预设

    private void BuildPresetCombo()
    {
        _presets = Bf1AiService.AllPresets();
        _suppressPresetEvent = true;
        try
        {
            PresetCombo.Items.Clear();
            PresetCombo.Items.Add(new ComboBoxItem { Content = "（当前自定义配置，未套用预设）", Tag = null });
            foreach (var preset in _presets)
            {
                PresetCombo.Items.Add(new ComboBoxItem { Content = preset.DisplayName, Tag = preset });
            }
        }
        finally
        {
            _suppressPresetEvent = false;
        }
    }

    private void RefreshPresetSelection()
    {
        _suppressPresetEvent = true;
        try
        {
            var match = PresetCombo.Items.OfType<ComboBoxItem>()
                .FirstOrDefault(item => item.Tag is Bf1AiPreset preset && preset.Id == _presetId);
            PresetCombo.SelectedItem = match ?? PresetCombo.Items.OfType<ComboBoxItem>().FirstOrDefault();
        }
        finally
        {
            _suppressPresetEvent = false;
        }
        SyncPresetNameFromSelection();
        UpdateDeleteButtonState();
    }

    private void SyncPresetNameFromSelection()
    {
        if (PresetCombo.SelectedItem is ComboBoxItem { Tag: Bf1AiPreset preset })
        {
            PresetNameBox.Text = preset.Name;
        }
    }

    private void UpdateDeleteButtonState()
    {
        if (DeletePresetButton is null) return;
        var typed = PresetNameBox?.Text.Trim() ?? "";
        DeletePresetButton.IsEnabled = SelectedPreset is { Builtin: false }
            || (typed.Length > 0 && Bf1AiService.FindUserPresetByName(typed) is not null);
    }

    private void PresetNameBox_TextChanged(object sender, TextChangedEventArgs e) => UpdateDeleteButtonState();

    private void PresetCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateDeleteButtonState();
        if (_suppressPresetEvent) return;
        SyncPresetNameFromSelection();
        UpdateDeleteButtonState();
    }

    private Bf1AiPreset? SelectedPreset => (PresetCombo.SelectedItem as ComboBoxItem)?.Tag as Bf1AiPreset;

    private void ApplyPreset_Click(object sender, RoutedEventArgs e)
    {
        var preset = SelectedPreset;
        if (preset is null)
        {
            SetHint("请先在下拉列表中选择一个预设。", ok: false);
            return;
        }
        _config = Bf1AiData.NormalizeConfig(preset.Config);
        _presetId = preset.Id;
        PresetNameBox.Text = preset.Name;
        RefreshAllControls();
        PersistState();
        SetHint($"已套用预设「{preset.Name}」（尚未写入游戏）。", ok: true);
    }

    private void SavePreset_Click(object sender, RoutedEventArgs e)
    {
        Keyboard.ClearFocus();
        var name = PresetNameBox.Text.Trim();
        if (name.Length == 0)
        {
            SetHint("请先输入预设名称。", ok: false);
            PresetNameBox.Focus();
            return;
        }
        var preset = Bf1AiService.SaveUserPreset(name, _config, out var message);
        if (preset is null)
        {
            SetHint(message, ok: false);
            return;
        }
        _presetId = preset.Id;
        BuildPresetCombo();
        RefreshPresetSelection();
        PersistState();
        SetHint(message + "（存于 BF1\\AI\\Presets）", ok: true);
    }

    private void DeletePreset_Click(object sender, RoutedEventArgs e)
    {
        Keyboard.ClearFocus();
        var typed = PresetNameBox.Text.Trim();
        var preset = Bf1AiService.FindUserPresetByName(typed)
            ?? (SelectedPreset is { Builtin: false } selected ? selected : null);
        if (preset is null)
        {
            SetHint(SelectedPreset?.Builtin == true ? "内置预设不可删除（可修改后点「保存预设」存成自己的预设）。" : "请先选择或输入要删除的预设名称。", ok: false);
            return;
        }
        var confirm = MessageBox.Show(Window.GetWindow(this), $"确定删除预设「{preset.Name}」吗？",
            "删除预设", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;
        if (!Bf1AiService.DeleteUserPreset(preset.Id, out var message))
        {
            SetHint(message, ok: false);
            return;
        }
        if (_presetId == preset.Id) _presetId = null;
        BuildPresetCombo();
        _suppressPresetEvent = true;
        try
        {
            PresetCombo.SelectedIndex = 0;
        }
        finally
        {
            _suppressPresetEvent = false;
        }
        PresetNameBox.Text = "";
        PersistState();
        SetHint($"已删除预设「{preset.Name}」。", ok: true);
    }

    private void OpenPresetDir_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(Bf1AiService.UserPresetDir);
            OpenDirectory(Bf1AiService.UserPresetDir, "预设目录不存在。");
        }
        catch (Exception ex)
        {
            SetHint("无法打开预设目录：" + ex.Message, ok: false);
        }
    }

    // ---------------------------------------------------------------- 参数分组界面

    private void BuildGroupUi()
    {
        GroupsPanel.Children.Clear();
        _refreshers.Clear();
        _refreshers.Add(UpdateNamesUi);
        _badgeUpdaters.Clear();
        _builtUpstream = _compat.Upstream;
        var firstExpanded = true;
        foreach (var group in _groups)
        {
            // 只展示当前上游真正可用的字段，不可用的旧版参数整组隐藏，不再放一堆灰框。
            var fields = group.Fields
                .Where(f => Bf1AiSchema.IsAvailable(f.Path, _compat.Upstream, out _))
                .ToList();
            if (fields.Count == 0) continue;

            var groupRef = group;
            var header = new Grid { Margin = new Thickness(0, 2, 0, 2), MinWidth = 520 };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var title = new TextBlock
            {
                Text = group.Title,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            title.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
            Grid.SetColumn(title, 0);
            header.Children.Add(title);

            var badge = new TextBlock
            {
                FontSize = 11.5,
                Margin = new Thickness(10, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            badge.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
            Grid.SetColumn(badge, 1);
            header.Children.Add(badge);

            var reset = new Button
            {
                Content = "本组恢复默认",
                Style = Application.Current?.TryFindResource("SubtleButton") as Style,
                Padding = new Thickness(10, 3, 10, 3),
                FontSize = 11.5,
            };
            reset.Click += (_, args) =>
            {
                args.Handled = true;
                foreach (var spec in fields)
                {
                    WriteFieldValue(spec, spec.DefaultValue?.DeepClone());
                }
                RefreshAllControls();
                PersistState();
                SetHint($"已把「{groupRef.Title}」恢复为默认值（尚未写入游戏）。", ok: null);
            };
            Grid.SetColumn(reset, 2);
            header.Children.Add(reset);

            var body = new StackPanel { Margin = new Thickness(4, 8, 0, 4) };
            foreach (var spec in fields)
            {
                body.Children.Add(BuildRow(spec));
            }

            var expander = new Expander
            {
                Header = header,
                Content = body,
                IsExpanded = firstExpanded,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
            };
            expander.SetResourceReference(Control.ForegroundProperty, "TextPrimary");
            firstExpanded = false;

            var card = new Border
            {
                Style = Application.Current?.TryFindResource("Card") as Style,
                Padding = new Thickness(14, 10, 14, 10),
                Margin = new Thickness(0, 10, 0, 0),
                Child = expander,
            };
            GroupsPanel.Children.Add(card);

            _badgeUpdaters.Add(() =>
            {
                var changed = fields.Count(IsModified);
                badge.Text = changed > 0 ? $"已改 {changed} 项" : "";
            });
        }
        RefreshAllControls();
    }

    private FrameworkElement BuildRow(Bf1AiFieldSpec spec)
    {
        var available = Bf1AiSchema.IsAvailable(spec.Path, _compat.Upstream, out var unavailableReason);
        var row = new Grid { Margin = new Thickness(0, 5, 0, 5) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(240) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var label = new TextBlock
        {
            Text = spec.Label,
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        label.SetResourceReference(TextBlock.ForegroundProperty, available ? "TextPrimary" : "TextSecondary");
        Grid.SetColumn(label, 0);
        row.Children.Add(label);

        var tips = new List<string>();
        if (spec.Help.Length > 0) tips.Add(spec.Help);
        if (spec.Hint is { Length: > 0 }) tips.Add("提示：" + spec.Hint);
        if (spec.Nullable) tips.Add("留空 = 不修改");
        if (!spec.Nullable && spec.DefaultValue is not null) tips.Add("默认：" + Bf1AiSchema.FormatIniValue(spec.DefaultValue));
        if (spec.Kind == "ids") tips.Add("多个 ID 用英文逗号分隔，例如 RemingtonM10, ColtM1911");
        if (!available) tips.Add("当前不可用：" + unavailableReason);
        row.ToolTip = string.Join("\n", tips);

        var right = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(right, 1);
        row.Children.Add(right);

        FrameworkElement control = spec.Kind switch
        {
            "bool" => spec.Nullable ? BuildNullableBool(spec) : BuildPlainBool(spec),
            "int" or "float" => BuildNumber(spec),
            "enum" => BuildEnum(spec),
            _ => BuildIds(spec),
        };
        control.IsEnabled = available;
        right.Children.Add(control);

        var hint = BuildHintText(spec, available, unavailableReason);
        if (hint is not null)
        {
            right.Children.Add(hint);
        }
        return row;
    }

    private TextBlock? BuildHintText(Bf1AiFieldSpec spec, bool available, string unavailableReason)
    {
        if (!available)
        {
            return HintBlock("当前版本不可用");
        }
        if (spec.Kind is "int" or "float" && spec.Min is { } min && spec.Max is { } max)
        {
            return HintBlock(FormatNumber(min) + "–" + FormatNumber(max));
        }
        return null;
    }

    private static TextBlock HintBlock(string text)
    {
        var block = new TextBlock
        {
            Text = text,
            FontSize = 11,
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 420,
        };
        block.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
        return block;
    }

    private static void StyleCombo(ComboBox combo)
    {
        combo.SetResourceReference(Control.BackgroundProperty, "CardBg");
        combo.SetResourceReference(Control.ForegroundProperty, "TextPrimary");
        combo.SetResourceReference(Control.BorderBrushProperty, "CardBorder");
        combo.BorderThickness = new Thickness(1);
        combo.VerticalContentAlignment = VerticalAlignment.Center;
    }

    private static void StyleTextBox(TextBox box)
    {
        box.SetResourceReference(Control.BackgroundProperty, "CardBg");
        box.SetResourceReference(Control.ForegroundProperty, "TextPrimary");
        box.SetResourceReference(Control.BorderBrushProperty, "CardBorder");
        box.BorderThickness = new Thickness(1);
        box.Padding = new Thickness(6, 4, 6, 4);
        box.VerticalContentAlignment = VerticalAlignment.Center;
        box.FontSize = 12.5;
        box.Height = 30;
    }

    // ---- 各类型控件 ----

    private FrameworkElement BuildNullableBool(Bf1AiFieldSpec spec)
    {
        var combo = new ComboBox { Width = 220, Height = 30, FontSize = 12 };
        StyleCombo(combo);
        combo.Items.Add(new ComboBoxItem { Content = "不修改（保留原值）", Tag = null });
        combo.Items.Add(new ComboBoxItem { Content = "开启（1）", Tag = true });
        combo.Items.Add(new ComboBoxItem { Content = "关闭（0）", Tag = false });
        combo.SelectionChanged += (_, _) =>
        {
            if (_loading) return;
            var tag = (combo.SelectedItem as ComboBoxItem)?.Tag;
            WriteFieldValue(spec, tag is bool b ? JsonValue.Create(b) : null);
        };
        _refreshers.Add(() =>
        {
            var current = ReadFieldValue(spec);
            var want = current is null ? (bool?)null : Bf1AiData.Bool(current);
            foreach (var item in combo.Items.OfType<ComboBoxItem>())
            {
                if (item.Tag is null && want is null || item.Tag is bool tb && want == tb)
                {
                    combo.SelectedItem = item;
                    break;
                }
            }
        });
        return combo;
    }

    private FrameworkElement BuildPlainBool(Bf1AiFieldSpec spec)
    {
        var check = new CheckBox { VerticalAlignment = VerticalAlignment.Center, FontSize = 12.5, Content = "启用" };
        check.SetResourceReference(Control.ForegroundProperty, "TextPrimary");
        check.Click += (_, _) =>
        {
            if (_loading) return;
            WriteFieldValue(spec, JsonValue.Create(check.IsChecked == true));
        };
        _refreshers.Add(() =>
        {
            var current = ReadFieldValue(spec);
            check.IsChecked = current is null ? spec.DefaultValue is not null && Bf1AiData.Bool(spec.DefaultValue) == true : Bf1AiData.Bool(current) == true;
        });
        return check;
    }

    private FrameworkElement BuildNumber(Bf1AiFieldSpec spec)
    {
        var box = new TextBox { Width = 200 };
        StyleTextBox(box);

        void ResetBorder()
        {
            box.SetResourceReference(Control.BorderBrushProperty, "CardBorder");
            box.ToolTip = null;
        }

        void MarkInvalid(string why)
        {
            box.BorderBrush = InvalidBrush;
            box.ToolTip = why;
        }

        void Revert()
        {
            var current = ReadFieldValue(spec);
            _loading = true;
            try
            {
                box.Text = current is null ? "" : FormatNumberForEdit(current);
            }
            finally
            {
                _loading = false;
            }
            ResetBorder();
        }

        void Commit()
        {
            if (_loading) return;
            var raw = box.Text.Trim();
            if (raw.Length == 0)
            {
                if (spec.Nullable)
                {
                    WriteFieldValue(spec, null);
                    ResetBorder();
                }
                else
                {
                    Revert();
                }
                return;
            }
            if (spec.Kind == "int")
            {
                if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
                {
                    MarkInvalid("需要填写整数。");
                    return;
                }
                if ((spec.Min is { } min && number < min) || (spec.Max is { } max && number > max))
                {
                    MarkInvalid($"超出允许范围（{FormatNumber(spec.Min!.Value)}–{FormatNumber(spec.Max!.Value)}）。");
                    return;
                }
                ResetBorder();
                WriteFieldValue(spec, JsonValue.Create(number));
            }
            else
            {
                if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
                {
                    MarkInvalid("需要填写数字。");
                    return;
                }
                if ((spec.Min is { } min && number < min) || (spec.Max is { } max && number > max))
                {
                    MarkInvalid($"超出允许范围（{FormatNumber(spec.Min!.Value)}–{FormatNumber(spec.Max!.Value)}）。");
                    return;
                }
                ResetBorder();
                WriteFieldValue(spec, JsonValue.Create(number));
            }
        }

        box.LostFocus += (_, _) => Commit();
        box.KeyDown += (_, args) =>
        {
            if (args.Key == Key.Enter)
            {
                Commit();
                args.Handled = true;
            }
        };
        _refreshers.Add(() =>
        {
            var current = ReadFieldValue(spec);
            box.Text = current is null ? "" : FormatNumberForEdit(current);
            ResetBorder();
        });
        return box;
    }

    private FrameworkElement BuildEnum(Bf1AiFieldSpec spec)
    {
        var combo = new ComboBox { Width = 220, Height = 30, FontSize = 12 };
        StyleCombo(combo);
        if (spec.Nullable)
        {
            combo.Items.Add(new ComboBoxItem { Content = "不修改（保留原值）", Tag = null });
        }
        if (spec.Choices is not null)
        {
            foreach (var choice in spec.Choices)
            {
                var raw = Bf1AiData.Text(choice) ?? choice?.ToJsonString() ?? "";
                combo.Items.Add(new ComboBoxItem { Content = ChoiceText(spec, raw), Tag = raw });
            }
        }
        combo.SelectionChanged += (_, _) =>
        {
            if (_loading) return;
            var tag = (combo.SelectedItem as ComboBoxItem)?.Tag as string;
            WriteFieldValue(spec, tag is null ? null : JsonValue.Create(tag));
        };
        _refreshers.Add(() =>
        {
            var current = ReadFieldValue(spec);
            var text = current is null ? null : Bf1AiData.Text(current);
            var match = combo.Items.OfType<ComboBoxItem>().FirstOrDefault(item =>
                item.Tag is null && text is null || item.Tag is string tag && tag == text);
            combo.SelectedItem = match ?? combo.Items.OfType<ComboBoxItem>().FirstOrDefault();
        });
        return combo;
    }

    private FrameworkElement BuildIds(Bf1AiFieldSpec spec)
    {
        var box = new TextBox { Width = 340 };
        StyleTextBox(box);
        void Commit()
        {
            if (_loading) return;
            var text = box.Text.Trim();
            WriteFieldValue(spec, text.Length == 0 ? null : JsonValue.Create(text));
        }
        box.LostFocus += (_, _) => Commit();
        box.KeyDown += (_, args) =>
        {
            if (args.Key == Key.Enter)
            {
                Commit();
                args.Handled = true;
            }
        };
        _refreshers.Add(() =>
        {
            var current = ReadFieldValue(spec);
            box.Text = current is null ? "" : Bf1AiData.Text(current) ?? "";
        });
        return box;
    }

    private static string ChoiceText(Bf1AiFieldSpec spec, string raw)
    {
        if (spec.Key is "match_mode" or "mode")
        {
            return $"{Bf1AiData.GameModeLabel(raw)}（{raw}）";
        }
        return spec.Key switch
        {
            "faction_weapons" => raw switch { "off" => "关闭（off）", "loose" => "宽松优先（loose）", "strict" => "严格（strict）", _ => raw },
            "team1_faction" => raw switch { "entente" => "协约国（entente）", "central" => "同盟国（central）", _ => raw },
            "prefer_vcache_or_pcores" => raw switch
            {
                "auto" => "自动（auto）", "soft" => "软优选（soft）", "force" => "强制（force）",
                "all" => "全部核心（all）", "off" => "关闭（off）", _ => raw,
            },
            _ => raw,
        };
    }

    // ---------------------------------------------------------------- 配置值读写

    private JsonNode? ReadFieldValue(Bf1AiFieldSpec spec)
    {
        JsonNode? node = _config;
        foreach (var part in spec.Path.Split('.'))
        {
            if (node is not JsonObject obj || !obj.TryGetPropertyValue(part, out var next)) return null;
            node = next;
        }
        return node;
    }

    private void WriteFieldValue(Bf1AiFieldSpec spec, JsonNode? value)
    {
        var parts = spec.Path.Split('.');
        JsonNode? node = _config;
        for (var i = 0; i < parts.Length - 1; i++)
        {
            if (node is not JsonObject obj) return;
            if (obj[parts[i]] is JsonObject child)
            {
                node = child;
            }
            else
            {
                child = new JsonObject();
                obj[parts[i]] = child;
                node = child;
            }
        }
        if (node is JsonObject target)
        {
            target[parts[^1]] = value;
        }
    }

    private bool IsModified(Bf1AiFieldSpec spec) => !SameValue(ReadFieldValue(spec), spec.DefaultValue);

    private static bool SameValue(JsonNode? a, JsonNode? b)
    {
        if (a is null || b is null) return a is null && b is null;
        var aKind = a is JsonValue av ? av.GetValueKind() : JsonValueKind.Object;
        var bKind = b is JsonValue bv ? bv.GetValueKind() : JsonValueKind.Object;
        if (aKind is JsonValueKind.True or JsonValueKind.False || bKind is JsonValueKind.True or JsonValueKind.False)
        {
            return Bf1AiData.Bool(a) == Bf1AiData.Bool(b);
        }
        if (aKind == JsonValueKind.Number && bKind == JsonValueKind.Number)
        {
            return Bf1AiData.TryNumber(a, out var ad) && Bf1AiData.TryNumber(b, out var bd) && Math.Abs(ad - bd) < 1e-9;
        }
        return string.Equals(a.ToJsonString(), b.ToJsonString(), StringComparison.Ordinal);
    }

    private static string FormatNumber(double value)
    {
        if (value == Math.Floor(value) && Math.Abs(value) < 1e15)
        {
            return ((long)value).ToString(CultureInfo.InvariantCulture);
        }
        return value.ToString("0.############", CultureInfo.InvariantCulture);
    }

    private static string FormatNumberForEdit(JsonNode node)
    {
        return Bf1AiData.TryNumber(node, out var d) ? FormatNumber(d) : Bf1AiData.Text(node) ?? "";
    }

    private void RefreshAllControls()
    {
        _loading = true;
        try
        {
            foreach (var refresh in _refreshers) refresh();
        }
        finally
        {
            _loading = false;
        }
        UpdateBadges();
    }

    private void UpdateBadges()
    {
        foreach (var update in _badgeUpdaters) update();
    }

    private void ScheduleSave()
    {
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void PersistState()
    {
        _saveTimer.Stop();
        Bf1AiService.SaveStateConfig(_config, _presetId);
    }

    private void SetHint(string text, bool? ok)
    {
        ActionHint.Text = text;
        if (ok is null)
        {
            ActionHint.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
        }
        else
        {
            ActionHint.SetResourceReference(TextBlock.ForegroundProperty, ok.Value ? "Success" : "Warn");
        }
    }

    // ---------------------------------------------------------------- 写入 / 启动 / 读取 / 回退

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        Keyboard.ClearFocus();
        PersistState();
        var result = Bf1AiService.Apply(_config, _compat, _names, reshuffle: false);
        if (result.Ok)
        {
            _compat = Bf1AiCompat.Inspect(_gameDir);
            RenderStatus();
            UpdateNamesUi();
        }
        SetHint(result.Message, result.Ok);
    }

    private void ApplyLaunch_Click(object sender, RoutedEventArgs e)
    {
        Keyboard.ClearFocus();
        PersistState();
        // 每次开局都重新抽取一批呼号（reshuffle: true）。
        var result = Bf1AiService.Apply(_config, _compat, _names, reshuffle: true);
        if (!result.Ok)
        {
            SetHint(result.Message, false);
            return;
        }
        UpdateNamesUi();
        var (ok, message) = Bf1AiService.LaunchSolo(_compat, _config);
        SetHint(result.Message + "；" + message, ok);
    }

    private void ReloadFromGame_Click(object sender, RoutedEventArgs e)
    {
        var notes = Bf1AiService.LoadFromGame(_config, _compat, out var message);
        RefreshAllControls();
        PersistState();
        var hint = message;
        if (notes.Count > 0)
        {
            hint += " 提示：" + string.Join(" ", notes.Take(5)) + (notes.Count > 5 ? " …" : "");
        }
        SetHint(hint, notes.Count == 0 && _compat.SoloReady ? true : null);
    }

    private void ResetAll_Click(object sender, RoutedEventArgs e)
    {
        _config = Bf1AiData.NormalizeConfig(null);
        _presetId = null;
        RefreshAllControls();
        RefreshPresetSelection();
        PersistState();
        SetHint("已恢复全部默认值（尚未写入游戏）。", ok: null);
    }
}
