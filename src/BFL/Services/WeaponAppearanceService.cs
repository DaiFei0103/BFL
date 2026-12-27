using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using BFL.Models;

namespace BFL.Services;

public sealed class WeaponAppearanceEntry
{
    [JsonPropertyName("skin")] public string? Skin { get; set; }
    [JsonPropertyName("sight")] public string? Sight { get; set; }
    [JsonPropertyName("partSkins")] public Dictionary<string, string> PartSkins { get; set; } = new();

    public WeaponAppearanceEntry Clone() => new()
    {
        Skin = Skin,
        Sight = Sight,
        PartSkins = new Dictionary<string, string>(PartSkins, StringComparer.OrdinalIgnoreCase),
    };
}

/// <summary>
/// BFL 本地“枪械通用外观表”：以武器资产路径为唯一键，跨国家、跨兵种共享整枪皮肤、分部位涂装与瞄具。
/// 只存在 BFL 自身目录（%LOCALAPPDATA%\BFL\weapon_appearance.json），不写游戏文件、不依赖插件格式。
/// 规则：玩家在某兵种保存过一把枪的外观后，其它兵种只要选上同一把枪就立即显示这套外观。
/// </summary>
public static class WeaponAppearanceService
{
    private static readonly object Sync = new();
    private static Dictionary<string, WeaponAppearanceEntry>? _cache;
    private static string? _cachePath;

    private static string StorePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "BFL", "weapon_appearance.json");

    private static string NormKey(string weaponName) =>
        weaponName.Replace('\\', '/').Trim().ToLowerInvariant();

    private static Dictionary<string, WeaponAppearanceEntry> LoadLocked(string? storePath)
    {
        var path = storePath ?? StorePath;
        if (_cache is not null && string.Equals(_cachePath, path, StringComparison.OrdinalIgnoreCase)) return _cache;
        _cachePath = path;
        var map = new Dictionary<string, WeaponAppearanceEntry>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (File.Exists(path))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8));
                if (doc.RootElement.TryGetProperty("weapons", out var w) && w.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in w.EnumerateObject())
                    {
                        if (prop.Value.ValueKind != JsonValueKind.Object) continue;
                        try
                        {
                            var entry = prop.Value.Deserialize<WeaponAppearanceEntry>() ?? new WeaponAppearanceEntry();
                            entry.PartSkins ??= new Dictionary<string, string>();
                            map[NormKey(prop.Name)] = entry.Clone();
                        }
                        catch { /* 单条损坏跳过 */ }
                    }
                }
            }
        }
        catch
        {
            // 读取失败退回空表，不影响界面正常使用
        }
        _cache = map;
        return map;
    }

    private static void PersistLocked(Dictionary<string, WeaponAppearanceEntry> map, string? storePath)
    {
        var path = storePath ?? StorePath;
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var ordered = map.OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .ToDictionary(kv => kv.Key, kv => kv.Value.Clone(), StringComparer.Ordinal);
        var json = JsonSerializer.Serialize(new Dictionary<string, Dictionary<string, WeaponAppearanceEntry>>
        {
            ["weapons"] = ordered,
        }, new JsonSerializerOptions { WriteIndented = true });
        var tmp = path + ".bfl.tmp";
        File.WriteAllText(tmp, json, new UTF8Encoding(false));
        File.Move(tmp, path, true);
    }

    private static void ApplyEntry(WeaponAppearanceEntry entry, OfflineKitPreset draft)
    {
        draft.Skin = entry.Skin;
        draft.Sight = entry.Sight;
        draft.PartSkins.Clear();
        foreach (var kv in entry.PartSkins) draft.PartSkins[kv.Key] = kv.Value;
    }

    /// <summary>切枪时调用：若这把枪已有通用外观记录则套用并返回 true；否则返回 false（由调用方清空外观）。</summary>
    public static bool TryApplyExisting(string? weaponName, OfflineKitPreset draft, string? storePath = null)
    {
        if (string.IsNullOrWhiteSpace(weaponName) || draft is null) return false;
        lock (Sync)
        {
            var map = LoadLocked(storePath);
            if (!map.TryGetValue(NormKey(weaponName), out var entry)) return false;
            ApplyEntry(entry, draft);
            return true;
        }
    }

    /// <summary>
    /// 加载兵种草稿时调用：这把枪有通用外观则用它覆盖草稿里的外观；
    /// 若是第一次见到这把枪，则用该兵种当前已有的皮肤/瞄具作为初始值在内存里记住（只记内存，不落盘）。
    /// </summary>
    public static void ApplyWithSeed(string? weaponName, OfflineKitPreset draft, string? storePath = null)
    {
        if (string.IsNullOrWhiteSpace(weaponName) || draft is null) return;
        lock (Sync)
        {
            var map = LoadLocked(storePath);
            var key = NormKey(weaponName);
            if (!map.TryGetValue(key, out var entry))
            {
                entry = new WeaponAppearanceEntry
                {
                    Skin = draft.Skin,
                    Sight = draft.Sight,
                    PartSkins = new Dictionary<string, string>(draft.PartSkins, StringComparer.OrdinalIgnoreCase),
                };
                map[key] = entry;
            }
            ApplyEntry(entry, draft);
        }
    }

    /// <summary>编辑外观时实时调用：只更新内存里的通用外观表，不写文件；点保存时才统一落盘。</summary>
    public static void UpdateFromDraft(string? weaponName, OfflineKitPreset draft, string? storePath = null)
    {
        if (string.IsNullOrWhiteSpace(weaponName) || draft is null) return;
        lock (Sync)
        {
            var map = LoadLocked(storePath);
            map[NormKey(weaponName)] = new WeaponAppearanceEntry
            {
                Skin = string.IsNullOrWhiteSpace(draft.Skin) ? null : draft.Skin,
                Sight = string.IsNullOrWhiteSpace(draft.Sight) ? null : draft.Sight,
                PartSkins = draft.PartSkins
                    .Where(kv => !string.IsNullOrWhiteSpace(kv.Value))
                    .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase),
            };
        }
    }

    /// <summary>点保存时调用：把当前草稿中的皮肤/瞄具记为这把枪的通用外观，并把内存外观表写入本地文件。</summary>
    public static void SaveFromDraft(string? weaponName, OfflineKitPreset draft, string? storePath = null)
    {
        if (string.IsNullOrWhiteSpace(weaponName) || draft is null) return;
        lock (Sync)
        {
            var map = LoadLocked(storePath);
            map[NormKey(weaponName)] = new WeaponAppearanceEntry
            {
                Skin = string.IsNullOrWhiteSpace(draft.Skin) ? null : draft.Skin,
                Sight = string.IsNullOrWhiteSpace(draft.Sight) ? null : draft.Sight,
                PartSkins = draft.PartSkins
                    .Where(kv => !string.IsNullOrWhiteSpace(kv.Value))
                    .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase),
            };
            PersistLocked(map, storePath);
        }
    }
}
