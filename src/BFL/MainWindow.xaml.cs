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
        ["设置"] = ["通用", "外观", "路径", "关于"],
    };

    private string _primary = "启动";
    private string? _secondary;

    public MainWindow()
    {
        InitializeComponent();
        SelectPrimary("启动");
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
        if (sender is RadioButton { Content: string section })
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

        SecondaryTitle.Text = module;
        var sections = SecondaryTabsByModule.TryGetValue(module, out var list) ? list : [];
        SecondaryTabs.ItemsSource = sections;
        if (sections.Length > 0)
        {
            SecondaryTabs.UpdateLayout();
            if (SecondaryTabs.ItemContainerGenerator.ContainerFromIndex(0) is RadioButton first)
            {
                first.IsChecked = true;
            }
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
        PrimaryContent.Content = new PlaceholderPage(_primary, section);
    }

    private void TopBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Maximize_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
