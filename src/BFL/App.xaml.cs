using System.Windows;

namespace BFL;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        // 在任何窗口解析 XAML 前注入主题资源，保证 DynamicResource 生效
        ThemeService.Load();
        base.OnStartup(e);
    }
}
