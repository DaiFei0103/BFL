using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;

namespace BFL;

public sealed record ThemeItem(string Key, string Name, string Group);

public static class ThemeService
{
    public static readonly IReadOnlyList<ThemeItem> Items =
    [
        new("Accent", "主强调色", "强调色"),
        new("AccentHover", "主色悬停", "强调色"),
        new("AccentSoft", "主色浅底", "强调色"),
        new("RailBg", "左侧栏背景", "区域背景"),
        new("RailBorder", "左侧栏边框", "区域背景"),
        new("TopBg", "顶部栏背景", "区域背景"),
        new("ContentBg", "内容区背景", "区域背景"),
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
            ["CardBg"] = "#FFFFFF",
            ["CardBorder"] = "#E3E0D8",
            ["TextPrimary"] = "#1D1C19",
            ["TextSecondary"] = "#77746C",
            ["RailText"] = "#F2F0EA",
            ["RailTextDim"] = "#9D9A92",
            ["Success"] = "#4FA876",
            ["Warn"] = "#D4A13A",
        },
        ["PCL 粉"] = new Dictionary<string, string>
        {
            ["Accent"] = "#E86A92",
            ["AccentHover"] = "#D4557E",
            ["AccentSoft"] = "#FDEAF0",
            ["RailBg"] = "#FAF6F7",
            ["RailBorder"] = "#F0E2E6",
            ["TopBg"] = "#E86A92",
            ["ContentBg"] = "#FFFFFF",
            ["CardBg"] = "#FFFFFF",
            ["CardBorder"] = "#ECE6E8",
            ["TextPrimary"] = "#2B2427",
            ["TextSecondary"] = "#7D7276",
            ["RailText"] = "#3A2F33",
            ["RailTextDim"] = "#9C8D92",
            ["Success"] = "#39B37A",
            ["Warn"] = "#E0A100",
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

    private static string ConfigPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BFL", "theme.json");

    public static void Load()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                var loaded = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(ConfigPath));
                if (loaded is not null)
                {
                    foreach (var item in Items)
                    {
                        if (loaded.TryGetValue(item.Key, out var hex) && IsValidHex(hex))
                        {
                            Current[item.Key] = hex;
                        }
                    }
                }
            }
        }
        catch
        {
            // 配置损坏时回退默认主题
            foreach (var kv in Defaults)
            {
                Current[kv.Key] = kv.Value;
            }
        }
        Apply();
    }

    public static bool IsValidHex(string? hex) =>
        hex is not null && System.Text.RegularExpressions.Regex.IsMatch(hex, "^#[0-9A-Fa-f]{6}$");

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

    private static void Apply()
    {
        if (Application.Current is null)
        {
            return;
        }
        foreach (var kv in Current)
        {
            var resourceKey = kv.Key + "Color";
            if (Application.Current.Resources.Contains(resourceKey))
            {
                Application.Current.Resources[resourceKey] = ColorConverter.ConvertFromString(kv.Value);
            }
        }
    }

    private static void Save()
    {
        try
        {
            var dir = Path.GetDirectoryName(ConfigPath)!;
            Directory.CreateDirectory(dir);
            File.WriteAllText(ConfigPath, JsonSerializer.Serialize(Current, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
            // 无法写入时保持内存中的即时效果
        }
    }
}
