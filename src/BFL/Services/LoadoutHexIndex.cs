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
/// 数据源来自 OfflineCompany 下对照表（loadout_guid_index.txt、loadout_map_final.json、loadout_sight_values.json；缺失时由内置种子表自动释放），
/// 用于 TONGA 1.0.3+ 精简掉 itemName / valueName / name / kit / characterName 后仍能按编号准确回读。
/// 只读本地对照表，绝不修改游戏文件，也不猜测未收录的编号。
/// </summary>
internal static class LoadoutHexIndex
{
    private static readonly object Gate = new();
    private static bool _loaded;
    private static readonly Dictionary<string, List<string>> HexToPaths = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, List<string>> HexToKitNames = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, string> PathToGuidHex = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, string> KitNameToGuidHex = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, string> CustomizationShortToGuidHex = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>载具 customization_asset 短名（如 veh_puma_customization_asset）对应的 v3 条目键 GUID hex。</summary>
    public static string? CustomizationGuidHexFor(string? shortName)
    {
        if (string.IsNullOrWhiteSpace(shortName)) return null;
        lock (Gate)
        {
            EnsureLoaded();
            return CustomizationShortToGuidHex.TryGetValue(shortName.Trim().ToLowerInvariant(), out var hx) ? hx : null;
        }
    }

    /// <summary>资产路径对应的 v3 十六进制 GUID（__InstanceGuid 原始字节序 hex）；查不到返回 null。</summary>
    public static string? GuidHexForPath(string? path)
    {
        var p = NormalizePath(path);
        if (p.Length == 0) return null;
        lock (Gate)
        {
            EnsureLoaded();
            return PathToGuidHex.TryGetValue(p, out var hx) ? hx : null;
        }
    }

    /// <summary>兵种短名对应的 v3 loadouts 条目键（kit 资产 __InstanceGuid 原始字节序 hex）；查不到返回 null。</summary>
    public static string? KitGuidHexFor(string? kitKey)
    {
        if (string.IsNullOrWhiteSpace(kitKey)) return null;
        lock (Gate)
        {
            EnsureLoaded();
            return KitNameToGuidHex.TryGetValue(kitKey.Trim(), out var hx) ? hx : null;
        }
    }

    private static string NormalizePath(string? raw) => (raw ?? "").Replace('\\', '/').Trim().ToLowerInvariant();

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
        lock (Gate)
        {
            if (_loaded) return;
            try { LoadoutTableResources.EnsureAvailable(); } catch { /* 释放失败时仍尝试读取磁盘已有表 */ }
            var dir = OfflineCompanyPaths.RootDir;

            // 旧版 v2 编号映射（loadouts.json version:2 使用）；独立加载，缺失不影响 v3 GUID 索引。
            try
            {
                var mapPath = Path.Combine(dir, "loadout_map_final.json");
                if (File.Exists(mapPath))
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
            }
            catch
            {
                // v2 编号表不可读不影响 v3 索引
            }

            try
            {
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
            }
            catch
            {
                // 瞄具补充表不可读时忽略
            }

            // TONGA 1.0.3 (version 3) 使用 __InstanceGuid 原始字节序（bytes_le）32hex 作为键和引用值。
            try
            {
                var guidIndexPath = Path.Combine(dir, "loadout_guid_index.txt");
                if (File.Exists(guidIndexPath))
                {
                    foreach (var line in File.ReadLines(guidIndexPath, Encoding.UTF8))
                    {
                        if (line.Length < 38) continue;
                        var c1 = line.IndexOf('\t');
                        if (c1 < 0) continue;
                        var c2 = line.IndexOf('\t', c1 + 1);
                        if (c2 < 0) continue;
                        var tag = line.Substring(0, c1);
                        var k = line.Substring(c1 + 1, c2 - c1 - 1).Trim();
                        var v = line.Substring(c2 + 1).Trim();
                        if (tag == "H")
                        {
                            foreach (var p in v.Split('|'))
                            {
                                AddPath(k, p);
                                var np = NormalizePath(p);
                                if (np.StartsWith("gameplay/kits/", StringComparison.Ordinal))
                                {
                                    var segs = np.TrimEnd('/').Split('/');
                                    var kitName = segs[segs.Length - 1];
                                    AddKitName(k, kitName);
                                    if (!KitNameToGuidHex.ContainsKey(kitName)) KitNameToGuidHex[kitName] = k;
                                }
                            }
                        }
                        else if (tag == "P")
                        {
                            var np = NormalizePath(k);
                            if (np.Length > 0 && v.Length == 32)
                            {
                                PathToGuidHex[np] = v;
                                AddPath(v, np);
                                if (np.EndsWith("_customization_asset", StringComparison.Ordinal))
                                {
                                    var bsegs = np.Split('/');
                                    CustomizationShortToGuidHex[bsegs[bsegs.Length - 1]] = v;
                                }
                            }
                        }
                    }
                }
            }
            catch
            {
                // GUID 索引加载失败保持空表，回读退化为不识别而不是误识别。
            }

            _loaded = true;
        }
    }
}
