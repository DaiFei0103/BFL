using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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

    private string _primary = "启动";
    private string? _secondary;
    private bool _suppressSecondaryChecked;

    public MainWindow()
    {
        ThemeService.Load();
        InitializeComponent();
        SelectPrimary("启动");
        ThemeService.Changed += ApplyThemeVisuals;
        ApplyThemeVisuals();
    }

    private void Window_SourceInitialized(object? sender, EventArgs e)
    {
        GlassService.Attach(this);
    }

    private void ApplyThemeVisuals()
    {
        if (BgWallpaper is null)
        {
            return;
        }
        try
        {
            if (ThemeService.HasBackgroundImage)
            {
                var bmp = new System.Windows.Media.Imaging.BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(ThemeService.BackgroundImage!);
                bmp.EndInit();
                BgWallpaper.Source = bmp;
                BgWallpaper.Visibility = System.Windows.Visibility.Visible;
                // 清晰度 100 -> 无模糊；0 -> 强模糊（旧版逻辑）
                BgBlur.Radius = (100 - ThemeService.Clarity) * 0.18;
            }
            else
            {
                BgWallpaper.Source = null;
                BgWallpaper.Visibility = System.Windows.Visibility.Collapsed;
                BgBlur.Radius = 0;
            }
        }
        catch
        {
            BgWallpaper.Visibility = System.Windows.Visibility.Collapsed;
        }
        GlassService.Apply();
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
        if (!_suppressSecondaryChecked && sender is RadioButton { Content: string section })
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
        DefaultRail.Visibility = isLaunch ? Visibility.Visible : Visibility.Collapsed;
        SecondaryRail.Visibility = isLaunch ? Visibility.Collapsed : Visibility.Visible;

        if (isLaunch)
        {
            _secondary = null;
            PrimaryContent.Content = new LaunchPage();
            return;
        }

        var sections = SecondaryTabsByModule.TryGetValue(module, out var list) ? list : [];
        RebuildSecondaryTabs(sections);
    }

    // 每次切换大类都重建二级标签，避免 ItemsControl 复用容器时残留旧的 IsChecked 高亮
    private void RebuildSecondaryTabs(string[] sections)
    {
        _suppressSecondaryChecked = true;
        try
        {
            SecondaryTabs.Children.Clear();
            var style = (Style)FindResource("RailItemRadio");
            foreach (var section in sections)
            {
                var radio = new RadioButton
                {
                    Content = section,
                    GroupName = "SecondaryTab",
                    Style = style,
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
            _suppressSecondaryChecked = false;
        }
        if (sections.Length > 0)
        {
            SelectSecondary(sections[0]);
        }
    }

    private void SelectSecondary(string section)
    {
        _secondary = section;
        if (_primary == "启动")
        {
            return;
        }
        PrimaryContent.Content = section switch
        {
            "外观" => new AppearancePage(),
            "关于" => new AboutPage(),
            _ => new PlaceholderPage(_primary, section),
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
