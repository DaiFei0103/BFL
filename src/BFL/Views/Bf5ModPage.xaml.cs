using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BFL.Services;
using BFL.Services.Bf1Mods;
using BFL.Services.Bf5Mods;

namespace BFL.Views;

/// <summary>战地 5 专属「Mod 管理」：BFL 自有模组库 + .fbmod 资源级冲突检查 + 同步 DISPATCH 底座构建加载。</summary>
public partial class Bf5ModPage : UserControl
{
    private const string BfvProfile = "bfv";

    private sealed class RowEntry
    {
        public Bf1ModInfo Info { get; set; } = new();
        public bool On { get; set; }
        public bool Listed { get; set; }
    }

    private readonly string _libraryDir;
    private readonly Bf5ModConfig _config;
    private readonly List<RowEntry> _rows = [];
    private string? _selectedFile;
    private string _filter = "全部";
    private bool _initialized;
    private bool _suppressEvents;
    private bool _busy;

    public Bf5ModPage()
    {
        InitializeComponent();
        _libraryDir = Bf5ModStore.LibraryDir;
        Directory.CreateDirectory(_libraryDir);
        _config = Bf5ModStore.Load();

        _initialized = true;
        ReloadRows();
        Refresh();
    }

    private string LibraryPath(string fileName) => Path.Combine(_libraryDir, fileName);

    private void ReloadRows()
    {
        var library = Bf1ModPackage.LoadLibrary(_libraryDir, BfvProfile);
        var byFile = library.ToDictionary(x => x.File, StringComparer.OrdinalIgnoreCase);
        var plan = Bf5ModStore.CurrentPlan(_config);

        _rows.Clear();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in plan)
        {
            if (!seen.Add(item.File)) continue;
            byFile.TryGetValue(item.File, out var info);
            info ??= new Bf1ModInfo
            {
                File = item.File,
                Name = Path.GetFileNameWithoutExtension(item.File),
                Issue = "模组库中缺少该文件",
            };
            _rows.Add(new RowEntry { Info = info, On = item.Enabled, Listed = true });
        }
        foreach (var info in library)
        {
            if (!seen.Add(info.File)) continue;
            _rows.Add(new RowEntry { Info = info, On = false, Listed = false });
        }

        CompareConflicts();
    }

    private void CompareConflicts()
    {
        foreach (var r in _rows) r.Info.On = r.On;
        Bf1ModPackage.CompareConflicts(_rows.Select(r => r.Info));
    }

    private bool PersistPlan()
    {
        var items = _rows.Where(r => r.Listed || r.On)
            .Select(r => new Bf5ModPlanItem { File = r.Info.File, Enabled = r.On })
            .ToList();
        _config.Packs[_config.SelectedPack] = items;
        try
        {
            Bf5ModStore.Save(_config);
            return true;
        }
        catch (Exception ex)
        {
            ProgressText.Text = "保存方案失败：" + ex.Message;
            return false;
        }
    }

    private void Refresh()
    {
        if (_suppressEvents) return;
        _suppressEvents = true;
        try
        {
            var names = _config.Packs.Keys.ToList();
            if (!names.Contains(_config.SelectedPack, StringComparer.OrdinalIgnoreCase)) names.Add(_config.SelectedPack);
            names = names.OrderBy(n => n == "默认方案" ? 0 : 1).ThenBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
            PlanBox.ItemsSource = names;
            PlanBox.SelectedItem = _config.SelectedPack;

            FilterAll.Content = $"全部 {_rows.Count}";
            FilterOn.Content = $"已启用 {_rows.Count(r => r.On)}";
            FilterIssue.Content = $"有冲突 {_rows.Count(r => r.On && r.Info.Overlaps.Count > 0)}";
            LoadOnLaunchBox.IsChecked = _config.LoadModsOnLaunch;
        }
        finally
        {
            _suppressEvents = false;
        }

        var query = SearchBox.Text.Trim();
        var visible = _rows.Where(r =>
            (_filter == "全部" || (_filter == "已启用" && r.On) || (_filter == "有冲突" && r.On && r.Info.Overlaps.Count > 0)) &&
            (string.IsNullOrWhiteSpace(query) ||
             r.Info.DisplayTitle.Contains(query, StringComparison.OrdinalIgnoreCase) ||
             r.Info.Author.Contains(query, StringComparison.OrdinalIgnoreCase) ||
             r.Info.File.Contains(query, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        ModRows.Children.Clear();
        for (int i = 0; i < visible.Count; i++)
        {
            var row = visible[i];
            int enabledOrder = row.On ? _rows.Where(r => r.On).ToList().IndexOf(row) + 1 : 0;
            ModRows.Children.Add(BuildRow(row, enabledOrder));
        }
        EmptyHintText.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ListStatusText.Text = $"显示 {visible.Count} 项 / 已启用 {_rows.Count(r => r.On)} 项";
        UpdateCheckSummary();
        UpdateDetails();
        UpdateSyncState();
    }

    private Border BuildRow(RowEntry row, int enabledOrder)
    {
        var selected = string.Equals(_selectedFile, row.Info.File, StringComparison.OrdinalIgnoreCase);
        var border = new Border
        {
            Padding = new Thickness(14, 8, 14, 8),
            Margin = new Thickness(0, 0, 0, 2),
            CornerRadius = new CornerRadius(5),
            Cursor = Cursors.Hand,
        };
        border.SetResourceReference(BackgroundProperty, selected ? "AccentSoft" : "CardBg");

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(62) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(74) });

        var check = new CheckBox
        {
            IsChecked = row.On,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left,
            Cursor = Cursors.Hand,
        };
        check.Checked += (_, _) => ToggleRow(row, true);
        check.Unchecked += (_, _) => ToggleRow(row, false);
        Grid.SetColumn(check, 0);
        grid.Children.Add(check);

        var orderText = MakeText(row.On ? $"{enabledOrder:00}" : "–", 11.5, "TextSecondary");
        Grid.SetColumn(orderText, 1);
        grid.Children.Add(orderText);

        var namePanel = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var nameText = MakeText(row.Info.DisplayTitle, 12.5, "TextPrimary");
        nameText.FontWeight = FontWeights.SemiBold;
        namePanel.Children.Add(nameText);
        string sub = string.IsNullOrWhiteSpace(row.Info.Author) ? row.Info.File : $"{row.Info.Author} · {row.Info.File}";
        namePanel.Children.Add(MakeText(sub, 11, "TextSecondary"));
        Grid.SetColumn(namePanel, 2);
        grid.Children.Add(namePanel);

        var versionText = MakeText(string.IsNullOrWhiteSpace(row.Info.Version) ? "-" : row.Info.Version, 11.5, "TextSecondary");
        versionText.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(versionText, 3);
        grid.Children.Add(versionText);

        var statusText = row.Info.HasIssue
            ? MakeText("文件异常", 11.5, "Warn")
            : row.On && row.Info.Overlaps.Count > 0
                ? MakeText($"冲突 {row.Info.Overlaps.Count}", 11.5, "Warn")
                : MakeText("", 11.5, "TextSecondary");
        statusText.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(statusText, 4);
        grid.Children.Add(statusText);

        border.Child = grid;
        border.MouseLeftButtonUp += (_, _) =>
        {
            if (_busy) return;
            _selectedFile = row.Info.File;
            Refresh();
        };
        return border;
    }

    private static TextBlock MakeText(string text, double size, string colorKey)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontSize = size,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        tb.SetResourceReference(ForegroundProperty, colorKey);
        return tb;
    }

    private void UpdateCheckSummary()
    {
        var onRows = _rows.Where(r => r.On).ToList();
        int conflictPairs = onRows.Sum(r => r.Info.Overlaps.Count) / 2;
        int missing = onRows.Count(r => r.Info.HasIssue || !File.Exists(LibraryPath(r.Info.File)));

        CheckSummaryText.Text = conflictPairs > 0
            ? $"发现 {conflictPairs} 处资源冲突 · {onRows.Count} 个启用模组"
            : $"未发现资源冲突 · {onRows.Count} 个启用模组";

        if (missing > 0)
        {
            ConflictDetailText.Text = $"有 {missing} 个启用模组文件缺失或无法读取";
        }
        else if (conflictPairs > 0)
        {
            var lines = new List<string>();
            foreach (var r in onRows.Where(r => r.Info.Overlaps.Count > 0))
            {
                foreach (var other in r.Info.Overlaps.Keys)
                {
                    if (string.CompareOrdinal(r.Info.File, other) < 0)
                        lines.Add($"「{r.Info.Name}」与「{other}」重叠 {r.Info.Overlaps[other].Count} 项资源");
                }
            }
            ConflictDetailText.Text = string.Join("\n", lines.Distinct().Take(6));
        }
        else
        {
            ConflictDetailText.Text = string.Empty;
        }
    }

    private void UpdateDetails()
    {
        var row = _rows.FirstOrDefault(r => string.Equals(r.Info.File, _selectedFile, StringComparison.OrdinalIgnoreCase));
        if (row is null)
        {
            DetailOrderText.Text = "";
            DetailNameText.Text = "选择模组查看详情";
            DetailMetaText.Text = "";
            DetailStatsText.Text = "";
            DetailDescText.Text = "";
            DetailIssueText.Visibility = Visibility.Collapsed;
            return;
        }

        var enabled = _rows.Where(r => r.On).ToList();
        int order = enabled.IndexOf(row) + 1;
        DetailOrderText.Text = order > 0 ? $"加载顺序 {order:00}" : "未启用";
        DetailNameText.Text = row.Info.DisplayTitle;
        DetailMetaText.Text = string.Join(" · ", new[] { row.Info.Version, row.Info.Author }.Where(x => !string.IsNullOrWhiteSpace(x)));
        DetailStatsText.Text = row.Info.Size > 0
            ? $"大小 {Bf1ModPackage.FormatSize(row.Info.Size)} · 修改资源 {row.Info.Assets.Count} 项"
            : row.Info.File;

        string desc = string.IsNullOrWhiteSpace(row.Info.Description) ? row.Info.File : row.Info.Description;
        DetailDescText.Text = desc;

        if (row.Info.HasIssue)
        {
            DetailIssueText.Text = row.Info.Issue;
            DetailIssueText.Visibility = Visibility.Visible;
        }
        else if (row.On && row.Info.Overlaps.Count > 0)
        {
            DetailIssueText.Text = $"与 {_rows.FirstOrDefault(x => x.Info.File == row.Info.Overlaps.Keys.First())?.Info.Name ?? row.Info.Overlaps.Keys.First()} 等模组存在资源冲突（不同内容覆盖同一资源）";
            DetailIssueText.Visibility = Visibility.Visible;
        }
        else
        {
            DetailIssueText.Visibility = Visibility.Collapsed;
        }
    }

    private List<string> ExpectedDispatchPaths()
    {
        return _rows.Where(r => r.On)
            .Select(r => LibraryPath(r.Info.File))
            .Where(p => File.Exists(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private void UpdateSyncState()
    {
        var state = DispatchModSync.Inspect(_config.LoadModsOnLaunch, ExpectedDispatchPaths());
        SyncBadgeText.Text = state.Text;
        SyncBadgeText.SetResourceReference(ForegroundProperty, state.Current ? "TextSecondary" : "Warn");
        if (!_busy)
        {
            SaveApplyButton.IsEnabled = !DispatchModSync.IsGameRunning();
        }
    }

    private void ToggleRow(RowEntry row, bool on)
    {
        if (_suppressEvents || _busy) return;
        row.On = on;
        row.Listed = true;
        if (on) _selectedFile = row.Info.File;
        PersistPlan();
        CompareConflicts();
        Refresh();
    }

    private void Filter_Checked(object sender, RoutedEventArgs e)
    {
        if (!_initialized || _suppressEvents) return;
        if (ReferenceEquals(sender, FilterAll)) _filter = "全部";
        else if (ReferenceEquals(sender, FilterOn)) _filter = "已启用";
        else if (ReferenceEquals(sender, FilterIssue)) _filter = "有冲突";
        Refresh();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (SearchPlaceholder is not null)
            SearchPlaceholder.Visibility = string.IsNullOrEmpty(SearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        if (_initialized && !_suppressEvents) Refresh();
    }

    private void PlanBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents || _busy || PlanBox.SelectedItem is not string plan || plan == _config.SelectedPack) return;
        _config.SelectedPack = plan;
        _selectedFile = null;
        PersistPlan();
        ReloadRows();
        Refresh();
    }

    private void SaveAsPlan_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var dialog = new TextInputDialog("另存为新方案（复制当前方案的模组勾选与顺序）", $"{_config.SelectedPack} 副本")
        {
            Owner = Window.GetWindow(this),
            Validator = name => _config.Packs.Keys.Contains(name, StringComparer.OrdinalIgnoreCase)
                ? "已存在同名方案，请换一个名称。"
                : null,
        };
        if (dialog.ShowDialog() != true) return;

        PersistPlan();
        _config.Packs[dialog.Value] = Bf5ModStore.CurrentPlan(_config).Select(x => new Bf5ModPlanItem { File = x.File, Enabled = x.Enabled }).ToList();
        _config.SelectedPack = dialog.Value;
        try { Bf5ModStore.Save(_config); } catch (Exception ex) { ProgressText.Text = ex.Message; }
        ReloadRows();
        Refresh();
    }

    private void LoadOnLaunch_Changed(object sender, RoutedEventArgs e)
    {
        if (!_initialized || _suppressEvents) return;
        _config.LoadModsOnLaunch = LoadOnLaunchBox.IsChecked == true;
        try
        {
            Bf5ModStore.Save(_config);
            ProgressText.Text = _config.LoadModsOnLaunch
                ? "已开启模组方案，点「保存并应用」写到底座"
                : "已关闭模组方案，点「保存并应用」恢复原版加载";
            UpdateSyncState();
        }
        catch (Exception ex)
        {
            ProgressText.Text = ex.Message;
        }
    }

    private void Import_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "导入战地 5 模组（可多选，复制进 BFL 模组库）",
            Filter = "Frosty 模组 (*.fbmod)|*.fbmod",
            Multiselect = true,
            CheckFileExists = true,
        };
        string knownBfvMods = @"G:\zhandiwuBOT\FrostyModManager\Mods\bfv";
        if (Directory.Exists(knownBfvMods)) dialog.InitialDirectory = knownBfvMods;
        else dialog.InitialDirectory = _libraryDir;

        if (dialog.ShowDialog(Window.GetWindow(this)) == true) _ = ImportPathsAsync(dialog.FileNames);
    }

    private async Task ImportPathsAsync(IReadOnlyList<string> paths)
    {
        if (_busy || paths.Count == 0) return;
        SetBusy(true);
        ProgressText.Text = "正在导入模组到 BFL 模组库…";
        try
        {
            var result = await Task.Run(() => Bf1ModPackage.Import(paths, _libraryDir, BfvProfile));
            ReloadRows();

            foreach (var p in paths)
            {
                string name = Path.GetFileName(p);
                if (!File.Exists(LibraryPath(name))) continue;
                var row = _rows.FirstOrDefault(r => string.Equals(r.Info.File, name, StringComparison.OrdinalIgnoreCase));
                if (row is not null)
                {
                    row.On = true;
                    row.Listed = true;
                }
            }

            PersistPlan();
            CompareConflicts();
            Refresh();

            var msg = $"已导入 {result.Added} 个模组到 BFL 模组库并加入当前方案；点「保存并应用」写到底座";
            if (result.Skipped.Count > 0) msg += "；" + string.Join("；", result.Skipped.Take(3));
            ProgressText.Text = msg;
            ProgressText.ToolTip = result.Skipped.Count > 0 ? string.Join("\n", result.Skipped) : null;
        }
        catch (Exception ex)
        {
            ProgressText.Text = "导入失败：" + ex.Message;
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        ImportButton.IsEnabled = !busy;
        SaveApplyButton.IsEnabled = !busy;
        PlanBox.IsEnabled = !busy;
        UpdateSyncState();
    }

    private void SaveApply_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var enabled = _rows.Where(r => r.On).ToList();
        var broken = enabled.Where(r => r.Info.HasIssue || !File.Exists(LibraryPath(r.Info.File))).ToList();
        if (broken.Count > 0)
        {
            ProgressText.Text = "启用模组中有缺失或异常文件，请先取消勾选或重新导入：" + string.Join("、", broken.Select(b => b.Info.Name).Take(3));
            return;
        }

        SetBusy(true);
        try
        {
            if (!PersistPlan()) return;
            var outcome = DispatchModSync.Sync(_config.LoadModsOnLaunch, ExpectedDispatchPaths());
            ProgressText.Text = outcome.Message;
            if (outcome.Ok && !string.IsNullOrWhiteSpace(outcome.BackupPath))
                ProgressText.ToolTip = "底座配置已备份到：" + outcome.BackupPath;
            Refresh();
        }
        catch (Exception ex)
        {
            ProgressText.Text = "保存并应用失败：" + ex.Message;
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void MoveUp_Click(object sender, RoutedEventArgs e) => MoveSelected(-1);
    private void MoveDown_Click(object sender, RoutedEventArgs e) => MoveSelected(1);

    private void MoveSelected(int delta)
    {
        if (_busy || _selectedFile is null) return;
        var onRows = _rows.Where(r => r.On).ToList();
        int idx = onRows.FindIndex(r => r.Info.File == _selectedFile);
        int target = idx + delta;
        if (idx < 0 || target < 0 || target >= onRows.Count) return;

        var a = onRows[idx];
        var b = onRows[target];
        int ia = _rows.IndexOf(a), ib = _rows.IndexOf(b);
        (_rows[ia], _rows[ib]) = (_rows[ib], _rows[ia]);
        PersistPlan();
        CompareConflicts();
        Refresh();
    }

    private void LocateFile_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedFile is null) return;
        string path = LibraryPath(_selectedFile);
        if (File.Exists(path))
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        }
        else
        {
            ProgressText.Text = "该模组文件不在模组库中，请重新导入。";
        }
    }

    private void RemoveItem_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _selectedFile is null) return;
        var row = _rows.FirstOrDefault(r => string.Equals(r.Info.File, _selectedFile, StringComparison.OrdinalIgnoreCase));
        if (row is null) return;
        _rows.Remove(row);
        PersistPlan();
        if (File.Exists(LibraryPath(row.Info.File)))
        {
            row.On = false;
            row.Listed = false;
            _rows.Add(row);
        }
        _selectedFile = null;
        PersistPlan();
        CompareConflicts();
        Refresh();
    }

    private void OpenLibrary_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(_libraryDir);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_libraryDir}\"") { UseShellExecute = true });
    }

    private void Root_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Root_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths && paths.Length > 0)
            _ = ImportPathsAsync(paths);
    }
}
