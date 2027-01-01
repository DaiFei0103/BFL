using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using BFL.Models;
using BFL.Services;

namespace BFL.Views;

public partial class Bf1HomePage : UserControl
{
	private readonly GameProfile _profile;

	private readonly Action _openAiSettings;

	private readonly List<Button> _quickButtons = new List<Button>();

	private bool _loading;

	private bool _sending;

	public Bf1HomePage(GameProfile profile, Action openAiSettings)
	{
		InitializeComponent();
		_profile = profile;
		_openAiSettings = openAiSettings;
		BuildQuickCounts();
		TotalBox.TextChanged += delegate
		{
			UpdateHighlight();
		};
		Refresh();
	}

	private void BuildQuickCounts()
	{
		QuickCounts.Children.Clear();
		_quickButtons.Clear();
		int[] quickTotalCounts = Bf1HomeService.QuickTotalCounts;
		for (int i = 0; i < quickTotalCounts.Length; i++)
		{
			int count = quickTotalCounts[i];
			Button button = new Button
			{
				Content = count.ToString(CultureInfo.InvariantCulture),
				Tag = count,
				Style = (Style)FindResource("SubtleButton"),
				Padding = new Thickness(14.0, 6.0, 14.0, 6.0),
				FontSize = 12.5,
				Margin = new Thickness(0.0, 0.0, 8.0, 6.0),
				ToolTip = ((count == 0) ? "目标总人数 0：清空本局人机（仅真人）" : $"目标总人数 {count}（含真人，自动扣除真人数后发送 !setbot）")
			};
			button.Click += delegate
			{
				TotalBox.Text = count.ToString(CultureInfo.InvariantCulture);
			};
			_quickButtons.Add(button);
			QuickCounts.Children.Add(button);
		}
	}

	private static SolidColorBrush ResourceBrush(string key, string fallbackHex)
	{
		if (!(Application.Current?.Resources[key] is Color color))
		{
			return ThemeService.BrushFor(fallbackHex);
		}
		return new SolidColorBrush(color);
	}

	private void HighlightQuick(int? selected)
	{
		SolidColorBrush solidColorBrush = ResourceBrush("Accent", "#2F80ED");
		SolidColorBrush solidColorBrush2 = ResourceBrush("AccentSoft", "#DCEBFF");
		SolidColorBrush solidColorBrush3 = ResourceBrush("TextPrimary", "#1D2430");
		SolidColorBrush solidColorBrush4 = ResourceBrush("CardBorder", "#E2E6ED");
		using List<Button>.Enumerator enumerator = _quickButtons.GetEnumerator();
		Button current;
		int num2;
		bool flag;
		for (; enumerator.MoveNext(); flag = (byte)num2 != 0, current.Background = (flag ? solidColorBrush2 : Brushes.White), current.Foreground = (flag ? solidColorBrush : solidColorBrush3), current.BorderBrush = (flag ? solidColorBrush : solidColorBrush4), current.FontWeight = (flag ? FontWeights.SemiBold : FontWeights.Normal))
		{
			current = enumerator.Current;
			if (selected.HasValue)
			{
				int valueOrDefault = selected.GetValueOrDefault();
				if (current.Tag is int num)
				{
					num2 = ((num == valueOrDefault) ? 1 : 0);
					continue;
				}
			}
			num2 = 0;
		}
	}

	private void UpdateHighlight()
	{
		if (!_loading)
		{
			HighlightQuick(int.TryParse(TotalBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var result) ? new int?(result) : ((int?)null));
		}
	}

	public void Refresh()
	{
		_loading = true;
		try
		{
			Bf1HomeInfo bf1HomeInfo = Bf1HomeService.Load(_profile);
			TextBlock currentBotsText = CurrentBotsText;
			int? botsCount = bf1HomeInfo.BotsCount;
			object text;
			if (botsCount.HasValue)
			{
				int valueOrDefault = botsCount.GetValueOrDefault();
				text = $"开局配置：{valueOrDefault} 人机 · 含本人约 {Math.Min(255, valueOrDefault + 1)} 人";
			}
			else
			{
				text = "未读取到 config.txt";
			}
			currentBotsText.Text = (string)text;
			if (string.IsNullOrWhiteSpace(TotalBox.Text) || !int.TryParse(TotalBox.Text, out var _))
			{
				TextBox totalBox = TotalBox;
				botsCount = bf1HomeInfo.BotsCount;
				object text2;
				if (botsCount.HasValue)
				{
					int valueOrDefault2 = botsCount.GetValueOrDefault();
					text2 = Math.Min(255, valueOrDefault2 + 1).ToString(CultureInfo.InvariantCulture);
				}
				else
				{
					text2 = "64";
				}
				totalBox.Text = (string)text2;
			}
			if (string.IsNullOrWhiteSpace(HumansBox.Text))
			{
				HumansBox.Text = "1";
			}
			foreach (Button quickButton in _quickButtons)
			{
				quickButton.IsEnabled = bf1HomeInfo.Ready;
			}
			BotsHint.ToolTip = "「对局中立即执行」切回游戏发送 !setbot，按总人数扣除真人数后对局中即时生效。";
			StatusText.Text = bf1HomeInfo.StatusText;
			StatusText.ToolTip = ((bf1HomeInfo.StatusDetail.Length > 0) ? bf1HomeInfo.StatusDetail : bf1HomeInfo.StatusText);
			UpstreamText.Text = (string.IsNullOrWhiteSpace(bf1HomeInfo.GameBuild) ? bf1HomeInfo.Upstream : (bf1HomeInfo.Upstream + "（游戏 " + bf1HomeInfo.GameBuild + "）"));
			UpstreamText.ToolTip = "由底座 DLL 哈希识别；与 BF1BOT-AI-Patch 的兼容性检测结果一致。";
			MapText.Text = bf1HomeInfo.MapName;
			MapText.ToolTip = (string.IsNullOrWhiteSpace(bf1HomeInfo.MapSource) ? "未检测到地图轮换或近期对局记录" : ("来源：" + bf1HomeInfo.MapSource));
			ModeText.Text = bf1HomeInfo.ModeName;
			ModeText.ToolTip = "取自 config.txt [Match] Mode / MapList.txt / 最近对局";
			TextBlock lastLaunchText = LastLaunchText;
			DateTimeOffset? lastLaunchedAt = bf1HomeInfo.LastLaunchedAt;
			lastLaunchText.Text = ((!lastLaunchedAt.HasValue) ? "暂无记录" : lastLaunchedAt.GetValueOrDefault().LocalDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
			PlayerText.Text = (string.IsNullOrWhiteSpace(bf1HomeInfo.PlayerName) ? "未检测到" : bf1HomeInfo.PlayerName);
			GameDirText.Text = (string.IsNullOrWhiteSpace(bf1HomeInfo.GameDir) ? "未检测到" : bf1HomeInfo.GameDir);
			GameDirText.ToolTip = bf1HomeInfo.GameDir;
			ConfigPathText.Text = (string.IsNullOrWhiteSpace(bf1HomeInfo.ConfigPath) ? "未检测到" : bf1HomeInfo.ConfigPath);
			ConfigPathText.ToolTip = bf1HomeInfo.ConfigPath;
			DetailText.Text = bf1HomeInfo.StatusDetail;
		}
		finally
		{
			_loading = false;
			UpdateHighlight();
		}
	}

	private bool TryReadPlan(out int total, out int humans, out int bots, bool quiet = false)
	{
		total = 0;
		humans = 1;
		bots = 0;
		int num2;
		if (int.TryParse(TotalBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out total))
		{
			int num = total;
			num2 = ((num >= 0 && num <= 255) ? 1 : 0);
		}
		else
		{
			num2 = 0;
		}
		int num3;
		if (int.TryParse(HumansBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out humans))
		{
			int num = humans;
			num3 = ((num >= 0 && num <= 255) ? 1 : 0);
		}
		else
		{
			num3 = 0;
		}
		bool flag = (byte)num3 != 0;
		if (num2 == 0 || !flag || (total > 0 && humans > total))
		{
			if (!quiet)
			{
				MessageBox.Show("目标总人数填 0～255（0 = 清空人机）；真人数填 0～255 且不能超过总人数。", "本机总人数", MessageBoxButton.OK, MessageBoxImage.Exclamation);
			}
			return false;
		}
		bots = ((total != 0) ? (total - humans) : 0);
		if (bots > 254)
		{
			if (!quiet)
			{
				MessageBox.Show("!setbot 最多 254 个人机；请把目标总人数降到 254 或增加真人数。", "本机总人数", MessageBoxButton.OK, MessageBoxImage.Exclamation);
			}
			return false;
		}
		return true;
	}

	private async void LiveApply_Click(object sender, RoutedEventArgs e)
	{
		if (_loading || _sending || !TryReadPlan(out var _, out var _, out var bots))
		{
			return;
		}
		_sending = true;
		LiveApplyButton.IsEnabled = false;
		try
		{
			var (flag, text) = await Bf1LiveBotChat.SendSetBotsAsync(_profile, bots);
			BotsHint.Text = text;
			BotsHint.Foreground = ThemeService.BrushFor(flag ? "#2E9B5B" : "#D9534F");
		}
		finally
		{
			_sending = false;
			LiveApplyButton.IsEnabled = true;
		}
	}

	private void OpenLogDir_Click(object sender, RoutedEventArgs e)
	{
		string logDir = LaunchService.LogDir;
		if (!Directory.Exists(logDir))
		{
			try
			{
				Directory.CreateDirectory(logDir);
			}
			catch
			{
			}
		}
		if (Directory.Exists(logDir))
		{
			Process.Start(new ProcessStartInfo
			{
				FileName = logDir,
				UseShellExecute = true
			});
		}
		else
		{
			BotsHint.Text = "未找到 BFL 日志目录：" + logDir;
		}
	}

	private void OpenConfig_Click(object sender, RoutedEventArgs e)
	{
		string configPath = Bf1HomeService.Load(_profile).ConfigPath;
		if (!string.IsNullOrWhiteSpace(configPath) && File.Exists(configPath))
		{
			Process.Start(new ProcessStartInfo
			{
				FileName = configPath,
				UseShellExecute = true
			});
		}
		else
		{
			BotsHint.Text = "未找到单人配置文件：" + configPath;
		}
	}

	private void OpenAiSettings_Click(object sender, RoutedEventArgs e)
	{
		_openAiSettings();
	}


}
