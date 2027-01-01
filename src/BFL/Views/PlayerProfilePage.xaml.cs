using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using BFL.Models;
using BFL.Services;
using Microsoft.Win32;

namespace BFL.Views;

/// <summary>
/// 按「版本选择」当前版本分流的档案页。A 区五个分区（玩家信息 / 步兵档案 /
/// 载具档案 / 武器精通 / 功勋成绩）共用此容器，内容依版本真实存档渲染。
/// </summary>
public sealed partial class PlayerProfilePage : UserControl
{
    private readonly GameProfile _profile;
    private readonly GameFamily _family;
    private readonly string _section;
    private readonly Action<PlayerIdentity?> _onIdentityChanged;
    private readonly Action _onGoVersionSelect;
    private readonly Action _onAvatarChanged;
    private Bf5ArchiveSnapshot? _snapshot;
    // BF1 账户选择在同一游戏系列的五个分区之间保持，但绝不跨版本串用
    private static string? _bf1SelectedIdentity;
    private static GameFamily _bf1SelectedFamily;

    private Bf1ArchiveSnapshot? _bf1Snapshot;
    private string? _playerName;
    private long _loadoutsTicks = -1;
    private string _resolvedIdentityName = "";

    /// <summary>
    /// 从其它档案分区切回本页（实例复用）时调用：
    /// 步兵/载具档案若 loadouts.json 与玩家身份都未变化，则原样保留当前界面、滚动位置与未保存草稿，零重建。
    /// </summary>
    public void OnReactivatedFromCache()
    {
        if (_family != GameFamily.BF5 || _section is not ("步兵档案" or "载具档案")) return;
        var identity = PlayerIdentityService.Resolve(_profile);
        if (GameLoadoutService.GetLoadoutsLastWriteTicks() == _loadoutsTicks
            && string.Equals(identity?.Name ?? "", _resolvedIdentityName, StringComparison.Ordinal))
        {
            return;
        }
        Reload();
    }

    public PlayerProfilePage(
        GameProfile profile,
        GameFamily family,
        string section,
        Action<PlayerIdentity?> onIdentityChanged,
        Action onGoVersionSelect,
        Action onAvatarChanged)
    {
        InitializeComponent();
        _profile = profile;
        _family = family;
        _section = section;
        _onIdentityChanged = onIdentityChanged;
        _onGoVersionSelect = onGoVersionSelect;
        _onAvatarChanged = onAvatarChanged;
        Reload();
    }

    private void Reload()
    {
        var identity = PlayerIdentityService.Resolve(_profile);
        _onIdentityChanged(identity);
        SourceTitle.Text = _family switch
        {
            GameFamily.BF1 => "战地 1 · 档案信息",
            GameFamily.BF5 => "战地 5 · 离线连队档案",
            _ => "战地 2042 · 档案信息",
        };
        SourcePath.Text = identity is null
            ? "未从本机存档读取到玩家 ID"
            : $"玩家 ID：{identity.Name} · {PlayerIdentityService.DescribeSource(identity)}";
        var isBf5 = _family == GameFamily.BF5;
        var bf5Ready = isBf5 && OfflineCompanySetupService.IsReady;
        // 离线连队部署/自检/删除只在「玩家信息」分区显示，其余分区不重复
        HeaderCard.Visibility = _section == "玩家信息" ? Visibility.Visible : Visibility.Collapsed;
        DeployButton.Visibility = isBf5 && !bf5Ready ? Visibility.Visible : Visibility.Collapsed;
        ResetArchiveButton.Visibility = bf5Ready ? Visibility.Visible : Visibility.Collapsed;
        UninstallButton.Visibility = bf5Ready ? Visibility.Visible : Visibility.Collapsed;
        HealthText.Visibility = Visibility.Collapsed;
        RefreshButton.Visibility = isBf5 ? Visibility.Collapsed : Visibility.Visible;
        OpenDirButton.Visibility = isBf5 ? Visibility.Collapsed : (identity is null ? Visibility.Collapsed : Visibility.Visible);
        ExportButton.Visibility = isBf5 ? Visibility.Collapsed : Visibility.Visible;
        GoVersionSelectButton.Visibility = isBf5 ? Visibility.Collapsed : Visibility.Visible;
        SetupStatusText.Visibility = Visibility.Collapsed;

        if (_family == GameFamily.BF5)
        {
            _bf1Snapshot = null;
            RenderBf5(identity);
            return;
        }
        if (_family == GameFamily.BF1)
        {
            _snapshot = null;
            RenderBf1(identity);
            return;
        }

        _snapshot = null;
        _bf1Snapshot = null;
        EmptyCard.Visibility = Visibility.Visible;
        SectionHost.Visibility = Visibility.Collapsed;
        EmptyTitle.Text = "战地 2042 · 展示占位";
        EmptyHint.Text = "战地 2042 目前仅作展示占位，未配置档案读取。切换至战地 1 或战地 5 可查看各自独立档案。";
    }

    private string? Bf1SelectedIdentity =>
        _bf1SelectedFamily == GameFamily.BF1 ? _bf1SelectedIdentity : null;

    private void RenderBf1(PlayerIdentity? identity)
    {
        _bf1Snapshot = Bf1ArchiveService.Load(_profile, Bf1SelectedIdentity ?? identity?.Name);
        SourcePath.Text = _bf1Snapshot is null || !string.IsNullOrWhiteSpace(_bf1Snapshot.Error)
            ? "探测位置：<BF1 游戏目录及一层子目录>\\bf1stats_v2.bin"
            : $"玩家 ID：{_bf1Snapshot.SelectedName ?? identity?.Name ?? "未识别"} · {_bf1Snapshot.SavePath}";

        if (_bf1Snapshot is null || !string.IsNullOrWhiteSpace(_bf1Snapshot.Error) || _bf1Snapshot.Accounts.Count == 0)
        {
            EmptyCard.Visibility = Visibility.Visible;
            SectionHost.Visibility = Visibility.Collapsed;
            EmptyTitle.Text = "未找到 BF1 战绩数据";
            EmptyHint.Text = _bf1Snapshot?.Error
                ?? "未检测到 bf1stats_v2.bin。请在「版本选择」中指定 BF1 游戏目录或存档路径；本页与 BF5 档案相互独立。";
            return;
        }

        var selectedName = _bf1Snapshot.SelectedName;
        if (!string.IsNullOrWhiteSpace(selectedName) &&
            !string.Equals(selectedName, identity?.Name, StringComparison.OrdinalIgnoreCase))
        {
            _onIdentityChanged(new PlayerIdentity(
                _family, selectedName, _bf1Snapshot.SavePath,
                File.Exists(_bf1Snapshot.SavePath) ? File.GetLastWriteTime(_bf1Snapshot.SavePath) : null));
        }

        EmptyCard.Visibility = Visibility.Collapsed;
        SectionHost.Visibility = Visibility.Visible;
        SectionHost.Content = new Bf1ArchiveView().Bind(
            _bf1Snapshot,
            identity,
            AvatarStore.Get(AvatarStore.Load(), _family, selectedName ?? identity?.Name),
            _section,
            cfg =>
            {
                AvatarStore.Set(AvatarStore.Load(), _family, selectedName ?? identity?.Name, cfg);
                _onAvatarChanged();
            },
            accIdentity =>
            {
                _bf1SelectedIdentity = accIdentity;
                _bf1SelectedFamily = GameFamily.BF1;
                Reload();
            },
            Reload);
    }

    private void RenderBf5(PlayerIdentity? identity)
    {
        _loadoutsTicks = GameLoadoutService.GetLoadoutsLastWriteTicks();
        _resolvedIdentityName = identity?.Name ?? "";
        var ready = OfflineCompanySetupService.IsReady;
        var browseOnlyArchive = _section is "步兵档案" or "载具档案";
        if (!ready && !browseOnlyArchive)
        {
            SourcePath.Text = "尚未部署 · 点右侧「部署离线连队」，BFL 会自动从本机正版战地 5 提取所需资源";
            EmptyCard.Visibility = Visibility.Visible;
            SectionHost.Visibility = Visibility.Collapsed;
            EmptyTitle.Text = "离线连队尚未部署";
            EmptyHint.Text = "点击上方「部署离线连队」后，BFL 会自动准备 Frosty SDK、安装游戏内插件，"
                + "并从本机正版战地 5 只读提取官方资料与图标。全程不修改游戏文件；首次约需 1~2 分钟。";
            return;
        }

        // 健康提示只在「玩家信息」分区展示；步兵/载具档案在已就绪时跳过体检（省去同步验证 Python 与统计图标/缓存的开销）。
        if (_section == "玩家信息" || !ready)
        {
            var health = OfflineCompanySetupService.CheckHealth();
            HealthText.Text = ready
                ? health.Summary
                : "离线连队服务未就绪：步兵档案/载具档案仍可只读浏览（上次缓存资料），保存需服务恢复后再用。";
            HealthText.ToolTip = health.Detail;
            HealthText.Visibility = ready && health.Healthy ? Visibility.Collapsed : Visibility.Visible;
        }
        else
        {
            HealthText.Visibility = Visibility.Collapsed;
        }

        var dir = Bf5ArchiveService.ResolveDataDirectory(_profile) ?? Bf5ArchiveService.ResolveDataDirectoryLoose(_profile);
        _snapshot = Bf5ArchiveService.Load(dir, _profile.BaseDirectory);
        SourcePath.Text = _snapshot is null
            ? "探测位置：<游戏目录>\\plugins\\Tonga-Loadout\\data"
            : $"玩家 ID：{identity?.Name ?? "未识别"} · {_snapshot.DataDirectory}";

        var players = _snapshot?.Players ?? [];
        if (players.Count == 0)
        {
            if (browseOnlyArchive)
            {
                _playerName = identity?.Name ?? "玩家";
                SourcePath.Text = "只读浏览模式 · 未检测到 mastery.txt / preset.txt · 玩家：" + _playerName;
                EmptyCard.Visibility = Visibility.Collapsed;
                SectionHost.Visibility = Visibility.Visible;
                SectionHost.Content = _section == "步兵档案"
                    ? MakeSection<ArchiveInfantryView>(v => v.Bind(_profile, _playerName, _snapshot))
                    : MakeSection<ArchiveVehicleView>(v => v.Bind(_profile, _playerName, _snapshot));
                return;
            }
            EmptyCard.Visibility = Visibility.Visible;
            SectionHost.Visibility = Visibility.Collapsed;
            EmptyTitle.Text = "未找到 BF5 离线连队档案";
            EmptyHint.Text = "未检测到 mastery.txt / preset.txt。可在「版本选择」中指定 BF5 游戏目录，"
                + "或在「版本设置 → 概览」中指定存档目录；离线连队数据通常位于 <游戏目录>\\plugins\\Tonga-Loadout\\data。";
            return;
        }

        if (_playerName is null || !players.Any(p => p.Name == _playerName))
        {
            _playerName = players.FirstOrDefault(p => p.Name == identity?.Name)?.Name ?? players[0].Name;
        }
        var player = players.First(p => p.Name == _playerName);
        var kits = _section == "步兵档案" || _section == "载具档案"
            ? new List<Bf5KitInfo>()
            : Bf5ArchiveService.LoadKits(_snapshot!.DataDirectory, _profile.BaseDirectory)
                .Where(k => k.Player == player.Name).ToList();
        var catalog = _section == "武器精通"
            ? Bf5OfficialCatalogService.Resolve(_profile, _snapshot!.DataDirectory)
            : null;

        EmptyCard.Visibility = Visibility.Collapsed;
        SectionHost.Visibility = Visibility.Visible;
        SectionHost.Content = _section switch
        {
            "步兵档案" => MakeSection<ArchiveInfantryView>(v => v.Bind(_profile, player.Name, _snapshot)),
            "载具档案" => MakeSection<ArchiveVehicleView>(v => v.Bind(_profile, player.Name, _snapshot)),
            "武器精通" => MakeSection<ArchiveWeaponMasteryView>(v => v.Bind(player, catalog)),
            "功勋成绩" => MakeSection<ArchiveHonoursView>(v => v.Bind(player, kits, _snapshot)),
            _ => MakeSection<ArchivePlayerInfoView>(v => v.Bind(
                _family,
                identity,
                AvatarStore.Get(AvatarStore.Load(), _family, identity?.Name),
                _snapshot,
                players.Select(p => p.Name).ToList(),
                player.Name,
                cfg =>
                {
                    AvatarStore.Set(AvatarStore.Load(), _family, identity?.Name, cfg);
                    _onAvatarChanged();
                },
                name => { _playerName = name; Reload(); },
                () => Reload())),
        };
    }

    private static UserControl MakeSection<T>(Action<T> bind) where T : UserControl, new()
    {
        var view = new T();
        bind(view);
        return view;
    }

    private async void DeployOfflineCompany_Click(object sender, RoutedEventArgs e)
    {
        DeployButton.IsEnabled = false;
        UninstallButton.IsEnabled = false;
        SetupStatusText.Visibility = Visibility.Visible;
        SetupStatusText.Text = "正在部署离线连队…";
        try
        {
            await OfflineCompanySetupService.PrepareAsync(msg =>
                Dispatcher.BeginInvoke(() => SetupStatusText.Text = msg));
            Reload();
        }
        catch (Exception ex)
        {
            SetupStatusText.Text = "部署未完成：" + ex.Message;
            MessageBox.Show(ex.Message, "部署离线连队", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            DeployButton.IsEnabled = true;
            UninstallButton.IsEnabled = true;
        }
    }

    private void ResetArchive_Click(object sender, RoutedEventArgs e)
    {
        var confirm = MessageBox.Show(
            "确定重置离线连队档案吗？\n\n将清空：武器击杀/爆头（精通）记录、战斗日志、会话状态、自定义配装，之后从 0 重新记录。\n"
            + "资料、图标、游戏插件与游戏本体存档不受影响；重置前会自动备份。",
            "重置档案", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;

        DeployButton.IsEnabled = false;
        ResetArchiveButton.IsEnabled = false;
        UninstallButton.IsEnabled = false;
        var (ok, message) = OfflineCompanySetupService.ResetArchive();
        Reload();
        DeployButton.IsEnabled = true;
        ResetArchiveButton.IsEnabled = true;
        UninstallButton.IsEnabled = true;
        if (ok)
        {
            SetupStatusText.Visibility = Visibility.Visible;
            SetupStatusText.Text = message;
            MessageBox.Show(message, "重置档案", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        else
        {
            SetupStatusText.Visibility = Visibility.Visible;
            SetupStatusText.Text = "重置失败：" + message;
            MessageBox.Show(message, "重置档案", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void UninstallOfflineCompany_Click(object sender, RoutedEventArgs e)
    {
        var confirm = MessageBox.Show(
            "确定删除 BFL 离线连队吗？\n\n将清除 G:\\BFL_Beta\\OfflineCompany 中的资料与图标，并卸载游戏内 Tonga-Loadout 插件；"
            + "玩家档案数据（mastery / preset 等）会保留，之后可重新部署。",
            "删除离线连队", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        DeployButton.IsEnabled = false;
        UninstallButton.IsEnabled = false;
        var (ok, message) = OfflineCompanySetupService.Uninstall();
        Reload();
        if (!ok)
        {
            SetupStatusText.Visibility = Visibility.Visible;
            SetupStatusText.Text = "删除失败：" + message;
            MessageBox.Show(message, "删除离线连队", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        DeployButton.IsEnabled = true;
        UninstallButton.IsEnabled = true;
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => Reload();

    private void GoVersionSelect_Click(object sender, RoutedEventArgs e) => _onGoVersionSelect();

    private void OpenDir_Click(object sender, RoutedEventArgs e)
    {
        var dir = _family == GameFamily.BF1
            ? Path.GetDirectoryName(_bf1Snapshot?.SavePath)
            : _snapshot?.DataDirectory;
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
        }
        catch
        {
            // 资源管理器不可用时忽略
        }
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        if (_snapshot is null || _snapshot.Players.Count == 0) return;
        var dialog = new SaveFileDialog
        {
            Filter = "JSON 文件|*.json",
            FileName = $"bf5-archive-{_playerName ?? "player"}-{DateTime.Now:yyyyMMdd}.json",
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            Bf5ArchiveService.ExportJson(_snapshot, dialog.FileName);
            MessageBox.Show("档案快照已导出，原始存档未做任何改动。", "导出完成", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"导出失败：{ex.Message}", "导出失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
