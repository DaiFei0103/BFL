using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BFL.Models;
using BFL.Services;
using Microsoft.Win32;

namespace BFL.Views;

/// <summary>玩家信息：活体身份卡片网格 + 战绩属性条 + 头像设置。</summary>
public sealed partial class ArchivePlayerInfoView : UserControl
{
    private AvatarConfig _avatar = new();
    private Action<AvatarConfig>? _onAvatarSave;
    private Action<string>? _onSelectPlayer;
    private Action? _onRefresh;

    public ArchivePlayerInfoView()
    {
        InitializeComponent();
        ArchiveUi.AttachScrollToTop(PageScroll, ToTopButton);
    }

    public void Bind(
        GameFamily family,
        PlayerIdentity? identity,
        AvatarConfig avatar,
        Bf5ArchiveSnapshot? bf5,
        IReadOnlyList<string> playerNames,
        string? selectedPlayer,
        Action<AvatarConfig> onAvatarSave,
        Action<string> onSelectPlayer,
        Action onRefresh)
    {
        _avatar = avatar;
        _onAvatarSave = onAvatarSave;
        _onSelectPlayer = onSelectPlayer;
        _onRefresh = onRefresh;
        Root.Children.Clear();

        var versionLabel = family switch
        {
            GameFamily.BF1 => "战地 1",
            GameFamily.BF5 => "战地 5",
            _ => "战地 2042",
        };
        ArchiveUi.SectionHeaderTip(Root, "玩家信息",
            $"{versionLabel} · 身份直接取自当前版本存档文件");

        var names = playerNames.Count > 0 ? playerNames :
            (!string.IsNullOrWhiteSpace(identity?.Name) ? [identity.Name] : []);

        var grid = ArchiveUi.CardGrid(4, 14);
        grid.ToolTip = $"档案内玩家（点击切换） · {names.Count} 位玩家";
        foreach (var name in names)
        {
            var captured = name;
            grid.Children.Add(ArchiveUi.ItemCard(
                name, name == identity?.Name ? "当前活体 ID" : "档案记录",
                name == selectedPlayer, name == identity?.Name ? "活体" : null,
                () => _onSelectPlayer?.Invoke(captured)));
        }
        Root.Children.Add(grid);

        var player = bf5?.Players.FirstOrDefault(p => p.Name == selectedPlayer);
        var detail = new StackPanel();
        ArchiveUi.DetailHeader(detail,
            identity?.Name ?? selectedPlayer ?? "未检测到玩家 ID",
            null,
            ArchiveUi.Badge(versionLabel));
        detail.ToolTip = identity is null
            ? "未在本机存档中找到玩家身份；请在「版本选择」中确认游戏与存档目录。"
            : $"来源：{PlayerIdentityService.DescribeSource(identity)}"
              + (player is null ? string.Empty : " · 进度条口径：总击杀对比档案最高玩家，其余为真实占比。");

        if (player is not null)
        {
            var kills = player.TotalKills;
            var headshots = player.TotalHeadshots;
            var maxed = player.Items.Count(i => i.Rank >= i.MaxRank && i.MaxRank > 0);
            var maxKills = bf5?.Players.Max(p => p.TotalKills) ?? kills;
            double Share(int v) => kills > 0 ? Math.Clamp(Math.Round(v * 100.0 / kills, 1), 0, 100) : 0;
            var maxedRatio = player.Items.Count > 0 ? maxed * 100.0 / player.Items.Count : 0;

            detail.Children.Add(ArchiveUi.StatBar("总击杀",
                kills.ToString(CultureInfo.InvariantCulture),
                maxKills > 0 ? kills * 100.0 / maxKills : 0,
                gold: true));
            detail.Children.Add(ArchiveUi.StatBar("武器击杀",
                player.WeaponKills.ToString(CultureInfo.InvariantCulture), Share(player.WeaponKills), top: 4));
            detail.Children.Add(ArchiveUi.StatBar("载具击杀",
                player.VehicleKills.ToString(CultureInfo.InvariantCulture), Share(player.VehicleKills), top: 4));
            detail.Children.Add(ArchiveUi.StatBar("特殊击杀",
                player.CombatKills.ToString(CultureInfo.InvariantCulture), Share(player.CombatKills), top: 4));
            detail.Children.Add(ArchiveUi.StatBar("爆头率",
                kills > 0 ? $"{headshots * 100.0 / kills:0.0}%" : "0.0%",
                kills > 0 ? headshots * 100.0 / kills : 0, top: 4));
            detail.Children.Add(ArchiveUi.StatBar("满级精通",
                $"{maxed} / {player.Items.Count}", maxedRatio, top: 4));
        }

        var refreshRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
        var refresh = new Button
        {
            Content = "重新读取存档",
            Style = (Style)Application.Current.FindResource("SubtleButton"),
            Padding = new Thickness(10, 5, 10, 5),
            FontSize = 11.5,
        };
        refresh.Click += (_, _) => _onRefresh?.Invoke();
        refreshRow.Children.Add(refresh);
        if (identity is not null && File.Exists(identity.SourcePath))
        {
            var openBtn = new Button
            {
                Content = "打开档案目录",
                Style = (Style)Application.Current.FindResource("SubtleButton"),
                Padding = new Thickness(10, 5, 10, 5),
                FontSize = 11.5,
                Margin = new Thickness(8, 0, 0, 0),
            };
            openBtn.Click += (_, _) => OpenFolder(Path.GetDirectoryName(identity.SourcePath));
            refreshRow.Children.Add(openBtn);
        }
        detail.Children.Add(refreshRow);
        var detailCard = ArchiveUi.Card(16, 12);
        detailCard.Child = detail;
        Root.Children.Add(detailCard);

        AddAvatarSection(family, identity, avatar);
    }

    private void AddAvatarSection(GameFamily family, PlayerIdentity? identity, AvatarConfig avatar)
    {
        var card = ArchiveUi.Card(16, 12);
        var stack = new StackPanel();
        var sub = ArchiveUi.Text("头像设置", 13, "TextPrimary", bold: true,
            margin: new Thickness(0, 0, 0, 8));
        sub.ToolTip = "按「版本 + 玩家 ID」分别记忆；头像图片仅记录路径，不复制、不改动游戏文件。";
        stack.Children.Add(sub);

        var previewRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0) };
        var box = new Border
        {
            Width = 60,
            Height = 60,
            CornerRadius = new CornerRadius(14),
            ClipToBounds = true,
            VerticalAlignment = VerticalAlignment.Center,
        };
        box.Background = ParseBrush(avatar.AccentHex) ?? new SolidColorBrush(ThemeService.ColorFromHex("#3A4D6B"));
        var initial = ArchiveUi.Text(identity?.Initial ?? "?", 24, "TextPrimary", bold: true);
        initial.HorizontalAlignment = HorizontalAlignment.Center;
        initial.VerticalAlignment = VerticalAlignment.Center;
        initial.Foreground = Brushes.White;
        if (avatar.Mode == "Image" && File.Exists(avatar.ImagePath))
        {
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(avatar.ImagePath);
                bmp.EndInit();
                box.Child = new Image { Source = bmp, Stretch = Stretch.UniformToFill };
            }
            catch { box.Child = initial; }
        }
        else
        {
            box.Child = initial;
        }
        previewRow.Children.Add(box);

        var actions = new StackPanel { Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        var btnRow = new StackPanel { Orientation = Orientation.Horizontal };
        var pickImage = new Button { Content = "选择图片", Style = (Style)Application.Current.FindResource("SubtleButton"), Padding = new Thickness(10, 5, 10, 5), FontSize = 11.5 };
        pickImage.Click += PickImage_Click;
        btnRow.Children.Add(pickImage);
        var useInitial = new Button { Content = "使用首字", Style = (Style)Application.Current.FindResource("SubtleButton"), Padding = new Thickness(10, 5, 10, 5), FontSize = 11.5, Margin = new Thickness(8, 0, 0, 0) };
        useInitial.Click += (_, _) => Save(new AvatarConfig { Mode = "Initial", AccentHex = _avatar.AccentHex, Note = _avatar.Note });
        btnRow.Children.Add(useInitial);
        var pickColor = new Button { Content = "背景配色", Style = (Style)Application.Current.FindResource("SubtleButton"), Padding = new Thickness(10, 5, 10, 5), FontSize = 11.5, Margin = new Thickness(8, 0, 0, 0) };
        pickColor.Click += PickColor_Click;
        btnRow.Children.Add(pickColor);
        actions.Children.Add(btnRow);
        actions.ToolTip = avatar.Mode == "Image"
            ? $"当前：自定义图片（{Path.GetFileName(avatar.ImagePath)}）"
            : "当前：ID 首字头像";
        previewRow.Children.Add(actions);
        stack.Children.Add(previewRow);
        card.Child = stack;
        Root.Children.Add(card);
    }

    private void PickImage_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Filter = "图片文件|*.png;*.jpg;*.jpeg;*.webp;*.bmp",
            Title = "选择档案头像图片",
        };
        if (dialog.ShowDialog() != true) return;
        Save(new AvatarConfig
        {
            Mode = "Image",
            ImagePath = dialog.FileName,
            AccentHex = _avatar.AccentHex,
            Note = _avatar.Note,
        });
    }

    private void PickColor_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ColorPickerDialog(string.IsNullOrWhiteSpace(_avatar.AccentHex) ? "#3A4D6B" : _avatar.AccentHex)
        {
            Owner = Window.GetWindow(this),
        };
        if (dialog.ShowDialog() != true) return;
        Save(new AvatarConfig
        {
            Mode = _avatar.Mode,
            ImagePath = _avatar.ImagePath,
            AccentHex = dialog.SelectedHex ?? string.Empty,
            Note = _avatar.Note,
        });
    }

    private void Save(AvatarConfig config)
    {
        _avatar = config;
        _onAvatarSave?.Invoke(config);
    }

    private static Brush? ParseBrush(string? hex) =>
        ThemeService.IsValidHex(hex) ? new SolidColorBrush(ThemeService.ColorFromHex(hex!)) : null;

    private static void OpenFolder(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) return;
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        }
        catch { }
    }
}
