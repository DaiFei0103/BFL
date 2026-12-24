using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using BFL.Services;

namespace BFL.Views;

public partial class LaunchPage : UserControl
{
    private string? _logPath;

    public LaunchPage()
    {
        InitializeComponent();
    }

    public void ShowLaunchResult(LaunchResult result, string familyName, string mode)
    {
        _logPath = result.LogPath;
        StatusDot.Fill = result.Started
            ? new SolidColorBrush(ThemeService.ColorFromHex("#22A06B"))
            : new SolidColorBrush(ThemeService.ColorFromHex("#E0A100"));
        StatusTitle.Text = $"{familyName} · {(result.Started ? "启动成功" : "未能启动")}";
        StatusDetail.Text = $"{mode}模式：{result.Message}";
        LogPathText.Text = result.LogPath is null ? string.Empty : $"日志：{result.LogPath}";
        FeedbackCard.Visibility = Visibility.Visible;
    }

    private void OpenLog_Click(object sender, RoutedEventArgs e)
    {
        if (_logPath is null || !File.Exists(_logPath))
        {
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(_logPath) { UseShellExecute = true });
        }
        catch
        {
            // 无关联程序时忽略
        }
    }
}
