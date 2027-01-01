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

        if (family == GameFamily.BF2042)
        {
            TitleText.Text = $"{familyName} · 版本设置";
            SubtitleText.Text = "离线补丁版";
            ConfigCard.Visibility = Visibility.Collapsed;
            Bf2042InfoCard.Visibility = Visibility.Visible;
            return;
        }

        var report = VersionScanner.Detect(profile);
        TitleText.Text = $"{familyName} · 概览";
        SubtitleText.Text = report.Game.State == CheckState.Ready
            ? "游戏本体已就绪"
            : "未检测到游戏本体，请到「版本选择」完成目录检测";
        SubtitleText.SetResourceReference(TextBlock.ForegroundProperty,
            report.Game.State == CheckState.Ready ? "TextSecondary" : "Warn");
        LastLaunchText.Text = profile.LastLaunchedAt is { } last
            ? $"上次启动：{last.LocalDateTime:yyyy-MM-dd HH:mm}"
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
            LegacyBasePanel.Visibility = Visibility.Collapsed;
            BaseExeLabel.Text = "DISPATCH 程序（留空自动检测）";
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
        else
        {
            BaseExeLabel.Text = "离线底座程序";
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
