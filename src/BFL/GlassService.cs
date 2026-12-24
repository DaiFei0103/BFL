using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace BFL;

/// <summary>
/// Windows 11 DWM 窗口外观：原生圆角、系统阴影与亚克力背景。
/// DWM 自带描边已关闭，只保留 XAML 单层 12px 细描边；不支持的系统静默降级。
/// </summary>
public static class GlassService
{
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_BORDER_COLOR = 34;
    private const int DWMWA_WINDOW_CORNER_RADIUS = 35;
    private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;

    private const int DWMWCP_ROUND = 2;
    private const int DWMSBT_NONE = 0;
    private const int DWMSBT_TRANSIENTWINDOW = 3; // 亚克力（模糊桌面）

    public const int CornerRadius = 12;

    private static IntPtr _hwnd;
    private static bool _windowAttrsApplied;
    private static int _lastDark = -1;
    private static int _lastBackdrop = -1;

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    public static void Attach(Window window)
    {
        _hwnd = new WindowInteropHelper(window).Handle;
        _windowAttrsApplied = false;
        _lastDark = -1;
        _lastBackdrop = -1;
        Apply();
    }

    public static void Apply()
    {
        if (_hwnd == IntPtr.Zero)
        {
            return;
        }
        try
        {
            // 圆角与描边只在窗口创建时设置一次，调色/滑块变化时跳过
            if (!_windowAttrsApplied)
            {
                var round = DWMWCP_ROUND;
                DwmSetWindowAttribute(_hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));
                var radius = CornerRadius;
                DwmSetWindowAttribute(_hwnd, DWMWA_WINDOW_CORNER_RADIUS, ref radius, sizeof(int));
                var noBorder = unchecked((int)0xFFFFFFFF); // DWMWA_COLOR_NONE
                DwmSetWindowAttribute(_hwnd, DWMWA_BORDER_COLOR, ref noBorder, sizeof(int));
                _windowAttrsApplied = true;
            }

            var dark = ThemeService.IsDark ? 1 : 0;
            if (dark != _lastDark)
            {
                DwmSetWindowAttribute(_hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
                _lastDark = dark;
            }

            // 三区毛玻璃：无背景图且开启毛玻璃时启用系统亚克力
            var backdrop = ThemeService.GlassEnabled && !ThemeService.HasBackgroundImage
                ? DWMSBT_TRANSIENTWINDOW
                : DWMSBT_NONE;
            if (backdrop != _lastBackdrop)
            {
                DwmSetWindowAttribute(_hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int));
                _lastBackdrop = backdrop;
            }
        }
        catch
        {
            // 系统不支持时保持原样
        }
    }
}
