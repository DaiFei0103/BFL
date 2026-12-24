using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace BFL.Views;

/// <summary>
/// 全屏透明滴管取色层：十字准星跟随鼠标，左键取任意屏幕像素颜色，Esc/右键取消。
/// </summary>
public partial class EyedropperOverlay : Window
{
    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll")]
    private static extern uint GetPixel(IntPtr hDC, int x, int y);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForSystem();

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    private const int SM_XVIRTUALSCREEN = 76;
    private const int SM_YVIRTUALSCREEN = 77;
    private const int SM_CXVIRTUALSCREEN = 78;
    private const int SM_CYVIRTUALSCREEN = 79;

    private readonly double _dpiScale;
    private readonly SolidColorBrush _chipBrush = new(Colors.White);
    private string _currentHex = "#FFFFFF";

    public string? PickedHex { get; private set; }

    private EyedropperOverlay()
    {
        InitializeComponent();
        ColorChip.Background = _chipBrush;
        try
        {
            _dpiScale = GetDpiForSystem() / 96.0;
        }
        catch
        {
            _dpiScale = 1.0;
        }
        if (_dpiScale <= 0)
        {
            _dpiScale = 1.0;
        }

        var sx = GetSystemMetrics(SM_XVIRTUALSCREEN);
        var sy = GetSystemMetrics(SM_YVIRTUALSCREEN);
        var sw = GetSystemMetrics(SM_CXVIRTUALSCREEN);
        var sh = GetSystemMetrics(SM_CYVIRTUALSCREEN);
        Left = sx / _dpiScale;
        Top = sy / _dpiScale;
        Width = sw / _dpiScale;
        Height = sh / _dpiScale;
        Loaded += (_, _) => Focus();
    }

    public static string? Pick()
    {
        var overlay = new EyedropperOverlay();
        return overlay.ShowDialog() == true ? overlay.PickedHex : null;
    }

    private string SampleColor()
    {
        try
        {
            if (!GetCursorPos(out var pt))
            {
                return _currentHex;
            }
            var dc = GetDC(IntPtr.Zero);
            if (dc == IntPtr.Zero)
            {
                return _currentHex;
            }
            try
            {
                var rgb = GetPixel(dc, pt.X, pt.Y);
                var r = (int)(rgb & 0xFF);
                var g = (int)((rgb >> 8) & 0xFF);
                var b = (int)((rgb >> 16) & 0xFF);
                return $"#{r:X2}{g:X2}{b:X2}";
            }
            finally
            {
                ReleaseDC(IntPtr.Zero, dc);
            }
        }
        catch
        {
            return _currentHex;
        }
    }

    private void UpdateIndicator(Point pos)
    {
        Canvas.SetLeft(Crosshair, pos.X - 14);
        Canvas.SetTop(Crosshair, pos.Y - 14);
        var tipX = pos.X + 22;
        var tipY = pos.Y + 22;
        if (tipX + Tip.Width > ActualWidth - 4)
        {
            tipX = pos.X - Tip.Width - 22;
        }
        if (tipY + 90 > ActualHeight - 4)
        {
            tipY = pos.Y - 90 - 22;
        }
        Canvas.SetLeft(Tip, tipX);
        Canvas.SetTop(Tip, tipY);
    }

    private void Overlay_MouseMove(object sender, MouseEventArgs e)
    {
        UpdateIndicator(e.GetPosition(this));
        _currentHex = SampleColor();
        HexText.Text = _currentHex;
        _chipBrush.Color = ThemeService.ColorFromHex(_currentHex);
    }

    private void Overlay_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
        {
            _currentHex = SampleColor();
            PickedHex = _currentHex;
            DialogResult = true;
        }
        else if (e.ChangedButton == MouseButton.Right)
        {
            DialogResult = false;
        }
    }

    private void Overlay_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            DialogResult = false;
        }
    }
}
