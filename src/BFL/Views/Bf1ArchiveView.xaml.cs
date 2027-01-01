using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BFL.Models;
using BFL.Services;
using Microsoft.Win32;

namespace BFL.Views;

/// <summary>
/// BF1 五分区档案视图：玩家信息 / 步兵档案 / 载具档案 / 武器精通 / 功勋成绩。
/// 全部数据只读来自 BF1BOT 的 bf1stats_v2.bin，与 BF5 档案完全隔离；
/// 原生代码由 Bf1ArchiveNames 转译为中文显示（具体型号或中文类别），原码与来源统一挂在 ToolTip。
/// </summary>
public sealed partial class Bf1ArchiveView : UserControl
{
    private const string ClassScoreTip = "来源：bf1stats_v2.bin · native_stats 的 sc_assault / sc_medic / sc_support / sc_scout 兵种得分。";
    private const string WeaponScoreTip = "来源：native_stats 的 sc_smgs / sc_sniperrifles / sc_shotguns / sc_lmgs / sc_handguns / sc_melee 武器类别得分。";
    private const string VehicleScoreTip = "来源：native_stats 的 sc_tanks / sc_behvehicles / sc_cavalry / sc_airvehicles / sc_tanker / sc_pilot 载具得分。";
    private const string NativeCodeTip = "中文名按存档代码语素对照 BF1 官方中文译名整理（仅供展示参考），原码保留在提示中以便溯源；统计数值本身未做任何改动。";

    private Bf1ArchiveSnapshot? _snapshot;
    private PlayerIdentity? _identity;
    private AvatarConfig _avatar = new();
    private string _section = "玩家信息";
    private Action<AvatarConfig>? _onAvatarSave;
    private Action<string>? _onSelectIdentity;
    private Action? _onRefresh;
    private readonly Dictionary<string, int> _selected = new(StringComparer.Ordinal);

    public Bf1ArchiveView()
    {
        InitializeComponent();
        ArchiveUi.AttachScrollToTop(PageScroll, ToTopButton);
    }

    public Bf1ArchiveView Bind(
        Bf1ArchiveSnapshot? snapshot,
        PlayerIdentity? identity,
        AvatarConfig avatar,
        string section,
        Action<AvatarConfig> onAvatarSave,
        Action<string> onSelectIdentity,
        Action onRefresh)
    {
        _snapshot = snapshot;
        _identity = identity;
        _avatar = avatar;
        _section = section;
        _onAvatarSave = onAvatarSave;
        _onSelectIdentity = onSelectIdentity;
        _onRefresh = onRefresh;
        RenderSection(snapshot);
        return this;
    }

    /// <summary>重绘当前分区：必须先清空根容器，否则点击卡片选择时会不断追加重复内容。</summary>
    private void RenderSection(Bf1ArchiveSnapshot? snapshot)
    {
        Root.Children.Clear();
        ArchiveUi.SectionHeaderTip(Root, _section,
            $"战地 1 · 只读来自 {snapshot?.SavePath ?? "bf1stats_v2.bin"} · 与 BF5 档案相互独立");

        if (snapshot is null || !string.IsNullOrWhiteSpace(snapshot.Error) || snapshot.Accounts.Count == 0)
        {
            ArchiveUi.AddEmpty(Root, "未找到 BF1 战绩数据",
                string.IsNullOrWhiteSpace(snapshot?.Error)
                    ? "未检测到 bf1stats_v2.bin 中的账户记录。请在「版本选择」中确认 BF1 游戏目录或存档路径。"
                    : snapshot!.Error!);
            return;
        }

        switch (_section)
        {
            case "步兵档案": RenderInfantry(snapshot); break;
            case "载具档案": RenderVehicle(snapshot); break;
            case "武器精通": RenderWeaponMastery(snapshot); break;
            case "功勋成绩": RenderHonours(snapshot); break;
            default: RenderPlayerInfo(snapshot); break;
        }
    }

    // ── 玩家信息 ──────────────────────────────────────────────────────────

    private void RenderPlayerInfo(Bf1ArchiveSnapshot snap)
    {
        var accounts = ArchiveUi.CardGrid(4, 14);
        accounts.ToolTip = "BF1 离线战绩库中的账户（点击切换查看）";
        foreach (var acc in snap.Accounts)
        {
            var isLive = acc.Name == _identity?.Name;
            accounts.Children.Add(ArchiveUi.ItemCard(
                acc.Name,
                isLive ? "当前活体 ID" : "档案账户",
                acc.Identity == snap.SelectedIdentity,
                isLive ? "活体" : null,
                () => _onSelectIdentity?.Invoke(acc.Identity)));
        }
        Root.Children.Add(accounts);

        var detail = new StackPanel();
        ArchiveUi.DetailHeader(detail, snap.SelectedName ?? "未识别玩家", null, ArchiveUi.Badge("战地 1"));
        detail.ToolTip = $"来源：{snap.SavePath} · 场次/击杀/死亡/得分/时长来自 rounds 表，累计经验来自 native_stats.sc_rank，军衔等级来自 battlepacks.rankClaimed。";

        AddMetrics(detail,
            ("总击杀", Bf1ArchiveSnapshot.FormatNumber(snap.TotalKills)),
            ("总死亡", Bf1ArchiveSnapshot.FormatNumber(snap.TotalDeaths)),
            ("K / D", snap.KillDeathRatio.ToString("0.00", CultureInfo.CurrentCulture)),
            ("总得分", Bf1ArchiveSnapshot.FormatNumber(snap.TotalScore)),
            ("参战场次", Bf1ArchiveSnapshot.FormatNumber(snap.TotalRounds)),
            ("在场时长", Bf1ArchiveSnapshot.FormatDuration(snap.TotalSeconds)),
            ("军衔等级", snap.RankClaimed == 0 ? "未登记" : $"Lv.{snap.RankClaimed}"),
            ("累计经验", Bf1ArchiveSnapshot.FormatNumber(snap.Metric("sc_rank"))));

        var weaponKills = snap.Metric("c___kw_g");
        var headshots = snap.Metric("c___hsh_g");
        var wins = snap.Rounds.Count(r => r.Winner);
        AddBars(detail,
            ("击杀占比", $"{snap.TotalKills} / {snap.TotalKills + snap.TotalDeaths}",
                snap.TotalKills + snap.TotalDeaths > 0 ? snap.TotalKills * 100.0 / (snap.TotalKills + snap.TotalDeaths) : 0, true,
                "总击杀在总击杀+总死亡中的占比（来自 rounds）"),
            ("爆头率", weaponKills > 0 ? $"{headshots * 100.0 / weaponKills:0.0}%" : "—",
                weaponKills > 0 ? Math.Clamp(headshots * 100.0 / weaponKills, 0, 100) : 0, false,
                "c___hsh_g 爆头数 / c___kw_g 武器击杀数"),
            ("胜场占比", snap.TotalRounds > 0 ? $"{wins} / {snap.TotalRounds}" : "—",
                snap.TotalRounds > 0 ? wins * 100.0 / snap.TotalRounds : 0, false,
                "rounds.winner ≠ 0 的场次占比"),
            ("场均击杀", $"{snap.AvgKills:0.0}（最高 {snap.BestRoundKills}）",
                snap.BestRoundKills > 0 ? Math.Clamp(snap.AvgKills * 100.0 / snap.BestRoundKills, 0, 100) : 0, false,
                "场均击杀相对最高单场击杀的比例"));

        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
        var refresh = Subtle("重新读取存档");
        refresh.Click += (_, _) => _onRefresh?.Invoke();
        row.Children.Add(refresh);
        if (File.Exists(snap.SavePath))
        {
            var open = Subtle("打开档案目录");
            open.Margin = new Thickness(8, 0, 0, 0);
            open.Click += (_, _) => OpenFolder(Path.GetDirectoryName(snap.SavePath));
            row.Children.Add(open);
        }
        detail.Children.Add(row);
        Root.Children.Add(WrapCard(detail));

        var res = new StackPanel();
        ArchiveUi.SubHeader(res, "资源与进度", ArchiveUi.Badge("battlepacks + meta.xml"));
        AddMetrics(res,
            ("现金", Bf1ArchiveSnapshot.FormatNumber(snap.Cash)),
            ("废料", Bf1ArchiveSnapshot.FormatNumber(snap.Scraps)),
            ("兑换券", Bf1ArchiveSnapshot.FormatNumber(snap.Vouchers)),
            ("装备条目", Bf1ArchiveSnapshot.FormatNumber(snap.Equipment.Count)),
            ("已开启", Bf1ArchiveSnapshot.FormatNumber(snap.Opened)),
            ("战役章节", Bf1ArchiveSnapshot.FormatNumber(snap.CampaignLevels)),
            ("成就解锁", $"{snap.AchievementsUnlocked} / {snap.AchievementsTotal}"),
            ("每周积分", Bf1ArchiveSnapshot.FormatNumber(snap.Metric("lm_week"))));
        Root.Children.Add(WrapCard(res));

        var recent = Bf1ArchiveService.RecentRounds(snap, 12);
        if (recent.Count > 0)
        {
            ArchiveUi.SubHeader(Root, "对局记录（按行序倒序）", ArchiveUi.Badge($"{recent.Count} 场"));
            var grid = ArchiveUi.CardGrid(4, 14);
            grid.ToolTip = "按 rounds 表行序倒序显示；卡片内容为真实单场数据。";
            foreach (var r in recent)
            {
                var card = ArchiveUi.ItemCard(
                    r.MapName,
                    $"{r.ModeName} · {r.Kills} 击杀 / {r.Deaths} 死亡",
                    false,
                    Bf1ArchiveSnapshot.FormatNumber(r.Score));
                card.ToolTip = $"{r.MapName}（{r.Level}）\n{r.ModeName}（{r.Mode}） · {(r.Winner ? "获胜" : "未获胜")}\n"
                    + $"击杀 {r.Kills} · 死亡 {r.Deaths} · 得分 {r.Score} · 时长 {Bf1ArchiveSnapshot.FormatDuration(r.Seconds)}\n{Bf1ArchiveNames.TranslateTip}";
                grid.Children.Add(card);
            }
            Root.Children.Add(grid);
        }

        AddAvatarSection();
    }

    private void AddAvatarSection()
    {
        var card = ArchiveUi.Card(16, 12);
        var stack = new StackPanel();
        var sub = ArchiveUi.Text("头像设置", 13, "TextPrimary", bold: true,
            margin: new Thickness(0, 0, 0, 8));
        sub.ToolTip = "按「版本 + 玩家 ID」分别记忆；头像图片仅记录路径，不复制、不改动游戏文件。";
        stack.Children.Add(sub);

        var previewRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        var box = new Border
        {
            Width = 56,
            Height = 56,
            CornerRadius = new CornerRadius(14),
            ClipToBounds = true,
            VerticalAlignment = VerticalAlignment.Center,
        };
        box.Background = ThemeService.IsValidHex(_avatar.AccentHex)
            ? new SolidColorBrush(ThemeService.ColorFromHex(_avatar.AccentHex))
            : new SolidColorBrush(ThemeService.ColorFromHex("#3A4D6B"));
        var initial = ArchiveUi.Text(_identity?.Initial ?? "?", 22, "TextPrimary", bold: true,
            horizontal: HorizontalAlignment.Center, vertical: VerticalAlignment.Center);
        initial.Foreground = Brushes.White;
        if (_avatar.Mode == "Image" && File.Exists(_avatar.ImagePath))
        {
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(_avatar.ImagePath);
                bmp.EndInit();
                box.Child = new Image { Source = bmp, Stretch = Stretch.UniformToFill };
            }
            catch { box.Child = initial; }
        }
        else box.Child = initial;
        previewRow.Children.Add(box);

        var actions = new StackPanel { Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        var btnRow = new StackPanel { Orientation = Orientation.Horizontal };
        var pick = Subtle("选择图片");
        pick.Click += (_, _) =>
        {
            var dialog = new OpenFileDialog { Filter = "图片文件|*.png;*.jpg;*.jpeg;*.webp;*.bmp", Title = "选择档案头像图片" };
            if (dialog.ShowDialog() == true)
            {
                _onAvatarSave?.Invoke(new AvatarConfig
                {
                    Mode = "Image", ImagePath = dialog.FileName, AccentHex = _avatar.AccentHex, Note = _avatar.Note,
                });
            }
        };
        btnRow.Children.Add(pick);
        var useInitial = Subtle("使用首字");
        useInitial.Margin = new Thickness(8, 0, 0, 0);
        useInitial.Click += (_, _) => _onAvatarSave?.Invoke(new AvatarConfig
        {
            Mode = "Initial", AccentHex = _avatar.AccentHex, Note = _avatar.Note,
        });
        btnRow.Children.Add(useInitial);
        var pickColor = Subtle("背景配色");
        pickColor.Margin = new Thickness(8, 0, 0, 0);
        pickColor.Click += (_, _) =>
        {
            var dialog = new ColorPickerDialog(string.IsNullOrWhiteSpace(_avatar.AccentHex) ? "#3A4D6B" : _avatar.AccentHex)
            {
                Owner = Window.GetWindow(this),
            };
            if (dialog.ShowDialog() == true)
            {
                _onAvatarSave?.Invoke(new AvatarConfig
                {
                    Mode = _avatar.Mode, ImagePath = _avatar.ImagePath, AccentHex = dialog.SelectedHex ?? string.Empty,
                    Note = _avatar.Note,
                });
            }
        };
        btnRow.Children.Add(pickColor);
        actions.Children.Add(btnRow);
        previewRow.Children.Add(actions);
        stack.Children.Add(previewRow);
        card.Child = stack;
        Root.Children.Add(card);
    }

    // ── 步兵档案 ──────────────────────────────────────────────────────────

    private void RenderInfantry(Bf1ArchiveSnapshot snap)
    {
        var classes = new (string Key, string Label)[]
        {
            ("sc_assault", "突击兵"), ("sc_medic", "医疗兵"), ("sc_support", "支援兵"), ("sc_scout", "侦察兵"),
        };
        var selected = _selected.GetValueOrDefault("class", 0);
        selected = Math.Clamp(selected, 0, classes.Length - 1);
        var classGrid = ArchiveUi.CardGrid(4, 14);
        classGrid.ToolTip = ClassScoreTip;
        var maxClass = classes.Max(c => snap.Metric(c.Key));
        for (var i = 0; i < classes.Length; i++)
        {
            var idx = i;
            var (key, label) = classes[i];
            classGrid.Children.Add(ArchiveUi.ItemCard(label, "兵种得分", i == selected,
                Bf1ArchiveSnapshot.FormatNumber(snap.Metric(key)),
                () => { _selected["class"] = idx; RenderSection(snap); }));
        }
        Root.Children.Add(classGrid);

        var detail = new StackPanel();
        ArchiveUi.DetailHeader(detail, classes[selected].Label, null,
            ArchiveUi.Badge(Bf1ArchiveSnapshot.FormatNumber(snap.Metric(classes[selected].Key))));
        detail.ToolTip = ClassScoreTip + " " + NativeCodeTip;
        AddBars(detail, classes.Select(c =>
        (
            c.Label,
            Bf1ArchiveSnapshot.FormatNumber(snap.Metric(c.Key)),
            maxClass > 0 ? snap.Metric(c.Key) * 100.0 / maxClass : 0,
            c.Key == classes[selected].Key,
            (string?)ClassScoreTip
        )).ToArray());
        Root.Children.Add(WrapCard(detail));

        var weaponKills = snap.Metric("c___kw_g");
        var headshots = snap.Metric("c___hsh_g");
        AddMetrics(Root,
            ("武器击杀", Bf1ArchiveSnapshot.FormatNumber(weaponKills)),
            ("爆头数", Bf1ArchiveSnapshot.FormatNumber(headshots)),
            ("爆头率", weaponKills > 0 ? $"{headshots * 100.0 / weaponKills:0.0}%" : "—"),
            ("技能评分", snap.Metric("skill").ToString("0.0", CultureInfo.CurrentCulture)));

        var weaponScores = new (string Key, string Label)[]
        {
            ("sc_smgs", "冲锋枪"), ("sc_sniperrifles", "狙击步枪"), ("sc_shotguns", "霰弹枪"),
            ("sc_lmgs", "轻机枪"), ("sc_handguns", "手枪"), ("sc_melee", "近战"),
        };
        var maxWeapon = weaponScores.Max(w => snap.Metric(w.Key));
        var block = new StackPanel();
        ArchiveUi.SubHeader(block, "武器类别得分", ArchiveUi.Badge("native_stats"));
        block.ToolTip = WeaponScoreTip;
        AddBars(block, weaponScores.Select(w =>
        (
            w.Label,
            Bf1ArchiveSnapshot.FormatNumber(snap.Metric(w.Key)),
            maxWeapon > 0 ? snap.Metric(w.Key) * 100.0 / maxWeapon : 0,
            false,
            (string?)WeaponScoreTip
        )).ToArray());
        Root.Children.Add(WrapCard(block));
    }

    // ── 载具档案 ──────────────────────────────────────────────────────────

    private void RenderVehicle(Bf1ArchiveSnapshot snap)
    {
        var scores = new (string Key, string Label)[]
        {
            ("sc_tanks", "坦克"), ("sc_behvehicles", "巨兽载具"), ("sc_tanker", "坦克兵"), ("sc_cavalry", "骑兵"),
            ("sc_horsevehicle", "战马"), ("sc_airvehicles", "飞行器"), ("sc_pilot", "飞行员"), ("sc_transportvehicles", "运输载具"),
        };
        var selected = Math.Clamp(_selected.GetValueOrDefault("vehicleScore", 0), 0, scores.Length - 1);
        var grid = ArchiveUi.CardGrid(4, 14);
        grid.ToolTip = VehicleScoreTip;
        var maxScore = scores.Max(s => snap.Metric(s.Key));
        for (var i = 0; i < scores.Length; i++)
        {
            var idx = i;
            var (key, label) = scores[i];
            grid.Children.Add(ArchiveUi.ItemCard(label, "载具得分", i == selected,
                Bf1ArchiveSnapshot.FormatNumber(snap.Metric(key)),
                () => { _selected["vehicleScore"] = idx; RenderSection(snap); }));
        }
        Root.Children.Add(grid);

        var detail = new StackPanel();
        ArchiveUi.DetailHeader(detail, scores[selected].Label, null,
            ArchiveUi.Badge(Bf1ArchiveSnapshot.FormatNumber(snap.Metric(scores[selected].Key))));
        detail.ToolTip = VehicleScoreTip + " " + NativeCodeTip;
        AddBars(detail, scores.Select(s =>
        (
            s.Label,
            Bf1ArchiveSnapshot.FormatNumber(snap.Metric(s.Key)),
            maxScore > 0 ? snap.Metric(s.Key) * 100.0 / maxScore : 0,
            s.Key == scores[selected].Key,
            (string?)VehicleScoreTip
        )).ToArray());
        Root.Children.Add(WrapCard(detail));

        AddNamedSection(snap, "vehicleKill", "载具击杀", snap.VehicleKills,
            "来源：native_stats 的 c_*__ki_g 载具击杀短键。同一载具可能存在别名键，均为真实记录。");
        AddNamedSection(snap, "destroyed", "摧毁载具", snap.DestroyedVehicles,
            "来源：native_stats 的 c_*__di_g 摧毁载具短键。");
    }

    // ── 武器精通 ──────────────────────────────────────────────────────────

    private void RenderWeaponMastery(Bf1ArchiveSnapshot snap)
    {
        var weaponKills = snap.Metric("c___kw_g");
        var headshots = snap.Metric("c___hsh_g");
        AddMetrics(Root,
            ("武器击杀", Bf1ArchiveSnapshot.FormatNumber(weaponKills)),
            ("爆头数", Bf1ArchiveSnapshot.FormatNumber(headshots)),
            ("爆头率", weaponKills > 0 ? $"{headshots * 100.0 / weaponKills:0.0}%" : "—"),
            ("装备条目", Bf1ArchiveSnapshot.FormatNumber(snap.Equipment.Count)));

        AddNamedSection(snap, "weaponKill", "武器击杀", snap.WeaponKills,
            "来源：native_stats 的 c_*__kw_g 短键，按真实击杀数降序。卡片显示中文名（具体型号或中文类别），原码与来源见悬停提示。",
            snap.WeaponHeadshots);

        if (snap.Equipment.Count == 0) return;
        ArchiveUi.SubHeader(Root, "装备库", ArchiveUi.Badge($"{snap.Equipment.Count} 件"));
        var grid = ArchiveUi.CardGrid(4, 14);
        grid.ToolTip = "来源：battlepacks:<账号>.equipment 中的原生装备编号（存档只存数字编号，无中文名可对照），按存档顺序展示前 24 件。";
        foreach (var id in snap.Equipment.Take(24))
        {
            grid.Children.Add(ArchiveUi.ItemCard(
                id.ToString(CultureInfo.CurrentCulture),
                "原生装备 ID",
                false,
                null));
        }
        Root.Children.Add(grid);
    }

    // ── 功勋成绩 ──────────────────────────────────────────────────────────

    private void RenderHonours(Bf1ArchiveSnapshot snap)
    {
        var weaponKills = snap.Metric("c___kw_g");
        var headshots = snap.Metric("c___hsh_g");
        var wins = snap.Rounds.Count(r => r.Winner);
        var maxRoundScore = snap.Rounds.Count == 0 ? 0 : snap.Rounds.Max(r => r.Score);
        var maxRoundSeconds = snap.Rounds.Count == 0 ? 0 : snap.Rounds.Max(r => r.Seconds);
        var avgScore = snap.TotalRounds == 0 ? 0 : (double)snap.TotalScore / snap.TotalRounds;
        var avgSeconds = snap.TotalRounds == 0 ? 0 : snap.TotalSeconds / snap.TotalRounds;

        var honours = new (string Title, string Badge, string Value, string Detail, double Ratio)[]
        {
            ("总击杀", $"K/D {snap.KillDeathRatio:0.00}", Bf1ArchiveSnapshot.FormatNumber(snap.TotalKills),
                "rounds 表全部对局击杀合计；占比为击杀 /（击杀+死亡）。",
                snap.TotalKills + snap.TotalDeaths > 0 ? snap.TotalKills * 100.0 / (snap.TotalKills + snap.TotalDeaths) : 0),
            ("爆头率", Bf1ArchiveSnapshot.FormatNumber(headshots),
                weaponKills > 0 ? $"{headshots * 100.0 / weaponKills:0.0}%" : "—",
                "c___hsh_g 爆头 / c___kw_g 武器击杀。",
                weaponKills > 0 ? Math.Clamp(headshots * 100.0 / weaponKills, 0, 100) : 0),
            ("战斗嘉奖", Bf1ArchiveSnapshot.FormatNumber(snap.AwardCount) + " 次",
                Bf1ArchiveSnapshot.FormatNumber(snap.AwardScore),
                "awards 表 score 合计；占比为嘉奖得分 / 回合总得分。",
                snap.TotalScore > 0 ? Math.Clamp(snap.AwardScore * 100.0 / snap.TotalScore, 0, 100) : 0),
            ("最高单场击杀", Bf1ArchiveSnapshot.FormatNumber(snap.BestRoundKills) + " 击杀",
                Bf1ArchiveSnapshot.FormatNumber(snap.TotalRounds) + " 场",
                "rounds 表单场最高击杀；占比为最高单场 / 总击杀。",
                snap.TotalKills > 0 ? Math.Clamp(snap.BestRoundKills * 100.0 / snap.TotalKills, 0, 100) : 0),
            ("胜场占比", $"{wins} / {snap.TotalRounds}",
                Bf1ArchiveSnapshot.FormatDuration(snap.TotalSeconds),
                "rounds.winner ≠ 0 的场次比例与在场总时长。",
                snap.TotalRounds > 0 ? wins * 100.0 / snap.TotalRounds : 0),
            ("成就解锁", $"{snap.AchievementsUnlocked} / {snap.AchievementsTotal}",
                "ach*_00",
                "native_stats 中 ach*_00 已解锁项；占比为解锁 / 总成就项。",
                snap.AchievementsTotal > 0 ? snap.AchievementsUnlocked * 100.0 / snap.AchievementsTotal : 0),
            ("场均得分", Bf1ArchiveSnapshot.FormatNumber(avgScore) + " 分",
                Bf1ArchiveSnapshot.FormatNumber(snap.TotalScore) + " 总分",
                "回合总得分 / 场次；占比为场均得分 / 最高单场得分。",
                maxRoundScore > 0 ? Math.Clamp(avgScore * 100.0 / maxRoundScore, 0, 100) : 0),
            ("场均时长", Bf1ArchiveSnapshot.FormatDuration(avgSeconds),
                Bf1ArchiveSnapshot.FormatDuration(snap.TotalSeconds),
                "在场总时长 / 场次；占比为场均时长 / 最长单场时长。",
                maxRoundSeconds > 0 ? Math.Clamp(avgSeconds * 100.0 / maxRoundSeconds, 0, 100) : 0),
        };

        var selected = Math.Clamp(_selected.GetValueOrDefault("honour", 0), 0, honours.Length - 1);
        var grid = ArchiveUi.CardGrid(4, 14);
        grid.ToolTip = "仅汇总 bf1stats_v2.bin 中真实存在的字段，不生成虚构奖章。";
        for (var i = 0; i < honours.Length; i++)
        {
            var idx = i;
            var h = honours[i];
            grid.Children.Add(ArchiveUi.ItemCard(h.Title, h.Badge, i == selected, h.Value,
                () => { _selected["honour"] = idx; RenderSection(snap); }));
        }
        Root.Children.Add(grid);

        var detail = new StackPanel();
        var hItem = honours[selected];
        ArchiveUi.DetailHeader(detail, hItem.Title, hItem.Detail, ArchiveUi.Badge(hItem.Badge));
        AddBars(detail, honours.Select(h =>
        (
            h.Title,
            $"{h.Value} · {h.Badge}",
            h.Ratio,
            h.Title == hItem.Title,
            (string?)h.Detail
        )).ToArray());
        Root.Children.Add(WrapCard(detail));

        var awards = snap.Awards.OrderByDescending(a => a.Score).ThenByDescending(a => a.Count).Take(16).ToList();
        if (awards.Count == 0) return;
        ArchiveUi.SubHeader(Root, "嘉奖记录", ArchiveUi.Badge($"{awards.Count} 项"));
        var aGrid = ArchiveUi.CardGrid(4, 14);
        aGrid.ToolTip = "来源：awards 表的真实 code、次数与 score；卡片显示中文转译名（勋带 / 服役星 / 任务 / 成就等），原码见悬停提示。";
        var aSelected = Math.Clamp(_selected.GetValueOrDefault("award", 0), 0, awards.Count - 1);
        var maxAward = awards.Max(a => a.Score);
        for (var i = 0; i < awards.Count; i++)
        {
            var idx = i;
            var a = awards[i];
            var aTerm = Bf1ArchiveNames.Award(a.Code, a.GroupId);
            aGrid.Children.Add(ArchiveUi.ItemCard(aTerm.Name, $"{a.Count} 次 · {aTerm.Kind}", i == aSelected,
                Bf1ArchiveSnapshot.FormatNumber(a.Score),
                () => { _selected["award"] = idx; RenderSection(snap); }));
        }
        Root.Children.Add(aGrid);

        var aDetail = new StackPanel();
        var picked = awards[aSelected];
        var pickedTerm = Bf1ArchiveNames.Award(picked.Code, picked.GroupId);
        ArchiveUi.DetailHeader(aDetail, pickedTerm.Name,
            $"原码 {picked.Code} · {pickedTerm.Kind}（嘉奖组 {picked.GroupId}） · 记录 {picked.Count} 次 · 累计原生计数 {picked.NativeTotal}",
            ArchiveUi.Badge(Bf1ArchiveSnapshot.FormatNumber(picked.Score) + " 分"));
        aDetail.ToolTip = NativeCodeTip;
        AddBars(aDetail, awards.Take(8).Select(a =>
        (
            Bf1ArchiveNames.Award(a.Code, a.GroupId).Name,
            $"{Bf1ArchiveSnapshot.FormatNumber(a.Score)} · {a.Count} 次",
            maxAward > 0 ? Math.Clamp(a.Score * 100.0 / maxAward, 0, 100) : 0,
            a.Code == picked.Code,
            (string?)$"原码 {a.Code} · {NativeCodeTip}"
        )).ToArray());
        Root.Children.Add(WrapCard(aDetail));
    }

    // ── 共用构件 ──────────────────────────────────────────────────────────

    private void AddNamedSection(
        Bf1ArchiveSnapshot snap,
        string key,
        string title,
        IReadOnlyList<Bf1NamedValue> items,
        string tooltip,
        IReadOnlyList<Bf1NamedValue>? headshots = null)
    {
        ArchiveUi.SubHeader(Root, title, ArchiveUi.Badge($"{items.Count} 项"));
        if (items.Count == 0)
        {
            ArchiveUi.AddEmpty(Root, "暂无记录", "当前 BF1 战绩库中未包含对应原生统计项。");
            return;
        }
        var ordered = items.OrderByDescending(x => x.Value).Take(24).ToList();
        var selected = Math.Clamp(_selected.GetValueOrDefault(key, 0), 0, ordered.Count - 1);
        var max = ordered[0].Value;

        var grid = ArchiveUi.CardGrid(4, 14);
        grid.ToolTip = tooltip;
        for (var i = 0; i < ordered.Count; i++)
        {
            var idx = i;
            var item = ordered[i];
            grid.Children.Add(ArchiveUi.ItemCard(item.Label, NamedSubtitle(item), i == selected,
                Bf1ArchiveSnapshot.FormatNumber(item.Value),
                () => { _selected[key] = idx; RenderSection(snap); }));
        }
        Root.Children.Add(grid);

        var picked = ordered[selected];
        var detail = new StackPanel();
        var hs = headshots?.FirstOrDefault(h => h.Code == picked.Code);
        var detailText = $"原码 {picked.Code} · {picked.Kind ?? "未分类"}"
            + (hs is null ? string.Empty : $" · 对应爆头 {Bf1ArchiveSnapshot.FormatNumber(hs.Value)}");
        ArchiveUi.DetailHeader(detail, picked.Label, detailText,
            ArchiveUi.Badge(Bf1ArchiveSnapshot.FormatNumber(picked.Value)));
        detail.ToolTip = string.IsNullOrWhiteSpace(picked.ToolTip) ? tooltip : picked.ToolTip;
        AddBars(detail, ordered.Take(8).Select(item =>
        (
            item.Label,
            Bf1ArchiveSnapshot.FormatNumber(item.Value),
            max > 0 ? Math.Clamp(item.Value * 100.0 / max, 0, 100) : 0,
            item.Code == picked.Code,
            (string?)(string.IsNullOrWhiteSpace(item.ToolTip) ? tooltip : item.ToolTip)
        )).ToArray());
        Root.Children.Add(WrapCard(detail));
    }

    /// <summary>卡片副标题：具体型号显示「类别 · 原码」，仅中文类别时只显示原码。</summary>
    private static string NamedSubtitle(Bf1NamedValue item) =>
        item.Specific && !string.IsNullOrWhiteSpace(item.Kind)
            ? $"{item.Kind} · 原码 {item.Code}"
            : $"原码 {item.Code}";

    private static void AddMetrics(StackPanel root, params (string Label, string Value)[] items)
    {
        var grid = new UniformGrid { Columns = 4, Margin = new Thickness(0, 8, 0, 12) };
        foreach (var (label, value) in items)
        {
            grid.Children.Add(ArchiveUi.MetricCard(label, value));
        }
        root.Children.Add(grid);
    }

    private static void AddBars(StackPanel root,
        params (string Label, string Value, double Ratio, bool Gold, string? Tip)[] bars)
    {
        for (var i = 0; i < bars.Length; i++)
        {
            var b = bars[i];
            var bar = ArchiveUi.StatBar(b.Label, b.Value, b.Ratio, b.Gold, top: i == 0 ? 8 : 4);
            if (!string.IsNullOrWhiteSpace(b.Tip)) bar.ToolTip = b.Tip;
            root.Children.Add(bar);
        }
    }

    private static Border WrapCard(StackPanel content)
    {
        var card = ArchiveUi.Card(16, 12);
        card.Child = content;
        return card;
    }

    private static Button Subtle(string text)
    {
        return new Button
        {
            Content = text,
            Style = (Style)Application.Current.FindResource("SubtleButton"),
            Padding = new Thickness(10, 5, 10, 5),
            FontSize = 11.5,
        };
    }

    private static void OpenFolder(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) return;
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        }
        catch
        {
            // 资源管理器不可用时忽略
        }
    }
}
