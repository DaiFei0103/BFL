using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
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
        SaveBox.Text = profile.SavePath;
        NotesBox.Text = profile.Notes;
    }

    private void OpenVersionSelect_Click(object sender, RoutedEventArgs e) => _openVersionSelect();

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        _profile.LaunchArguments = ArgsBox.Text.Trim();
        _profile.WorkingDirectory = WorkDirBox.Text.Trim();
        _profile.BaseExecutable = BaseExeBox.Text.Trim();
        _profile.SavePath = SaveBox.Text.Trim();
        _profile.Notes = NotesBox.Text.Trim();
        _onSave(_profile);
        SaveHint.Text = "已保存";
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
            Filter = "可执行文件 (*.exe)|*.exe",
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
