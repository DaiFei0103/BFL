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

/// <summary>玩家信息：活体身份卡片网格 + 战绩属性条 + 头像与备注分层设置。</summary>
public sealed partial class ArchivePlayerInfoView : UserControl
{
    private AvatarConfig _avatar = new();
    private Action<AvatarConfig>? _onAvatarSave;
    private Action<string>? _onSelectPlayer;
    private Action? _onRefresh;

    public ArchivePlayerInfoView()
    {
        InitializeComponent();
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
            _ => "战地 4",
        };
        ArchiveUi.SectionHeader(Root, "玩家信息 · 活体身份 · 头像设置",
            $"{versionLabel} · 身份直接取自当前版本存档文件");

        var names = playerNames.Count > 0 ? playerNames :
            (!string.IsNullOrWhiteSpace(identity?.Name) ? [identity.Name] : []);
        Root.Children.Add(ArchiveUi.FilterRow("档案内玩家（点击切换）", null,
            $"{names.Count} 位玩家", out _));

        var grid = ArchiveUi.CardGrid(4, 14);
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
            identity is null
                ? "未在本机存档中找到玩家身份；请在「版本选择」中确认游戏与存档目录。"
                : $"来源：{PlayerIdentityService.DescribeSource(identity)}",
            ArchiveUi.Badge(versionLabel));

        if (player is not null)
        {
            var kills = player.TotalKills;
            var headshots = player.TotalHeadshots;
            var maxGroup = new[]
            {
                kills, player.Items.Count,
                player.Items.Count(i => i.Rank >= i.MaxRank && i.MaxRank > 0),
            }.Max();
            detail.Children.Add(ArchiveUi.StatBar("总击杀",
                kills.ToString(CultureInfo.InvariantCulture), maxGroup > 0 ? kills * 100.0 / maxGroup : 0,
                gold: true));
            detail.Children.Add(ArchiveUi.StatBar("爆头率",
                kills > 0 ? $"{headshots * 100.0 / kills:0.0}%" : "0.0%",
                kills > 0 ? headshots * 100.0 / kills : 0, top: 4));
            detail.Children.Add(ArchiveUi.StatBar("精通条目",
                player.Items.Count.ToString(CultureInfo.InvariantCulture),
                maxGroup > 0 ? player.Items.Count * 100.0 / maxGroup : 0, top: 4));
            detail.Children.Add(ArchiveUi.StatBar("满级精通",
                player.Items.Count(i => i.Rank >= i.MaxRank && i.MaxRank > 0).ToString(CultureInfo.InvariantCulture),
                maxGroup > 0 ? player.Items.Count(i => i.Rank >= i.MaxRank && i.MaxRank > 0) * 100.0 / maxGroup : 0,
                top: 4));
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
        AddNoteSection(avatar);

        if (bf5 is not null)
        {
            var protect = ArchiveUi.Card(16, 0);
            var stack = new StackPanel();
            stack.Children.Add(ArchiveUi.Text("档案保护", 13, "TextPrimary", bold: true));
            stack.Children.Add(ArchiveUi.Text(
                "BFL 仅只读解析 Tonga-Loadout/data 下的 mastery.txt、preset.txt、status.txt 与 company_catalog.json；"
                + "不会修改任何游戏文件或第三方底座，导出快照也只写到用户指定的位置。",
                11.5, "TextSecondary", wrap: TextWrapping.Wrap, margin: new Thickness(0, 8, 0, 0)));
            protect.Child = stack;
            Root.Children.Add(protect);
        }
    }

    private void AddAvatarSection(GameFamily family, PlayerIdentity? identity, AvatarConfig avatar)
    {
        var card = ArchiveUi.Card(16, 12);
        var stack = new StackPanel();
        ArchiveUi.SubHeader(stack, "头像设置",
            ArchiveUi.Text("按「版本 + 玩家 ID」分别记忆", 11.5, "TextSecondary"));
        stack.Children.Add(ArchiveUi.Text(
            "头像图片仅记录路径，不复制、不改动游戏文件。",
            11.5, "TextSecondary", wrap: TextWrapping.Wrap));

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
        actions.Children.Add(ArchiveUi.Text(
            avatar.Mode == "Image" ? $"当前：自定义图片（{Path.GetFileName(avatar.ImagePath)}）" : "当前：ID 首字头像",
            11, "TextSecondary", margin: new Thickness(0, 8, 0, 0)));
        previewRow.Children.Add(actions);
        stack.Children.Add(previewRow);
        card.Child = stack;
        Root.Children.Add(card);
    }

    private void AddNoteSection(AvatarConfig avatar)
    {
        var card = ArchiveUi.Card(16, 12);
        var stack = new StackPanel();
        ArchiveUi.SubHeader(stack, "本地备注");
        var noteBox = new TextBox
        {
            Text = avatar.Note,
            Background = new SolidColorBrush(ThemeService.ColorFromHex("#FFFFFF")),
            BorderBrush = new SolidColorBrush(ThemeService.ColorFromHex("#E4E7EC")),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 6, 8, 6),
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Height = 64,
            Margin = new Thickness(0, 6, 0, 0),
            FontSize = 12.5,
        };
        noteBox.SetResourceReference(Control.BackgroundProperty, "CardBg");
        noteBox.SetResourceReference(Control.BorderBrushProperty, "CardBorder");
        noteBox.SetResourceReference(Control.ForegroundProperty, "TextPrimary");
        stack.Children.Add(noteBox);
        var saveNote = new Button
        {
            Content = "保存备注",
            Style = (Style)Application.Current.FindResource("SubtleButton"),
            HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(10, 5, 10, 5),
            FontSize = 11.5,
            Margin = new Thickness(0, 10, 0, 0),
        };
        saveNote.Click += (_, _) => Save(new AvatarConfig
        {
            Mode = _avatar.Mode,
            ImagePath = _avatar.ImagePath,
            AccentHex = _avatar.AccentHex,
            Note = noteBox.Text,
        });
        stack.Children.Add(saveNote);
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
