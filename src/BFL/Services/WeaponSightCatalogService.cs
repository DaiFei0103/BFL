using System.Collections.Concurrent;
using System.IO;
using System.Text.Json;
using BFL.Models;

namespace BFL.Services;

/// <summary>瞄具选择卡片的一项；所有项都对应 loadouts.json 里的 slotName="sights" (slot=0)。</summary>
public sealed record WeaponSightChoice(
    string Rel,
    string Name,
    string Subtitle,
    string FullLabel,
    string Tooltip,
    string IconSkinKey,
    bool IsPainted,
    bool IsMechanical);

/// <summary>
/// 游戏内同款「瞄具 / 准星」目录：
/// 1) 原厂瞄具（w.Sights，写入 loadouts.json 时用默认瞄具表的 GUID value）；
/// 2) 涂装瞄具（skinOptics 中的光学镜变体，写入 skinOptics 对应解锁资产）；
/// 3) 机械准星涂装（skins[skin].frontsight 与 skinOptics 中的 rear/frontsight 变体——游戏里同样存在 sights 槽，如李恩菲尔德 FrontSight_Figurehead）。
/// 只收录 2.2 写回器确认能解析出 value 的条目，保证点选后保存不会静默跳过。
/// </summary>
public static class WeaponSightCatalogService
{
    private static readonly object Sync = new();
    private static Dictionary<string, List<(string SkinKey, string Rel)>>? _paintedOptics;
    private static Dictionary<string, List<(string SkinKey, string Rel)>>? _frontSightSkins;
    private static readonly ConcurrentDictionary<string, IReadOnlyList<WeaponSightChoice>> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, string> IconSkinKeyCache = new(StringComparer.OrdinalIgnoreCase);

    private static readonly string[] FamilyTokens =
    [
        "infrared", "m3carbine_sight", "unertl", "no32", "longscope", "longrangescope", "longrangesight", "zf39",
        "zfg42", "m84", "zf41", "mediumscope", "mediumsight", "zf4", "_pu_", "scope_3x", "telescope",
        "aperture", "diopter", "aasight", "aa_sight", "extrasight", "nydar", "reflex", "relflex", "reflector",
        "lattey", "lense", "lens", "buckhorn",
    ];

    public static IReadOnlyList<WeaponSightChoice> GetChoices(OfflineWeaponInfo? weapon)
    {
        if (weapon is null) return [];
        return Cache.GetOrAdd(weapon.Name, _ => BuildChoices(weapon));
    }

    public static WeaponSightChoice? FindChoice(OfflineWeaponInfo? weapon, string? rel)
    {
        if (weapon is null || string.IsNullOrWhiteSpace(rel)) return null;
        return GetChoices(weapon).FirstOrDefault(c => string.Equals(c.Rel, rel, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>从 loadouts.json 的 sights.valueName 还原成界面草稿使用的 rel（兼容多级目录如 tripoli/tier1/...）。</summary>
    public static string? MatchFromValueName(OfflineWeaponInfo? weapon, string? valueName)
    {
        if (weapon is null || string.IsNullOrWhiteSpace(valueName)) return null;
        var vn = valueName.Replace('\\', '/').Trim();

        foreach (var c in GetChoices(weapon))
        {
            if (vn.EndsWith("/" + c.Rel, StringComparison.OrdinalIgnoreCase))
                return c.Rel;
        }
        foreach (var s in weapon.Sights)
        {
            if (vn.EndsWith("/" + s.Rel, StringComparison.OrdinalIgnoreCase))
                return s.Rel;
        }

        var segs = vn.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segs.Length >= 2)
        {
            var lastTwo = segs[^2] + "/" + segs[^1];
            var hit = weapon.Sights.FirstOrDefault(s => string.Equals(s.Rel, lastTwo, StringComparison.OrdinalIgnoreCase));
            if (hit is not null) return hit.Rel;
        }
        return null;
    }

    private static List<WeaponSightChoice> BuildChoices(OfflineWeaponInfo w)
    {
        EnsureCatalog();
        var result = new List<WeaponSightChoice>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var folder = WeaponFolder(w);

        foreach (var s in w.Sights)
        {
            if (string.IsNullOrWhiteSpace(s.Rel) || !seen.Add(s.Rel)) continue;
            result.Add(new WeaponSightChoice(
                s.Rel,
                string.IsNullOrWhiteSpace(s.Name) ? s.Label : s.Name,
                string.IsNullOrWhiteSpace(s.Zoom) ? "原厂倍镜" : s.Zoom,
                string.IsNullOrWhiteSpace(s.Label) ? s.Name : s.Label,
                string.IsNullOrWhiteSpace(s.Desc) ? s.Label : $"{s.Label} · {s.Desc}",
                "default",
                IsPainted: false,
                IsMechanical: IsMechanicalRel(s.Rel)));
        }

        var catKey = ResolveCatalogKey(w);
        if (catKey is not null && _paintedOptics is not null && _frontSightSkins is not null)
        {
            // 先涂装光学瞄具，再机械准星涂装；各组内按涂装名排序，和游戏里按套装排布一致。
            var paintedList = new List<WeaponSightChoice>();
            var mechList = new List<WeaponSightChoice>();

            if (_paintedOptics.TryGetValue(catKey, out var optics))
            {
                foreach (var (skinKey, rel) in optics)
                {
                    if (string.IsNullOrWhiteSpace(rel) || IsMechanicalRel(rel) || seen.Contains(rel)) continue;
                    if (!GameLoadoutWriter.CanResolveSightValue(folder, rel)) continue;
                    var skinLabel = ResolveSkinLabel(w, skinKey);
                    var (name, zoom, desc) = DescribeOptic(rel, w.Sights);
                    var subtitle = string.IsNullOrWhiteSpace(zoom) ? $"{skinLabel}涂装" : $"{skinLabel}涂装 · {zoom}";
                    paintedList.Add(new WeaponSightChoice(
                        rel,
                        name,
                        subtitle,
                        $"{name}（{skinLabel}涂装）",
                        $"{name} · {skinLabel}涂装 {zoom}".TrimEnd() + (string.IsNullOrWhiteSpace(desc) ? "" : $"\n{desc}"),
                        ResolveIconSkinKey(skinKey),
                        IsPainted: true,
                        IsMechanical: false));
                    seen.Add(rel);
                }
            }

            var mechCandidates = new List<(string SkinKey, string Rel)>();
            if (_frontSightSkins.TryGetValue(catKey, out var frontSkins))
                mechCandidates.AddRange(frontSkins);
            if (_paintedOptics.TryGetValue(catKey, out var optics2))
                mechCandidates.AddRange(optics2.Where(x => IsMechanicalRel(x.Rel)));

            foreach (var (skinKey, rel) in mechCandidates)
            {
                if (string.IsNullOrWhiteSpace(rel) || seen.Contains(rel)) continue;
                if (!GameLoadoutWriter.CanResolveSightValue(folder, rel)) continue;
                var skinLabel = ResolveSkinLabel(w, skinKey);
                var fn = rel.Replace('\\', '/').Split('/')[^1];
                var isRear = fn.Contains("rearsight", StringComparison.OrdinalIgnoreCase);
                var name = isRear ? "机械照门" : "机械准星";
                mechList.Add(new WeaponSightChoice(
                    rel,
                    name,
                    $"{skinLabel}涂装",
                    $"{name}（{skinLabel}涂装）",
                    $"{skinLabel}涂装的{(isRear ? "机械照门" : "机械准星")}外观（与倍镜一样写入游戏 sights 槽）",
                    ResolveIconSkinKey(skinKey),
                    IsPainted: true,
                    IsMechanical: true));
                seen.Add(rel);
            }

            result.AddRange(paintedList.OrderBy(c => c.Subtitle, StringComparer.CurrentCulture));
            result.AddRange(mechList.OrderBy(c => c.Subtitle, StringComparer.CurrentCulture));
        }

        return result;
    }

    private static string ResolveSkinLabel(OfflineWeaponInfo w, string skinKey)
    {
        var hit = w.Skins.FirstOrDefault(s => string.Equals(s.Key, skinKey, StringComparison.OrdinalIgnoreCase));
        if (hit is not null && !string.IsNullOrWhiteSpace(hit.Label)) return hit.Label;

        var cut = System.Text.RegularExpressions.Regex.Replace(skinKey, @"_tier\d+$", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (!cut.Equals(skinKey, StringComparison.OrdinalIgnoreCase))
        {
            hit = w.Skins.FirstOrDefault(s => string.Equals(s.Key, cut, StringComparison.OrdinalIgnoreCase));
            if (hit is not null && !string.IsNullOrWhiteSpace(hit.Label)) return hit.Label;
        }
        return skinKey;
    }

    private static (string Name, string Zoom, string Desc) DescribeOptic(string rel, List<OfflineSightInfo> baseSights)
    {
        var fn = rel.Replace('\\', '/').Split('/')[^1].ToLowerInvariant();
        foreach (var token in FamilyTokens)
        {
            if (!fn.Contains(token, StringComparison.Ordinal)) continue;
            var baseHit = baseSights.FirstOrDefault(s =>
            {
                var bf = s.Rel.Replace('\\', '/').Split('/')[^1].ToLowerInvariant();
                return bf.Contains(token, StringComparison.Ordinal);
            });
            if (baseHit is not null)
                return (string.IsNullOrWhiteSpace(baseHit.Name) ? baseHit.Label : baseHit.Name, baseHit.Zoom, baseHit.Desc);
        }

        if (fn.Contains("mediumscope") || fn.Contains("mediumsight") || fn.Contains("zf4") || fn.Contains("telescope"))
            return ("中距离瞄准镜", "3 倍镜", "");
        if (fn.Contains("longscope") || fn.Contains("longrange") || fn.Contains("zf39") || fn.Contains("unertl"))
            return ("远距离瞄准镜", "6 倍镜", "");
        if (fn.Contains("zf41")) return ("近距离瞄准镜", "2 倍镜", "");
        if (fn.Contains("nydar")) return ("NYDAR 反射瞄具", "1 倍镜", "");
        if (fn.Contains("reflex") || fn.Contains("relflex") || fn.Contains("reflector")) return ("反射式瞄具", "1 倍镜", "");
        if (fn.Contains("lense") || fn.Contains("lens") || fn.Contains("lattey")) return ("拉提瞄具", "1.25 倍镜", "");
        if (fn.Contains("aa")) return ("防空瞄具", "1.25 倍镜", "");
        if (fn.Contains("aperture") || fn.Contains("diopter")) return ("孔径式瞄具", "2 倍镜", "");
        if (fn.Contains("infrared") || fn.Contains("m3carbine_sight")) return ("红外瞄准镜", "3 倍镜", "");
        return ("光学瞄具", "", "");
    }

    private static bool IsMechanicalRel(string rel)
    {
        var fn = rel.Replace('\\', '/').Split('/')[^1];
        return fn.Contains("rearsight", StringComparison.OrdinalIgnoreCase)
            || fn.Contains("frontsight", StringComparison.OrdinalIgnoreCase)
            || fn.Contains("ironsight", StringComparison.OrdinalIgnoreCase)
            || fn.Contains("buckhorn", StringComparison.OrdinalIgnoreCase);
    }

    private static string WeaponFolder(OfflineWeaponInfo w)
    {
        var name = w.Name.Replace('\\', '/');
        var idx = name.LastIndexOf('/');
        return idx > 0 ? name[..idx] : "";
    }

    private static string? ResolveCatalogKey(OfflineWeaponInfo w)
    {
        if (_paintedOptics is null) return null;
        if (!string.IsNullOrWhiteSpace(w.Wkey) && _paintedOptics.ContainsKey(w.Wkey)) return w.Wkey.ToLowerInvariant();
        var segs = WeaponFolder(w).Split('/', StringSplitOptions.RemoveEmptyEntries);
        var lastTwo = segs.Length >= 2 ? (segs[^2] + "/" + segs[^1]).ToLowerInvariant() : "";
        return _paintedOptics.ContainsKey(lastTwo) ? lastTwo : null;
    }

    private static string ResolveIconSkinKey(string skinKey)
    {
        return IconSkinKeyCache.GetOrAdd(skinKey, key =>
        {
            if (OfflineCompanyStateService.LoadSkinIcon(key, null) is not null) return key;
            var cut = System.Text.RegularExpressions.Regex.Replace(key, @"_tier\d+$", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (!cut.Equals(key, StringComparison.OrdinalIgnoreCase) &&
                OfflineCompanyStateService.LoadSkinIcon(cut, null) is not null)
                return cut;
            return "default";
        });
    }

    private static void EnsureCatalog()
    {
        if (_paintedOptics is not null && _frontSightSkins is not null) return;
        lock (Sync)
        {
            if (_paintedOptics is not null && _frontSightSkins is not null) return;
            var optics = new Dictionary<string, List<(string SkinKey, string Rel)>>(StringComparer.OrdinalIgnoreCase);
            var fronts = new Dictionary<string, List<(string SkinKey, string Rel)>>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var path = Path.Combine(OfflineCompanyPaths.RootDir, "loadout_weapon_catalog.json");
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                if (doc.RootElement.TryGetProperty("catalog", out var catalog) && catalog.ValueKind == JsonValueKind.Object)
                {
                    foreach (var entry in catalog.EnumerateObject())
                    {
                        var key = entry.Name.ToLowerInvariant();
                        var opList = new List<(string SkinKey, string Rel)>();
                        var frList = new List<(string SkinKey, string Rel)>();

                        if (entry.Value.TryGetProperty("skinOptics", out var so) && so.ValueKind == JsonValueKind.Object)
                        {
                            foreach (var sk in so.EnumerateObject())
                            {
                                if (sk.Value.ValueKind != JsonValueKind.Object) continue;
                                foreach (var item in sk.Value.EnumerateObject())
                                    if (item.Value.ValueKind == JsonValueKind.String)
                                    {
                                        var rel = item.Value.GetString() ?? "";
                                        if (!string.IsNullOrWhiteSpace(rel)) opList.Add((sk.Name, rel));
                                    }
                            }
                        }

                        if (entry.Value.TryGetProperty("skins", out var skins) && skins.ValueKind == JsonValueKind.Object)
                        {
                            foreach (var sk in skins.EnumerateObject())
                            {
                                if (sk.Value.ValueKind != JsonValueKind.Object) continue;
                                if (sk.Value.TryGetProperty("frontsight", out var fs) && fs.ValueKind == JsonValueKind.String)
                                {
                                    var rel = fs.GetString() ?? "";
                                    if (!string.IsNullOrWhiteSpace(rel)) frList.Add((sk.Name, rel));
                                }
                            }
                        }

                        optics[key] = opList;
                        fronts[key] = frList;
                    }
                }
            }
            catch
            {
                // 读取失败时仅展示默认瞄具，不抛到界面层
            }
            _paintedOptics = optics;
            _frontSightSkins = fronts;
        }
    }
}
