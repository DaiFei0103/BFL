using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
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

    private static readonly string[] ArchiveSections = ["玩家信息", "步兵档案", "载具档案", "武器精通", "功勋成绩"];

    private readonly Style _railItemStyle;
    private readonly ProfileState _state;
    private readonly ModState _modState;
    private LaunchPage? _launchPage;
    private string? _launchHint;
    private string _primary = "启动";
    private string? _launchSubView;
    private string _versionSettingsSection = "概览";
    private string _archiveSection = "玩家信息";
    private readonly Dictionary<string, PlayerProfilePage> _archivePageCache = new(StringComparer.Ordinal);
    private GameFamily _selectedFamily = GameFamily.BF1;
    private PlayerIdentity? _identity;
    private DateTime _lastIdentityCheck = DateTime.MinValue;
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
        Bf5Session.Changed += () => Dispatcher.BeginInvoke(new Action(UpdateLaunchSubtitle));
        _bf5LiveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _bf5LiveTimer.Tick += (_, _) => RefreshBf5LiveStatus();
        _bf5LiveTimer.Start();
        ApplyThemeVisuals();
        Activated += Window_Activated;
        _initialized = true;
        UpdateIdentity(true);
        UpdateLaunchSubtitle();
    }

    private void Window_SourceInitialized(object? sender, EventArgs e) => GlassService.Attach(this);

    // 窗口重新获得焦点时低成本复查存档变化，使外部修改后的 ID 立即反映到头像区
    private void Window_Activated(object? sender, EventArgs e)
    {
        if (!_initialized) return;
        var before = _identity?.Signature;
        UpdateIdentity();
        if (_identity?.Signature != before && _launchSubView == "用户信息")
        {
            ShowLaunchSubContent();
        }
        RefreshBf5LiveStatus();
    }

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
        UpdateIdentity(true);
        UpdateLaunchSubtitle();
        ShowLaunchSubContent();
        if (_launchSubView is null)
        {
            PrimaryContent.Content = GetLaunchPage();
        }
    }

    private void UpdateIdentity(bool force = false)
    {
        if (!force && DateTime.UtcNow - _lastIdentityCheck < TimeSpan.FromMilliseconds(400))
        {
            return;
        }
        _lastIdentityCheck = DateTime.UtcNow;
        var identity = PlayerIdentityService.Resolve(ResolveProfile(_selectedFamily));
        _identity = identity;
        RefreshAvatarDisplay();
    }

    private void RefreshAvatarDisplay()
    {
        var cfg = AvatarStore.Get(AvatarStore.Load(), _selectedFamily, _identity?.Name);
        AvatarInitial.Text = _identity?.Initial ?? "—";
        var showImage = cfg.Mode == "Image" && File.Exists(cfg.ImagePath);
        if (showImage)
        {
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(cfg.ImagePath);
                bmp.EndInit();
                AvatarImage.Source = bmp;
            }
            catch
            {
                showImage = false;
                AvatarImage.Source = null;
            }
        }
        else
        {
            AvatarImage.Source = null;
        }
        AvatarImage.Visibility = showImage ? Visibility.Visible : Visibility.Collapsed;
        AvatarInitial.Visibility = showImage ? Visibility.Collapsed : Visibility.Visible;
        AvatarBox.Background = ThemeService.IsValidHex(cfg.AccentHex)
            ? new SolidColorBrush(ThemeService.ColorFromHex(cfg.AccentHex))
            : new SolidColorBrush(ThemeService.ColorFromHex("#3A4D6B"));

        IdentityName.Text = _identity?.Name ?? "未检测到玩家 ID";
        IdentityStatus.Text = _identity is null
            ? "未读取到存档"
            : $"{FamilyNames[_selectedFamily]} · 离线账户";
        IdentityName.ToolTip = _identity is null
            ? "未从当前版本存档中检测到玩家 ID"
            : PlayerIdentityService.DescribeSource(_identity);
    }

    private void UpdateLaunchSubtitle()
    {
        var hasProfile = _state.Profiles.Any(p => p.Family == _selectedFamily);
        if (_selectedFamily == GameFamily.BF5 && OfflineModeRadio.IsChecked == true)
        {
            LaunchSubtitle.Text = $"战地 5 · {Bf5LiveStateText()}";
            return;
        }
        var suffix = _launchHint ?? (hasProfile ? "已配置" : _identity is not null ? "已读取档案" : "未选择版本");
        LaunchSubtitle.Text = $"{FamilyNames[_selectedFamily]} · {suffix}";
    }

    private readonly DispatcherTimer _bf5LiveTimer;
    private bool _autoAttachRunning;
    private long _nextAutoAttachAt;

    /// <summary>
    /// 每 2 秒按真实进程与控制通道刷新左下角状态（不依赖窗口切焦点或启动结果回调）。
    /// bfv.exe 消失立即清掉残留连接；检测到游戏在跑但控制通道未连时自动尝试接管（例如 DISPATCH 点击检测误报失败后游戏才起来）。
    /// </summary>
    private void RefreshBf5LiveStatus()
    {
        if (_selectedFamily != GameFamily.BF5 || OfflineModeRadio.IsChecked != true)
        {
            UpdateLaunchSubtitle();
            return;
        }

        var gameRunning = Bf5DirectLaunchService.GameProcessRunning();
        if (gameRunning)
        {
            if (_launchHint == "未能启动")
            {
                _launchHint = null;
            }
            if (!_launching && !Bf5Session.IsConnected && Environment.TickCount64 >= _nextAutoAttachAt)
            {
                _nextAutoAttachAt = Environment.TickCount64 + 5000;
                _ = TryAutoAttachBf5Async();
            }
        }
        else if (!_launching && Bf5Session.Client is not null)
        {
            Bf5Session.Disconnect();
        }

        UpdateLaunchSubtitle();
    }

    private async Task TryAutoAttachBf5Async()
    {
        if (_autoAttachRunning)
        {
            return;
        }
        _autoAttachRunning = true;
        try
        {
            await Bf5Session.EnsureConnectedAsync(1500);
        }
        catch
        {
            // 控制通道尚未就绪或正在进图，下一个节流周期自动重试
        }
        finally
        {
            _autoAttachRunning = false;
        }
    }

    /// <summary>BF5 离线：底部按钮副标题按真实进程/控制通道实时推导，不保留过期的“已启动 / 未能启动”。</summary>
    private string Bf5LiveStateText()
    {
        if (_launching)
        {
            return "正在启动…";
        }
        if (Bf5DirectLaunchService.GameProcessRunning())
        {
            if (Bf5Session.IsConnected)
            {
                return Bf5Session.State?.InMatch == true ? "对局中" : "已连接";
            }
            return "游戏运行中";
        }
        return _launchHint == "未能启动" ? "未能启动" : "未运行";
    }

    private GameProfile ResolveProfile(GameFamily family) =>
        _state.Profiles.FirstOrDefault(p => p.Family == family)
        ?? new GameProfile { Family = family, Name = FamilyNames[family] };

    private LaunchPage GetLaunchPage()
    {
        if (_launchPage is null)
        {
            _launchPage = new LaunchPage { SaveProfile = SaveProfile };
        }
        _launchPage.Bind(ResolveProfile(_selectedFamily), _selectedFamily);
        return _launchPage;
    }

    private bool _launching;

    private async void LaunchGame_Click(object sender, RoutedEventArgs e)
    {
        if (_launching)
        {
            return;
        }
        var offline = OfflineModeRadio.IsChecked == true;
        var family = _selectedFamily;
        if (offline && family == GameFamily.BF5)
        {
            await LaunchBf5OfflineAsync();
            return;
        }

        var mode = offline ? "离线" : "正版";
        var familyName = FamilyNames[family];
        LaunchResult result;

        if (family == GameFamily.BF4)
        {
            result = new LaunchResult(false, "战地 4 仅作展示占位，暂不执行启动", null, null);
        }
        else
        {
            var profile = ResolveProfile(family);
            result = LaunchService.Launch(profile, offline);
            if (result.Started)
            {
                profile.LastLaunchedAt = DateTimeOffset.Now;
                SaveProfile(profile);
                GetLaunchPage().Bind(profile, family);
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

    /// <summary>
    /// BF5 离线一键直启：BFL 后台完成 Frosty 配置 → Tonga 等待注入 → Frosty -launch → 等待 bfv.exe；
    /// 期间按钮禁用并持续刷新加载态，用户无需切到 Tonga / Frosty。
    /// </summary>
    private async Task LaunchBf5OfflineAsync()
    {
        const string familyName = "战地 5";
        var profile = ResolveProfile(GameFamily.BF5);
        var page = GetLaunchPage();
        _launching = true;
        LaunchPrimaryButton.IsEnabled = false;
        _launchHint = "正在启动游戏…";
        UpdateLaunchSubtitle();
        page.ShowLaunchProgress("正在检查游戏与模组环境…");
        if (_primary == "启动" && _launchSubView is null)
        {
            PrimaryContent.Content = page;
        }

        try
        {
            var progress = new Progress<string>(text =>
            {
                if (!_launching)
                {
                    return;
                }
                if (_selectedFamily == GameFamily.BF5)
                {
                    LaunchSubtitle.Text = $"{familyName} · {text}";
                }
                page.ShowLaunchProgress(text);
            });
            var result = await Task.Run(() => Bf5DirectLaunchService.Launch(profile, progress));
            _launching = false;
            if (result.Started)
            {
                profile.LastLaunchedAt = DateTimeOffset.Now;
                SaveProfile(profile);
            }
            _launchHint = result.Started ? null : "未能启动";
            UpdateLaunchSubtitle();
            page.ShowLaunchResult(result, familyName, "离线");
            if (_primary == "启动" && _launchSubView is null)
            {
                PrimaryContent.Content = page;
            }
        }
        catch (Exception ex)
        {
            _launching = false;
            _launchHint = "未能启动";
            UpdateLaunchSubtitle();
            page.ShowLaunchResult(new LaunchResult(false, $"启动异常：{ex.Message}", null, null), familyName, "离线");
        }
        finally
        {
            _launching = false;
            LaunchPrimaryButton.IsEnabled = true;
        }
    }

    private void ShowLaunchSubContent()
    {
        if (_launchSubView is null)
        {
            return;
        }
        if (_launchSubView == "用户信息")
        {
            var pageProfile = ResolveProfile(_selectedFamily);
            var cacheKey = $"{_selectedFamily}|{_archiveSection}|{pageProfile.GameExecutable}|{pageProfile.SavePath}";
            if (_archivePageCache.TryGetValue(cacheKey, out var cachedPage))
            {
                PrimaryContent.Content = cachedPage;
                cachedPage.OnReactivatedFromCache();
                return;
            }
            var page = new PlayerProfilePage(
                pageProfile,
                _selectedFamily,
                _archiveSection,
                identity =>
                {
                    if (identity?.Signature != _identity?.Signature)
                    {
                        _identity = identity;
                        RefreshAvatarDisplay();
                        UpdateLaunchSubtitle();
                    }
                },
                () => EnterLaunchSubView("版本选择"),
                RefreshAvatarDisplay);
            _archivePageCache[cacheKey] = page;
            PrimaryContent.Content = page;
            return;
        }
        var profile = ResolveProfile(_selectedFamily);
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
        UpdateIdentity(true);
        UpdateLaunchSubtitle();
    }

    private void VersionSelect_Click(object sender, RoutedEventArgs e) => EnterLaunchSubView("版本选择");

    private void VersionSettings_Click(object sender, RoutedEventArgs e) => EnterLaunchSubView("版本设置");

    private void UserInfo_Click(object sender, MouseButtonEventArgs e) => EnterLaunchSubView("用户信息");

    private void BuildArchiveSections()
    {
        UserInfoSections.Children.Clear();
        _suppressTabChecked = true;
        try
        {
            foreach (var section in ArchiveSections)
            {
                var radio = new RadioButton
                {
                    Style = _railItemStyle,
                    GroupName = "ArchiveSection",
                    Tag = section,
                    Content = section,
                    IsChecked = section == _archiveSection,
                };
                radio.Checked += ArchiveSection_Checked;
                UserInfoSections.Children.Add(radio);
            }
            if (UserInfoSections.Children.OfType<RadioButton>().All(r => r.IsChecked != true) &&
                UserInfoSections.Children.Count > 0)
            {
                ((RadioButton)UserInfoSections.Children[0]).IsChecked = true;
            }
        }
        finally
        {
            _suppressTabChecked = false;
        }
    }

    private void ArchiveSection_Checked(object sender, RoutedEventArgs e)
    {
        if (_initialized && !_suppressTabChecked && sender is RadioButton { Tag: string section })
        {
            _archiveSection = section;
            ShowLaunchSubContent();
        }
    }

    private void EnterLaunchSubView(string subView)
    {
        if (subView != "用户信息") _archivePageCache.Clear();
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
        else if (subView == "用户信息")
        {
            UpdateIdentity(true);
            BuildArchiveSections();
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
        UpdateIdentity(true);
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
            UpdateIdentity(true);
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
