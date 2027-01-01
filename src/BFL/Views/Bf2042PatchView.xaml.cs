using System.IO;
using System.Windows;
using System.Windows.Controls;
using BFL.Models;
using BFL.Services;
using BFL.Services.Bf2042;
using Microsoft.Win32;

namespace BFL.Views;

/// <summary>战地 2042 离线补丁一键部署 / 卸载面板（置于「版本选择」页，替换原展示占位卡）。</summary>
public partial class Bf2042PatchView : UserControl
{
    private readonly GameProfile _profile;
    private readonly Action<GameProfile> _onProfileChanged;
    private bool _initialized;
    private bool _busy;
    private CancellationTokenSource? _pollCts;

    public Bf2042PatchView(GameProfile profile, Action<GameProfile> onProfileChanged)
    {
        InitializeComponent();
        _profile = profile;
        _onProfileChanged = onProfileChanged;
        Loaded += OnLoaded;
        Unloaded += (_, _) => _pollCts?.Cancel();
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_initialized) return;
        _initialized = true;

        string? gameDir = Bf2042PatchService.ResolveGameDir(_profile.GameExecutable);
        GameDirBox.Text = gameDir ?? "";
        RescanZipsInternal(preselectExisting: true);

        // 预填非密码项
        if (!string.IsNullOrEmpty(gameDir) && File.Exists(Path.Combine(gameDir, "Config.txt")))
        {
            var cfg = Bf2042PatchService.ReadConfigFromGameDir(gameDir);
            EmailBox.Text = cfg.EaEmail == "YOUR_EA_MAIL" ? "" : cfg.EaEmail;
            PlayerNameBox.Text = cfg.PlayerName;
            SelectFreq(cfg.ServerFrequency <= 0 ? 45 : cfg.ServerFrequency);
        }
        else if (string.IsNullOrWhiteSpace(PlayerNameBox.Text))
        {
            PlayerNameBox.Text = "BFL_Player";
        }

        await RefreshStatusAsync(silent: true);
    }

    private void SelectFreq(int freq)
    {
        int index = freq <= 30 ? 0 : freq >= 60 ? 2 : 1;
        FreqBox.SelectedIndex = index;
    }

    private string CurrentGameDir => GameDirBox.Text.Trim();

    private string CurrentZip => (PackageBox.SelectedItem as string) ?? PackageBox.Text.Trim();

    private Bf2042ConfigValues ReadFormConfig() => new()
    {
        EaEmail = EmailBox.Text.Trim(),
        EaPassword = PasswordBox.Password,
        PlayerName = PlayerNameBox.Text.Trim(),
        ServerFrequency = FreqBox.SelectedIndex == 0 ? 30 : FreqBox.SelectedIndex == 2 ? 60 : 45,
        DisablePreRound = DisablePreRoundCheck.IsChecked == true,
        NoInteractivityTimeout = "0",
    };

    // ---------------- 压缩包识别 ----------------

    private void RescanZipsInternal(bool preselectExisting)
    {
        string? previous = preselectExisting ? CurrentZip : null;
        PackageBox.Items.Clear();
        IReadOnlyList<Bf2042PackageInfo> found = Bf2042PatchService.DiscoverPackages();
        foreach (var p in found) PackageBox.Items.Add(p.ZipPath);

        if (!string.IsNullOrEmpty(previous))
        {
            PackageBox.SelectedItem = previous;
            PackageBox.Text = previous;
        }
        else if (PackageBox.Items.Count > 0)
        {
            PackageBox.SelectedIndex = 0;
        }
        else if (!string.IsNullOrWhiteSpace(previous))
        {
            PackageBox.Text = previous;
        }
        UpdatePackagePreview();
    }

    private void UpdatePackagePreview()
    {
        string zip = CurrentZip;
        if (string.IsNullOrWhiteSpace(zip) || !File.Exists(zip))
        {
            PackageInfoText.Text = string.IsNullOrWhiteSpace(zip)
                ? "未找到补丁压缩包，可点「浏览 zip…」选择。"
                : $"压缩包不存在：{zip}";
            VersionWarnText.Visibility = Visibility.Collapsed;
            return;
        }

        try
        {
            var pkg = Bf2042PatchService.InspectPackage(zip);
            if (!pkg.IsValidPatch)
            {
                PackageInfoText.Text = $"未通过校验：{pkg.ZipFileName} 内缺少 BF2042_NO_EA_DRM.exe 或 dinput8.dll / 2042LSX.dll。请确认选的是 2042 离线补丁包。";
                VersionWarnText.Visibility = Visibility.Collapsed;
                return;
            }

            PackageInfoText.Text = $"{pkg.ZipFileName} · {pkg.FileCount} 个文件 · {pkg.ZipSizeBytes / 1024.0 / 1024.0:0.0} MB";
            PackageInfoText.ToolTip = $"完整路径：{zip}\n标称兼容版本：{pkg.CompatVersionFromReadme}";

            string gameVer = GetRetailVersionShort(CurrentGameDir);
            if (!string.IsNullOrEmpty(gameVer) &&
                !gameVer.StartsWith(pkg.CompatVersionFromReadme, StringComparison.OrdinalIgnoreCase) &&
                pkg.CompatVersionFromReadme != gameVer)
            {
                VersionWarnText.Text = $"补丁标称兼容 {pkg.CompatVersionFromReadme}，本机游戏为 {gameVer}（补丁独立运行，不覆盖正版 exe）。";
                VersionWarnText.ToolTip = "补丁主程序为独立的 BF2042_NO_EA_DRM.exe，不会覆盖正版 BF2042.exe，可随时一键卸载还原。";
                VersionWarnText.Visibility = Visibility.Visible;
            }
            else
            {
                VersionWarnText.Visibility = Visibility.Collapsed;
            }
        }
        catch (Exception ex)
        {
            PackageInfoText.Text = $"读取压缩包失败：{ex.Message}";
            VersionWarnText.Visibility = Visibility.Collapsed;
        }
    }

    private static string GetRetailVersionShort(string gameDir)
    {
        try
        {
            string exe = Path.Combine(gameDir, Bf2042PatchService.RetailExeName);
            if (!File.Exists(exe)) return "";
            string? v = System.Diagnostics.FileVersionInfo.GetVersionInfo(exe).FileVersion;
            return string.IsNullOrWhiteSpace(v) ? "" : v.Replace(",", ".").Replace(" ", "");
        }
        catch { return ""; }
    }

    // ---------------- 状态刷新 ----------------

    private async Task RefreshStatusAsync(bool silent)
    {
        string dir = CurrentGameDir;
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
        {
            StateBadgeText.Text = "未找到目录";
            StateText.Text = "未找到游戏安装目录";
            StateDetailText.Text = "请点「自动查找」或「浏览…」选择包含 BF2042.exe 的目录。";
            return;
        }

        // 先用磁盘状态同步填充，避免异步探测期间一直停在「-」
        bool diskExe = File.Exists(Path.Combine(dir, Bf2042PatchService.PatchExeName));
        StateText.Text = diskExe ? "已部署离线补丁" : "未部署（官方正版）";
        StateDetailText.Text = diskExe ? "BF2042_NO_EA_DRM.exe 就绪" : "";
        StateBadgeText.Text = diskExe ? "已部署" : "未部署";

        if (!int.TryParse(ApiPortBox.Text.Trim(), out int port) || port <= 0 || port > 65535)
            port = Bf2042PatchService.DefaultApiPort;

        var s = await Bf2042PatchService.InspectStatusAsync(dir, port);
        StateText.Text = s.PatchExePresent ? "已部署离线补丁" : "未部署（官方正版）";
        StateDetailText.Text = s.PatchExePresent ? $"补丁主程序版本 {s.PatchExeVersion}" : "";

        StateBadgeText.Text = s.PatchExePresent ? "已部署" : "未部署";

        string patchVerNote = s.PatchExePresent ? $" · 补丁 {s.PatchExeVersion}" : "";
        GameVersionText.Text = $"官方版本 {s.GameVersion}{patchVerNote}";
        RegistryStateText.Text = s.RegistryBlockActive ? "已拦截 EA App 拉起" : "未拦截（正常正版状态）";
        RegistryStateText.SetResourceReference(ForegroundProperty, s.RegistryBlockActive ? "TextPrimary" : "TextSecondary");
        RegistryStateText.ToolTip = $"当前 ClientPath：{s.CurrentClientPath ?? "空"}\n{s.RegistryText}";
        ApiStateText.Text = s.ApiOnline ? "运行中" : "未就绪（进游戏后开启）";
        ApiStateText.ToolTip = $"127.0.0.1:{s.ApiPort}";

        // 若 Config.txt 已有非占位账号而输入框为空，保持留空语义即可；此处不覆盖用户正在输入的内容
        OpenControllerButton.IsEnabled = s.ControllerPresent && !_busy;
        SaveConfigButton.IsEnabled = s.PatchExePresent && !_busy;
        LaunchButton.IsEnabled = s.PatchExePresent && !_busy;
        UninstallButton.IsEnabled = (s.PatchExePresent || s.HasBflManifest) && !_busy;
        InstallButton.IsEnabled = !_busy;
        RepairRegButton.IsEnabled = !_busy;
    }

    // ---------------- 事件 ----------------

    private void AutoFindGame_Click(object sender, RoutedEventArgs e)
    {
        string? dir = Bf2042PatchService.ResolveGameDir();
        if (dir is null)
        {
            MessageBox.Show(Window.GetWindow(this), "未自动找到战地 2042，请点击「浏览…」手动选择包含 BF2042.exe 的游戏目录。", "战地 2042", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        GameDirBox.Text = dir;
        SaveGameDirToProfile(dir);
        UpdatePackagePreview();
        _ = RefreshStatusAsync(silent: true);
    }

    private void BrowseGame_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择战地 2042 官方主程序 BF2042.exe",
            Filter = "BF2042 主程序 (BF2042.exe)|BF2042.exe;bf2042.exe|可执行文件 (*.exe)|*.exe",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog() != true) return;
        string? dir = Path.GetDirectoryName(dialog.FileName);
        if (string.IsNullOrEmpty(dir)) return;
        GameDirBox.Text = dir;
        SaveGameDirToProfile(dir);
        UpdatePackagePreview();
        _ = RefreshStatusAsync(silent: true);
    }

    private void SaveGameDirToProfile(string gameDir)
    {
        _profile.GameExecutable = Path.Combine(gameDir, Bf2042PatchService.RetailExeName);
        _profile.GamePathManual = true;
        _onProfileChanged(_profile);
    }

    private void RescanZips_Click(object sender, RoutedEventArgs e) => RescanZipsInternal(preselectExisting: true);

    private void BrowseZip_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择 2042 离线补丁压缩包",
            Filter = "ZIP 压缩包 (*.zip)|*.zip",
            CheckFileExists = true,
        };
        string initial = CurrentZip;
        if (!string.IsNullOrWhiteSpace(initial) && File.Exists(initial))
            dialog.InitialDirectory = Path.GetDirectoryName(initial);
        else if (Directory.Exists(@"G:\bfBot"))
            dialog.InitialDirectory = @"G:\bfBot";

        if (dialog.ShowDialog() != true) return;
        if (!PackageBox.Items.Contains(dialog.FileName)) PackageBox.Items.Add(dialog.FileName);
        PackageBox.SelectedItem = dialog.FileName;
        PackageBox.Text = dialog.FileName;
        UpdatePackagePreview();
    }

    private void PackageBox_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdatePackagePreview();
    private void PackageBox_DropDownClosed(object sender, EventArgs e) => UpdatePackagePreview();
    private void PackageBox_LostFocus(object sender, RoutedEventArgs e) => UpdatePackagePreview();

    private async void Install_Click(object sender, RoutedEventArgs e)
    {
        string dir = CurrentGameDir;
        string zip = CurrentZip;
        if (string.IsNullOrWhiteSpace(dir) || !File.Exists(Path.Combine(dir, Bf2042PatchService.RetailExeName)))
        {
            MessageBox.Show(Window.GetWindow(this), "请先指定正确的战地 2042 游戏目录（需包含 BF2042.exe）。", "参数检查", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (string.IsNullOrWhiteSpace(zip) || !File.Exists(zip))
        {
            MessageBox.Show(Window.GetWindow(this), "请先选择有效的离线补丁 zip 压缩包。", "参数检查", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        SaveGameDirToProfile(dir);
        var options = new Bf2042InstallOptions
        {
            GameDir = dir,
            ZipPath = zip,
            Config = ReadFormConfig(),
            ApplyRegistry = true,
        };

        await RunBusyAsync("正在部署补丁，请留意可能的 UAC 管理员确认弹窗…", progress =>
            Bf2042PatchService.InstallAsync(options, progress), ok =>
            {
                string patchExe = Path.Combine(dir, Bf2042PatchService.PatchExeName);
                if (File.Exists(patchExe))
                {
                    _profile.BaseExecutable = patchExe;
                    _onProfileChanged(_profile);
                }
            });
    }

    private async void SaveConfig_Click(object sender, RoutedEventArgs e)
    {
        string dir = CurrentGameDir;
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
        var cfg = ReadFormConfig();
        await RunBusyAsync("正在写入 Config.txt 与 Win32Game.cfg…", null, null, () =>
        {
            Bf2042PatchService.WriteConfigFiles(dir, cfg);
            return new Bf2042OperationResult
            {
                Success = true,
                Message = "已保存账号/参数到游戏目录（Config.txt 与 Win32Game.cfg）。若游戏已启动，重启游戏或重新开局后生效。",
            };
        });
    }

    private async void RepairReg_Click(object sender, RoutedEventArgs e)
    {
        await RunBusyAsync("正在请求管理员权限导入防 EA App 注册表…", progress =>
            Bf2042PatchService.RepairRegistryAsync(progress), null);
    }

    private async void Uninstall_Click(object sender, RoutedEventArgs e)
    {
        string dir = CurrentGameDir;
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
        var owner = Window.GetWindow(this);

        bool confirm = MessageBox.Show(owner,
            "确定要卸载 2042 离线补丁并回到官方正版吗？\n\n" +
            "BFL 将执行：\n" +
            "• 删除本次安装新增的补丁文件（严格按安装清单，不动其它文件）\n" +
            "• 恢复被覆盖文件的原始备份\n" +
            "• 若防 EA App 注册表仍是 BFL 写入的值，将还原为安装前的值（可能弹一次 UAC 确认）\n\n" +
            "正版 BF2042.exe 与 Data/Patch 全程未被修改，卸载后直接恢复官方状态。\n" +
            "请先确保游戏已完全退出。是否继续？",
            "卸载补丁 · 回到官方正版", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
        if (!confirm) return;

        try
        {
            await RunBusyAsync("正在卸载补丁并恢复官方文件…", progress =>
                Bf2042PatchService.UninstallAsync(dir, forceWithoutManifest: false, restoreRegistry: true, progress), null);
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("没有匹配的 BFL 安装记录"))
        {
            bool force = MessageBox.Show(owner,
                "当前目录没有 BFL 的安装备份记录（补丁可能是之前手动解压进去的）。\n\n" +
                "可以按补丁标准文件清单删除这 10 个补丁文件（2042LSX.dll、BF2042Controller.exe、BF2042_NO_EA_DRM.exe、" +
                "Config.txt、Win32Game.cfg、_FUCK_EA_App.reg、说明文档、dinput8.dll、dinput8_org.dll），并清理防 EA App 注册表。\n" +
                "注意：因为没有安装前备份，若其中有文件曾覆盖过官方同名文件则无法恢复（官方原版目录本不含这些文件）。\n\n是否继续？",
                "无记录卸载确认", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;
            if (!force) return;

            await RunBusyAsync("正在按标准清单清理补丁文件…", progress =>
                Bf2042PatchService.UninstallAsync(dir, forceWithoutManifest: true, restoreRegistry: true, progress), null);
        }
    }

    private void Launch_Click(object sender, RoutedEventArgs e)
    {
        string dir = CurrentGameDir;
        var owner = Window.GetWindow(this);
        try
        {
            var cfg = Bf2042PatchService.ReadConfigFromGameDir(dir);
            if (string.IsNullOrWhiteSpace(cfg.EaEmail) || string.Equals(cfg.EaEmail, "YOUR_EA_MAIL", StringComparison.OrdinalIgnoreCase))
            {
                bool go = MessageBox.Show(owner,
                    "Config.txt 里的 EA 账号（登录邮箱）目前还是默认占位符，获取 Denuvo token 可能会失败。\n\n" +
                    "建议先在上面填好真实 EA 账号（邮箱）/密码并点「保存账号/参数到游戏」（或点「一键部署补丁」时一起写入）。\n\n仍要立即启动吗？",
                    "EA 账号未填写", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;
                if (!go)
                {
                    EmailBox.Focus();
                    return;
                }
            }

            Bf2042PatchService.LaunchPatchGame(dir);
            ShowResult(true, "已启动 BF2042_NO_EA_DRM.exe。首次启动需联网获取 token，请稍候进入游戏初始设置界面。", []);
            StartApiPolling();
        }
        catch (Exception ex)
        {
            ShowResult(false, $"启动失败：{ex.Message}", []);
        }
    }

    private void OpenController_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Bf2042PatchService.LaunchOfficialController(CurrentGameDir);
            ShowResult(true, "已打开官方控制器（备用）。注意其默认 API 端口需与游戏一致（20721），需进入游戏初始设置界面后操作。", []);
        }
        catch (Exception ex)
        {
            ShowResult(false, $"打开官方控制器失败：{ex.Message}", []);
        }
    }

    private async void RefreshStatus_Click(object sender, RoutedEventArgs e) => await RefreshStatusAsync(silent: false);

    // ---------------- 通用忙碌执行与轮询 ----------------

    private async Task RunBusyAsync(
        string busyText,
        Func<IProgress<string>, Task<Bf2042OperationResult>>? taskWithProgress,
        Action<bool>? onDone,
        Func<Bf2042OperationResult>? syncWork = null)
    {
        if (_busy) return;
        _busy = true;
        _pollCts?.Cancel();
        SetButtonsEnabled(false);
        BusyBar.Visibility = Visibility.Visible;
        ProgressText.Visibility = Visibility.Visible;
        ProgressText.Text = busyText;
        ResultBorder.Visibility = Visibility.Collapsed;

        try
        {
            var progress = new Progress<string>(msg => ProgressText.Text = msg);
            Bf2042OperationResult result = syncWork is not null
                ? await Task.Run(syncWork)
                : await taskWithProgress!(progress);

            ProgressText.Text = string.IsNullOrEmpty(result.Message) ? "" : result.Message;
            var lines = new List<string>();
            lines.AddRange(result.Steps);
            lines.AddRange(result.Warnings.Select(w => "注意：" + w));
            ShowResult(result.Warnings.Count == 0, result.Message, lines);
            onDone?.Invoke(result.Success);
        }
        catch (Exception ex)
        {
            ProgressText.Text = "操作未完成：" + ex.Message;
            ShowResult(false, "操作未完成：" + ex.Message, []);
        }
        finally
        {
            _busy = false;
            BusyBar.Visibility = Visibility.Collapsed;
            ProgressText.Visibility = string.IsNullOrWhiteSpace(ProgressText.Text) ? Visibility.Collapsed : Visibility.Visible;
            await RefreshStatusAsync(silent: true);
        }
    }

    private void SetButtonsEnabled(bool enabled)
    {
        InstallButton.IsEnabled = enabled;
        SaveConfigButton.IsEnabled = enabled;
        RepairRegButton.IsEnabled = enabled;
        UninstallButton.IsEnabled = enabled;
        LaunchButton.IsEnabled = enabled;
        OpenControllerButton.IsEnabled = enabled;
    }

    private void ShowResult(bool ok, string summary, IEnumerable<string> lines)
    {
        ResultBorder.Visibility = Visibility.Visible;
        ResultSummaryText.Text = summary;
        ResultStepsText.Text = string.Join("\n", lines);
        ResultSummaryText.SetResourceReference(ForegroundProperty, ok ? "TextPrimary" : "Warn");
    }

    private void StartApiPolling()
    {
        _pollCts?.Cancel();
        var cts = new CancellationTokenSource();
        _pollCts = cts;
        _ = Task.Run(async () =>
        {
            for (int i = 0; i < 18; i++)
            {
                try { await Task.Delay(5000, cts.Token); }
                catch (OperationCanceledException) { return; }
                try
                {
                    await Dispatcher.InvokeAsync(async () =>
                    {
                        if (!_busy) await RefreshStatusAsync(silent: true);
                    });
                    bool online = await Bf2042PatchService.ProbeApiAsync();
                    if (online) return;
                }
                catch { return; }
            }
        });
    }
}
