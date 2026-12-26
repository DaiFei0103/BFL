using System.IO;
using System.Text.Json;

namespace BFL.Services;

public sealed record Bf5MapMode(string Id, string Name, string ChineseName);

public sealed class Bf5MapInfo
{
    public string Level { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string ChineseName { get; init; } = string.Empty;
    public string ImageName { get; init; } = string.Empty;
    public string ImagePath { get; init; } = string.Empty;
    public List<Bf5MapMode> Modes { get; init; } = [];

    public string DisplayName => string.IsNullOrWhiteSpace(ChineseName) ? Name : ChineseName;
}

/// <summary>
/// BF5 地图 / 模式 / 封面图目录：只读 DISPATCH 安装目录自带的
/// assets/products/tonga/catalog.json 与 maps/*.jpg（官方素材，无需另行提取）。
/// 地图与模式补上中文名（游戏内常用中文译名）。
/// </summary>
public static class Bf5CatalogService
{
    private static readonly object Gate = new();
    private static bool _loaded;
    private static List<Bf5MapInfo> _maps = [];

    private static readonly Dictionary<string, string> MapChinese = new(StringComparer.OrdinalIgnoreCase)
    {
        ["HALVØY"] = "哈尔沃伊",
        ["FJELL 652"] = "菲耶尔 652",
        ["NARVIK"] = "纳尔维克",
        ["ARRAS"] = "阿拉斯",
        ["DEVASTATION"] = "毁灭",
        ["TWISTED STEEL"] = "扭曲钢铁",
        ["AERODROME"] = "机场",
        ["HAMADA"] = "哈马达",
        ["ROTTERDAM"] = "鹿特丹",
        ["OPERATION UNDERGROUND"] = "地下行动",
        ["AL MARJ ENCAMPMENT"] = "阿尔玛吉营地",
        ["LOFOTEN ISLANDS"] = "罗弗敦群岛",
        ["PROVENCE"] = "普罗旺斯",
        ["TWISTED STEEL US"] = "扭曲钢铁（美军）",
        ["PANZERSTORM US"] = "装甲风暴（美军）",
        ["MERCURY"] = "水星行动",
        ["MARITA"] = "玛丽塔",
        ["IWO JIMA"] = "硫磺岛",
        ["SOLOMON ISLANDS"] = "所罗门群岛",
        ["PACIFIC STORM"] = "太平洋风暴",
        ["WAKE ISLAND"] = "威克岛",
        ["AL SUNDAN"] = "阿尔苏丹",
        ["PANZERSTORM"] = "装甲风暴",
        ["ARRAS (CHAPTER 2)"] = "阿拉斯（第二章）",
        ["DEVASTATION (FORTRESS)"] = "毁灭（要塞）",
        ["HAMADA (FORTRESS)"] = "哈马达（要塞）",
        ["NARVIK (GRIND)"] = "纳尔维克（GRIND）",
        ["DEVASTATION (GRIND)"] = "毁灭（GRIND）",
        ["TWISTED STEEL (GRIND)"] = "扭曲钢铁（GRIND）",
        ["ROTTERDAM (GRIND)"] = "鹿特丹（GRIND）",
    };

    private static readonly Dictionary<string, string> ModeChinese = new(StringComparer.OrdinalIgnoreCase)
    {
        ["AIRBORNE"] = "空降",
        ["BREAKTHROUGH"] = "突破",
        ["CONQUEST"] = "征服",
        ["DOMINATION"] = "占领",
        ["FINAL STAND"] = "最后抵抗",
        ["FINAL STAND ALONE"] = "最后抵抗（孤军）",
        ["FINAL STAND (ALONE)"] = "最后抵抗（孤军）",
        ["FRONTLINES"] = "前线",
        ["FRONTLINES (MEDIUM)"] = "前线（中型）",
        ["OUTPOST"] = "前哨",
        ["RUSH"] = "突袭",
        ["RUSH LARGE"] = "突袭（大型）",
        ["SQUAD CONQUEST"] = "小队征服",
        ["SQUAD CONQUEST (TOURNAMENT)"] = "小队征服（竞技）",
        ["TEAM DEATHMATCH"] = "团队死斗",
        ["FIRESTORM (DUO)"] = "火焰风暴（双人）",
        ["FIRESTORM (SOLO)"] = "火焰风暴（单人）",
        ["FIRESTORM (SQUAD)"] = "火焰风暴（小队）",
    };

    public static IReadOnlyList<Bf5MapInfo> Maps
    {
        get
        {
            EnsureLoaded();
            return _maps;
        }
    }

    public static bool IsAvailable
    {
        get
        {
            EnsureLoaded();
            return _maps.Count > 0;
        }
    }

    public static Bf5MapInfo? FindMap(string? level)
    {
        if (string.IsNullOrWhiteSpace(level))
        {
            return null;
        }
        EnsureLoaded();
        return _maps.FirstOrDefault(m => string.Equals(m.Level, level, StringComparison.OrdinalIgnoreCase))
               ?? _maps.FirstOrDefault(m => string.Equals(Path.GetFileName(m.Level), Path.GetFileName(level), StringComparison.OrdinalIgnoreCase));
    }

    public static string MapDisplayName(string? level)
    {
        var map = FindMap(level);
        if (map is not null)
        {
            return map.DisplayName;
        }
        return string.IsNullOrWhiteSpace(level) ? "未选择地图" : Path.GetFileName(level);
    }

    public static string ModeDisplayName(string? modeId, string? fallbackEnglish = null)
    {
        if (!string.IsNullOrWhiteSpace(modeId))
        {
            foreach (var map in Maps)
            {
                var m = map.Modes.FirstOrDefault(x => string.Equals(x.Id, modeId, StringComparison.OrdinalIgnoreCase));
                if (m is not null)
                {
                    return m.ChineseName;
                }
            }
        }
        if (!string.IsNullOrWhiteSpace(fallbackEnglish))
        {
            return ModeChinese.TryGetValue(fallbackEnglish.Trim(), out var zh) ? zh : fallbackEnglish;
        }
        return string.IsNullOrWhiteSpace(modeId) ? "未知模式" : modeId;
    }

    /// <summary>DISPATCH 自带素材目录（products/tonga），找不到返回 null。</summary>
    public static string? ResolveAssetsDir()
    {
        var roots = new List<string>();
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        roots.Add(Path.Combine(local, "Programs", "Dispatch"));
        foreach (var exeDir in DispatchLocator.InstallDirs())
        {
            roots.Add(exeDir);
        }
        foreach (var root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var appDir = Path.Combine(root, "app");
            if (!Directory.Exists(appDir))
            {
                continue;
            }
            try
            {
                foreach (var versionDir in Directory.EnumerateDirectories(appDir).OrderByDescending(Path.GetFileName))
                {
                    var dir = Path.Combine(versionDir, "assets", "products", "tonga");
                    if (File.Exists(Path.Combine(dir, "catalog.json")))
                    {
                        return dir;
                    }
                }
            }
            catch
            {
                // 跳过无权限子目录
            }
        }
        return null;
    }

    private static void EnsureLoaded()
    {
        if (_loaded)
        {
            return;
        }
        lock (Gate)
        {
            if (_loaded)
            {
                return;
            }
            _maps = LoadFromDisk();
            _loaded = true;
        }
    }

    private static List<Bf5MapInfo> LoadFromDisk()
    {
        var result = new List<Bf5MapInfo>();
        try
        {
            var dir = ResolveAssetsDir();
            if (dir is null)
            {
                return result;
            }
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "catalog.json")));
            if (!doc.RootElement.TryGetProperty("maps", out var maps) || maps.ValueKind != JsonValueKind.Array)
            {
                return result;
            }
            foreach (var item in maps.EnumerateArray())
            {
                var level = GetString(item, "level");
                var name = GetString(item, "name");
                var image = GetString(item, "image");
                var imagePath = string.IsNullOrWhiteSpace(image) ? string.Empty : Path.Combine(dir, "maps", image + ".jpg");
                var modes = new List<Bf5MapMode>();
                if (item.TryGetProperty("modes", out var modeArray) && modeArray.ValueKind == JsonValueKind.Array)
                {
                    foreach (var mode in modeArray.EnumerateArray())
                    {
                        var id = GetString(mode, "id");
                        var modeName = GetString(mode, "name");
                        if (string.IsNullOrWhiteSpace(id))
                        {
                            continue;
                        }
                        modes.Add(new Bf5MapMode(id, modeName, TranslateMode(modeName)));
                    }
                }
                result.Add(new Bf5MapInfo
                {
                    Level = level,
                    Name = name,
                    ChineseName = MapChinese.TryGetValue(name.Trim(), out var zh) ? zh : name,
                    ImageName = image,
                    ImagePath = imagePath,
                    Modes = modes,
                });
            }
        }
        catch
        {
            // 素材损坏时返回空列表，界面按不可用处理
        }
        return result;
    }

    private static string TranslateMode(string english)
    {
        var key = english.Trim();
        if (ModeChinese.TryGetValue(key, out var zh))
        {
            return zh;
        }
        // 变体：FINAL STAND ALONE / FINAL STAND (ALONE) 等已在上表；其余退化为原名
        return string.IsNullOrWhiteSpace(key) ? "未知模式" : key;
    }

    private static string GetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;
}
