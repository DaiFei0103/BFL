using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BFL.Models;
using BFL.Services;

namespace BFL.Views;

public partial class LaunchPage : UserControl
{
    private string? _logPath;
    private GameProfile? _profile;
    private GameFamily _family = GameFamily.BF1;
    private List<Bf5RotationEntry> _rotation = [];
    private bool _loadingUi;
    private LaunchResult? _lastResult;
    private DateTime? _launchFailedAt;
    private bool _failureSupersededByProcess;
    private string _lastMode = "离线";
    private bool _progressActive;
    private string _progressText = string.Empty;
    private readonly DispatcherTimer _liveTimer;

    /// <summary>由 MainWindow 注入：保存当前 profile（BFL 配置持久化）。</summary>
    public Action<GameProfile>? SaveProfile { get; set; }

    public LaunchPage()
    {
        InitializeComponent();
        Bf5Session.Changed += OnSessionChanged;
        Bf5Session.Log += OnSessionLog;
        _liveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _liveTimer.Tick += (_, _) =>
        {
            if (_family == GameFamily.BF5)
            {
                RefreshStateUi();
                RefreshFeedback();
                UpdateCurrentTeamBadge();
            }
        };
        _liveTimer.Start();
    }

    /// <summary>绑定当前游戏版本：BF5 时显示离线服务器控制面板并回填已保存的服务器配置；其他版本不显示 BF5 任何卡片。</summary>
    public void Bind(GameProfile profile, GameFamily family)
    {
        _profile = profile;
        _family = family;
        if (family != GameFamily.BF5)
        {
            ServerCard.Visibility = Visibility.Collapsed;
            FeedbackCard.Visibility = Visibility.Collapsed;
            _lastResult = null;
            _progressActive = false;
            return;
        }
        ServerCard.Visibility = Visibility.Visible;
        LoadFromProfile(profile);
        RefreshStateUi();
        RefreshFeedback();
    }

    public void ShowLaunchResult(LaunchResult result, string familyName, string mode)
    {
        if (_family != GameFamily.BF5)
        {
            FeedbackCard.Visibility = Visibility.Collapsed;
            return;
        }
        _lastResult = result;
        _lastMode = mode;
        _launchFailedAt = result.Started ? null : DateTime.Now;
        _failureSupersededByProcess = false;
        _progressActive = false;
        _logPath = result.LogPath;
        RefreshFeedback();
    }

    /// <summary>启动编排进行中：C 区先显示进度态，结束后由 ShowLaunchResult 覆盖。</summary>
    public void ShowLaunchProgress(string text)
    {
        if (_family != GameFamily.BF5)
        {
            return;
        }
        _progressActive = true;
        _progressText = text;
        RefreshFeedback();
    }

    /// <summary>按真实运行状态刷新启动反馈卡（不沿用已过期的“启动成功”）。</summary>
    private void RefreshFeedback()
    {
        if (_family != GameFamily.BF5)
        {
            FeedbackCard.Visibility = Visibility.Collapsed;
            return;
        }
        if (_progressActive)
        {
            FeedbackCard.Visibility = Visibility.Visible;
            StatusDot.Fill = new SolidColorBrush(ThemeService.ColorFromHex("#E0A100"));
            StatusTitle.Text = "战地 5 · 正在启动游戏";
            StatusDetail.Text = _progressText;
            LogPathText.Text = string.Empty;
            return;
        }
        if (_lastResult is null)
        {
            FeedbackCard.Visibility = Visibility.Collapsed;
            return;
        }
        FeedbackCard.Visibility = Visibility.Visible;
        LogPathText.Text = _lastResult.LogPath is null ? string.Empty : $"日志：{_lastResult.LogPath}";
        var gameRunning = Bf5DirectLaunchService.GameProcessRunning();
        var connected = Bf5Session.IsConnected && gameRunning;
        var state = Bf5Session.State;
        if (gameRunning && _launchFailedAt is not null)
        {
            // 启动编排曾报失败，但游戏进程随后真的起来了：那次失败已被现实推翻，游戏退出后不再翻出旧报错。
            _failureSupersededByProcess = true;
        }
        if (connected)
        {
            StatusDot.Fill = new SolidColorBrush(ThemeService.ColorFromHex("#22A06B"));
            if (state?.InMatch == true)
            {
                StatusTitle.Text = "战地 5 · 对局中";
                var seconds = state.RoundTime > 36000 ? state.RoundTime / 1000.0 : state.RoundTime;
                var time = TimeSpan.FromSeconds(Math.Max(0, seconds));
                StatusDetail.Text = $"{Bf5CatalogService.MapDisplayName(state.Level)} · {Bf5CatalogService.ModeDisplayName(state.Mode, state.ModeName)} · 回合 {time.Minutes:00}:{time.Seconds:00}";
            }
            else if (state?.InMainMenu == true)
            {
                StatusTitle.Text = "战地 5 · 已连接（主菜单）";
                StatusDetail.Text = "控制通道已连接，请选择地图与模式后点「开局 / 换图」。";
            }
            else
            {
                StatusTitle.Text = "战地 5 · 已连接";
                StatusDetail.Text = "控制通道已连接，正在加载游戏…";
            }
            return;
        }
        if (gameRunning)
        {
            StatusDot.Fill = new SolidColorBrush(ThemeService.ColorFromHex("#E0A100"));
            StatusTitle.Text = "战地 5 · 游戏运行中";
            StatusDetail.Text = "已检测到 bfv.exe 进程，等待 Tonga 控制通道就绪…";
            return;
        }
        if (_lastResult is { Started: false } && !_failureSupersededByProcess &&
            _launchFailedAt is { } failedAt && DateTime.Now - failedAt < TimeSpan.FromSeconds(90))
        {
            StatusDot.Fill = new SolidColorBrush(ThemeService.ColorFromHex("#E0A100"));
            StatusTitle.Text = "战地 5 · 未能启动";
            StatusDetail.Text = _lastResult.Message;
        }
        else
        {
            StatusDot.Fill = new SolidColorBrush(ThemeService.ColorFromHex("#8A94A6"));
            StatusTitle.Text = "战地 5 · 未运行";
            StatusDetail.Text = _lastResult.Started
                ? "游戏已退出，当前没有运行中的对局。"
                : "当前没有运行中的战地 5 进程。点击「启动游戏」启动，或自行启动游戏后由 BFL 自动连接。";
        }
    }

    // ---------- 会话事件 ----------

    private void OnSessionChanged()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(OnSessionChanged));
            return;
        }
        RefreshStateUi();
        RefreshFeedback();
    }

    private void OnSessionLog(string message)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action<string>(OnSessionLog), message);
            return;
        }
        if (_family == GameFamily.BF5)
        {
            SetHint(message);
        }
    }

    // ---------- 回填 / 读取界面 ----------

    private void LoadFromProfile(GameProfile profile)
    {
        _loadingUi = true;
        try
        {
            var config = profile.Bf5Server ?? new Bf5ServerConfig();
            var maps = Bf5CatalogService.Maps;
            MapBox.ItemsSource = maps;
            RotMapBox.ItemsSource = maps;
            if (maps.Count == 0)
            {
                SetHint("未找到 DISPATCH 自带的地图素材（assets/products/tonga/catalog.json），地图 / 模式列表不可用；其余参数仍可手动开局。");
            }
            ServerNameBox.Text = config.ServerName;
            PasswordBox.Text = config.Password;
            MaxPlayersSlider.Value = Math.Clamp(config.MaxPlayers <= 0 ? 64 : config.MaxPlayers, MaxPlayersSlider.Minimum, MaxPlayersSlider.Maximum);
            TicketSlider.Value = Math.Clamp(config.TicketCountScale <= 0 ? 100 : config.TicketCountScale, TicketSlider.Minimum, TicketSlider.Maximum);
            RoundTimeSlider.Value = Math.Clamp(config.RoundTimeLimit <= 0 ? 300 : config.RoundTimeLimit, RoundTimeSlider.Minimum, RoundTimeSlider.Maximum);
            DisablePreRoundCheck.IsChecked = config.DisablePreRound;
            SpectatorCheck.IsChecked = config.Spectator;
            ProxyCheck.IsChecked = config.UseProxy;
            SelectLevelAndMode(config.Level, config.Mode);
            SelectFactionPreference(config.FactionPreference);
            PlayerNameBox.Text = config.PlayerName ?? string.Empty;
            _rotation = config.Rotation?.Select(r => new Bf5RotationEntry(r.Level, r.Mode)).ToList() ?? [];
            RotationEnabledCheck.IsChecked = config.RotationEnabled;
            RebuildRotationList();
            if (maps.Count > 0)
            {
                RotMapBox.SelectedIndex = 0;
            }
            UpdateSliderLabels();
        }
        finally
        {
            _loadingUi = false;
        }
        UpdatePreview();
        UpdateFactionHint();
        UpdateCurrentTeamBadge();
        try
        {
            var saved = BuildConfigFromUi();
            Bf5TeamService.WriteTeamPreferenceFile(saved.FactionPreference, saved.PlayerName, saved.Level);
        }
        catch
        {
            // 初始加载阶段插件路径未就绪时忽略，后续点选/开局还会再写
        }
    }

    private void SelectFactionPreference(string? preference)
    {
        // 旧版本遗留的 jpn 选项已废弃，迁移为默认不换队
        var tag = string.Equals(preference, "jpn", StringComparison.OrdinalIgnoreCase)
            ? Bf5TeamService.DefaultPreference
            : preference;
        RebuildFactionOptions(tag);
    }

    /// <summary>按当前所选地图的真实阵营重建下拉框：进攻方 - XX / 防守方 - XX（不改变地图选择）。</summary>
    private void RebuildFactionOptions(string? preferredTag = null)
    {
        if (FactionBox is null || MapBox is null)
        {
            return;
        }
        var keepTag = preferredTag ?? CurrentFactionPreference();
        var level = (MapBox.SelectedItem as Bf5MapInfo)?.Level;
        FactionBox.Items.Clear();
        FactionBox.Items.Add(new ComboBoxItem { Content = "跟随地图默认（不自动换队）", Tag = Bf5TeamService.DefaultPreference });
        FactionBox.Items.Add(new ComboBoxItem { Content = Bf5TeamService.TeamOptionLabel(1, level), Tag = Bf5TeamService.Team1Preference });
        FactionBox.Items.Add(new ComboBoxItem { Content = Bf5TeamService.TeamOptionLabel(2, level), Tag = Bf5TeamService.Team2Preference });

        foreach (var item in FactionBox.Items.OfType<ComboBoxItem>())
        {
            if (string.Equals(item.Tag as string, keepTag, StringComparison.OrdinalIgnoreCase))
            {
                FactionBox.SelectedItem = item;
                break;
            }
        }
        if (FactionBox.SelectedItem is null)
        {
            FactionBox.SelectedIndex = 0;
        }
    }

    private string CurrentFactionPreference() =>
        (FactionBox.SelectedItem as ComboBoxItem)?.Tag as string ?? Bf5TeamService.DefaultPreference;

    private void UpdateFactionHint(string? extraNote = null)
    {
        if (FactionHintText is null)
        {
            return;
        }
        var pref = CurrentFactionPreference();
        var map = MapBox.SelectedItem as Bf5MapInfo;
        var (t1, t2) = Bf5TeamService.GetMapFactions(map?.Level);
        string note;
        if (!string.IsNullOrEmpty(extraNote))
        {
            note = extraNote;
        }
        else if (pref == Bf5TeamService.Team1Preference || pref == Bf5TeamService.Team2Preference)
        {
            var t = pref == Bf5TeamService.Team1Preference ? 1 : 2;
            note = $"已选「{Bf5TeamService.TeamOptionLabel(t, map?.Level)}」（队伍 #{t}）：已提前锁定该阵营，点「开局 / 换图」进图即按此阵营分队，也会阻止自动平衡把你换走；选「跟随地图默认」恢复游戏原生分队。";
        }
        else if (!string.IsNullOrEmpty(t1) && t1 != "混战")
        {
            note = $"当前地图：进攻方 {t1}（队伍 #1） / 防守方 {t2}（队伍 #2）。选「跟随地图默认」不自动换队；征服/死斗等无攻守模式分别对应队伍 #1 / #2。";
        }
        else
        {
            note = "火风暴等混战模式不区分进攻/防守阵营；对局中可随时点右侧「对局中换到另一方」。";
        }
        FactionHintText.Text = note;
    }

    private void UpdateCurrentTeamBadge()
    {
        if (CurrentTeamText is null || PlayerNameBox is null || FactionBox is null)
        {
            return;
        }
        var name = Bf5TeamService.ResolvePlayerName(PlayerNameBox.Text);
        if (string.IsNullOrWhiteSpace(PlayerNameBox.Text) && !string.IsNullOrWhiteSpace(name) && !PlayerNameBox.IsKeyboardFocusWithin)
        {
            PlayerNameBox.Text = name;
        }
        var team = Bf5TeamService.GetCurrentTeam(name);
        CurrentTeamText.Text = string.IsNullOrWhiteSpace(name)
            ? "当前队伍：未知（未识别玩家名）"
            : (team.HasValue ? $"当前：队伍 #{team}" : "当前：队伍读取中…");
    }

    private async void FactionBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingUi || !IsLoaded || MapBox is null || ServerNameBox is null || TickBox is null || PlayerNameBox is null)
        {
            return;
        }
        var config = BuildConfigFromUi();
        PersistConfigFromUi();
        UpdateFactionHint();

        try
        {
            var targetTeam = Bf5TeamService.ResolveTargetTeam(config.FactionPreference);
            // 下拉框一选中立刻写入插件偏好文件：尚未进图就先备好，进图即按该阵营分队
            Bf5TeamService.WriteTeamPreferenceFile(config.FactionPreference, config.PlayerName, config.Level);
            if (targetTeam is 1 or 2)
            {
                // notBefore 传 null：对局中改选阵营时直接参考最近一次分队/广播记录
                Bf5TeamService.StartAutoEnsureTeam(targetTeam, config.PlayerName, config.Level, null, msg =>
                    Dispatcher.BeginInvoke(new Action(() => { if (_family == GameFamily.BF5) SetHint(msg); })));
            }
            else
            {
                SetHint("已选择「跟随地图默认」：已取消阵营锁定，分队和回合换边恢复游戏原生规则。");
            }
        }
        catch (Exception ex)
        {
            SetHint($"阵营偏好写入失败：{ex.Message}");
        }
        await Task.CompletedTask;
    }

    private async void SwitchTeamNow_Click(object sender, RoutedEventArgs e)
    {
        if (_family != GameFamily.BF5)
        {
            return;
        }
        SwitchTeamNowButton.IsEnabled = false;
        try
        {
            PersistConfigFromUi();
            await Bf5TeamService.SwitchLocalPlayerNowAsync(PlayerNameBox.Text, msg =>
                Dispatcher.BeginInvoke(new Action(() => SetHint(msg))));
            UpdateCurrentTeamBadge();
        }
        catch (Exception ex)
        {
            SetHint($"换队失败：{ex.Message}");
        }
        finally
        {
            SwitchTeamNowButton.IsEnabled = true;
        }
    }

    private void SelectLevelAndMode(string? level, string? mode)
    {
        var maps = Bf5CatalogService.Maps;
        Bf5MapInfo? map = null;
        if (!string.IsNullOrWhiteSpace(level))
        {
            map = maps.FirstOrDefault(m => string.Equals(m.Level, level, StringComparison.OrdinalIgnoreCase))
                  ?? maps.FirstOrDefault(m => string.Equals(Path.GetFileName(m.Level), Path.GetFileName(level), StringComparison.OrdinalIgnoreCase));
        }
        map ??= maps.FirstOrDefault();
        MapBox.SelectedItem = map;
        PopulateModes(map, mode);
    }

    private void PopulateModes(Bf5MapInfo? map, string? modeId)
    {
        var modes = map?.Modes ?? [];
        ModeBox.ItemsSource = modes;
        Bf5MapMode? mode = null;
        if (!string.IsNullOrWhiteSpace(modeId))
        {
            mode = modes.FirstOrDefault(m => string.Equals(m.Id, modeId, StringComparison.OrdinalIgnoreCase));
        }
        mode ??= modes.FirstOrDefault();
        ModeBox.SelectedItem = mode;
        UpdateMapPathText();
        RebuildFactionOptions();
    }

    private void UpdateMapPathText()
    {
        var map = MapBox.SelectedItem as Bf5MapInfo;
        var mode = ModeBox.SelectedItem as Bf5MapMode;
        MapPathText.Text = map is null
            ? string.Empty
            : $"{map.Level}   ·   {mode?.Id ?? "（无可用模式）"}";
    }

    private void ModeBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingUi)
        {
            return;
        }
        UpdateMapPathText();
        UpdateFactionHint();
    }

    private Bf5ServerConfig BuildConfigFromUi()
    {
        var config = (_profile?.Bf5Server ?? new Bf5ServerConfig()).Clone();
        config.ServerName = ServerNameBox.Text.Trim();
        config.Password = PasswordBox.Text.Trim();
        config.MaxPlayers = (int)Math.Round(MaxPlayersSlider.Value);
        config.TicketCountScale = (int)Math.Round(TicketSlider.Value);
        config.RoundTimeLimit = (int)Math.Round(RoundTimeSlider.Value);
        config.Tickrate = (TickBox.SelectedItem as ComboBoxItem)?.Tag is string tag && int.TryParse(tag, out var tick) ? tick : 1;
        if (MapBox.SelectedItem is Bf5MapInfo map)
        {
            config.Level = map.Level;
        }
        if (ModeBox.SelectedItem is Bf5MapMode mode)
        {
            config.Mode = mode.Id;
        }
        config.DisablePreRound = DisablePreRoundCheck.IsChecked == true;
        config.Spectator = SpectatorCheck.IsChecked == true;
        config.UseProxy = ProxyCheck.IsChecked == true;
        config.Rotation = _rotation.Select(r => new Bf5RotationEntry(r.Level, r.Mode)).ToList();
        config.RotationEnabled = RotationEnabledCheck.IsChecked == true;
        config.FactionPreference = CurrentFactionPreference();
        config.PlayerName = PlayerNameBox?.Text.Trim() ?? config.PlayerName;
        return config;
    }

    /// <summary>把界面值写回 profile 并持久化；对局已连接时同步给会话（轮换列表即时生效）。</summary>
    private void PersistConfigFromUi()
    {
        if (_profile is null || _loadingUi)
        {
            return;
        }
        var config = BuildConfigFromUi();
        _profile.Bf5Server = config;
        SaveProfile?.Invoke(_profile);
        if (Bf5Session.IsConnected)
        {
            Bf5Session.UpdateConfig(config);
        }
    }

    private void ServerValue_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        UpdateSliderLabels();
    }

    private void UpdateSliderLabels()
    {
        if (MaxPlayersValue is null || TicketValue is null || RoundTimeValue is null)
        {
            return;
        }
        MaxPlayersValue.Text = $"{Math.Round(MaxPlayersSlider.Value):0}";
        TicketValue.Text = $"{Math.Round(TicketSlider.Value):0}%";
        RoundTimeValue.Text = $"{Math.Round(RoundTimeSlider.Value):0}%";
    }

    // ---------- 地图 / 模式 / 预览 ----------

    private void MapBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingUi)
        {
            return;
        }
        PopulateModes(MapBox.SelectedItem as Bf5MapInfo, null);
        UpdatePreview();
        UpdateFactionHint();
    }

    private void UpdatePreview()
    {
        var map = MapBox.SelectedItem as Bf5MapInfo;
        BitmapImage? image = null;
        if (map is not null && !string.IsNullOrWhiteSpace(map.ImagePath) && File.Exists(map.ImagePath))
        {
            try
            {
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.UriSource = new Uri(map.ImagePath, UriKind.Absolute);
                bitmap.DecodePixelWidth = 640;
                bitmap.EndInit();
                bitmap.Freeze();
                image = bitmap;
            }
            catch
            {
                image = null;
            }
        }
        MapPreview.Source = image;
        PreviewFallback.Visibility = image is null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RotMapBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var map = RotMapBox.SelectedItem as Bf5MapInfo;
        var modes = map?.Modes ?? [];
        RotModeBox.ItemsSource = modes;
        RotModeBox.SelectedIndex = modes.Count > 0 ? 0 : -1;
    }

    private void AddRotation_Click(object sender, RoutedEventArgs e)
    {
        if (RotMapBox.SelectedItem is not Bf5MapInfo map || RotModeBox.SelectedItem is not Bf5MapMode mode)
        {
            SetHint("请先在右侧选择要加入轮换的地图与模式。");
            return;
        }
        _rotation.Add(new Bf5RotationEntry(map.Level, mode.Id));
        RebuildRotationList();
        PersistConfigFromUi();
        SetHint($"已添加到轮换：{map.DisplayName} · {mode.ChineseName}");
    }

    private void RotationEnabled_Changed(object sender, RoutedEventArgs e)
    {
        PersistConfigFromUi();
    }

    private void RebuildRotationList()
    {
        RotListPanel.Children.Clear();
        if (_rotation.Count == 0)
        {
            RotListPanel.Children.Add(new TextBlock
            {
                Text = "（轮换列表为空：始终只玩当前地图）",
                FontSize = 12,
                Foreground = BrushOf("TextSecondary", "#6B7280"),
            });
            return;
        }
        for (var i = 0; i < _rotation.Count; i++)
        {
            var entry = _rotation[i];
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            row.Children.Add(new TextBlock
            {
                Text = $"{i + 1}. {Bf5CatalogService.MapDisplayName(entry.Level)} · {Bf5CatalogService.ModeDisplayName(entry.Mode)}",
                FontSize = 12.5,
                MinWidth = 220,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = BrushOf("TextPrimary", "#1D2430"),
            });
            var remove = new Button
            {
                Content = "移除",
                Style = TryFindResource("SubtleButton") as Style,
                Margin = new Thickness(8, 0, 0, 0),
            };
            var index = i;
            remove.Click += (_, _) =>
            {
                if (index >= 0 && index < _rotation.Count)
                {
                    _rotation.RemoveAt(index);
                    RebuildRotationList();
                    PersistConfigFromUi();
                }
            };
            row.Children.Add(remove);
            RotListPanel.Children.Add(row);
        }
    }

    // ---------- 服务器操作 ----------

    private async void SendServer_Click(object sender, RoutedEventArgs e)
    {
        if (_family != GameFamily.BF5 || _profile is null)
        {
            return;
        }
        if (!Bf5Session.IsConnected)
        {
            SetHint("尚未连接控制通道：请先点击「启动游戏」，待游戏进入主菜单后再点「开局 / 换图」。");
            return;
        }
        var config = BuildConfigFromUi();
        _profile.Bf5Server = config;
        SaveProfile?.Invoke(_profile);
        Bf5TeamService.CancelAutoTeam();
        SendServerButton.IsEnabled = false;
        try
        {
            var targetTeam = Bf5TeamService.ResolveTargetTeam(config.FactionPreference);
            // 关键：先发 server 指令之前就写好阵营偏好文件，确保地图加载与插件启动时已就位
            Bf5TeamService.WriteTeamPreferenceFile(config.FactionPreference, config.PlayerName, config.Level);
            var startedAt = DateTime.Now;
            await Bf5Session.SendServerAsync(config);
            if (targetTeam is 1 or 2)
            {
                Bf5TeamService.StartAutoEnsureTeam(targetTeam, config.PlayerName, config.Level, startedAt, msg =>
                    Dispatcher.BeginInvoke(new Action(() => { if (_family == GameFamily.BF5) SetHint(msg); })));
                SetHint($"已下发开局 / 换图指令：{Bf5CatalogService.MapDisplayName(config.Level)} · {Bf5CatalogService.ModeDisplayName(config.Mode)}；已预置「{Bf5TeamService.PreferenceLabel(config.FactionPreference, config.Level)}」，进图直接按该阵营分队。");
            }
            else
            {
                SetHint($"已下发开局 / 换图指令：{Bf5CatalogService.MapDisplayName(config.Level)} · {Bf5CatalogService.ModeDisplayName(config.Mode)}（跟随地图默认阵营）");
            }
        }
        catch (Exception ex)
        {
            SetHint($"下发失败：{ex.Message}");
        }
        finally
        {
            SendServerButton.IsEnabled = true;
        }
    }

    private async void RestartRound_Click(object sender, RoutedEventArgs e)
    {
        if (_family != GameFamily.BF5)
        {
            return;
        }
        if (!Bf5Session.IsConnected)
        {
            SetHint("尚未连接控制通道：请先点击「启动游戏」。");
            return;
        }
        RestartButton.IsEnabled = false;
        try
        {
            await Bf5Session.RestartRoundAsync();
            SetHint("已发送重新开始回合指令。");
        }
        catch (Exception ex)
        {
            SetHint($"重开回合失败：{ex.Message}");
        }
        finally
        {
            RestartButton.IsEnabled = true;
        }
    }

    // ---------- 状态显示 ----------

    private void RefreshStateUi()
    {
        if (_family != GameFamily.BF5)
        {
            return;
        }
        if (!Bf5Session.IsConnected)
        {
            SrvDot.Fill = BrushOf("TextSecondary", "#8A94A6");
            SrvStateText.Text = "未连接";
            if (SrvHint.Text.StartsWith("控制通道已断开", StringComparison.Ordinal))
            {
                SetHint(Bf5DirectLaunchService.GameProcessRunning()
                    ? "游戏运行中，控制通道暂未连接，BFL 正在自动重连…"
                    : "游戏未运行，控制通道已断开。点击「启动游戏」，或自行启动游戏后由 BFL 自动连接。");
            }
            return;
        }
        var state = Bf5Session.State;
        if (state is null)
        {
            SrvDot.Fill = BrushOf("Warn", "#E0A100");
            SrvStateText.Text = "已连接 · 等待状态";
            return;
        }
        if (state.InMatch)
        {
            SrvDot.Fill = BrushOf("Success", "#22A06B");
            var seconds = state.RoundTime > 36000 ? state.RoundTime / 1000.0 : state.RoundTime;
            var time = TimeSpan.FromSeconds(Math.Max(0, seconds));
            SrvStateText.Text = $"对局中 · {Bf5CatalogService.MapDisplayName(state.Level)} · {Bf5CatalogService.ModeDisplayName(state.Mode, state.ModeName)} · 回合 {time.Minutes:00}:{time.Seconds:00}";
        }
        else if (state.InMainMenu)
        {
            SrvDot.Fill = BrushOf("Warn", "#E0A100");
            SrvStateText.Text = "已连接 · 主菜单（点击「开局 / 换图」自动主持）";
        }
        else
        {
            SrvDot.Fill = BrushOf("Warn", "#E0A100");
            SrvStateText.Text = $"已连接 · 加载中（状态 {state.State}）";
        }
    }

    private void SetHint(string text)
    {
        SrvHint.Text = text;
    }

    private Brush BrushOf(string key, string fallbackHex)
    {
        return TryFindResource(key) as Brush ?? new SolidColorBrush(ThemeService.ColorFromHex(fallbackHex));
    }

    // ---------- 日志 ----------

    private void OpenLog_Click(object sender, RoutedEventArgs e) => OpenFile(_logPath);

    private static void OpenFile(string? path)
    {
        if (path is null || !File.Exists(path))
        {
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch
        {
            // 无关联程序时忽略
        }
    }
}
