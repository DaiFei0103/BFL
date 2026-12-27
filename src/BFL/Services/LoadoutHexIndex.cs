using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace BFL.Services;

/// <summary>
/// loadouts.json 物品编号（32 位小端 hex 字符串）-> 本地资产路径 / 兵种名的反向索引。
/// 数据源全部来自 OfflineCompany 下已有对照表（loadout_map_final.json、loadout_sight_values.json），
/// 用于 TONGA 1.0.3+ 精简掉 itemName / valueName / name / kit / characterName 后仍能按编号准确回读。
/// 只读本地对照表，绝不修改游戏文件，也不猜测未收录的编号。
/// </summary>
internal static class LoadoutHexIndex
{
    private static readonly object Gate = new();
    private static bool _loaded;
    private static readonly Dictionary<string, List<string>> HexToPaths = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, List<string>> HexToKitNames = new(StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<string> PathsForHex(string? hex)
    {
        var key = NormalizeHex(hex);
        if (key.Length == 0) return [];
        lock (Gate)
        {
            EnsureLoaded();
            return HexToPaths.TryGetValue(key, out var list) ? list.ToArray() : [];
        }
    }

    public static bool KitKeyMatches(string? entryKeyHex, string? kitKey)
    {
        if (string.IsNullOrWhiteSpace(kitKey)) return false;
        var key = NormalizeHex(entryKeyHex);
        if (key.Length == 0) return false;
        lock (Gate)
        {
            EnsureLoaded();
            if (!HexToKitNames.TryGetValue(key, out var names)) return false;
            return names.Any(n => string.Equals(n, kitKey, StringComparison.OrdinalIgnoreCase));
        }
    }

    public static string? SlotNameFor(int slot) => slot switch
    {
        0 => "sights",
        1 => "receiver",
        2 => "stock",
        3 => "barrel",
        4 => "muzzle",
        6 => "magazine",
        7 => "grip",
        8 => "charm",
        _ => null,
    };

    internal static string NumKeyHex(ulong n)
    {
        var b = new byte[16];
        BitConverter.GetBytes(n).CopyTo(b, 0);
        BitConverter.GetBytes(n + 1).CopyTo(b, 8);
        return Convert.ToHexString(b).ToLowerInvariant();
    }

    private static string NormalizeHex(string? raw)
    {
        var s = (raw ?? "").Replace("-", "").Trim().ToLowerInvariant();
        if (s.StartsWith("0x", StringComparison.Ordinal)) s = s[2..];
        return s.Length == 32 && s.All(Uri.IsHexDigit) ? s : "";
    }

    private static string KeyFromNumberString(string raw)
    {
        var s = (raw ?? "").Trim().ToLowerInvariant();
        if (s.StartsWith("0x", StringComparison.Ordinal)) s = s[2..];
        if (s.Length == 32 && ulong.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _)) return s;
        if (ulong.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var n)) return NumKeyHex(n);
        return "";
    }

    private static void AddPath(string hexKey, string? path)
    {
        if (string.IsNullOrWhiteSpace(hexKey) || string.IsNullOrWhiteSpace(path)) return;
        var p = path.Replace('\\', '/').Trim().ToLowerInvariant();
        if (p.Length == 0) return;
        if (!HexToPaths.TryGetValue(hexKey, out var list))
        {
            list = new List<string>();
            HexToPaths[hexKey] = list;
        }
        if (!list.Contains(p, StringComparer.OrdinalIgnoreCase)) list.Add(p);
    }

    private static void AddKitName(string hexKey, string? name)
    {
        if (string.IsNullOrWhiteSpace(hexKey) || string.IsNullOrWhiteSpace(name)) return;
        if (!HexToKitNames.TryGetValue(hexKey, out var list))
        {
            list = new List<string>();
            HexToKitNames[hexKey] = list;
        }
        if (!list.Contains(name, StringComparer.OrdinalIgnoreCase)) list.Add(name);
    }

    private static void EnsureLoaded()
    {
        if (_loaded) return;
        try
        {
            var dir = OfflineCompanyPaths.RootDir;
            var mapPath = Path.Combine(dir, "loadout_map_final.json");
            using (var doc = JsonDocument.Parse(File.ReadAllText(mapPath, Encoding.UTF8)))
            {
                var root = doc.RootElement;
                var assetPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in assets.EnumerateObject())
                    {
                        if (prop.Value.ValueKind != JsonValueKind.String) continue;
                        var hk = KeyFromNumberString(prop.Name);
                        var val = prop.Value.GetString() ?? "";
                        if (hk.Length == 0 || val.Length == 0) continue;
                        AddPath(hk, val);
                        assetPaths[prop.Name.Trim().ToLowerInvariant()] = val.Replace('\\', '/').ToLowerInvariant();

                        if (val.StartsWith("gameplay/kits/", StringComparison.OrdinalIgnoreCase))
                        {
                            var segs = val.Replace('\\', '/').TrimEnd('/').Split('/');
                            if (segs.Length > 0) AddKitName(hk, segs[^1]);
                        }
                    }
                }

                // 一个编号对应多个候选资产的条目：全部收录为候选，由槽位/目录选项消歧。
                if (root.TryGetProperty("unresolvedAssets", out var unres) && unres.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in unres.EnumerateObject())
                    {
                        if (prop.Value.ValueKind != JsonValueKind.Array) continue;
                        var hk = KeyFromNumberString(prop.Name);
                        if (hk.Length == 0) continue;
                        foreach (var item in prop.Value.EnumerateArray())
                            if (item.ValueKind == JsonValueKind.String) AddPath(hk, item.GetString());
                    }
                }

                if (root.TryGetProperty("kitKeys", out var kitKeys) && kitKeys.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in kitKeys.EnumerateObject())
                    {
                        if (prop.Value.ValueKind != JsonValueKind.String) continue;
                        AddKitName(KeyFromNumberString(prop.Name), prop.Value.GetString());
                    }
                }

                // numbers 表里的 guid（资源实例 GUID 十六进制）若与 assets 的编号同源，也一并挂上路径，覆盖 GUID 型 value。
                if (root.TryGetProperty("numbers", out var numbers) && numbers.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in numbers.EnumerateObject())
                    {
                        if (prop.Value.ValueKind != JsonValueKind.Object) continue;
                        if (!prop.Value.TryGetProperty("guid", out var gEl) || gEl.ValueKind != JsonValueKind.String) continue;
                        var g = (gEl.GetString() ?? "").Trim().ToLowerInvariant();
                        if (g.Length != 32) continue;
                        if (assetPaths.TryGetValue(prop.Name.Trim().ToLowerInvariant(), out var path))
                            AddPath(g, path);
                    }
                }
            }

            var sightPath = Path.Combine(dir, "loadout_sight_values.json");
            if (File.Exists(sightPath))
            {
                using var sdoc = JsonDocument.Parse(File.ReadAllText(sightPath, Encoding.UTF8));
                if (sdoc.RootElement.TryGetProperty("sightValues", out var sv) && sv.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in sv.EnumerateObject())
                    {
                        if (prop.Value.ValueKind != JsonValueKind.String) continue;
                        var v = (prop.Value.GetString() ?? "").Trim().ToLowerInvariant();
                        if (v.Length == 32) AddPath(v, prop.Name);
                    }
                }
            }

            _loaded = true;
        }
        catch
        {
            // 加载失败保持 _loaded = false，后续重试；本次按空表处理，回读退化为不识别而不是误识别。
        }
    }
}
