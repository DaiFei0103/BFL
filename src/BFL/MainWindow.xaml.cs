using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BFL.Models;
using BFL.Services;
using BFL.Views;

namespace BFL;

public partial class MainWindow : Window
{
    private static readonly Dictionary<string, string[]> SecondaryTabsByModule = new()
    {
        ["修改器"] = ["热注入", "参数预设", "运行日志"],
        ["联机"] = ["房间", "服务器", "联机设置"],
        ["下载"] = ["环境检测", "组件下载", "版本更新"],
        ["设置"] = ["通用", "外观", "路径", "免责声明", "关于"],
    };

    private static readonly Dictionary<GameFamily, string> FamilyNames = new()
    {
        [GameFamily.BF1] = "战地 1",
        [GameFamily.BF4] = "战地 4",
        [GameFamily.BF5] = "战地 5",
    };

    private readonly Style _railItemStyle;
    private readonly ProfileState _state;
    private readonly ModState _modState;
    private LaunchPage? _launchPage;
    private string? _launchHint;
    private string _primary = "启动";
    private string? _launchSubView;
    private string _versionSettingsSection = "概览";
    private string? _archivePlayer;
    private GameFamily _selectedFamily = GameFamily.BF1;
    private int _wallpaperVersion = -1;
    private int _wallpaperClarity = -1;
    private bool _initialized;
    private bool _suppressTabChecked;

    public MainWindow()
    {
        InitializeComponent();
        _railItemStyle = (Style)FindResource("RailItemRadio");
        _state = ProfileStore.Load();
        _modState = ModStore.Load();
        BuildGameFamilyTabs();
        SelectPrimary("启动");
        ThemeService.Changed += ApplyThemeVisuals;
        ApplyThemeVisuals();
        _initialized = true;
    }

    private void Window_SourceInitialized(object? sender, EventArgs e) => GlassService.Attach(this);

    private void ApplyThemeVisuals()
    {
        if (BgWallpaper is null)
        {
            return;
        }
        // 仅在背景图文件或清晰度变化时重新解码/更新，避免每次调色都重读磁盘
        if (_wallpaperVersion != ThemeService.BackgroundVersion)
        {
            _wallpaperVersion = ThemeService.BackgroundVersion;
            try
            {
                if (ThemeService.HasBackgroundImage)
                {
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.UriSource = new Uri(ThemeService.BackgroundImage!);
                    bmp.EndInit();
                    BgWallpaper.Source = bmp;
                    BgWallpaper.Visibility = Visibility.Visible;
                }
                else
                {
                    BgWallpaper.Source = null;
                    BgWallpaper.Visibility = Visibility.Collapsed;
                }
            }
            catch
            {
                BgWallpaper.Source = null;
                BgWallpaper.Visibility = Visibility.Collapsed;
            }
            _wallpaperClarity = -1;
        }
        if (_wallpaperClarity != ThemeService.Clarity)
        {
            _wallpaperClarity = ThemeService.Clarity;
            // 清晰度 100 -> 无模糊；0 -> 强模糊（旧版逻辑）
            BgBlur.Radius = ThemeService.HasBackgroundImage ? (100 - ThemeService.Clarity) * 0.18 : 0;
        }
    }

    private void BuildGameFamilyTabs()
    {
        var games = new[]
        {
            (GameFamily.BF1, "战地 1"),
            (GameFamily.BF4, "战地 4（展示占位）"),
            (GameFamily.BF5, "战地 5"),
        };
        GameFamilyTabs.Children.Clear();
        foreach (var (family, label) in games)
        {
            var radio = new RadioButton
            {
                Content = label,
                GroupName = "GameFamily",
                Style = _railItemStyle,
                Tag = family,
            };
            radio.Checked += GameFamily_Checked;
            GameFamilyTabs.Children.Add(radio);
        }
    }

    private void GameFamily_Checked(object sender, RoutedEventArgs e)
    {
        if (!_initialized || sender is not RadioButton { Tag: GameFamily family })
        {
            return;
        }
        _selectedFamily = family;
        _launchHint = null;
        UpdateLaunchSubtitle();
        ShowLaunchSubContent();
    }

    private void UpdateLaunchSubtitle()
    {
        var hasProfile = _state.Profiles.Any(p => p.Family == _selectedFamily);
        var suffix = _launchHint ?? (hasProfile ? "已配置" : "未选择版本");
        LaunchSubtitle.Text = $"{FamilyNames[_selectedFamily]} · {suffix}";
    }

    private LaunchPage GetLaunchPage() => _launchPage ??= new LaunchPage();

    private void LaunchGame_Click(object sender, RoutedEventArgs e)
    {
        var offline = OfflineModeRadio.IsChecked == true;
        var mode = offline ? "离线" : "正版";
        var familyName = FamilyNames[_selectedFamily];
        LaunchResult result;

        if (_selectedFamily == GameFamily.BF4)
        {
            result = new LaunchResult(false, "战地 4 仅作展示占位，暂不执行启动", null, null);
        }
        else
        {
            var profile = _state.Profiles.FirstOrDefault(p => p.Family == _selectedFamily)
                ?? new GameProfile { Family = _selectedFamily, Name = familyName };
            result = LaunchService.Launch(profile, offline);
            if (result.Started)
            {
                profile.LastLaunchedAt = DateTimeOffset.Now;
                SaveProfile(profile);
            }
        }

        _launchHint = result.Started ? "已启动" : "启动检查未通过";
        UpdateLaunchSubtitle();
        GetLaunchPage().ShowLaunchResult(result, familyName, mode);
        if (_primary == "启动" && _launchSubView is null)
        {
            PrimaryContent.Content = _launchPage;
        }
    }

    private void ShowLaunchSubContent()
    {
        if (_launchSubView is null)
        {
            return;
        }
        VersionSettingsName.Text = FamilyNames[_selectedFamily];
        if (_launchSubView == "用户信息")
        {
            var bf5 = _state.Profiles.FirstOrDefault(p => p.Family == GameFamily.BF5)
                ?? new GameProfile { Family = GameFamily.BF5, Name = FamilyNames[GameFamily.BF5] };
            PrimaryContent.Content = new PlayerProfilePage(bf5, _archivePlayer,
                BuildUserInfoRail, () => EnterLaunchSubView("版本选择"));
            return;
        }
        var profile = _state.Profiles.FirstOrDefault(p => p.Family == _selectedFamily)
            ?? new GameProfile { Family = _selectedFamily, Name = FamilyNames[_selectedFamily] };
        if (_launchSubView == "版本设置")
        {
            SelectVersionSettingsSection(profile);
            return;
        }
        PrimaryContent.Content = new GameDetailPage(_selectedFamily, profile, SaveProfile);
    }

    private void VersionSettingsTab_Checked(object sender, RoutedEventArgs e)
    {
        if (_initialized && !_suppressTabChecked && sender is RadioButton { Content: string section })
        {
            _versionSettingsSection = section;
            if (_launchSubView == "版本设置")
            {
                ShowLaunchSubContent();
            }
        }
    }

    private void SelectVersionSettingsSection(GameProfile profile)
    {
        PrimaryContent.Content = _versionSettingsSection switch
        {
            "Mod 管理" => new ModManagerPage(profile, _modState, () => ModStore.Save(_modState),
                () => EnterLaunchSubView("版本选择")),
            _ => new VersionOverviewPage(_selectedFamily, FamilyNames[_selectedFamily], profile,
                SaveProfile, () => EnterLaunchSubView("版本选择")),
        };
    }

    private void SaveProfile(GameProfile profile)
    {
        if (!_state.Profiles.Any(p => p.Id == profile.Id))
        {
            _state.Profiles.Add(profile);
        }
        ProfileStore.Save(_state);
        UpdateLaunchSubtitle();
    }

    private void VersionSelect_Click(object sender, RoutedEventArgs e) => EnterLaunchSubView("版本选择");

    private void VersionSettings_Click(object sender, RoutedEventArgs e) => EnterLaunchSubView("版本设置");

    private void UserInfo_Click(object sender, MouseButtonEventArgs e) => EnterLaunchSubView("用户信息");

    private void BuildUserInfoRail(IReadOnlyList<Bf5PlayerStats> players)
    {
        UserInfoTabs.Children.Clear();
        var header = new TextBlock
        {
            Text = "战地 5 · 离线连队档案",
            Foreground = (Brush)FindResource("RailTextDim"),
            FontSize = 11.5,
            Margin = new Thickness(20, 0, 16, 10),
        };
        UserInfoTabs.Children.Add(header);

        if (players.Count == 0)
        {
            UserInfoTabs.Children.Add(new TextBlock
            {
                Text = "暂无玩家档案",
                Foreground = (Brush)FindResource("RailTextDim"),
                FontSize = 12,
                Margin = new Thickness(20, 4, 16, 0),
            });
            return;
        }

        _suppressTabChecked = true;
        try
        {
            foreach (var player in players)
            {
                var radio = new RadioButton
                {
                    Style = _railItemStyle,
                    GroupName = "ArchivePlayer",
                    Tag = player.Name,
                    Content = player.Name,
                    IsChecked = player.Name == _archivePlayer,
                };
                radio.Checked += ArchivePlayer_Checked;
                UserInfoTabs.Children.Add(radio);
            }
        }
        finally
        {
            _suppressTabChecked = false;
        }
    }

    private void ArchivePlayer_Checked(object sender, RoutedEventArgs e)
    {
        if (_initialized && !_suppressTabChecked && sender is RadioButton { Tag: string name })
        {
            _archivePlayer = name;
            ShowLaunchSubContent();
        }
    }

    private void EnterLaunchSubView(string subView)
    {
        _launchSubView = subView;
        DefaultRail.Visibility = Visibility.Collapsed;
        SecondaryRail.Visibility = Visibility.Collapsed;
        GameSelectRail.Visibility = subView == "版本选择" ? Visibility.Visible : Visibility.Collapsed;
        VersionSettingsRail.Visibility = subView == "版本设置" ? Visibility.Visible : Visibility.Collapsed;
        UserInfoRail.Visibility = subView == "用户信息" ? Visibility.Visible : Visibility.Collapsed;
        BrandBlock.Visibility = Visibility.Collapsed;
        SubNavBlock.Visibility = Visibility.Visible;
        SubBackButton.Visibility = Visibility.Visible;
        SubNavTitle.Text = subView;

        if (subView == "版本选择" || subView == "版本设置")
        {
            _suppressTabChecked = true;
            try
            {
                foreach (var radio in GameFamilyTabs.Children.OfType<RadioButton>())
                {
                    radio.IsChecked = radio.Tag is GameFamily tagged && tagged == _selectedFamily;
                }
                if (subView == "版本设置")
                {
                    _versionSettingsSection = "概览";
                    foreach (var radio in VersionSettingsTabs.Children.OfType<RadioButton>())
                    {
                        radio.IsChecked = radio.Content as string == "概览";
                    }
                }
            }
            finally
            {
                _suppressTabChecked = false;
            }
        }
        UpdateLaunchSubtitle();
        ShowLaunchSubContent();
    }

    private void BackToMain_Click(object sender, RoutedEventArgs e)
    {
        _launchSubView = null;
        DefaultRail.Visibility = Visibility.Visible;
        GameSelectRail.Visibility = Visibility.Collapsed;
        VersionSettingsRail.Visibility = Visibility.Collapsed;
        UserInfoRail.Visibility = Visibility.Collapsed;
        SecondaryRail.Visibility = Visibility.Collapsed;
        BrandBlock.Visibility = Visibility.Visible;
        SubNavBlock.Visibility = Visibility.Collapsed;
        SubBackButton.Visibility = Visibility.Collapsed;
        UpdateLaunchSubtitle();
        PrimaryContent.Content = GetLaunchPage();
    }

    private void PrimaryTab_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: string module })
        {
            SelectPrimary(module);
        }
    }

    private void SecondaryTab_Checked(object sender, RoutedEventArgs e)
    {
        if (!_suppressTabChecked && sender is RadioButton { Content: string section })
        {
            SelectSecondary(section);
        }
    }

    private void SelectPrimary(string module)
    {
        if (PrimaryContent is null)
        {
            return;
        }
        _primary = module;
        var isLaunch = module == "启动";
        BrandBlock.Visibility = Visibility.Visible;
        SubNavBlock.Visibility = Visibility.Collapsed;
        SubBackButton.Visibility = Visibility.Collapsed;
        GameSelectRail.Visibility = Visibility.Collapsed;
        VersionSettingsRail.Visibility = Visibility.Collapsed;
        UserInfoRail.Visibility = Visibility.Collapsed;

        if (isLaunch)
        {
            _launchSubView = null;
            DefaultRail.Visibility = Visibility.Visible;
            SecondaryRail.Visibility = Visibility.Collapsed;
            UpdateLaunchSubtitle();
            PrimaryContent.Content = GetLaunchPage();
            return;
        }

        _launchSubView = null;
        DefaultRail.Visibility = Visibility.Collapsed;
        SecondaryRail.Visibility = Visibility.Visible;
        var sections = SecondaryTabsByModule.TryGetValue(module, out var list) ? list : [];
        RebuildSecondaryTabs(sections);
    }

    // 每次切换大类都重建二级标签，避免容器复用时残留旧的 IsChecked 高亮
    private void RebuildSecondaryTabs(string[] sections)
    {
        _suppressTabChecked = true;
        try
        {
            SecondaryTabs.Children.Clear();
            foreach (var section in sections)
            {
                var radio = new RadioButton
                {
                    Content = section,
                    GroupName = "SecondaryTab",
                    Style = _railItemStyle,
                };
                radio.Checked += SecondaryTab_Checked;
                SecondaryTabs.Children.Add(radio);
            }
            if (SecondaryTabs.Children.Count > 0)
            {
                ((RadioButton)SecondaryTabs.Children[0]).IsChecked = true;
            }
        }
        finally
        {
            _suppressTabChecked = false;
        }
        if (sections.Length > 0)
        {
            SelectSecondary(sections[0]);
        }
    }

    private void SelectSecondary(string section)
    {
        if (_primary == "启动")
        {
            return;
        }
        PrimaryContent.Content = section switch
        {
            "外观" => new AppearancePage(),
            "关于" => new AboutPage(),
            _ => new PlaceholderPage(),
        };
    }

    private void TopBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
