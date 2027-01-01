using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BFL.Models;
using BFL.Services;
using BFL.Services.Bf2042;
using BFL.Views;

namespace BFL;

public partial class MainWindow : Window
{
	private static readonly Dictionary<string, string[]> SecondaryTabsByModule = new Dictionary<string, string[]>
	{
		["修改器"] = new string[3] { "热注入", "参数预设", "运行日志" },
		["联机"] = new string[3] { "房间", "服务器", "联机设置" },
		["下载"] = new string[3] { "环境检测", "组件下载", "版本更新" },
		["设置"] = new string[5] { "通用", "外观", "路径", "免责声明", "关于" }
	};

	private static readonly Dictionary<GameFamily, string> FamilyNames = new Dictionary<GameFamily, string>
	{
		[GameFamily.BF1] = "战地 1",
		[GameFamily.BF5] = "战地 5",
		[GameFamily.BF2042] = "战地 2042"
	};

	private static readonly string[] ArchiveSections = new string[5] { "玩家信息", "步兵档案", "载具档案", "武器精通", "功勋成绩" };

	private readonly Style _railItemStyle;

	private readonly ProfileState _state;

	private readonly ModState _modState;

	private LaunchPage? _launchPage;

	private Bf1HomePage? _bf1HomePage;

	private string? _launchHint;

	private string _primary = "启动";

	private string? _launchSubView;

	private string _versionSettingsSection = "概览";

	private string _archiveSection = "玩家信息";

	private readonly Dictionary<string, PlayerProfilePage> _archivePageCache = new Dictionary<string, PlayerProfilePage>(StringComparer.Ordinal);

	private GameFamily _selectedFamily;

	private PlayerIdentity? _identity;

	private DateTime _lastIdentityCheck = DateTime.MinValue;

	private int _wallpaperVersion = -1;

	private int _wallpaperClarity = -1;

	private bool _initialized;

	private bool _suppressTabChecked;

	private readonly DispatcherTimer _bf5LiveTimer;

	private bool _autoAttachRunning;

	private long _nextAutoAttachAt;

	private bool _launching;

	public MainWindow()
	{
		//IL_00cc: Unknown result type (might be due to invalid IL or missing references)
		//IL_00d1: Unknown result type (might be due to invalid IL or missing references)
		//IL_00e3: Expected O, but got Unknown
		InitializeComponent();
		_railItemStyle = (Style)FindResource("RailItemRadio");
		_state = ProfileStore.Load();
		Bf5SquadPointsService.ApplyConfig(ResolveProfile(GameFamily.BF5).Bf5Server);
		_modState = ModStore.Load();
		_selectedFamily = NormalizeFamily(_state.SelectedFamily);
		BuildGameFamilyTabs();
		SelectPrimary("启动");
		ThemeService.Changed += ApplyThemeVisuals;
		Bf5Session.Changed += delegate
		{
			((DispatcherObject)this).Dispatcher.BeginInvoke((Delegate)new Action(UpdateLaunchSubtitle), Array.Empty<object>());
		};
		_bf5LiveTimer = new DispatcherTimer
		{
			Interval = TimeSpan.FromSeconds(2L)
		};
		_bf5LiveTimer.Tick += delegate
		{
			RefreshBf5LiveStatus();
		};
		_bf5LiveTimer.Start();
		ApplyThemeVisuals();
		base.Activated += Window_Activated;
		_initialized = true;
		UpdateIdentity(force: true);
		UpdateLaunchSubtitle();
	}

	private void Window_SourceInitialized(object? sender, EventArgs e)
	{
		GlassService.Attach(this);
	}

	private void Window_Activated(object? sender, EventArgs e)
	{
		if (_initialized)
		{
			string? text = _identity?.Signature;
			UpdateIdentity();
			if (_identity?.Signature != text && _launchSubView == "用户信息")
			{
				ShowLaunchSubContent();
			}
			RefreshBf5LiveStatus();
			if (_launchSubView == null && _primary == "启动" && _bf1HomePage != null)
			{
				_bf1HomePage.Refresh();
			}
		}
	}

	private void ApplyThemeVisuals()
	{
		if (BgWallpaper == null)
		{
			return;
		}
		if (_wallpaperVersion != ThemeService.BackgroundVersion)
		{
			_wallpaperVersion = ThemeService.BackgroundVersion;
			try
			{
				if (ThemeService.HasBackgroundImage)
				{
					BitmapImage bitmapImage = new BitmapImage();
					bitmapImage.BeginInit();
					bitmapImage.CacheOption = BitmapCacheOption.OnLoad;
					bitmapImage.UriSource = new Uri(ThemeService.BackgroundImage!);
					bitmapImage.EndInit();
					BgWallpaper.Source = bitmapImage;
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
			BgBlur.Radius = (ThemeService.HasBackgroundImage ? ((double)(100 - ThemeService.Clarity) * 0.18) : 0.0);
		}
	}

	private static GameFamily NormalizeFamily(GameFamily? family)
	{
		return family switch
		{
			GameFamily.BF5 => GameFamily.BF5, 
			GameFamily.BF2042 => GameFamily.BF2042, 
			_ => GameFamily.BF1, 
		};
	}

	private void BuildGameFamilyTabs()
	{
		(GameFamily, string)[] obj = new(GameFamily, string)[3]
		{
			(GameFamily.BF1, "战地 1"),
			(GameFamily.BF5, "战地 5"),
			(GameFamily.BF2042, "战地 2042")
		};
		GameFamilyTabs.Children.Clear();
		(GameFamily, string)[] array = obj;
		for (int i = 0; i < array.Length; i++)
		{
			(GameFamily, string) tuple = array[i];
			GameFamily item = tuple.Item1;
			string item2 = tuple.Item2;
			RadioButton radioButton = new RadioButton
			{
				Content = item2,
				GroupName = "GameFamily",
				Style = _railItemStyle,
				Tag = item,
				IsChecked = (item == _selectedFamily)
			};
			radioButton.Checked += GameFamily_Checked;
			GameFamilyTabs.Children.Add(radioButton);
		}
	}

	private void GameFamily_Checked(object sender, RoutedEventArgs e)
	{
		if (_initialized && sender is RadioButton { Tag: var tag } && tag is GameFamily gameFamily)
		{
			_selectedFamily = gameFamily;
			if (_state.SelectedFamily != gameFamily)
			{
				_state.SelectedFamily = gameFamily;
				ProfileStore.Save(_state);
			}
			_launchHint = null;
			UpdateIdentity(force: true);
			UpdateLaunchSubtitle();
			ShowLaunchSubContent();
			if (_launchSubView == null)
			{
				PrimaryContent.Content = GetHomePage();
			}
		}
	}

	private void UpdateIdentity(bool force = false)
	{
		if (force || !(DateTime.UtcNow - _lastIdentityCheck < TimeSpan.FromMilliseconds(400L, 0L)))
		{
			_lastIdentityCheck = DateTime.UtcNow;
			PlayerIdentity? identity = PlayerIdentityService.Resolve(ResolveProfile(_selectedFamily));
			_identity = identity;
			RefreshAvatarDisplay();
		}
	}

	private void RefreshAvatarDisplay()
	{
		AvatarConfig avatarConfig = AvatarStore.Get(AvatarStore.Load(), _selectedFamily, _identity?.Name);
		AvatarInitial.Text = _identity?.Initial ?? "—";
		bool flag = avatarConfig.Mode == "Image" && File.Exists(avatarConfig.ImagePath);
		if (flag)
		{
			try
			{
				BitmapImage bitmapImage = new BitmapImage();
				bitmapImage.BeginInit();
				bitmapImage.CacheOption = BitmapCacheOption.OnLoad;
				bitmapImage.UriSource = new Uri(avatarConfig.ImagePath);
				bitmapImage.EndInit();
				AvatarImage.Source = bitmapImage;
			}
			catch
			{
				flag = false;
				AvatarImage.Source = null;
			}
		}
		else
		{
			AvatarImage.Source = null;
		}
		AvatarImage.Visibility = ((!flag) ? Visibility.Collapsed : Visibility.Visible);
		AvatarInitial.Visibility = (flag ? Visibility.Collapsed : Visibility.Visible);
		AvatarBox.Background = (ThemeService.IsValidHex(avatarConfig.AccentHex) ? new SolidColorBrush(ThemeService.ColorFromHex(avatarConfig.AccentHex)) : new SolidColorBrush(ThemeService.ColorFromHex("#3A4D6B")));
		IdentityName.Text = _identity?.Name ?? "未检测到玩家 ID";
		IdentityStatus.Text = ((_identity is null) ? "未读取到存档" : (FamilyNames[_selectedFamily] + " · 离线账户"));
		IdentityName.ToolTip = ((_identity is null) ? "未从当前版本存档中检测到玩家 ID" : PlayerIdentityService.DescribeSource(_identity!));
	}

	private void UpdateLaunchSubtitle()
	{
		bool flag = _state.Profiles.Any((GameProfile p) => p.Family == _selectedFamily);
		if (_selectedFamily == GameFamily.BF5 && OfflineModeRadio.IsChecked == true)
		{
			LaunchSubtitle.Text = "战地 5 · " + Bf5LiveStateText();
			return;
		}
		string? text = _launchHint ?? (flag ? "已配置" : ((_identity is not null) ? "已读取档案" : "未选择版本"));
		LaunchSubtitle.Text = FamilyNames[_selectedFamily] + " · " + text;
	}

	private void RefreshBf5LiveStatus()
	{
		if (_selectedFamily != GameFamily.BF5 || OfflineModeRadio.IsChecked != true)
		{
			UpdateLaunchSubtitle();
			return;
		}
		if (Bf5DirectLaunchService.GameProcessRunning())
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
		else if (!_launching && Bf5Session.Client != null)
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
		}
		finally
		{
			_autoAttachRunning = false;
		}
	}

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
				Bf5ClientState? state = Bf5Session.State;
				if (state is null || !state.InMatch)
				{
					return "已连接";
				}
				return "对局中";
			}
			return "游戏运行中";
		}
		if (!(_launchHint == "未能启动"))
		{
			return "未运行";
		}
		return "未能启动";
	}

	private GameProfile ResolveProfile(GameFamily family)
	{
		return _state.Profiles.FirstOrDefault((GameProfile p) => p.Family == family) ?? new GameProfile
		{
			Family = family,
			Name = FamilyNames[family]
		};
	}

	private LaunchPage GetLaunchPage()
	{
		if (_launchPage == null)
		{
			_launchPage = new LaunchPage
			{
				SaveProfile = SaveProfile
			};
		}
		_launchPage.Bind(ResolveProfile(_selectedFamily), _selectedFamily);
		return _launchPage;
	}

	private UIElement GetHomePage()
	{
		if (_selectedFamily != 0)
		{
			return GetLaunchPage();
		}
		GameProfile profile = ResolveProfile(GameFamily.BF1);
		if (_bf1HomePage == null)
		{
			_bf1HomePage = new Bf1HomePage(profile, OpenBf1AiSettings);
		}
		else
		{
			_bf1HomePage.Refresh();
		}
		return _bf1HomePage;
	}

	private void OpenBf1AiSettings()
	{
		EnterLaunchSubView("版本设置");
		_versionSettingsSection = "功能调节";
		foreach (RadioButton item in VersionSettingsTabs.Children.OfType<RadioButton>())
		{
			item.IsChecked = item.Content as string == "功能调节";
		}
		ShowLaunchSubContent();
	}

	private async void LaunchGame_Click(object sender, RoutedEventArgs e)
	{
		if (_launching)
		{
			return;
		}
		bool valueOrDefault = OfflineModeRadio.IsChecked == true;
		GameFamily selectedFamily = _selectedFamily;
		if (valueOrDefault && selectedFamily == GameFamily.BF5)
		{
			await LaunchBf5OfflineAsync();
			return;
		}
		string mode = (valueOrDefault ? "离线" : "正版");
		string familyName = FamilyNames[selectedFamily];
		if (selectedFamily == GameFamily.BF2042)
		{
			LaunchBf2042PatchGame();
			return;
		}
		GameProfile gameProfile = ResolveProfile(selectedFamily);
		LaunchResult launchResult = LaunchService.Launch(gameProfile, valueOrDefault);
		if (launchResult.Started)
		{
			gameProfile.LastLaunchedAt = DateTimeOffset.Now;
			SaveProfile(gameProfile);
			GetLaunchPage().Bind(gameProfile, selectedFamily);
		}
		_launchHint = (launchResult.Started ? "已启动" : "启动检查未通过");
		UpdateLaunchSubtitle();
		GetLaunchPage().ShowLaunchResult(launchResult, familyName, mode);
		if (_primary == "启动" && _launchSubView == null)
		{
			PrimaryContent.Content = GetHomePage();
		}
	}

	private void LaunchBf2042PatchGame()
	{
		try
		{
			string? text = null;
			Bf2042InstallManifest? bf2042InstallManifest = Bf2042PatchService.LoadManifest();
			text = ((bf2042InstallManifest == null || !File.Exists(Path.Combine(bf2042InstallManifest.GameDir, "BF2042_NO_EA_DRM.exe"))) ? Bf2042PatchService.ResolveGameDir(ResolveProfile(GameFamily.BF2042).GameExecutable) : bf2042InstallManifest!.GameDir);
			if (string.IsNullOrWhiteSpace(text) || !Directory.Exists(text))
			{
				throw new DirectoryNotFoundException("未找到战地 2042 游戏目录，请先到「版本选择」页确认目录。");
			}
			if (!File.Exists(Path.Combine(text, "BF2042_NO_EA_DRM.exe")))
			{
				throw new FileNotFoundException("当前游戏目录还没有离线补丁主程序，请先在「版本选择」页点「一键部署补丁」。");
			}
			Bf2042ConfigValues bf2042ConfigValues = Bf2042PatchService.ReadConfigFromGameDir(text);
			if ((string.IsNullOrWhiteSpace(bf2042ConfigValues.EaEmail) || string.Equals(bf2042ConfigValues.EaEmail, "YOUR_EA_MAIL", StringComparison.OrdinalIgnoreCase)) && MessageBox.Show(this, "Config.txt 里的 EA 账号（登录邮箱）目前还是默认占位符，获取 Denuvo token 可能会失败。\n\n建议先到「版本选择」页填好真实 EA 账号（邮箱）/密码并保存。\n\n仍要立即启动吗？", "EA 账号未填写", MessageBoxButton.YesNo, MessageBoxImage.Exclamation) != MessageBoxResult.Yes)
			{
				_launchHint = "已取消启动";
				UpdateLaunchSubtitle();
				return;
			}
			Bf2042PatchService.LaunchPatchGame(text);
			GameProfile gameProfile = ResolveProfile(GameFamily.BF2042);
			if (_state.Profiles.Contains(gameProfile))
			{
				gameProfile.LastLaunchedAt = DateTimeOffset.Now;
				SaveProfile(gameProfile);
			}
			_launchHint = "已启动（离线补丁）";
			UpdateLaunchSubtitle();
			GetLaunchPage().ShowLaunchResult(new LaunchResult(Started: true, "已启动 BF2042_NO_EA_DRM.exe（离线补丁版）。首次启动需联网获取 Denuvo token。", null, null), "战地 2042", "离线补丁");
		}
		catch (Exception ex)
		{
			_launchHint = "启动未完成";
			UpdateLaunchSubtitle();
			GetLaunchPage().ShowLaunchResult(new LaunchResult(Started: false, ex.Message, null, null), "战地 2042", "离线补丁");
			MessageBox.Show(this, ex.Message, "战地 2042 启动未完成", MessageBoxButton.OK, MessageBoxImage.Asterisk);
			return;
		}
		if (_primary == "启动" && _launchSubView == null)
		{
			PrimaryContent.Content = GetHomePage();
		}
	}

	private async Task LaunchBf5OfflineAsync()
	{
		GameProfile profile = ResolveProfile(GameFamily.BF5);
		LaunchPage page = GetLaunchPage();
		_launching = true;
		LaunchPrimaryButton.IsEnabled = false;
		_launchHint = "正在启动游戏…";
		UpdateLaunchSubtitle();
		page.ShowLaunchProgress("正在检查游戏与模组环境…");
		if (_primary == "启动" && _launchSubView == null)
		{
			PrimaryContent.Content = page;
		}
		try
		{
			Progress<string> progress = new Progress<string>(delegate(string text)
			{
				if (_launching)
				{
					if (_selectedFamily == GameFamily.BF5)
					{
						LaunchSubtitle.Text = "战地 5 · " + text;
					}
					page.ShowLaunchProgress(text);
				}
			});
			LaunchResult launchResult = await Task.Run(() => Bf5DirectLaunchService.Launch(profile, progress));
			_launching = false;
			if (launchResult.Started)
			{
				profile.LastLaunchedAt = DateTimeOffset.Now;
				SaveProfile(profile);
			}
			_launchHint = (launchResult.Started ? null : "未能启动");
			UpdateLaunchSubtitle();
			page.ShowLaunchResult(launchResult, "战地 5", "离线");
			if (_primary == "启动" && _launchSubView == null)
			{
				PrimaryContent.Content = page;
			}
		}
		catch (Exception ex)
		{
			_launching = false;
			_launchHint = "未能启动";
			UpdateLaunchSubtitle();
			page.ShowLaunchResult(new LaunchResult(Started: false, "启动异常：" + ex.Message, null, null), "战地 5", "离线");
		}
		finally
		{
			_launching = false;
			LaunchPrimaryButton.IsEnabled = true;
		}
	}

	private void ShowLaunchSubContent()
	{
		if (_launchSubView == null)
		{
			return;
		}
		if (_launchSubView == "用户信息")
		{
			GameProfile gameProfile = ResolveProfile(_selectedFamily);
			string key = $"{_selectedFamily}|{_archiveSection}|{gameProfile.GameExecutable}|{gameProfile.SavePath}";
			if (_archivePageCache.TryGetValue(key, out PlayerProfilePage? value) && value is not null)
			{
				PrimaryContent.Content = value;
				value.OnReactivatedFromCache();
				return;
			}
			PlayerProfilePage playerProfilePage = new PlayerProfilePage(gameProfile, _selectedFamily, _archiveSection, delegate(PlayerIdentity? identity)
			{
				if (identity?.Signature != _identity?.Signature)
				{
					_identity = identity;
					RefreshAvatarDisplay();
					UpdateLaunchSubtitle();
				}
			}, delegate
			{
				EnterLaunchSubView("版本选择");
			}, RefreshAvatarDisplay);
			_archivePageCache[key] = playerProfilePage;
			PrimaryContent.Content = playerProfilePage;
		}
		else
		{
			GameProfile profile = ResolveProfile(_selectedFamily);
			if (_launchSubView == "版本设置")
			{
				SelectVersionSettingsSection(profile);
			}
			else
			{
				PrimaryContent.Content = new GameDetailPage(_selectedFamily, profile, SaveProfile);
			}
		}
	}

	private void VersionSettingsTab_Checked(object sender, RoutedEventArgs e)
	{
		if (_initialized && !_suppressTabChecked && sender is RadioButton { Content: string content })
		{
			_versionSettingsSection = content;
			if (_launchSubView == "版本设置")
			{
				ShowLaunchSubContent();
			}
		}
	}

	private void SelectVersionSettingsSection(GameProfile profile)
	{
		bool flag = _selectedFamily == GameFamily.BF1;
		VersionSettingsBf1AiTab.Visibility = ((!flag) ? Visibility.Collapsed : Visibility.Visible);
		if (!flag && _versionSettingsSection == "功能调节")
		{
			_versionSettingsSection = "概览";
			_suppressTabChecked = true;
			try
			{
				foreach (RadioButton item in VersionSettingsTabs.Children.OfType<RadioButton>())
				{
					item.IsChecked = item.Content as string == "概览";
				}
			}
			finally
			{
				_suppressTabChecked = false;
			}
		}
		ContentControl primaryContent = PrimaryContent;
		string versionSettingsSection = _versionSettingsSection;
		object content;
		if (versionSettingsSection == "Mod 管理")
		{
			if (_selectedFamily == GameFamily.BF5)
			{
				content = new Bf5ModPage();
			}
			else if (flag)
			{
				content = new Bf1ModPage(profile);
			}
			else
			{
				content = new ModManagerPage(profile, _modState, delegate
				{
					ModStore.Save(_modState);
				}, delegate
				{
					EnterLaunchSubView("版本选择");
				});
			}
		}
		else if (versionSettingsSection == "功能调节" && flag)
		{
			content = new Bf1AiPage(profile);
		}
		else
		{
			content = new VersionOverviewPage(_selectedFamily, FamilyNames[_selectedFamily], profile, SaveProfile, delegate
			{
				EnterLaunchSubView("版本选择");
			});
		}
		primaryContent.Content = content;
	}

	private void SaveProfile(GameProfile profile)
	{
		if (!_state.Profiles.Any((GameProfile p) => p.Id == profile.Id))
		{
			_state.Profiles.Add(profile);
		}
		ProfileStore.Save(_state);
		UpdateIdentity(force: true);
		UpdateLaunchSubtitle();
	}

	private void VersionSelect_Click(object sender, RoutedEventArgs e)
	{
		EnterLaunchSubView("版本选择");
	}

	private void VersionSettings_Click(object sender, RoutedEventArgs e)
	{
		EnterLaunchSubView("版本设置");
	}

	private void UserInfo_Click(object sender, MouseButtonEventArgs e)
	{
		EnterLaunchSubView("用户信息");
	}

	private void BuildArchiveSections()
	{
		UserInfoSections.Children.Clear();
		_suppressTabChecked = true;
		try
		{
			string[] archiveSections = ArchiveSections;
			foreach (string text in archiveSections)
			{
				RadioButton radioButton = new RadioButton
				{
					Style = _railItemStyle,
					GroupName = "ArchiveSection",
					Tag = text,
					Content = text,
					IsChecked = (text == _archiveSection)
				};
				radioButton.Checked += ArchiveSection_Checked;
				UserInfoSections.Children.Add(radioButton);
			}
			if (UserInfoSections.Children.OfType<RadioButton>().All((RadioButton r) => r.IsChecked != true) && UserInfoSections.Children.Count > 0)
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
		if (_initialized && !_suppressTabChecked && sender is RadioButton { Tag: string tag })
		{
			_archiveSection = tag;
			ShowLaunchSubContent();
		}
	}

	private void EnterLaunchSubView(string subView)
	{
		if (subView != "用户信息")
		{
			_archivePageCache.Clear();
		}
		_launchSubView = subView;
		DefaultRail.Visibility = Visibility.Collapsed;
		SecondaryRail.Visibility = Visibility.Collapsed;
		GameSelectRail.Visibility = ((!(subView == "版本选择")) ? Visibility.Collapsed : Visibility.Visible);
		VersionSettingsRail.Visibility = ((!(subView == "版本设置")) ? Visibility.Collapsed : Visibility.Visible);
		UserInfoRail.Visibility = ((!(subView == "用户信息")) ? Visibility.Collapsed : Visibility.Visible);
		BrandBlock.Visibility = Visibility.Collapsed;
		SubNavBlock.Visibility = Visibility.Visible;
		SubBackButton.Visibility = Visibility.Visible;
		SubNavTitle.Text = subView;
		switch (subView)
		{
		case "版本选择":
		case "版本设置":
			_suppressTabChecked = true;
			try
			{
				foreach (RadioButton item in GameFamilyTabs.Children.OfType<RadioButton>())
				{
					item.IsChecked = item.Tag is GameFamily gameFamily && gameFamily == _selectedFamily;
				}
				if (!(subView == "版本设置"))
				{
					break;
				}
				_versionSettingsSection = "概览";
				foreach (RadioButton item2 in VersionSettingsTabs.Children.OfType<RadioButton>())
				{
					item2.IsChecked = item2.Content as string == "概览";
				}
			}
			finally
			{
				_suppressTabChecked = false;
			}
			break;
		case "用户信息":
			UpdateIdentity(force: true);
			BuildArchiveSections();
			break;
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
		UpdateIdentity(force: true);
		UpdateLaunchSubtitle();
		PrimaryContent.Content = GetHomePage();
	}

	private void PrimaryTab_Checked(object sender, RoutedEventArgs e)
	{
		if (sender is RadioButton { Tag: string tag })
		{
			SelectPrimary(tag);
		}
	}

	private void SecondaryTab_Checked(object sender, RoutedEventArgs e)
	{
		if (!_suppressTabChecked && sender is RadioButton { Content: string content })
		{
			SelectSecondary(content);
		}
	}

	private void SelectPrimary(string module)
	{
		if (PrimaryContent != null)
		{
			_primary = module;
			bool num = module == "启动";
			BrandBlock.Visibility = Visibility.Visible;
			SubNavBlock.Visibility = Visibility.Collapsed;
			SubBackButton.Visibility = Visibility.Collapsed;
			GameSelectRail.Visibility = Visibility.Collapsed;
			VersionSettingsRail.Visibility = Visibility.Collapsed;
			UserInfoRail.Visibility = Visibility.Collapsed;
			if (num)
			{
				_launchSubView = null;
				DefaultRail.Visibility = Visibility.Visible;
				SecondaryRail.Visibility = Visibility.Collapsed;
				UpdateIdentity(force: true);
				UpdateLaunchSubtitle();
				PrimaryContent.Content = GetHomePage();
			}
			else
			{
				_launchSubView = null;
				DefaultRail.Visibility = Visibility.Collapsed;
				SecondaryRail.Visibility = Visibility.Visible;
				string[]? value;
				string[] sections = (SecondaryTabsByModule.TryGetValue(module, out value) ? value! : Array.Empty<string>());
				RebuildSecondaryTabs(sections);
			}
		}
	}

	private void RebuildSecondaryTabs(string[] sections)
	{
		_suppressTabChecked = true;
		try
		{
			SecondaryTabs.Children.Clear();
			foreach (string content in sections)
			{
				RadioButton radioButton = new RadioButton
				{
					Content = content,
					GroupName = "SecondaryTab",
					Style = _railItemStyle
				};
				radioButton.Checked += SecondaryTab_Checked;
				SecondaryTabs.Children.Add(radioButton);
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
		if (sections.Length != 0)
		{
			SelectSecondary(sections[0]);
		}
	}

	private void SelectSecondary(string section)
	{
		if (!(_primary == "启动"))
		{
			ContentControl primaryContent = PrimaryContent;
			object content = ((section == "外观") ? new AppearancePage() : ((!(section == "关于")) ? ((object)new PlaceholderPage()) : ((object)new AboutPage())));
			primaryContent.Content = content;
		}
	}

	private void TopBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
	{
		if (e.ButtonState == MouseButtonState.Pressed)
		{
			DragMove();
		}
	}

	private void Minimize_Click(object sender, RoutedEventArgs e)
	{
		base.WindowState = WindowState.Minimized;
	}

	private void Close_Click(object sender, RoutedEventArgs e)
	{
		Close();
	}


}
