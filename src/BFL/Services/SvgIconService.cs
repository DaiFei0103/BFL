using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;

namespace BFL.Services;

/// <summary>
/// 离线连队工作台的图标素材为纯 &lt;path d="M/L/Z"&gt; SVG。
/// 此处做只读轻量解析并转成 WPF DrawingImage，不复制或改动任何素材文件，颜色跟随主题。
/// </summary>
public static class SvgIconService
{
    private static readonly Regex ViewBoxRegex = new(@"viewBox\s*=\s*""([^""]+)""", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex PathRegex = new(@"<path\b([^>]*)/?>", RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.Singleline);
    private static readonly Regex AttrRegex = new(@"([\w:-]+)\s*=\s*""([^""]*)""", RegexOptions.Compiled);
    private static readonly Regex NumRegex = new(@"-?\d*\.?\d+(?:[eE][+-]?\d+)?", RegexOptions.Compiled);
    private static readonly Dictionary<string, ImageSource> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object Sync = new();

    public static string? LastError { get; private set; }

    static SvgIconService()
    {
        ThemeService.Changed += () => { lock (Sync) Cache.Clear(); };
    }

    public static string CurrentForegroundHex =>
        Application.Current?.Resources["TextPrimary"] is Color c
            ? $"#{c.R:X2}{c.G:X2}{c.B:X2}"
            : "#1D2430";

    public static ImageSource? Load(string path, string? colorHex = null)
    {
        var hex = string.IsNullOrWhiteSpace(colorHex) ? CurrentForegroundHex : colorHex;
        var key = path + "|" + hex;
        lock (Sync)
        {
            if (Cache.TryGetValue(key, out var hit)) return hit;
            try
            {
                var image = Build(path, hex);
                if (image is not null) Cache[key] = image;
                return image;
            }
            catch (Exception ex)
            {
                LastError = ex.ToString();
                return null;
            }
        }
    }

    private static ImageSource? Build(string path, string foregroundHex)
    {
        var text = File.ReadAllText(path);
        var vbMatch = ViewBoxRegex.Match(text);
        double vx = 0, vy = 0, vw = 100, vh = 100;
        if (vbMatch.Success)
        {
            var nums = NumRegex.Matches(vbMatch.Groups[1].Value)
                .Select(m => double.Parse(m.Value, CultureInfo.InvariantCulture)).ToList();
            if (nums.Count == 4) { vx = nums[0]; vy = nums[1]; vw = nums[2]; vh = nums[3]; }
        }
        if (vw <= 0 || vh <= 0) return null;

        var foreground = (Color)ColorConverter.ConvertFromString(foregroundHex);
        var brush = new SolidColorBrush(foreground);
        brush.Freeze();

        var group = new DrawingGroup();
        foreach (Match pathMatch in PathRegex.Matches(text))
        {
            var attrs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match a in AttrRegex.Matches(pathMatch.Groups[1].Value))
                attrs[a.Groups[1].Value] = a.Groups[2].Value;
            if (!attrs.TryGetValue("d", out var d) || string.IsNullOrWhiteSpace(d)) continue;

            var geo = ParsePath(d, vx, vy, vw, vh);
            if (geo is null) continue;
            var opacity = 1.0;
            if (attrs.TryGetValue("fill-opacity", out var opStr)
                && double.TryParse(opStr, NumberStyles.Float, CultureInfo.InvariantCulture, out var op))
                opacity = Math.Clamp(op, 0, 1);
            var drawBrush = opacity >= 0.999 ? brush : new SolidColorBrush(foreground) { Opacity = opacity };
            drawBrush.Freeze();
            group.Children.Add(new GeometryDrawing(drawBrush, null, geo));
        }
        if (group.Children.Count == 0) return null;
        var scaled = new DrawingGroup { ClipGeometry = new RectangleGeometry(new Rect(0, 0, vw, vh)) };
        scaled.Children.Add(group);
        // 按 viewBox 左上角平移到原点，统一由 Image.Stretch=Uniform 缩放
        scaled.Transform = new TranslateTransform(-vx, -vy);
        scaled.Freeze();
        var image = new DrawingImage(scaled);
        image.Freeze();
        return image;
    }

    private static StreamGeometry? ParsePath(string d, double vx, double vy, double vw, double vh)
    {
        var geo = new StreamGeometry();
        var started = false;
        using (var ctx = geo.Open())
        {
        double x = vx, y = vy, startX = vx, startY = vy;
        var cmd = 'M';
        var idx = 0;
        // 按正则 token（命令字母或数字）顺序解析
        var allTokens = Regex.Matches(d, @"[MLZmlz]|-?\d*\.?\d+(?:[eE][+-]?\d+)?");
        double GetNum() => double.Parse(allTokens[idx++].Value, CultureInfo.InvariantCulture);
        bool IsCmdAt(int i) => i < allTokens.Count && allTokens[i].Value.Length == 1
            && "MLZmlz".Contains(allTokens[i].Value, StringComparison.Ordinal);

        while (idx < allTokens.Count)
        {
            if (IsCmdAt(idx)) cmd = allTokens[idx++].Value[0];
            if (cmd == 'Z' || cmd == 'z')
            {
                // BeginFigure 会自动闭合上一个图形；此处只重置坐标
                x = startX; y = startY;
                cmd = 'M';
                continue;
            }
            if (!HasNumbers(allTokens, idx)) break;
            if (cmd == 'M' || cmd == 'm')
            {
                var nx = GetNum(); var ny = GetNum();
                if (cmd == 'm') { nx += x; ny += y; }
                x = nx; y = ny; startX = x; startY = y;
                ctx.BeginFigure(new Point(x, y), true, true);
                started = true;
                cmd = cmd == 'm' ? 'l' : 'L';
            }
            else if (cmd == 'L' || cmd == 'l')
            {
                var nx = GetNum(); var ny = GetNum();
                if (cmd == 'l') { nx += x; ny += y; }
                x = nx; y = ny;
                ctx.LineTo(new Point(x, y), true, false);
            }
            else break;
        }
        }
        if (!started) return null;
        geo.Freeze();
        return geo;
    }

    private static bool HasNumbers(MatchCollection tokens, int idx) =>
        idx < tokens.Count && !"MLZmlz".Contains(tokens[idx].Value, StringComparison.Ordinal);

}
