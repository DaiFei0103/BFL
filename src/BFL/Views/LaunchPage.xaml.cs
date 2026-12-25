using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using BFL.Models;
using BFL.Services;

namespace BFL.Views;

public partial class LaunchPage : UserControl
{
    private string? _logPath;
    private string? _botLogPath;
    private GameProfile? _profile;
    private GameFamily _family = GameFamily.BF1;

    public LaunchPage()
    {
        InitializeComponent();
    }

    /// <summary>绑定当前游戏版本，决定是否显示 BF5 离线底座状态卡并刷新运行态。</summary>
    public void Bind(GameProfile profile, GameFamily family)
    {
        _profile = profile;
        _family = family;
        if (family != GameFamily.BF5 || (ResolveLauncher() is null && ResolveBaseDirectory() is null))
        {
            BotCard.Visibility = Visibility.Collapsed;
            return;
        }
        BotCard.Visibility = Visibility.Visible;
        RefreshBotStatus();
    }

    public void ShowLaunchResult(LaunchResult result, string familyName, string mode)
    {
        _logPath = result.LogPath;
        StatusDot.Fill = new SolidColorBrush(ThemeService.ColorFromHex(result.Started ? "#22A06B" : "#E0A100"));
        StatusTitle.Text = $"{familyName} · {(result.Started ? "启动成功" : "未能启动")}";
        StatusDetail.Text = $"{mode}模式：{result.Message}";
        LogPathText.Text = result.LogPath is null ? string.Empty : $"日志：{result.LogPath}";
        FeedbackCard.Visibility = Visibility.Visible;
    }

    /// <summary>启动编排进行中：C 区先显示进度态，结束后由 ShowLaunchResult 覆盖。</summary>
    public void ShowLaunchProgress(string text)
    {
        StatusDot.Fill = new SolidColorBrush(ThemeService.ColorFromHex("#E0A100"));
        StatusTitle.Text = "战地 5 · 正在启动游戏";
        StatusDetail.Text = text;
        LogPathText.Text = string.Empty;
        FeedbackCard.Visibility = Visibility.Visible;
    }

    private void RefreshBotStatus()
    {
        if (_family != GameFamily.BF5)
        {
            return;
        }
        var launcher = ResolveLauncher();
        var pid = LaunchService.IsBaseRunning(launcher);
        BotStatusDot.Fill = new SolidColorBrush(ThemeService.ColorFromHex(pid is null ? "#8A94A6" : "#22A06B"));
        BotStatusText.Text = pid is null ? "当前状态：未运行" : $"当前状态：运行中（PID {pid}）";
        if (launcher is null)
        {
            BotExeText.Text = "启动程序：未找到，请在「版本设置 → 概览」自动检测或手动指定";
        }
        else
        {
            var ext = Path.GetExtension(launcher);
            var scriptNote = string.Equals(ext, ".bat", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(ext, ".cmd", StringComparison.OrdinalIgnoreCase)
                ? "（批处理脚本无法按路径追踪运行态，建议登记 exe）"
                : string.Empty;
            BotExeText.Text = $"启动程序：{launcher}{scriptNote}";
        }
    }

    private string? ResolveBaseDirectory()
    {
        if (_profile is null)
        {
            return null;
        }
        if (!string.IsNullOrWhiteSpace(_profile.BaseDirectory) && Directory.Exists(_profile.BaseDirectory))
        {
            return _profile.BaseDirectory;
        }
        var detected = VersionScanner.Detect(_profile).Base;
        return (detected.State == CheckState.Ready || detected.State == CheckState.Unrecognized)
            && Directory.Exists(detected.Path)
            ? detected.Path
            : null;
    }

    private string? ResolveLauncher()
    {
        if (_profile is null)
        {
            return null;
        }
        var baseDir = ResolveBaseDirectory();
        var gameDir = Path.GetDirectoryName(_profile.GameExecutable);
        return VersionScanner.ResolveBaseLauncher(_family, _profile.BaseExecutable, baseDir, gameDir);
    }

    private void StartBot_Click(object sender, RoutedEventArgs e)
    {
        if (_profile is null)
        {
            return;
        }
        var result = LaunchService.LaunchOfflineBot(_profile);
        _botLogPath = result.LogPath;
        ShowLaunchResult(result, "BF5 离线底座", "离线");
        BotHintText.Text = result.Started ? string.Empty : result.Message;
        RefreshBotStatus();
    }

    private void StopBot_Click(object sender, RoutedEventArgs e)
    {
        LaunchService.StopBase(ResolveLauncher(), out var message);
        BotHintText.Text = message;
        RefreshBotStatus();
    }

    private void OpenBotLog_Click(object sender, RoutedEventArgs e)
    {
        var path = _botLogPath;
        if (path is null || !File.Exists(path))
        {
            path = Directory.Exists(LaunchService.LogDir)
                ? Directory.GetFiles(LaunchService.LogDir, "bf5bot-*.log")
                    .OrderByDescending(File.GetLastWriteTimeUtc)
                    .FirstOrDefault()
                : null;
        }
        OpenFile(path);
    }

    private void OpenLog_Click(object sender, RoutedEventArgs e) => OpenFile(_logPath);

    private static void OpenFile(string? path)
    {
        if (path is null || !File.Exists(path))
        {
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch
        {
            // 无关联程序时忽略
        }
    }
}
