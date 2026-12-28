using System.Collections.Concurrent;
using System.IO;
using System.Text.Json;
using BFL.Models;

namespace BFL.Services;

/// <summary>瞄具选择卡片的一项；所有项都来自武器本体 WeaponSocket_Optics 槽，对应 loadouts.json 的 sights (slot=0)。</summary>
public sealed record WeaponSightChoice(
    string Rel,
    string Name,
    string Subtitle,
    string FullLabel,
    string Tooltip,
    string IconSkinRel,
    string ReticleSvgPath,
    bool IsPainted,
    bool IsMechanical,
    string ValueName = "",
    string ValueGuid = "");

/// <summary>
/// 游戏内同款「瞄具 / 准星」目录。
/// 数据来自 weapon_sight_catalog.json（只读提取自游戏武器 *_customization 的 BFCustomizationUnlockParts[WeaponSocket_Optics]
/// 的 SelectableUnlocks 有序列表；每项名称/倍率/黑白缩略图由配件变体实际挂载的瞄具网格决定，涂装名与左图标取自官方涂装套装元数据）。
/// 不再按文件名里的 frontsight/rearsight 猜测机瞄，也不再从插件部件表拼接。
/// </summary>
public static class WeaponSightCatalogService
{
    private sealed class CatalogFile
    {
        public List<CatalogWeapon> Weapons { get; set; } = [];
    }

    private sealed class CatalogWeapon
    {
        public string Folder { get; set; } = "";
        public List<CatalogItem> Items { get; set; } = [];
    }

    private sealed class CatalogItem
    {
        public string Rel { get; set; } = "";
        public string AssetPath { get; set; } = "";
        public string ValueName { get; set; } = "";
        public string ValueGuid { get; set; } = "";
        public string SkinKey { get; set; } = "";
        public string SkinName { get; set; } = "";
        public string TypeName { get; set; } = "";
        public string Zoom { get; set; } = "";
        public string IconSkinRel { get; set; } = "";
        public string ReticleSvg { get; set; } = "";
        public bool IsPainted { get; set; }
        public bool IsMechanical { get; set; }
        public bool IsDefault { get; set; }
    }

    private static readonly object Sync = new();
    private static Dictionary<string, CatalogWeapon>? _byFolder;
    private static Dictionary<string, CatalogWeapon>? _byLeafFolder;
    private static readonly ConcurrentDictionary<string, IReadOnlyList<WeaponSightChoice>> Cache = new(StringComparer.OrdinalIgnoreCase);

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

    /// <summary>从 loadouts.json 的 sights.valueName 还原成界面草稿使用的 rel。</summary>
    public static string? MatchFromValueName(OfflineWeaponInfo? weapon, string? valueName)
    {
        if (weapon is null || string.IsNullOrWhiteSpace(valueName)) return null;
        var vn = valueName.Replace('\\', '/').Trim().ToLowerInvariant();

        foreach (var c in GetChoices(weapon))
        {
            if ((!string.IsNullOrEmpty(c.ValueName) && vn == c.ValueName.Replace('\\', '/').ToLowerInvariant())
                || vn.EndsWith("/" + c.Rel.Replace('\\', '/').ToLowerInvariant(), StringComparison.Ordinal))
                return c.Rel;
        }
        foreach (var s in weapon.Sights)
        {
            if (vn.EndsWith("/" + s.Rel.Replace('\\', '/').ToLowerInvariant(), StringComparison.Ordinal))
                return s.Rel;
        }
        return null;
    }

    /// <summary>写回兜底：编号对与 200 条默认表都查不到时，用游戏 UnlockAsset 自身的 __InstanceGuid（bytes_le hex）作为 sights.value。</summary>
    public static bool TryResolveSightWrite(OfflineWeaponInfo? weapon, string? rel, out string value, out string valueName)
    {
        value = "";
        valueName = "";
        var hit = FindChoice(weapon, rel);
        if (hit is null || string.IsNullOrEmpty(hit.ValueGuid)) return false;
        value = hit.ValueGuid;
        valueName = string.IsNullOrWhiteSpace(hit.ValueName) ? hit.Rel : hit.ValueName;
        return true;
    }

    private static List<WeaponSightChoice> BuildChoices(OfflineWeaponInfo w)
    {
        EnsureCatalog();
        var result = new List<WeaponSightChoice>();
        if (_byFolder is null || _byLeafFolder is null) return result;

        var folder = WeaponFolder(w).ToLowerInvariant();
        CatalogWeapon? cw = null;
        if (!_byFolder.TryGetValue(folder, out cw))
        {
            var segs = folder.Split('/', StringSplitOptions.RemoveEmptyEntries);
            var leaf = segs.Length > 0 ? segs[^1] : "";
            if (leaf.Length > 0) _byLeafFolder.TryGetValue(leaf, out cw);
        }
        if (cw is null) return result;

        foreach (var it in cw.Items)
        {
            if (string.IsNullOrWhiteSpace(it.Rel)) continue;
            var title = it.SkinName;
            if (string.IsNullOrWhiteSpace(title) && it.IsPainted) title = ResolveSkinLabel(w, it.SkinKey);
            if (string.IsNullOrWhiteSpace(title)) title = it.TypeName;

            var zoomPart = string.IsNullOrWhiteSpace(it.Zoom) ? "" : " · " + it.Zoom;
            var subtitle = it.IsPainted ? it.TypeName + zoomPart : "原厂" + zoomPart;
            var fullLabel = it.IsPainted ? $"{title}（{it.TypeName}）" : $"{title}（原厂）";
            var reticlePath = OfflineCompanyStateService.ResolveAssetPath(it.ReticleSvg) ?? "";
            var tooltip = $"{title}\n{it.TypeName}{(string.IsNullOrWhiteSpace(it.Zoom) ? "" : " · " + it.Zoom)}\n资产：{it.AssetPath}";

            result.Add(new WeaponSightChoice(
                it.Rel,
                title,
                subtitle,
                fullLabel,
                tooltip,
                it.IconSkinRel,
                reticlePath,
                it.IsPainted,
                it.IsMechanical,
                it.ValueName,
                it.ValueGuid));
        }
        return result;
    }

    private static string ResolveSkinLabel(OfflineWeaponInfo w, string skinKey)
    {
        var hit = w.Skins.FirstOrDefault(s => string.Equals(s.Key, skinKey, StringComparison.OrdinalIgnoreCase));
        return hit is not null && !string.IsNullOrWhiteSpace(hit.Label) ? hit.Label : skinKey;
    }

    private static string WeaponFolder(OfflineWeaponInfo w)
    {
        var name = w.Name.Replace('\\', '/');
        var idx = name.LastIndexOf('/');
        return idx > 0 ? name[..idx] : name;
    }

    private static void EnsureCatalog()
    {
        if (_byFolder is not null && _byLeafFolder is not null) return;
        lock (Sync)
        {
            if (_byFolder is not null && _byLeafFolder is not null) return;
            var byFolder = new Dictionary<string, CatalogWeapon>(StringComparer.OrdinalIgnoreCase);
            var byLeaf = new Dictionary<string, CatalogWeapon>(StringComparer.OrdinalIgnoreCase);
            try
            {
                LoadoutTableResources.EnsureAvailable();
                var path = Path.Combine(OfflineCompanyPaths.RootDir, "weapon_sight_catalog.json");
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                if (doc.RootElement.TryGetProperty("weapons", out var arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var wEl in arr.EnumerateArray())
                    {
                        var folder = wEl.TryGetProperty("folder", out var fEl) ? (fEl.GetString() ?? "").ToLowerInvariant() : "";
                        if (folder.Length == 0) continue;
                        var cw = new CatalogWeapon { Folder = folder };
                        if (wEl.TryGetProperty("items", out var iArr) && iArr.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var itEl in iArr.EnumerateArray())
                            {
                                cw.Items.Add(new CatalogItem
                                {
                                    Rel = GetStr(itEl, "rel"),
                                    AssetPath = GetStr(itEl, "assetPath"),
                                    ValueName = GetStr(itEl, "valueName"),
                                    ValueGuid = GetStr(itEl, "valueGuid"),
                                    SkinKey = GetStr(itEl, "skinKey"),
                                    SkinName = GetStr(itEl, "skinName"),
                                    TypeName = GetStr(itEl, "typeName"),
                                    Zoom = GetStr(itEl, "zoom"),
                                    IconSkinRel = GetStr(itEl, "iconSkinRel"),
                                    ReticleSvg = GetStr(itEl, "reticleSvg"),
                                    IsPainted = GetBool(itEl, "isPainted"),
                                    IsMechanical = GetBool(itEl, "isMechanical"),
                                    IsDefault = GetBool(itEl, "isDefault"),
                                });
                            }
                        }
                        byFolder[folder] = cw;
                        var parts = folder.Split('/', StringSplitOptions.RemoveEmptyEntries);
                        var leaf = parts.Length > 0 ? parts[^1] : "";
                        if (leaf.Length > 0 && !byLeaf.ContainsKey(leaf)) byLeaf[leaf] = cw;
                    }
                }
            }
            catch
            {
                // 目录文件不可读时返回空列表，不抛到界面层
            }
            _byFolder = byFolder;
            _byLeafFolder = byLeaf;
        }
    }

    private static string GetStr(JsonElement el, string name) =>
        el.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? (p.GetString() ?? "") : "";

    private static bool GetBool(JsonElement el, string name) =>
        el.TryGetProperty(name, out var p) && (p.ValueKind == JsonValueKind.True || (p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var n) && n != 0));
}
