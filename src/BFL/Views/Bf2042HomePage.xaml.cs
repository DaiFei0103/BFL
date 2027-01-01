using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using BFL.Models;
using BFL.Services.Bf2042;

namespace BFL.Views;

/// <summary>战地 2042 简洁离线启动主页：只展示补丁/服务状态并提供直接启动，复杂配置留在版本选择页。</summary>
public partial class Bf2042HomePage : UserControl
{
    private readonly Action _launchAction;
    private readonly Action _openPatchSettings;
    private readonly DispatcherTimer _timer;
    private GameProfile? _profile;
    private bool _checking;

    public Bf2042HomePage(Action launchAction, Action openPatchSettings)
    {
        InitializeComponent();
        _launchAction = launchAction;
        _openPatchSettings = openPatchSettings;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _timer.Tick += (_, _) => _ = RefreshAsync();
        Loaded += (_, _) =>
        {
            _timer.Start();
            _ = RefreshAsync();
        };
        Unloaded += (_, _) => _timer.Stop();
    }

    public void Bind(GameProfile profile)
    {
        _profile = profile;
        // 先用本地磁盘状态即时填充，避免异步探测回来前字段为空白或闪烁
        FillSync();
    }

    public void ShowFeedback(bool ok, string message)
    {
        FeedbackText.Text = message;
        FeedbackText.SetResourceReference(ForegroundProperty, ok ? "TextSecondary" : "Warn");
    }

    private void FillSync()
    {
        string? gameDir = Bf2042PatchService.ResolveGameDir(_profile?.GameExecutable);
        GameDirText.Text = string.IsNullOrWhiteSpace(gameDir) ? "未找到游戏目录（请到「版本选择」指定）" : gameDir;
        GameDirText.ToolTip = gameDir;

        bool patchPresent = !string.IsNullOrWhiteSpace(gameDir) &&
                            File.Exists(Path.Combine(gameDir, Bf2042PatchService.PatchExeName));
        PatchStatusText.Text = patchPresent ? "已部署" : "未部署";
        PatchStatusText.SetResourceReference(ForegroundProperty, patchPresent ? "TextPrimary" : "TextSecondary");
        GoDeployButton.Visibility = patchPresent ? Visibility.Collapsed : Visibility.Visible;

        VersionText.Text = patchPresent
            ? FileVersion(Path.Combine(gameDir!, Bf2042PatchService.PatchExeName))
            : FileVersion(string.IsNullOrWhiteSpace(gameDir) ? "" : Path.Combine(gameDir, "BF2042.exe"));
    }

    private static string FileVersion(string exe)
    {
        try
        {
            if (!File.Exists(exe)) return "-";
            return System.Diagnostics.FileVersionInfo.GetVersionInfo(exe).FileVersion?.Replace(",", ".") ?? "-";
        }
        catch
        {
            return "-";
        }
    }

    private async Task RefreshAsync()
    {
        if (_checking || !IsLoaded) return;
        _checking = true;
        try
        {
            FillSync();
            string? gameDir = Bf2042PatchService.ResolveGameDir(_profile?.GameExecutable);
            if (string.IsNullOrWhiteSpace(gameDir)) return;
            var status = await Bf2042PatchService.InspectStatusAsync(gameDir, Bf2042PatchService.DefaultApiPort);
            ApiStatusText.Text = status.ApiOnline ? "运行中" : "未运行（进游戏后开启）";
            ApiStatusText.SetResourceReference(ForegroundProperty, status.ApiOnline ? "TextPrimary" : "TextSecondary");
        }
        catch
        {
            // 探测失败保持当前显示，不打扰界面
        }
        finally
        {
            _checking = false;
        }
    }

    private void LaunchButton_Click(object sender, RoutedEventArgs e) => _launchAction();

    private void OpenPatchSettings_Click(object sender, RoutedEventArgs e) => _openPatchSettings();

    private void RefreshButton_Click(object sender, RoutedEventArgs e) => _ = RefreshAsync();
}
