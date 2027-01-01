using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;

namespace BFL;

public sealed record ThemeItem(string Key, string Name, string Group);

public static class ThemeService
{
    public static event Action? Changed;

    public static readonly IReadOnlyList<ThemeItem> Items =
    [
        new("Accent", "主题色（顶栏/按钮）", "强调色"),
        new("AccentHover", "主色悬停", "强调色"),
        new("AccentSoft", "主色浅底", "强调色"),
        new("RailBg", "左侧栏背景", "区域背景"),
        new("ContentBg", "内容区背景", "区域背景"),
        new("WindowBorder", "窗口描边", "区域背景"),
        new("RailBorder", "左侧栏边框", "区域背景"),
        new("CardBg", "卡片背景", "区域背景"),
        new("CardBorder", "卡片边框", "区域背景"),
        new("TextPrimary", "主文字", "文字"),
        new("TextSecondary", "次要文字", "文字"),
        new("RailText", "侧栏主文字", "文字"),
        new("RailTextDim", "侧栏次文字", "文字"),
        new("Success", "成功 / 在线", "状态"),
        new("Warn", "警告 / 待处理", "状态"),
    ];

    public static readonly IReadOnlyDictionary<string, string> Defaults = new Dictionary<string, string>
    {
        ["Accent"] = "#2B7BFF",
        ["AccentHover"] = "#1E6AE8",
        ["AccentSoft"] = "#E8F0FF",
        ["RailBg"] = "#1B1F27",
        ["RailBorder"] = "#2C323E",
        ["TopBg"] = "#232833",
        ["ContentBg"] = "#F5F6F8",
        ["WindowBorder"] = "#232833",
        ["CardBg"] = "#FFFFFF",
        ["CardBorder"] = "#E4E7EC",
        ["TextPrimary"] = "#1D2430",
        ["TextSecondary"] = "#6B7280",
        ["RailText"] = "#D7DCE5",
        ["RailTextDim"] = "#8A93A3",
        ["Success"] = "#22A06B",
        ["Warn"] = "#E0A100",
    };

    public static readonly IReadOnlyDictionary<string, Dictionary<string, string>> Presets =
        new Dictionary<string, Dictionary<string, string>>
        {
            ["默认蓝"] = new(Defaults),
            ["黑白金"] = new Dictionary<string, string>
            {
                ["Accent"] = "#C9A45C",
                ["AccentHover"] = "#B58E46",
                ["AccentSoft"] = "#F7F1E3",
                ["RailBg"] = "#141517",
                ["RailBorder"] = "#2A2B2F",
                ["TopBg"] = "#1B1C20",
                ["ContentBg"] = "#F4F3F0",
                ["WindowBorder"] = "#1B1C20",
                ["CardBg"] = "#FFFFFF",
                ["CardBorder"] = "#E3E0D8",
                ["TextPrimary"] = "#1D1C19",
                ["TextSecondary"] = "#77746C",
                ["RailText"] = "#F2F0EA",
                ["RailTextDim"] = "#9D9A92",
                ["Success"] = "#4FA876",
                ["Warn"] = "#D4A13A",
            },
            ["暗夜"] = new Dictionary<string, string>
            {
                ["Accent"] = "#4C8DFF",
                ["AccentHover"] = "#397BE8",
                ["AccentSoft"] = "#26334A",
                ["RailBg"] = "#12151C",
                ["RailBorder"] = "#242A35",
                ["TopBg"] = "#181C25",
                ["ContentBg"] = "#1D222C",
                ["WindowBorder"] = "#181C25",
                ["CardBg"] = "#252B37",
                ["CardBorder"] = "#343C4B",
                ["TextPrimary"] = "#E7EBF2",
                ["TextSecondary"] = "#9AA4B5",
                ["RailText"] = "#D7DCE5",
                ["RailTextDim"] = "#8792A4",
                ["Success"] = "#3CB87B",
                ["Warn"] = "#DFA93E",
            },
        };

    private static readonly Dictionary<string, string> Current = new(Defaults);

    public static IReadOnlyDictionary<string, string> CurrentColors => Current;

    public static bool GlassEnabled { get; private set; } = true;
    public static int RailOpacity { get; private set; } = 88;
    public static int TopOpacity { get; private set; } = 88;
    public static int ContentOpacity { get; private set; } = 94;
    public static int Clarity { get; private set; } = 72;
    public static string? BackgroundImage { get; private set; }

    private static bool _hasBackgroundImage;

    public static bool HasBackgroundImage => _hasBackgroundImage;

    /// <summary>背景图变更计数器，供界面判断是否需要重新解码图片。</summary>
    public static int BackgroundVersion { get; private set; }

    public static bool IsDark
    {
        get
        {
            var c = ColorFromHex(Current["ContentBg"]);
            return (c.R * 0.299 + c.G * 0.587 + c.B * 0.114) < 128;
        }
    }

    private static readonly Dictionary<string, SolidColorBrush> StaticBrushes = new(StringComparer.OrdinalIgnoreCase);
    private static readonly JsonSerializerOptions SaveOptions = new() { WriteIndented = true };

    /// <summary>解析 #RRGGBB，供主题与界面复用，避免重复 ConvertFromString。</summary>
    public static Color ColorFromHex(string hex)
    {
        return Color.FromRgb(
            Convert.ToByte(hex.Substring(1, 2), 16),
            Convert.ToByte(hex.Substring(3, 2), 16),
            Convert.ToByte(hex.Substring(5, 2), 16));
    }

    /// <summary>获取可复用的冻结画刷（仅用于固定 UI 元素，不用于主题动态资源）。</summary>
    public static SolidColorBrush BrushFor(string hex)
    {
        if (!StaticBrushes.TryGetValue(hex, out var brush))
        {
            brush = new SolidColorBrush(ColorFromHex(hex));
            brush.Freeze();
            StaticBrushes[hex] = brush;
        }
        return brush;
    }

    private static string ConfigDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BFL");

    private static string ConfigPath => Path.Combine(ConfigDir, "theme.json");
    private static string BackgroundPath => Path.Combine(ConfigDir, "background.png");

    public static void Load()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(ConfigPath));
                var root = doc.RootElement;
                var colors = root.TryGetProperty("Colors", out var c) ? c : root;
                foreach (var item in Items)
                {
                    if (colors.TryGetProperty(item.Key, out var val) && val.ValueKind == JsonValueKind.String)
                    {
                        var hex = val.GetString();
                        if (IsValidHex(hex))
                        {
                            Current[item.Key] = hex!.ToUpperInvariant();
                        }
                    }
                }
                if (root.TryGetProperty("GlassEnabled", out var g))
                {
                    GlassEnabled = g.ValueKind == JsonValueKind.True;
                }
                if (root.TryGetProperty("RailOpacity", out var ro) && ro.TryGetInt32(out var rov))
                {
                    RailOpacity = Clamp(rov);
                }
                if (root.TryGetProperty("TopOpacity", out var to) && to.TryGetInt32(out var tov))
                {
                    TopOpacity = Clamp(tov);
                }
                if (root.TryGetProperty("ContentOpacity", out var co) && co.TryGetInt32(out var cov))
                {
                    ContentOpacity = Clamp(cov);
                }
                if (root.TryGetProperty("Clarity", out var cl) && cl.TryGetInt32(out var clv))
                {
                    Clarity = Math.Max(0, Math.Min(100, clv));
                }
                if (root.TryGetProperty("BackgroundImage", out var bi) && bi.ValueKind == JsonValueKind.String)
                {
                    var path = bi.GetString();
                    if (!string.IsNullOrEmpty(path) && File.Exists(path))
                    {
                        BackgroundImage = path;
                        _hasBackgroundImage = true;
                        BackgroundVersion++;
                    }
                }
            }
        }
        catch
        {
            ResetColorState();
        }
        Apply();
    }

    private static void ResetColorState()
    {
        foreach (var kv in Defaults)
        {
            Current[kv.Key] = kv.Value;
        }
    }

    private static int Clamp(int v) => Math.Max(20, Math.Min(100, v));

    public static bool IsValidHex(string? hex)
    {
        if (hex is null || hex.Length != 7 || hex[0] != '#')
        {
            return false;
        }
        for (var i = 1; i < 7; i++)
        {
            var c = hex[i];
            if (!((c >= '0' && c <= '9') || (c >= 'A' && c <= 'F') || (c >= 'a' && c <= 'f')))
            {
                return false;
            }
        }
        return true;
    }

    public static void Set(string key, string hex)
    {
        if (!Current.ContainsKey(key) || !IsValidHex(hex))
        {
            return;
        }
        Current[key] = hex.ToUpperInvariant();
        Apply();
        Save();
    }

    public static void ApplyPreset(string name)
    {
        if (!Presets.TryGetValue(name, out var preset))
        {
            return;
        }
        foreach (var kv in preset)
        {
            Current[kv.Key] = kv.Value;
        }
        Apply();
        Save();
    }

    public static void Reset() => ApplyPreset("默认蓝");

    public static void SetGlass(bool enabled)
    {
        GlassEnabled = enabled;
        Apply();
        Save();
    }

    public static void SetOpacity(string region, int percent)
    {
        percent = Clamp(percent);
        switch (region)
        {
            case "Rail": RailOpacity = percent; break;
            case "Top": TopOpacity = percent; break;
            case "Content": ContentOpacity = percent; break;
            default: return;
        }
        Apply();
        Save();
    }

    public static void SetClarity(int percent)
    {
        Clarity = Math.Max(0, Math.Min(100, percent));
        Apply();
        Save();
    }

    public static bool SetBackgroundImage(string source)
    {
        try
        {
            Directory.CreateDirectory(ConfigDir);
            var target = BackgroundPath;
            // 释放旧文件占用后再覆盖
            if (File.Exists(target))
            {
                File.Delete(target);
            }
            File.Copy(source, target, true);
            BackgroundImage = target;
            _hasBackgroundImage = true;
            BackgroundVersion++;
            Apply();
            Save();
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static void ClearBackgroundImage()
    {
        try
        {
            if (File.Exists(BackgroundPath))
            {
                File.Delete(BackgroundPath);
            }
        }
        catch
        {
            // 忽略
        }
        BackgroundImage = null;
        _hasBackgroundImage = false;
        BackgroundVersion++;
        Apply();
        Save();
    }

    /// <summary>
    /// 原地更新共享画刷的 Color（DP 变更会通知所有 DynamicResource 消费者），
    /// 避免每次调色/拖动滑块都新建 16 个画刷。
    /// A/B/C 三区按各自不透明度叠加，实现分区毛玻璃。
    /// </summary>
    public static void Apply()
    {
        if (Application.Current is null)
        {
            return;
        }
        var res = Application.Current.Resources;
        foreach (var kv in Current)
        {
            var color = ColorFromHex(kv.Value);
            var alpha = 1.0;
            if (GlassEnabled && kv.Key == "RailBg")
            {
                alpha = RailOpacity / 100.0;
            }
            var argb = Color.FromArgb((byte)(alpha * 255), color.R, color.G, color.B);
            SetBrush(res, kv.Key, argb);
        }

        // PCL2 风格右侧内容区：有壁纸时只铺一层很淡的内容底色遮罩，让壁纸直接透出来；
        // ContentOpacity 在这里表示「壁纸通透度」（越高遮罩越淡）。无壁纸或关闭毛玻璃时回退纯色底。
        var veilColor = ColorFromHex(Current["ContentBg"]);
        var veilAlpha = GlassEnabled && HasBackgroundImage
            ? Math.Clamp((100 - ContentOpacity) / 100.0, 0.0, 0.85)
            : 1.0;
        SetBrush(res, "ContentVeil", Color.FromArgb((byte)(veilAlpha * 255), veilColor.R, veilColor.G, veilColor.B));
        GlassService.Apply();
        Changed?.Invoke();
    }

    private static void SetBrush(ResourceDictionary res, string key, Color argb)
    {
        // 卡片与内容底色保持不透明或独立遮罩；共享画刷被 WPF 冻结时必须替换字典项而不是改 Color。
        if (res[key] is SolidColorBrush brush && !brush.IsFrozen)
        {
            if (brush.Color != argb)
            {
                brush.Color = argb;
            }
        }
        else
        {
            res[key] = new SolidColorBrush(argb);
        }
    }

    private static void Save()
    {
        try
        {
            Directory.CreateDirectory(ConfigDir);
            var payload = new Dictionary<string, object>
            {
                ["Colors"] = Current,
                ["GlassEnabled"] = GlassEnabled,
                ["RailOpacity"] = RailOpacity,
                ["TopOpacity"] = TopOpacity,
                ["ContentOpacity"] = ContentOpacity,
                ["Clarity"] = Clarity,
                ["BackgroundImage"] = BackgroundImage ?? "",
            };
            File.WriteAllText(ConfigPath, JsonSerializer.Serialize(payload, SaveOptions));
        }
        catch
        {
            // 无法写入时保持内存中的即时效果
        }
    }
}
