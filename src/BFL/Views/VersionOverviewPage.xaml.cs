using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using BFL.Models;
using BFL.Services;

namespace BFL.Views;

/// <summary>版本概览：快捷文件夹与启动摘要，不重复路径编辑和目录检测。</summary>
public partial class VersionOverviewPage : UserControl
{
    private readonly GameProfile _profile;
    private readonly string _familyName;

    public VersionOverviewPage(GameFamily family, string familyName, GameProfile profile)
    {
        InitializeComponent();
        _profile = profile;
        _familyName = familyName;

        if (family == GameFamily.BF4)
        {
            TitleText.Text = "战地 4 · 展示占位";
            SubtitleText.Text = "该游戏目前仅作展示占位，暂不提供概览与快捷文件夹。";
            LaunchInfoText.Visibility = Visibility.Collapsed;
            LastLaunchText.Visibility = Visibility.Collapsed;
            return;
        }

        var report = VersionScanner.Detect(profile);
        TitleText.Text = $"{familyName} · 概览";
        SubtitleText.Text = report.Game.State == CheckState.Ready
            ? "游戏本体已就绪，可通过下方快捷方式直达常用目录；路径调整请到「设置」与「版本选择」。"
            : "尚未检测到游戏本体，请先到「版本选择」完成目录检测与导入。";
        LaunchInfoText.Text = $"启动参数：{(string.IsNullOrWhiteSpace(profile.LaunchArguments) ? "（默认）" : profile.LaunchArguments)}"
            + $"　|　离线底座启动程序：{(string.IsNullOrWhiteSpace(profile.BaseExecutable) ? "（使用游戏主程序）" : Path.GetFileName(profile.BaseExecutable))}";
        LastLaunchText.Text = profile.LastLaunchedAt is { } last
            ? $"上次启动：{last.LocalDateTime:yyyy-MM-dd HH:mm:ss}"
            : "上次启动：暂无记录";
    }

    private void OpenGameDir_Click(object sender, RoutedEventArgs e) =>
        OpenDir(Path.GetDirectoryName(_profile.GameExecutable));

    private void OpenBaseDir_Click(object sender, RoutedEventArgs e) => OpenDir(_profile.BaseDirectory);

    private void OpenSaveDir_Click(object sender, RoutedEventArgs e)
    {
        var save = _profile.SavePath;
        if (string.IsNullOrWhiteSpace(save))
        {
            var detected = VersionScanner.ProbeSaveData(_profile.Family, null);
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
