using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace BFL;

/// <summary>
/// Windows 11 DWM 窗口外观：原生圆角、1px 描边、系统级亚克力毛玻璃。
/// 在不支持的系统上静默降级为普通无边框窗口。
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

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    public static void Attach(Window window)
    {
        _hwnd = new WindowInteropHelper(window).Handle;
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
            // 圆角
            var round = DWMWCP_ROUND;
            DwmSetWindowAttribute(_hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));
            var radius = CornerRadius;
            DwmSetWindowAttribute(_hwnd, DWMWA_WINDOW_CORNER_RADIUS, ref radius, sizeof(int));

            // 1px 描边（COLORREF = 0x00BBGGRR）
            var borderHex = ThemeService.CurrentColors.TryGetValue("WindowBorder", out var hex) ? hex : "#D0D5DD";
            var border = ParseColorRef(borderHex);
            DwmSetWindowAttribute(_hwnd, DWMWA_BORDER_COLOR, ref border, sizeof(int));

            // 深色模式系统阴影
            var dark = ThemeService.IsDark ? 1 : 0;
            DwmSetWindowAttribute(_hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));

            // 三区毛玻璃：无背景图且开启毛玻璃时启用系统亚克力
            var backdrop = ThemeService.GlassEnabled && !ThemeService.HasBackgroundImage
                ? DWMSBT_TRANSIENTWINDOW
                : DWMSBT_NONE;
            DwmSetWindowAttribute(_hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int));
        }
        catch
        {
            // 系统不支持时保持原样
        }
    }

    private static int ParseColorRef(string hex)
    {
        var color = (Color)ColorConverter.ConvertFromString(hex);
        return color.B << 16 | color.G << 8 | color.R;
    }
}
