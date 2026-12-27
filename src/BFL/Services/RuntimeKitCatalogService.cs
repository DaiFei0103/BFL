using System.IO;
using System.Text.Json;
using BFL.Models;

namespace BFL.Services;

/// <summary>
/// 用游戏服务器插件运行时导出的 company_catalog.json 修正离线档案的兵种目录。
/// 背景：state_cache.json 固定列了 32 份理论兵种，但每张地图/阵营配置实际只加载其中 16 份
/// （例如当前地图 1 队全是 Allied..._US，2 队全是 Axis..._Base）。玩家在旧列表里编辑
/// AlliedMedic_Base / AxisMedic_Base_JPN 等“幽灵兵种”时，进游戏出生根本收不到改动。
/// </summary>
public static class RuntimeKitCatalogService
{
    public static OfflineCompanyState BuildRuntimeState(string dataDir, OfflineCompanyState baseState)
    {
        var runtimeKits = TryLoadRuntimeKits(dataDir, baseState);
        if (runtimeKits is null || runtimeKits.Count == 0) return baseState;

        return new OfflineCompanyState
        {
            Version = baseState.Version,
            Player = baseState.Player,
            Status = baseState.Status,
            ActiveMods = baseState.ActiveMods,
            MapsSeen = baseState.MapsSeen,
            LastMapZh = baseState.LastMapZh,
            Kits = runtimeKits,
            WeaponsCatalog = baseState.WeaponsCatalog,
            Characters = baseState.Characters,
            Vehicles = baseState.Vehicles,
            Presets = baseState.Presets,
            VehiclePresets = baseState.VehiclePresets,
            WeaponSlotZh = baseState.WeaponSlotZh,
        };
    }

    private static List<OfflineKitInfo>? TryLoadRuntimeKits(string dataDir, OfflineCompanyState baseState)
    {
        try
        {
            var path = Path.Combine(dataDir, "company_catalog.json");
            if (!File.Exists(path)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (!doc.RootElement.TryGetProperty("kits", out var kitsEl) || kitsEl.ValueKind != JsonValueKind.Array)
                return null;

            var list = new List<OfflineKitInfo>();
            foreach (var el in kitsEl.EnumerateArray())
            {
                if (!el.TryGetProperty("key", out var keyProp) || keyProp.ValueKind != JsonValueKind.String) continue;
                var key = keyProp.GetString() ?? "";
                if (string.IsNullOrWhiteSpace(key)) continue;
                var kit = BuildKit(key, el, baseState);
                if (kit is not null) list.Add(kit);
            }

            // 若同一队伍里存在同名兵种+同战斗角色重复项（例如同队混装英美两套编制），用后缀区分分组避免互相覆盖。
            var groups = list.GroupBy(k => (k.Meta.Faction, k.Meta.Class, k.Meta.IsRole2)).ToList();
            foreach (var g in groups.Where(g => g.Count() > 1))
            {
                foreach (var dup in g)
                {
                    var suffix = dup.Key.Split('_').LastOrDefault();
                    if (string.IsNullOrWhiteSpace(suffix) || suffix == "Base") continue;
                    dup.Meta.Faction = dup.Meta.Faction + "_" + suffix;
                    dup.Meta.FactionZh = dup.Meta.FactionZh.Replace("）", $"·{suffix}）", StringComparison.Ordinal);
                    dup.Meta.Label = BuildLabel(dup.Meta, dup.Meta.FactionZh);
                }
            }
            return list;
        }
        catch
        {
            return null;
        }
    }

    private static OfflineKitInfo? BuildKit(string key, JsonElement runtimeEl, OfflineCompanyState baseState)
    {
        var template = baseState.Kits.FirstOrDefault(k => k.Key.Equals(key, StringComparison.OrdinalIgnoreCase));

        var meta = new OfflineKitMeta
        {
            Class = template?.Meta.Class ?? InferClass(key),
            ClassZh = template?.Meta.ClassZh ?? InferClassZh(key),
            IsRole2 = template?.Meta.IsRole2 ?? key.Contains("_CombatRole2", StringComparison.OrdinalIgnoreCase),
            RoleZh = template?.Meta.RoleZh ?? (key.Contains("_CombatRole2", StringComparison.OrdinalIgnoreCase) ? "第二战斗角色" : "轻步兵"),
        };
        if (string.IsNullOrWhiteSpace(meta.RoleZh)) meta.RoleZh = meta.IsRole2 ? "第二战斗角色" : "轻步兵";

        var shortGroup = key.StartsWith("Allied", StringComparison.OrdinalIgnoreCase) ? "1 队"
            : key.StartsWith("Axis", StringComparison.OrdinalIgnoreCase) ? "2 队"
            : (template?.Meta.FactionZh ?? "阵营");
        var nationZh = template?.Meta.FactionZh;
        if (string.IsNullOrWhiteSpace(nationZh) && template is not null)
            nationZh = template.Meta.Faction == "US" ? "美军" : template.Meta.Faction == "GER" ? "德军" : template.Meta.Faction;
        meta.Faction = shortGroup == "1 队" ? "Team1" : shortGroup == "2 队" ? "Team2" : (template?.Meta.Faction ?? key);
        meta.FactionZh = shortGroup == "1 队" ? $"1 队（{(string.IsNullOrWhiteSpace(nationZh) ? "盟军" : nationZh)}）"
            : shortGroup == "2 队" ? $"2 队（{(string.IsNullOrWhiteSpace(nationZh) ? "轴心" : nationZh)}）" : shortGroup;
        meta.Label = BuildLabel(meta, shortGroup);

        var weapons = new Dictionary<string, List<OfflineWeaponRef>>(StringComparer.Ordinal);
        if (runtimeEl.TryGetProperty("weapons", out var wObj) && wObj.ValueKind == JsonValueKind.Object)
        {
            foreach (var slotProp in wObj.EnumerateObject())
            {
                if (slotProp.Value.ValueKind != JsonValueKind.Array) continue;
                var slotKey = slotProp.Name;
                var runtimeNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var runtimeOrder = new List<string>();
                foreach (var item in slotProp.Value.EnumerateArray())
                {
                    var name = item.TryGetProperty("name", out var nProp) ? nProp.GetString() ?? "" : "";
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    if (runtimeNames.Add(name)) runtimeOrder.Add(name);
                }
                if (runtimeNames.Count == 0) continue;

                var refs = new List<OfflineWeaponRef>();
                var templateList = template?.Weapons.GetValueOrDefault(slotKey) ?? new List<OfflineWeaponRef>();
                foreach (var rn in runtimeOrder)
                {
                    var hit = templateList.FirstOrDefault(w => w.Name.Equals(rn, StringComparison.OrdinalIgnoreCase));
                    if (hit is not null)
                    {
                        refs.Add(CloneRef(hit));
                        continue;
                    }
                    var cat = baseState.WeaponsCatalog.Values.FirstOrDefault(w => w.Name.Equals(rn, StringComparison.OrdinalIgnoreCase));
                    refs.Add(new OfflineWeaponRef
                    {
                        Name = rn,
                        Label = cat?.Label ?? rn.Split('/')[^1],
                        Short = cat?.Short ?? rn.Split('/')[^1],
                        ImageUrl = cat?.ImageUrl,
                    });
                }
                if (refs.Count > 0) weapons[slotKey] = refs;
            }
        }

        var characters = new List<OfflineCharacterRef>();
        if (runtimeEl.TryGetProperty("characters", out var cEl) && cEl.ValueKind == JsonValueKind.Array)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in cEl.EnumerateArray())
            {
                if (c.TryGetProperty("name", out var np) && np.ValueKind == JsonValueKind.String)
                    names.Add(np.GetString() ?? "");
            }
            if (template is not null && names.Count > 0)
                characters = template.Characters.Where(c => names.Contains(c.Name)).Select(CloneChar).ToList();
        }
        if (characters.Count == 0 && template is not null)
            characters = template.Characters.Select(CloneChar).ToList();

        return new OfflineKitInfo
        {
            Key = key,
            Meta = meta,
            Weapons = weapons,
            Characters = characters,
        };
    }

    private static string BuildLabel(OfflineKitMeta meta, string shortGroup) =>
        $"{shortGroup} · {meta.ClassZh}（{(meta.IsRole2 ? "第二战斗角色" : "轻步兵")}）";

    private static string InferClass(string key) =>
        key.Contains("Assault", StringComparison.OrdinalIgnoreCase) ? "Assault"
        : key.Contains("Medic", StringComparison.OrdinalIgnoreCase) ? "Medic"
        : key.Contains("Recon", StringComparison.OrdinalIgnoreCase) ? "Recon"
        : key.Contains("Support", StringComparison.OrdinalIgnoreCase) ? "Support" : "Assault";

    private static string InferClassZh(string key) => InferClass(key) switch
    {
        "Assault" => "突击兵",
        "Medic" => "医疗兵",
        "Recon" => "侦察兵",
        "Support" => "支援兵",
        _ => "突击兵",
    };

    private static OfflineWeaponRef CloneRef(OfflineWeaponRef r) => new()
    {
        Id = r.Id,
        Name = r.Name,
        Short = r.Short,
        Label = r.Label,
        ImageUrl = r.ImageUrl,
    };

    private static OfflineCharacterRef CloneChar(OfflineCharacterRef c) => new()
    {
        Name = c.Name,
        Label = c.Label,
        Desc = c.Desc,
        IsElite = c.IsElite,
        ImageUrl = c.ImageUrl,
        Id = c.Id,
    };

    /// <summary>读取插件每 2.5 秒刷新的 status.txt，返回游戏当前真实兵种键（例如 AlliedMedic_Base_US）。</summary>
    public static string? ReadLiveKitKey(string dataDir)
    {
        try
        {
            var path = Path.Combine(dataDir, "status.txt");
            if (!File.Exists(path)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.TryGetProperty("kit", out var kp) && kp.ValueKind == JsonValueKind.String)
                return kp.GetString();
        }
        catch { /* 状态文件正在重写时忽略本次读取 */ }
        return null;
    }
}
