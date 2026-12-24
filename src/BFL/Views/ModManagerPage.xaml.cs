using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using BFL.Models;
using BFL.Services;

namespace BFL.Views;

/// <summary>版本设置 → Mod 管理：方案管理、筛选排序、冲突检查、备份部署与工具菜单。</summary>
public partial class ModManagerPage : UserControl
{
    private readonly GameProfile _profile;
    private readonly ModState _modState;
    private readonly Action _onChanged;
    private readonly Action? _openVersionSelect;
    private string _activePlan;
    private string? _selectedId;
    private string _filter = "全部";
    private string _savedSnapshot = string.Empty;
    private bool _suppressEvents;
    private bool _initialized;

    public ModManagerPage(GameProfile profile, ModState modState, Action onChanged, Action? openVersionSelect = null)
    {
        InitializeComponent();
        _profile = profile;
        _modState = modState;
        _onChanged = onChanged;
        _openVersionSelect = openVersionSelect;
        _activePlan = _modState.ActivePlan(_profile.Id);
        _modState.ActivePlans[_profile.Id] = _activePlan;
        NormalizeOrders();
        TakeSnapshot();
        _initialized = true;
        Refresh();
    }

    private List<ModPackage> CurrentPackages() => _modState.Packages
        .Where(p => p.ProfileId == _profile.Id && p.PlanName == _activePlan)
        .OrderBy(p => p.Order)
        .ThenBy(p => p.CreatedAt)
        .ToList();

    private List<string> PlanNames()
    {
        var plans = _modState.Packages
            .Where(p => p.ProfileId == _profile.Id)
            .Select(p => p.PlanName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (!plans.Contains(_activePlan, StringComparer.OrdinalIgnoreCase))
        {
            plans.Add(_activePlan);
        }
        return plans.OrderBy(p => p == "默认方案" ? 0 : 1).ThenBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private void NormalizeOrders()
    {
        var packages = CurrentPackages();
        for (int i = 0; i < packages.Count; i++)
        {
            packages[i].Order = i + 1;
        }
    }

    private void TakeSnapshot() => _savedSnapshot = JsonSerializer.Serialize(_modState);

    private void Refresh()
    {
        _suppressEvents = true;
        try
        {
            var names = PlanNames();
            PlanBox.ItemsSource = names;
            PlanBox.SelectedItem = _activePlan;
            FilterAll.Content = $"全部 {CurrentPackages().Count}";
            FilterEnabled.Content = $"已启用 {CurrentPackages().Count(p => p.Enabled)}";
            var ops = ModDeploymentService.PreviewPlan(CurrentPackages());
            var conflictOwners = ops.Where(o => o.ConflictWith is not null)
                .Select(o => o.ConflictWith!)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var pending = CurrentPackages().Count(p => p.Enabled &&
                (string.IsNullOrWhiteSpace(p.SourcePath) ||
                 (!File.Exists(p.SourcePath) && !Directory.Exists(p.SourcePath)) ||
                 conflictOwners.Contains(p.Name)));
            FilterPending.Content = $"待检查 {pending}";
        }
        finally
        {
            _suppressEvents = false;
        }

        var all = CurrentPackages();
        var deployed = all.Any(p => p.DeployedFiles.Count > 0 || !string.IsNullOrWhiteSpace(p.BackupDirectory));
        DeployedBadgeText.Text = deployed ? "已部署" : "未部署";

        var opsForRows = ModDeploymentService.PreviewPlan(all);
        var conflicts = opsForRows.Where(o => o.ConflictWith is not null)
            .Select(o => o.ConflictWith!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var query = SearchBox.Text.Trim();
        var visible = all.Where(p =>
            (_filter == "全部" || (_filter == "已启用" && p.Enabled) ||
             (_filter == "待检查" && p.Enabled &&
              (!SourceExists(p) || conflicts.Contains(p.Name)))) &&
            (string.IsNullOrWhiteSpace(query) ||
             p.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
             p.Author.Contains(query, StringComparison.OrdinalIgnoreCase) ||
             p.Description.Contains(query, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        ModRows.Children.Clear();
        for (int i = 0; i < visible.Count; i++)
        {
            ModRows.Children.Add(BuildRow(visible[i], all.FindIndex(p => p.Id == visible[i].Id) + 1, conflicts));
        }
        ListStatusText.Text = $"显示 {visible.Count} 项 / 已启用 {all.Count(p => p.Enabled)} 项";
        CheckSummaryText.Text = BuildCheckSummary(all, opsForRows);
        UpdateDetails();
    }

    private static bool SourceExists(ModPackage package) =>
        File.Exists(package.SourcePath) || Directory.Exists(package.SourcePath);

    private static string BuildCheckSummary(IReadOnlyList<ModPackage> packages, IReadOnlyList<ModFileOp> ops)
    {
        var enabled = packages.Count(p => p.Enabled);
        var conflicts = ops.Where(o => o.ConflictWith is not null)
            .Select(o => o.ConflictWith!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var missing = packages.Count(p => p.Enabled && !SourceExists(p));
        var text = conflicts.Count > 0
            ? $"发现 {conflicts.Count} 处路径冲突（{string.Join("、", conflicts)}）· {enabled} 个启用包"
            : $"未发现资源冲突 · {enabled} 个启用包（{ops.Count} 个文件）";
        if (missing > 0)
        {
            text += $"；{missing} 个启用包来源缺失";
        }
        return text;
    }

    private Border BuildRow(ModPackage package, int orderIndex, HashSet<string> conflicts)
    {
        var selected = package.Id == _selectedId;
        var row = new Border
        {
            Padding = new Thickness(14, 8, 14, 8),
            Margin = new Thickness(0, 0, 0, 2),
            CornerRadius = new CornerRadius(5),
            Cursor = Cursors.Hand,
            Tag = package.Id,
        };
        row.SetResourceReference(BackgroundProperty, selected ? "AccentSoft" : "CardBg");

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(58) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(66) });

        var checkBox = new CheckBox
        {
            IsChecked = package.Enabled,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left,
            Cursor = Cursors.Hand,
            ToolTip = "启用/停用此模组",
        };
        checkBox.Checked += (_, _) => ToggleEnabled(package, true);
        checkBox.Unchecked += (_, _) => ToggleEnabled(package, false);
        Grid.SetColumn(checkBox, 0);
        grid.Children.Add(checkBox);

        var orderText = new TextBlock
        {
            Text = package.Enabled ? $"{orderIndex:00}" : "–",
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
        };
        orderText.SetResourceReference(ForegroundProperty, "TextSecondary");
        Grid.SetColumn(orderText, 1);
        grid.Children.Add(orderText);

        var namePanel = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var nameText = new TextBlock
        {
            Text = package.Name,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        nameText.SetResourceReference(ForegroundProperty, "TextPrimary");
        namePanel.Children.Add(nameText);
        var subText = new TextBlock
        {
            Text = FormatSubLine(package),
            FontSize = 11,
            Margin = new Thickness(0, 2, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        subText.SetResourceReference(ForegroundProperty, "TextSecondary");
        namePanel.Children.Add(subText);
        Grid.SetColumn(namePanel, 2);
        grid.Children.Add(namePanel);

        var versionText = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(package.Version) ? "-" : package.Version,
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
        };
        versionText.SetResourceReference(ForegroundProperty, "TextSecondary");
        Grid.SetColumn(versionText, 3);
        grid.Children.Add(versionText);

        var checkText = new TextBlock
        {
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (!package.Enabled)
        {
            checkText.Text = "未启用";
            checkText.SetResourceReference(ForegroundProperty, "TextSecondary");
        }
        else if (!SourceExists(package))
        {
            checkText.Text = "来源缺失";
            checkText.SetResourceReference(ForegroundProperty, "Warn");
        }
        else if (conflicts.Contains(package.Name))
        {
            checkText.Text = "⚠ 重叠";
            checkText.SetResourceReference(ForegroundProperty, "Warn");
        }
        else
        {
            checkText.Text = "✓ 无重叠";
            checkText.SetResourceReference(ForegroundProperty, "Success");
        }
        Grid.SetColumn(checkText, 4);
        grid.Children.Add(checkText);

        row.Child = grid;
        row.MouseLeftButtonUp += (_, _) =>
        {
            _selectedId = package.Id;
            Refresh();
        };
        return row;
    }

    private static string FormatSubLine(ModPackage package) =>
        string.IsNullOrWhiteSpace(package.Author)
            ? FormatType(package)
            : $"{FormatType(package)} / {package.Author}";

    private static string FormatType(ModPackage package)
    {
        if (Directory.Exists(package.SourcePath))
        {
            return "文件夹";
        }
        var ext = Path.GetExtension(package.SourcePath);
        if (string.Equals(ext, ".fbmod", StringComparison.OrdinalIgnoreCase))
        {
            return ".fbmod";
        }
        return string.IsNullOrEmpty(ext) ? "文件" : ext.TrimStart('.');
    }

    private void UpdateDetails()
    {
        var package = CurrentPackages().FirstOrDefault(p => p.Id == _selectedId);
        if (package is null)
        {
            DetailOrderText.Text = "加载顺序 --";
            DetailNameText.Text = "选择模组以查看详情";
            DetailTypeText.Text = string.Empty;
            DetailStatsText.Text = string.Empty;
            DetailDescText.Text = string.Empty;
            DetailNoticeText.Visibility = Visibility.Collapsed;
            return;
        }
        var order = CurrentPackages().FindIndex(p => p.Id == package.Id) + 1;
        DetailOrderText.Text = $"加载顺序 {order:00}";
        DetailNameText.Text = package.Name;
        DetailTypeText.Text = $"{FormatType(package)} · {package.TargetDirectory}";
        var stats = ModDeploymentService.SourceStats(package.SourcePath);
        var size = FormatBytes(stats.Bytes);
        DetailStatsText.Text = $"文件大小 {size} · 文件 {stats.Count} 项"
            + (package.DeployedFiles.Count > 0
                ? $" · 已部署 {package.DeployedFiles.Count} 项"
                : string.Empty);
        DetailDescText.Text = string.IsNullOrWhiteSpace(package.Description)
            ? string.IsNullOrWhiteSpace(package.Notes) ? package.SourcePath : package.Notes
            : package.Description;

        var issues = new List<string>();
        if (!SourceExists(package))
        {
            issues.Add("来源路径不存在，请重新定位或编辑条目");
        }
        var ops = ModDeploymentService.Preview(package, _modState.Packages);
        var overlaps = ops.Where(o => o.ConflictWith is not null)
            .Select(o => o.ConflictWith!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (overlaps.Count > 0)
        {
            issues.Add($"与「{string.Join("、", overlaps)}」存在同路径重叠");
        }
        DetailNoticeText.Text = string.Join("；", issues);
        DetailNoticeText.Visibility = issues.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
        return $"{bytes / (1024.0 * 1024):F2} MB";
    }

    private void ToggleEnabled(ModPackage package, bool enabled)
    {
        if (_suppressEvents || package.Enabled == enabled)
        {
            return;
        }
        package.Enabled = enabled;
        _onChanged();
        Refresh();
    }

    private void SetFilter(string filter)
    {
        _filter = filter;
        Refresh();
    }

    private void Filter_Checked(object sender, RoutedEventArgs e)
    {
        // XAML 中 IsChecked="True" 会在构造函数赋值前触发，需等初始化完成
        if (!_initialized || _suppressEvents)
        {
            return;
        }
        if (sender == FilterAll) SetFilter("全部");
        else if (sender == FilterEnabled) SetFilter("已启用");
        else if (sender == FilterPending) SetFilter("待检查");
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_initialized)
        {
            Refresh();
        }
    }

    private void PlanBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents || PlanBox.SelectedItem is not string plan || plan == _activePlan)
        {
            return;
        }
        _activePlan = plan;
        _modState.ActivePlans[_profile.Id] = plan;
        _selectedId = null;
        NormalizeOrders();
        _onChanged();
        Refresh();
    }

    private void SaveAsPlan_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new TextInputDialog("另存为新方案（将复制当前方案的条目列表）", $"{_activePlan} 副本");
        dialog.Owner = Window.GetWindow(this);
        if (dialog.ShowDialog() != true)
        {
            return;
        }
        var newName = dialog.Value;
        if (PlanNames().Contains(newName, StringComparer.OrdinalIgnoreCase))
        {
            MessageBox.Show("已存在同名方案，请换一个名称。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        foreach (var source in CurrentPackages())
        {
            _modState.Packages.Add(new ModPackage
            {
                ProfileId = _profile.Id,
                PlanName = newName,
                Name = source.Name,
                SourcePath = source.SourcePath,
                TargetDirectory = source.TargetDirectory,
                Version = source.Version,
                Author = source.Author,
                Description = source.Description,
                Order = source.Order,
                Enabled = source.Enabled,
                Notes = source.Notes,
            });
        }
        _activePlan = newName;
        _modState.ActivePlans[_profile.Id] = newName;
        _selectedId = null;
        _onChanged();
        Refresh();
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => Refresh();

    private void ImportMods_Click(object sender, RoutedEventArgs e)
    {
        var files = new Microsoft.Win32.OpenFileDialog
        {
            Title = "导入模组文件（可多选，只读登记）",
            Filter = "模组文件 (*.fbmod;*.zip;*.dll)|*.fbmod;*.zip;*.dll|所有文件 (*.*)|*.*",
            Multiselect = true,
            CheckFileExists = true,
        };
        if (files.ShowDialog() == true)
        {
            ImportPaths(files.FileNames);
            return;
        }
        var folder = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = "或选择模组来源文件夹（只读登记）",
            UseDescriptionForTitle = true,
        };
        if (folder.ShowDialog() == System.Windows.Forms.DialogResult.OK)
        {
            ImportPaths([folder.SelectedPath]);
        }
    }

    private void ImportPaths(IEnumerable<string> paths)
    {
        var defaultTarget = ModPaths.DefaultModDirectory(_profile);
        var maxOrder = CurrentPackages().Count;
        ModPackage? last = null;
        foreach (var path in paths)
        {
            if (!File.Exists(path) && !Directory.Exists(path))
            {
                continue;
            }
            var name = Directory.Exists(path)
                ? Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
                : Path.GetFileNameWithoutExtension(path);
            maxOrder++;
            last = new ModPackage
            {
                ProfileId = _profile.Id,
                PlanName = _activePlan,
                Name = name,
                SourcePath = path,
                TargetDirectory = defaultTarget,
                Version = InferVersion(name),
                Description = $"来源：{path}",
                Order = maxOrder,
                Enabled = true,
            };
            _modState.Packages.Add(last);
        }
        if (last is not null)
        {
            _selectedId = last.Id;
            _onChanged();
        }
        Refresh();
    }

    private static string InferVersion(string name)
    {
        var match = Regex.Match(name, @"(?<!\d)(\d+(?:\.\d+){1,3})(?!\d)");
        return match.Success ? match.Value : string.Empty;
    }

    private void Root_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Root_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths && paths.Length > 0)
        {
            ImportPaths(paths);
        }
    }

    private void MoveUp_Click(object sender, RoutedEventArgs e) => MoveSelected(-1);

    private void MoveDown_Click(object sender, RoutedEventArgs e) => MoveSelected(1);

    private void MoveSelected(int delta)
    {
        var all = CurrentPackages();
        var index = all.FindIndex(p => p.Id == _selectedId);
        var target = index + delta;
        if (index < 0 || target < 0 || target >= all.Count)
        {
            return;
        }
        (all[index], all[target]) = (all[target], all[index]);
        for (int i = 0; i < all.Count; i++)
        {
            all[i].Order = i + 1;
        }
        _onChanged();
        Refresh();
    }

    private void LocateFile_Click(object sender, RoutedEventArgs e)
    {
        var package = CurrentPackages().FirstOrDefault(p => p.Id == _selectedId);
        if (package is null)
        {
            return;
        }
        var path = package.SourcePath;
        if (File.Exists(path))
        {
            OpenDirectory(Path.GetDirectoryName(path), Path.GetFileName(path));
        }
        else if (Directory.Exists(path))
        {
            OpenDirectory(path);
        }
        else
        {
            MessageBox.Show("来源路径不存在，请先用「编辑条目」重新定位。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void EditItem_Click(object sender, RoutedEventArgs e)
    {
        var package = CurrentPackages().FirstOrDefault(p => p.Id == _selectedId);
        if (package is null)
        {
            return;
        }
        if (package.DeployedFiles.Count > 0 || !string.IsNullOrWhiteSpace(package.BackupDirectory))
        {
            MessageBox.Show("已部署的条目请先部署回退或恢复原状后再编辑路径，避免备份与路径不一致。",
                "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var dialog = new ModEditorDialog(package) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() == true)
        {
            _onChanged();
            Refresh();
        }
    }

    private void RemoveItem_Click(object sender, RoutedEventArgs e)
    {
        var package = CurrentPackages().FirstOrDefault(p => p.Id == _selectedId);
        if (package is null)
        {
            return;
        }
        var deployed = package.DeployedFiles.Count > 0 || !string.IsNullOrWhiteSpace(package.BackupDirectory);
        var message = deployed
            ? $"「{package.Name}」已部署。移除前会自动回退到部署前状态，是否继续？（不会删除源文件）"
            : $"确定从当前方案移除「{package.Name}」吗？（不会删除源文件）";
        if (MessageBox.Show(message, "移除条目", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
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
        _selectedId = null;
        NormalizeOrders();
        _onChanged();
        Refresh();
    }

    private void ExportReport_Click(object sender, RoutedEventArgs e)
    {
        var all = CurrentPackages();
        var ops = ModDeploymentService.PreviewPlan(all);
        var sb = new StringBuilder();
        sb.AppendLine($"BFL 模组方案检查报告");
        sb.AppendLine($"时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"版本：{_profile.Name}（{_profile.Family}）");
        sb.AppendLine($"方案：{_activePlan}");
        sb.AppendLine($"启用包：{all.Count(p => p.Enabled)} / {all.Count}");
        sb.AppendLine($"预文件数：{ops.Count}（新增 {ops.Count(o => o.Action == "新增")}、覆盖 {ops.Count(o => o.Action == "覆盖")}）");
        sb.AppendLine($"路径冲突：{ops.Count(o => o.ConflictWith is not null)}");
        sb.AppendLine();
        foreach (var package in all)
        {
            var stats = ModDeploymentService.SourceStats(package.SourcePath);
            sb.AppendLine($"[{package.Order:00}] {(package.Enabled ? "启用" : "停用")} {package.Name} v{package.Version}");
            sb.AppendLine($"  来源：{package.SourcePath}");
            sb.AppendLine($"  目标：{package.TargetDirectory}");
            sb.AppendLine($"  作者：{package.Author} · 文件 {stats.Count} 项 · {FormatBytes(stats.Bytes)}");
        }
        sb.AppendLine();
        foreach (var op in ops.Where(o => o.ConflictWith is not null))
        {
            sb.AppendLine($"冲突：{op.RelativePath}（与「{op.ConflictWith}」重叠）");
        }
        var path = Path.Combine(LaunchService.LogDir, $"mod-report-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
        try
        {
            Directory.CreateDirectory(LaunchService.LogDir);
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch
        {
            MessageBox.Show("报告生成失败，请检查日志目录权限。", "导出失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void ToolsButton_Click(object sender, RoutedEventArgs e) => ToolsPopup.IsOpen = !ToolsPopup.IsOpen;

    private void ToolsMenu_Clicked(object sender, MouseButtonEventArgs e) => ToolsPopup.IsOpen = false;

    private void MenuLastDeployment_Click(object sender, RoutedEventArgs e)
    {
        var key = ModState.PlanKey(_profile.Id, _activePlan);
        if (!_modState.LastDeployments.TryGetValue(key, out var ids) || ids.Count == 0)
        {
            MessageBox.Show("当前方案暂无「一键部署」记录。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var idSet = ids.ToHashSet();
        foreach (var package in CurrentPackages())
        {
            package.Enabled = idSet.Contains(package.Id);
        }
        _onChanged();
        Refresh();
        MessageBox.Show($"已切换到上一次部署的资源（{idSet.Count} 项）。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void MenuViewComponent_Click(object sender, RoutedEventArgs e)
    {
        ToolsPopup.IsOpen = false;
        _openVersionSelect?.Invoke();
    }

    private void MenuOpenModDir_Click(object sender, RoutedEventArgs e) =>
        OpenDirectory(ModPaths.DefaultModDirectory(_profile));

    private void MenuCheckInterrupted_Click(object sender, RoutedEventArgs e)
    {
        var issues = ModDeploymentService.CheckInterrupted(CurrentPackages());
        MessageBox.Show(issues.Count == 0
            ? "未发现中断的安装，所有已部署文件与备份均完整。"
            : string.Join(Environment.NewLine, issues),
            "检查中断的安装", MessageBoxButton.OK,
            issues.Count == 0 ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    private void MenuOpenLogs_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(LaunchService.LogDir);
        OpenDirectory(LaunchService.LogDir);
    }

    private void MenuOpenBackups_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(ModPaths.BackupRoot);
        OpenDirectory(ModPaths.BackupRoot);
    }

    private void MenuRestoreBackup_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new BackupRestoreDialog(CurrentPackages()) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() == true)
        {
            Refresh();
        }
    }

    private void MenuAbout_Click(object sender, RoutedEventArgs e)
    {
        MessageBox.Show(
            "BFL Mod 管理：独立模组库，采用「登记 → 预览 → 备份 → 部署 → 回退」流程。\n" +
            "典型用法：勾选要启用的模组，点「一键部署」；异常时用「工具与备份」从自动备份恢复。\n" +
            "边界：不解析 .fbmod 二进制、不做热注入、不修改模组源文件与游戏本体，也不替代 BF1BOT / Tonga 底座。",
            "关于 Mod 管理", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void DiscardChanges_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var snap = JsonSerializer.Deserialize<ModState>(_savedSnapshot);
            if (snap is null)
            {
                return;
            }
            _modState.Packages.Clear();
            _modState.Packages.AddRange(snap.Packages);
            _modState.ActivePlans.Clear();
            foreach (var kv in snap.ActivePlans) _modState.ActivePlans[kv.Key] = kv.Value;
            _modState.LastDeployments.Clear();
            foreach (var kv in snap.LastDeployments) _modState.LastDeployments[kv.Key] = kv.Value;
            _activePlan = _modState.ActivePlan(_profile.Id);
            _selectedId = null;
            _onChanged();
            Refresh();
        }
        catch
        {
            // 快照无效时忽略
        }
    }

    private void SaveChanges_Click(object sender, RoutedEventArgs e)
    {
        _modState.ActivePlans[_profile.Id] = _activePlan;
        ModStore.Save(_modState);
        _onChanged();
        TakeSnapshot();
        CheckSummaryText.Text = $"方案「{_activePlan}」已保存";
    }

    private void DeployAll_Click(object sender, RoutedEventArgs e)
    {
        var enabled = CurrentPackages().Where(p => p.Enabled).ToList();
        if (enabled.Count == 0)
        {
            CheckSummaryText.Text = "当前方案没有启用的模组";
            return;
        }
        var deployed = 0;
        var skipped = new List<string>();
        foreach (var package in enabled)
        {
            var result = ModDeploymentService.Deploy(package, _modState.Packages, allowConflict: false);
            if (!result.Success)
            {
                skipped.Add($"「{package.Name}」：{result.Message}");
                continue;
            }
            package.DeployedFiles = result.DeployedFiles?.ToList() ?? [];
            package.BackupDirectory = result.BackupDirectory;
            package.DeployedAt = DateTimeOffset.Now;
            deployed++;
        }
        var key = ModState.PlanKey(_profile.Id, _activePlan);
        _modState.LastDeployments[key] = enabled.Select(p => p.Id).ToList();
        ModStore.Save(_modState);
        _onChanged();
        TakeSnapshot();
        Refresh();
        CheckSummaryText.Text = $"一键部署完成：{deployed} 项成功"
            + (skipped.Count > 0 ? $"，{skipped.Count} 项跳过（{string.Join("；", skipped)}）" : "，无冲突");
    }

    private void OpenModDir_Click(object sender, RoutedEventArgs e) =>
        OpenDirectory(ModPaths.DefaultModDirectory(_profile));

    private static void OpenDirectory(string? path, string? selectFile = null)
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
            var args = selectFile is null ? $"\"{path}\"" : $"/select,\"{Path.Combine(path, selectFile)}\"";
            Process.Start(new ProcessStartInfo("explorer.exe", args) { UseShellExecute = true });
        }
        catch
        {
            // 无资源管理器时忽略
        }
    }
}
