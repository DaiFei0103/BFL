using System.IO;
using System.Windows;
using System.Windows.Controls;
using BFL.Models;
using BFL.Services;

namespace BFL.Views;

/// <summary>编辑「版本选择」当前所选版本的启动与路径配置。</summary>
public partial class ProfileSettingsPage : UserControl
{
    private readonly GameFamily _family;
    private readonly GameProfile _profile;
    private readonly Action<GameProfile> _onSave;
    private readonly Action _openVersionSelect;

    public ProfileSettingsPage(GameFamily family, GameProfile profile,
        Action<GameProfile> onSave, Action openVersionSelect)
    {
        InitializeComponent();
        _family = family;
        _profile = profile;
        _onSave = onSave;
        _openVersionSelect = openVersionSelect;

        FamilyTitle.Text = family switch
        {
            GameFamily.BF1 => "战地 1 · 版本设置",
            GameFamily.BF5 => "战地 5 · 版本设置",
            GameFamily.BF4 => "战地 4 · 展示占位",
            _ => "版本设置",
        };

        if (family == GameFamily.BF4)
        {
            StatusLine.Visibility = Visibility.Collapsed;
            PathLine.Visibility = Visibility.Collapsed;
            SettingsCard.Visibility = Visibility.Collapsed;
            PlaceholderCard.Visibility = Visibility.Visible;
            return;
        }

        var report = VersionScanner.Detect(profile);
        StatusLine.Text = report.Game.State == CheckState.Ready
            ? $"游戏本体：{report.Game.Message}"
            : "游戏本体：未就绪，请先到「版本选择」完成检测与导入。";
        PathLine.Text = string.IsNullOrWhiteSpace(report.Game.Path)
            ? "安装目录：未指定"
            : $"安装目录：{report.Game.Path}";

        ArgsBox.Text = profile.LaunchArguments;
        WorkDirBox.Text = profile.WorkingDirectory;
        BaseExeBox.Text = profile.BaseExecutable;
        SaveBox.Text = profile.SavePath;
        NotesBox.Text = profile.Notes;
    }

    private void OpenVersionSelect_Click(object sender, RoutedEventArgs e) => _openVersionSelect();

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
}
