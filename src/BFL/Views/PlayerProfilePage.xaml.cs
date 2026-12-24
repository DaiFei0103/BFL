using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using BFL.Models;
using BFL.Services;
using Microsoft.Win32;

namespace BFL.Views;

public sealed partial class PlayerProfilePage : UserControl
{
    private readonly GameProfile _profile;
    private readonly Action<IReadOnlyList<Bf5PlayerStats>> _onPlayersLoaded;
    private readonly Action _onGoVersionSelect;
    private Bf5ArchiveSnapshot? _snapshot;
    private string? _playerName;

    public PlayerProfilePage(GameProfile profile, string? playerName,
        Action<IReadOnlyList<Bf5PlayerStats>> onPlayersLoaded, Action onGoVersionSelect)
    {
        InitializeComponent();
        _profile = profile;
        _playerName = playerName;
        _onPlayersLoaded = onPlayersLoaded;
        _onGoVersionSelect = onGoVersionSelect;
        Reload();
    }

    private void Reload()
    {
        var dir = Bf5ArchiveService.ResolveDataDirectory(_profile);
        _snapshot = Bf5ArchiveService.Load(dir, _profile.BaseDirectory);
        SourcePath.Text = _snapshot is null
            ? "探测位置：<游戏目录>\\plugins\\Tonga-Loadout\\data"
            : _snapshot.DataDirectory;

        var players = _snapshot?.Players ?? [];
        _onPlayersLoaded(players);
        if (players.Count == 0 || !players.Any(p => p.Name == _playerName))
        {
            _playerName = players.FirstOrDefault()?.Name;
        }

        var hasData = _snapshot is not null && players.Count > 0;
        EmptyCard.Visibility = hasData ? Visibility.Collapsed : Visibility.Visible;
        ContentPanel.Visibility = hasData ? Visibility.Visible : Visibility.Collapsed;
        if (!hasData)
        {
            EmptyHint.Text = "未检测到 mastery.txt / preset.txt。可在「版本选择」中指定 BF5 游戏目录，或在「版本设置 → 概览」中指定存档目录；"
                + "离线连队数据通常位于 <游戏目录>\\plugins\\Tonga-Loadout\\data。";
            return;
        }

        var player = players.First(p => p.Name == _playerName);
        KillsText.Text = player.TotalKills.ToString(CultureInfo.InvariantCulture);
        HeadshotText.Text = player.HeadshotRate.ToString("0.0", CultureInfo.InvariantCulture) + "%";
        ItemsText.Text = player.Items.Count.ToString(CultureInfo.InvariantCulture);
        KitsText.Text = player.KitCount.ToString(CultureInfo.InvariantCulture);

        var total = Math.Max(1, player.TotalKills);
        BuildBreakdown(player, total);

        var statusBits = new List<string>();
        if (!string.IsNullOrWhiteSpace(_snapshot!.StatusPlayer))
        {
            statusBits.Add($"最近联队角色：{_snapshot.StatusPlayer}");
        }
        if (!string.IsNullOrWhiteSpace(_snapshot.StatusVersion))
        {
            statusBits.Add($"工作台 v{_snapshot.StatusVersion}");
        }
        if (_snapshot.MasteryModifiedAt is { } mt)
        {
            statusBits.Add($"精通更新 {mt:MM-dd HH:mm}");
        }
        StatusText.Text = string.Join(" · ", statusBits);

        BuildMasteryList(player.Items);
    }

    private void BuildBreakdown(Bf5PlayerStats player, int total)
    {
        BreakdownBar.Children.Clear();
        BreakdownBar.ColumnDefinitions.Clear();
        BreakdownBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(1, player.WeaponKills), GridUnitType.Star) });
        BreakdownBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(1, player.VehicleKills), GridUnitType.Star) });
        BreakdownBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(1, player.CombatKills), GridUnitType.Star) });
        AddSegment(0, player.WeaponKills, "Accent");
        AddSegment(1, player.VehicleKills, "Success");
        AddSegment(2, player.CombatKills, "Warn");

        WeaponSplitText.Text = $"武器 {Pct(player.WeaponKills, total)}（{player.WeaponKills}）";
        VehicleSplitText.Text = $"载具 {Pct(player.VehicleKills, total)}（{player.VehicleKills}）";
        CombatSplitText.Text = $"战斗 {Pct(player.CombatKills, total)}（{player.CombatKills}）";
    }

    private void AddSegment(int column, int value, string brushKey)
    {
        if (value <= 0) return;
        var bar = new Border { Height = 10 };
        bar.SetResourceReference(Border.BackgroundProperty, brushKey);
        Grid.SetColumn(bar, column);
        BreakdownBar.Children.Add(bar);
    }

    private static string Pct(int value, int total) =>
        (Math.Round((double)value / Math.Max(1, total) * 100, 1)).ToString("0.0", CultureInfo.InvariantCulture) + "%";

    private void BuildMasteryList(IReadOnlyList<Bf5MasteryItem> items)
    {
        MasteryList.Items.Clear();
        foreach (var item in items)
        {
            var row = new Border
            {
                Padding = new Thickness(0, 9, 0, 9),
                BorderThickness = new Thickness(0, 0, 0, 1),
            };
            row.SetResourceReference(Border.BorderBrushProperty, "CardBorder");

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var namePanel = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            var name = new TextBlock
            {
                Text = item.DisplayName,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            name.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
            var raw = new TextBlock
            {
                Text = $"{CategoryName(item.Category)} · {item.RawKey}",
                FontSize = 10.5,
                Margin = new Thickness(0, 2, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            raw.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
            namePanel.Children.Add(name);
            namePanel.Children.Add(raw);
            Grid.SetRow(namePanel, 0);
            Grid.SetColumn(namePanel, 0);
            grid.Children.Add(namePanel);

            var rankBadge = new Border
            {
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(8, 3, 8, 3),
                Margin = new Thickness(0, 0, 14, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            rankBadge.SetResourceReference(Border.BackgroundProperty, "AccentSoft");
            var rankText = new TextBlock
            {
                Text = item.RankLabel,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
            };
            rankText.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
            rankBadge.Child = rankText;
            Grid.SetRow(rankBadge, 0);
            Grid.SetColumn(rankBadge, 1);
            grid.Children.Add(rankBadge);

            var nums = new TextBlock
            {
                Text = $"{item.Kills} 击杀 · {item.Headshots} 爆头（{item.HeadshotRate:0.0}%）",
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center,
                MinWidth = 190,
                TextAlignment = TextAlignment.Right,
            };
            nums.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
            Grid.SetRow(nums, 0);
            Grid.SetColumn(nums, 2);
            grid.Children.Add(nums);

            var progress = new Grid { Margin = new Thickness(0, 7, 0, 0), Height = 4 };
            var track = new Border { CornerRadius = new CornerRadius(2) };
            track.SetResourceReference(Border.BackgroundProperty, "CardBorder");
            progress.Children.Add(track);
            var fill = new Border { CornerRadius = new CornerRadius(2), Width = Math.Max(0, Math.Round(item.ProgressPct * 6.2, 0)) };
            fill.SetResourceReference(Border.BackgroundProperty, item.Rank >= item.MaxRank && item.MaxRank > 0 ? "Success" : "Accent");
            progress.Children.Add(fill);
            Grid.SetRow(progress, 1);
            Grid.SetColumnSpan(progress, 3);
            grid.Children.Add(progress);

            row.Child = grid;
            MasteryList.Items.Add(row);
        }
    }

    private static string CategoryName(Bf5ItemCategory category) => category switch
    {
        Bf5ItemCategory.Weapon => "武器 / 配备",
        Bf5ItemCategory.Vehicle => "载具 / 固定武备",
        _ => "战斗统计",
    };

    private void Refresh_Click(object sender, RoutedEventArgs e) => Reload();

    private void GoVersionSelect_Click(object sender, RoutedEventArgs e) => _onGoVersionSelect();

    private void OpenDir_Click(object sender, RoutedEventArgs e)
    {
        var dir = _snapshot?.DataDirectory;
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
        }
        catch
        {
            // 资源管理器不可用时忽略
        }
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        if (_snapshot is null || _snapshot.Players.Count == 0) return;
        var dialog = new SaveFileDialog
        {
            Filter = "JSON 文件|*.json",
            FileName = $"bf5-archive-{_playerName ?? "player"}-{DateTime.Now:yyyyMMdd}.json",
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            Bf5ArchiveService.ExportJson(_snapshot, dialog.FileName);
            MessageBox.Show("档案快照已导出，原始存档未做任何改动。", "导出完成", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"导出失败：{ex.Message}", "导出失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
