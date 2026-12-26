using System.Windows;
using BFL.Services;

namespace BFL;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        // 在任何窗口解析 XAML 前注入主题资源，保证 DynamicResource 生效
        ThemeService.Load();
        base.OnStartup(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // 退出兜底：若 DISPATCH 窗口还处于 BFL 隐藏的状态，恢复显示（不关闭进程）
        Bf5DirectLaunchService.RestoreHiddenDispatchWindow();
        base.OnExit(e);
    }
}
