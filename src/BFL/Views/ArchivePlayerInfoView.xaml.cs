using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BFL.Models;
using BFL.Services;
using Microsoft.Win32;

namespace BFL.Views;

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

        ArchiveUi.AddTitle(Root, "玩家信息", "身份与头像仅保存在本机，档案只读");

        // 活体身份卡
        var idCard = ArchiveUi.Card(18, 12);
        var idStack = new StackPanel();
        var idGrid = ArchiveUi.TwoColumn(
            ArchiveUi.Text(identity?.Name ?? "未检测到玩家 ID", 20, "TextPrimary", bold: true),
            ArchiveUi.Badge(family switch { GameFamily.BF1 => "战地 1", GameFamily.BF5 => "战地 5", _ => "战地 4" }));
        idStack.Children.Add(idGrid);
        idStack.Children.Add(ArchiveUi.Text(
            identity is null
                ? "未在本机存档中找到玩家身份；请在「版本选择」中确认游戏与存档目录。"
                : $"来源：{PlayerIdentityService.DescribeSource(identity)}",
            11.5, "TextSecondary", wrap: TextWrapping.Wrap, margin: new Thickness(0, 6, 0, 0)));
        idStack.Children.Add(ArchiveUi.Text(
            "此 ID 直接取自当前版本存档文件，切换版本或修改存档后重新读取即更新，不使用固定名称。",
            11.5, "TextSecondary", wrap: TextWrapping.Wrap, margin: new Thickness(0, 6, 0, 0)));
        var refreshRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
        refreshRow.Children.Add(new Button
        {
            Content = "重新读取存档",
            Style = (Style)Application.Current.FindResource("SubtleButton"),
            Padding = new Thickness(10, 5, 10, 5),
            FontSize = 11.5,
        });
        ((Button)refreshRow.Children[^1]).Click += (_, _) => _onRefresh?.Invoke();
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
        idStack.Children.Add(refreshRow);
        idCard.Child = idStack;
        Root.Children.Add(idCard);

        // 头像调整
        var avatarCard = ArchiveUi.Card(16, 12);
        var avatarStack = new StackPanel();
        avatarStack.Children.Add(ArchiveUi.Text("头像设置", 13.5, "TextPrimary", bold: true));
        avatarStack.Children.Add(ArchiveUi.Text(
            "按「版本 + 玩家 ID」分别记忆；头像图片仅记录路径，不复制、不改动游戏文件。",
            11.5, "TextSecondary", wrap: TextWrapping.Wrap, margin: new Thickness(0, 4, 0, 0)));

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
        avatarStack.Children.Add(previewRow);
        avatarCard.Child = avatarStack;
        Root.Children.Add(avatarCard);

        // 多玩家切换（仅档案文件里存在多个 ID 时显示）
        if (playerNames.Count > 1)
        {
            var playerCard = ArchiveUi.Card(16, 12);
            var playerStack = new StackPanel();
            playerStack.Children.Add(ArchiveUi.Text("档案内玩家", 13.5, "TextPrimary", bold: true));
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
            foreach (var name in playerNames)
            {
                var btn = new Button
                {
                    Content = name,
                    Style = (Style)Application.Current.FindResource(name == selectedPlayer ? "PrimaryButton" : "SubtleButton"),
                    Padding = new Thickness(10, 5, 10, 5),
                    FontSize = 11.5,
                    Margin = new Thickness(0, 0, 8, 0),
                };
                var captured = name;
                btn.Click += (_, _) => _onSelectPlayer?.Invoke(captured);
                buttons.Children.Add(btn);
            }
            playerStack.Children.Add(buttons);
            playerCard.Child = playerStack;
            Root.Children.Add(playerCard);
        }

        // 本地备注
        var noteCard = ArchiveUi.Card(16, 12);
        var noteStack = new StackPanel();
        noteStack.Children.Add(ArchiveUi.Text("本地备注", 13.5, "TextPrimary", bold: true));
        var noteBox = new TextBox
        {
            Text = avatar.Note,
            Background = new SolidColorBrush(ThemeService.ColorFromHex("#262C37")),
            BorderBrush = new SolidColorBrush(ThemeService.ColorFromHex("#343C4B")),
            BorderThickness = new Thickness(1),
            Foreground = (Brush)Application.Current.FindResource("TextPrimary"),
            CaretBrush = Brushes.White,
            Padding = new Thickness(8, 6, 8, 6),
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Height = 64,
            Margin = new Thickness(0, 10, 0, 0),
            FontSize = 12.5,
        };
        noteStack.Children.Add(noteBox);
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
        noteStack.Children.Add(saveNote);
        noteCard.Child = noteStack;
        Root.Children.Add(noteCard);

        if (bf5 is not null)
        {
            ArchiveUi.AddEmpty(Root, "档案保护",
                "BFL 仅只读解析 Tonga-Loadout/data 下的 mastery.txt、preset.txt、status.txt 与 company_catalog.json；"
                + "不会修改任何游戏文件或第三方底座，导出快照也只写到用户指定的位置。");
        }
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
