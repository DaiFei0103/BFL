using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BFL.Models;
using BFL.Services;

namespace BFL.Views;

/// <summary>版本设置 → Mod 管理：方案登记、冲突预览、备份部署与一键回退。</summary>
public partial class ModManagerPage : UserControl
{
    private static readonly Style SubtleButtonStyle = Application.Current.Resources["SubtleButton"] as Style
        ?? new Style(typeof(Button));

    private readonly GameProfile _profile;
    private readonly ModState _modState;
    private readonly Action _onChanged;
    private string? _editingId;

    public ModManagerPage(GameProfile profile, ModState modState, Action onChanged)
    {
        InitializeComponent();
        _profile = profile;
        _modState = modState;
        _onChanged = onChanged;
        Refresh();
    }

    private void Refresh()
    {
        PackagesList.Children.Clear();
        var packages = _modState.Packages
            .Where(p => p.ProfileId == _profile.Id)
            .ToList();
        EmptyHint.Visibility = packages.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var package in packages)
        {
            PackagesList.Children.Add(BuildPackageCard(package, packages));
        }
    }

    private Border BuildPackageCard(ModPackage package, IReadOnlyList<ModPackage> packages)
    {
        var card = new Border { Style = (Style)FindResource("Card"), Margin = new Thickness(0, 0, 0, 14) };
        var stack = new StackPanel();

        var header = new Grid { Margin = new Thickness(0, 0, 0, 4) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = new TextBlock
        {
            Text = package.Name,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        title.SetResourceReference(ForegroundProperty, "TextPrimary");
        Grid.SetColumn(title, 0);
        header.Children.Add(title);

        var enableBox = new CheckBox
        {
            Content = "启用",
            IsChecked = package.Enabled,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0),
            Cursor = Cursors.Hand,
        };
        enableBox.SetResourceReference(ForegroundProperty, "TextSecondary");
        enableBox.Checked += (_, _) => SetEnabled(package, true);
        enableBox.Unchecked += (_, _) => SetEnabled(package, false);
        Grid.SetColumn(enableBox, 1);
        header.Children.Add(enableBox);
        stack.Children.Add(header);

        var status = new TextBlock
        {
            Text = package.DeployedFiles.Count > 0
                ? $"已部署 {package.DeployedFiles.Count} 个文件 · {package.DeployedAt?.LocalDateTime:yyyy-MM-dd HH:mm}"
                : "未部署",
            FontSize = 12,
            Margin = new Thickness(0, 4, 0, 0),
            TextWrapping = TextWrapping.Wrap,
        };
        status.SetResourceReference(ForegroundProperty, "TextSecondary");
        stack.Children.Add(status);

        stack.Children.Add(InfoLine($"来源：{package.SourcePath}"));
        stack.Children.Add(InfoLine($"目标：{package.TargetDirectory}"));

        var notice = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 0),
            Visibility = Visibility.Collapsed,
        };
        notice.SetResourceReference(ForegroundProperty, "TextSecondary");
        stack.Children.Add(notice);

        var buttons = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        var previewBtn = new Button { Content = "预览", Style = SubtleButtonStyle, Margin = new Thickness(0, 0, 8, 6) };
        var deployBtn = new Button { Content = "部署", Style = SubtleButtonStyle, Margin = new Thickness(0, 0, 8, 6) };
        var rollbackBtn = new Button
        {
            Content = "回退",
            Style = SubtleButtonStyle,
            Margin = new Thickness(0, 0, 8, 6),
            IsEnabled = package.DeployedFiles.Count > 0 || !string.IsNullOrWhiteSpace(package.BackupDirectory),
        };
        var editBtn = new Button
        {
            Content = "编辑",
            Style = SubtleButtonStyle,
            Margin = new Thickness(0, 0, 8, 6),
            IsEnabled = package.DeployedFiles.Count == 0 && string.IsNullOrWhiteSpace(package.BackupDirectory),
            ToolTip = "已部署方案请先回退再编辑",
        };
        var openBtn = new Button { Content = "打开目录", Style = SubtleButtonStyle, Margin = new Thickness(0, 0, 8, 6) };
        var deleteBtn = new Button { Content = "删除方案", Style = SubtleButtonStyle, Margin = new Thickness(0, 0, 8, 6) };
        var forceBtn = new Button
        {
            Content = "仍然部署",
            Style = SubtleButtonStyle,
            Margin = new Thickness(0, 0, 8, 6),
            Visibility = Visibility.Collapsed,
        };

        previewBtn.Click += (_, _) => ShowPreview(package, notice, forceBtn);
        deployBtn.Click += (_, _) => Deploy(package, notice, forceBtn, allowConflict: false);
        forceBtn.Click += (_, _) => Deploy(package, notice, forceBtn, allowConflict: true);
        rollbackBtn.Click += (_, _) => Rollback(package);
        editBtn.Click += (_, _) => EditPackage(package);
        openBtn.Click += (_, _) => OpenDirectory(package.TargetDirectory);
        deleteBtn.Click += (_, _) => Delete(package);

        foreach (var button in new[] { previewBtn, deployBtn, rollbackBtn, editBtn, openBtn, deleteBtn, forceBtn })
        {
            buttons.Children.Add(button);
        }
        stack.Children.Add(buttons);
        card.Child = stack;
        return card;
    }

    private static TextBlock InfoLine(string text)
    {
        var block = new TextBlock
        {
            Text = text,
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 0),
        };
        block.SetResourceReference(ForegroundProperty, "TextSecondary");
        return block;
    }

    private void SetEnabled(ModPackage package, bool enabled)
    {
        package.Enabled = enabled;
        _onChanged();
        Refresh();
    }

    private void ShowPreview(ModPackage package, TextBlock notice, Button forceBtn)
    {
        var ops = ModDeploymentService.Preview(package, _modState.Packages);
        var add = ops.Count(o => o.Action == "新增");
        var overwrite = ops.Count(o => o.Action == "覆盖");
        var conflicts = ops.Where(o => o.ConflictWith is not null)
            .Select(o => o.ConflictWith!)
            .Distinct()
            .ToList();
        notice.Text = $"预览：共 {ops.Count} 个文件（新增 {add}、覆盖 {overwrite}）"
            + (conflicts.Count > 0 ? $"；与「{string.Join("、", conflicts)}」存在路径冲突" : "；无冲突");
        notice.Visibility = Visibility.Visible;
        forceBtn.Visibility = conflicts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Deploy(ModPackage package, TextBlock notice, Button forceBtn, bool allowConflict)
    {
        var result = ModDeploymentService.Deploy(package, _modState.Packages, allowConflict);
        if (!result.Success)
        {
            notice.Text = result.Message;
            notice.Visibility = Visibility.Visible;
            forceBtn.Visibility = result.Message.Contains("冲突") ? Visibility.Visible : Visibility.Collapsed;
            return;
        }
        package.DeployedFiles = result.DeployedFiles?.ToList() ?? [];
        package.BackupDirectory = result.BackupDirectory;
        package.DeployedAt = DateTimeOffset.Now;
        _onChanged();
        Refresh();
    }

    private void Rollback(ModPackage package)
    {
        var result = ModDeploymentService.Rollback(package);
        if (!result.Success)
        {
            MessageBox.Show(result.Message, "回退失败", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        _onChanged();
        Refresh();
    }

    private void Delete(ModPackage package)
    {
        var deployed = package.DeployedFiles.Count > 0 || !string.IsNullOrWhiteSpace(package.BackupDirectory);
        var message = deployed
            ? $"方案「{package.Name}」当前已部署。删除前将自动回退到部署前状态，是否继续？\n（不会删除模组源文件）"
            : $"确定删除方案「{package.Name}」的记录吗？\n（不会删除模组源文件）";
        if (MessageBox.Show(message, "删除方案", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            return;
        }
        if (deployed)
        {
            var rollback = ModDeploymentService.Rollback(package);
            if (!rollback.Success)
            {
                MessageBox.Show(rollback.Message, "回退失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
        }
        _modState.Packages.Remove(package);
        _onChanged();
        Refresh();
    }

    private void AddPackage_Click(object sender, RoutedEventArgs e)
    {
        _editingId = null;
        NameBox.Text = string.Empty;
        SourceBox.Text = string.Empty;
        TargetBox.Text = ModPaths.DefaultModDirectory(_profile);
        NameHint.Visibility = Visibility.Collapsed;
        TargetHint.Visibility = Visibility.Collapsed;
        EditorCard.Visibility = Visibility.Visible;
    }

    private void SavePackage_Click(object sender, RoutedEventArgs e)
    {
        var name = NameBox.Text.Trim();
        var source = SourceBox.Text.Trim();
        var target = TargetBox.Text.Trim();
        NameHint.Visibility = string.IsNullOrWhiteSpace(name) ? Visibility.Visible : Visibility.Collapsed;
        TargetHint.Visibility = string.IsNullOrWhiteSpace(target) ? Visibility.Visible : Visibility.Collapsed;
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(target))
        {
            return;
        }
        if (!File.Exists(source) && !Directory.Exists(source))
        {
            MessageBox.Show("来源文件或文件夹不存在，请重新选择。", "校验失败", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var package = _modState.Packages.FirstOrDefault(p => p.Id == _editingId);
        if (package is null)
        {
            package = new ModPackage { ProfileId = _profile.Id };
            _modState.Packages.Add(package);
        }
        package.Name = name;
        package.SourcePath = source;
        package.TargetDirectory = target;
        _onChanged();
        EditorCard.Visibility = Visibility.Collapsed;
        Refresh();
    }

    private void EditPackage(ModPackage package)
    {
        _editingId = package.Id;
        NameBox.Text = package.Name;
        SourceBox.Text = package.SourcePath;
        TargetBox.Text = package.TargetDirectory;
        NameHint.Visibility = Visibility.Collapsed;
        TargetHint.Visibility = Visibility.Collapsed;
        EditorCard.Visibility = Visibility.Visible;
    }

    private void CancelEditor_Click(object sender, RoutedEventArgs e)
    {
        _editingId = null;
        EditorCard.Visibility = Visibility.Collapsed;
    }

    private void BrowseSourceDir_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = "选择模组来源文件夹（只读）",
            UseDescriptionForTitle = true,
        };
        if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
        {
            SourceBox.Text = dialog.SelectedPath;
        }
    }

    private void BrowseSourceFile_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择模组来源文件（只读）",
            Filter = "所有文件 (*.*)|*.*",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog() == true)
        {
            SourceBox.Text = dialog.FileName;
        }
    }

    private void BrowseTarget_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = "选择模组部署目标目录",
            UseDescriptionForTitle = true,
        };
        if (!string.IsNullOrWhiteSpace(TargetBox.Text) && Directory.Exists(TargetBox.Text))
        {
            dialog.InitialDirectory = TargetBox.Text;
        }
        if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
        {
            TargetBox.Text = dialog.SelectedPath;
        }
    }

    private void OpenModDir_Click(object sender, RoutedEventArgs e) =>
        OpenDirectory(ModPaths.DefaultModDirectory(_profile));

    private static void OpenDirectory(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }
        if (!Directory.Exists(path))
        {
            try
            {
                Directory.CreateDirectory(path);
            }
            catch
            {
                return;
            }
        }
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch
        {
            // 无资源管理器时忽略
        }
    }
}
