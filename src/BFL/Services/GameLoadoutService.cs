using System.IO;
using System.Text;
using System.Text.Json;
using BFL.Models;

namespace BFL.Services;

/// <summary>游戏内保存的步兵配装覆盖信息（来自 DISPATCH\TONGA\loadouts.json）。</summary>
public sealed class GameKitOverlayInfo
{
    public bool HasRecord { get; set; }
    public OfflineKitPreset Overlay { get; set; } = new();
    public int TalentCount { get; set; }
    public Dictionary<string, List<string>> SpecTokensByWeapon { get; } = new(StringComparer.OrdinalIgnoreCase);
    public int MappedSlotCount { get; set; }
    public List<string> Notes { get; set; } = [];
}

/// <summary>游戏内保存的载具配装覆盖信息（涂装 / 外观件 token 与专长条目）。</summary>
public sealed class GameVehicleOverlayInfo
{
    public bool HasRecord { get; set; }
    public List<string> Tokens { get; set; } = [];
    public int TalentCount { get; set; }
    public bool HasTalentsArray { get; set; }
    public string EntryKey { get; set; } = "";
    public List<(int Slot, string TalentHex)> TalentEntries { get; } = [];
    public List<string> Notes { get; set; } = [];
}

/// <summary>
/// 只读解析 DISPATCH（Tonga LocalLoadouts）保存的游戏内配装文件 loadouts.json，
/// 把游戏里真实保存的兵种配装 / 载具外观转换成 BFL 目录可识别的字段。
/// 不修改游戏文件；专长 GUID 会与本地专长树的 UnlockGuid（步兵）或官方解锁资产表（载具）对应回节点。
/// </summary>
public static class GameLoadoutService
{
    private static readonly object Sync = new();

    // 观测到的已知映射（loadouts.json 的 key 是游戏网络侧物品 GUID，本地资料里没有完整对照表）。
    private static readonly Dictionary<string, string> KnownKitGuids = new(StringComparer.OrdinalIgnoreCase)
    {
        ["58130000000000005913000000000000"] = "AlliedMedic_Base",
        ["d310000000000000d410000000000000"] = "AxisMedic_Base",
    };

    private static readonly Dictionary<string, string> KnownVehicleGuids = new(StringComparer.OrdinalIgnoreCase)
    {
        ["87220000000000008822000000000000"] = "puma",
    };

    internal static string LoadoutsPath
    {
        get
        {
            var data = DispatchLocator.ResolveDataDir();
            if (!string.IsNullOrWhiteSpace(data))
            {
                var p = Path.Combine(data, "TONGA", "loadouts.json");
                if (File.Exists(p)) return p;
            }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Dispatch", "TONGA", "loadouts.json");
        }
    }

    /// <summary>loadouts.json 的最后修改时间（UTC ticks），用于切回档案分区时判断是否需要刷新。</summary>
    public static long GetLoadoutsLastWriteTicks()
    {
        try
        {
            var p = LoadoutsPath;
            return File.Exists(p) ? File.GetLastWriteTimeUtc(p).Ticks : 0;
        }
        catch
        {
            return 0;
        }
    }

    private static string MapPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BFL", "game_loadout_map.json");

    private static Dictionary<string, Dictionary<string, string>>? _learned;
    private static Dictionary<string, Dictionary<string, string>> Learned
    {
        get
        {
            if (_learned is not null) return _learned;
            var map = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase)
            {
                ["kits"] = new(StringComparer.OrdinalIgnoreCase),
                ["vehicles"] = new(StringComparer.OrdinalIgnoreCase),
            };
            try
            {
                if (File.Exists(MapPath))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(MapPath, Encoding.UTF8));
                    foreach (var bucket in new[] { "kits", "vehicles" })
                    {
                        if (!doc.RootElement.TryGetProperty(bucket, out var obj) || obj.ValueKind != JsonValueKind.Object) continue;
                        foreach (var prop in obj.EnumerateObject())
                        {
                            if (prop.Value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(prop.Value.GetString()))
                                map[bucket][NormalizeGuid(prop.Name)] = prop.Value.GetString()!;
                        }
                    }
                }
            }
            catch
            {
                // 映射文件损坏时退回内置映射
            }
            _learned = map;
            return map;
        }
    }

    /// <summary>BFL 写入载具外观后登记存档键 -> 载具 id，保证随后回读一致。</summary>
    internal static void RememberVehicle(string keyHex, string vehicleId) => Learn("vehicles", keyHex, vehicleId);

    private static void Learn(string bucket, string guid, string value)
    {
        var g = NormalizeGuid(guid);
        if (string.IsNullOrWhiteSpace(g) || string.IsNullOrWhiteSpace(value)) return;
        lock (Sync)
        {
            var map = Learned;
            if (map[bucket].TryGetValue(g, out var old) && string.Equals(old, value, StringComparison.OrdinalIgnoreCase)) return;
            map[bucket][g] = value;
            try
            {
                var dir = Path.GetDirectoryName(MapPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                var payload = new Dictionary<string, Dictionary<string, string>>
                {
                    ["kits"] = map["kits"],
                    ["vehicles"] = map["vehicles"],
                };
                File.WriteAllText(MapPath, JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
            }
            catch
            {
                // 学习缓存写失败不影响读取
            }
        }
    }

    private static string NormalizeGuid(string? guid) =>
        (guid ?? "").Replace("-", "").Trim().ToLowerInvariant();

    private static JsonDocument? Load(string? loadoutsPathOverride = null)
    {
        try
        {
            var path = string.IsNullOrWhiteSpace(loadoutsPathOverride) ? LoadoutsPath : loadoutsPathOverride;
            if (!File.Exists(path)) return null;
            var text = File.ReadAllText(path, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(text)) return null;
            return JsonDocument.Parse(text);
        }
        catch
        {
            return null;
        }
    }

    private static string? GetStr(JsonElement obj, string name)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(name, out var v)) return null;
        return v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    }

    private static int GetInt(JsonElement obj, string name)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(name, out var v)) return -1;
        return v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : -1;
    }

    private static bool NameEq(string? a, string? b) =>
        string.Equals((a ?? "").Replace('\\', '/'), (b ?? "").Replace('\\', '/'), StringComparison.OrdinalIgnoreCase);

    private static JsonElement? FindProp(JsonElement obj, string guid)
    {
        if (obj.ValueKind != JsonValueKind.Object) return null;
        var want = NormalizeGuid(guid);
        foreach (var p in obj.EnumerateObject())
            if (NormalizeGuid(p.Name) == want) return p.Value;
        return null;
    }

    private static OfflineWeaponInfo? LookupWeapon(OfflineCompanyState state, string? weaponName)
    {
        if (string.IsNullOrWhiteSpace(weaponName)) return null;
        if (state.WeaponsCatalog.TryGetValue(weaponName, out var w)) return w;
        foreach (var kv in state.WeaponsCatalog)
            if (NameEq(kv.Key, weaponName)) return kv.Value;
        return null;
    }

    private static string? ResolveKitKey(string guid, JsonElement rec)
    {
        var kitPath = GetStr(rec, "kit");
        if (!string.IsNullOrWhiteSpace(kitPath))
        {
            var segs = kitPath.Replace('\\', '/').TrimEnd('/').Split('/');
            var last = segs.Length > 0 ? segs[^1] : "";
            if (!string.IsNullOrWhiteSpace(last))
            {
                Learn("kits", guid, last);
                return last;
            }
        }
        var g = NormalizeGuid(guid);
        if (KnownKitGuids.TryGetValue(g, out var known)) return known;
        if (Learned["kits"].TryGetValue(g, out var learned)) return learned;
        return null;
    }

    /// <summary>在调用方指定的兵种范围内按条目 key hex 反查兵种短名（兼容 1.0.3 无 kit 字段）。</summary>
    private static bool EntryMatchesKit(string keyHex, string kitKey)
    {
        var g = NormalizeGuid(keyHex);
        if (KnownKitGuids.TryGetValue(g, out var known) && known.Equals(kitKey, StringComparison.OrdinalIgnoreCase))
            return true;
        return LoadoutHexIndex.KitKeyMatches(keyHex, kitKey);
    }

    /// <summary>读取某兵种在游戏内保存的配装覆盖层；无记录返回 null。</summary>
    public static GameKitOverlayInfo? GetKitOverlay(string kitKey, OfflineKitInfo kit, OfflineCompanyState state, string? loadoutsPathOverride = null)
    {
        if (string.IsNullOrWhiteSpace(kitKey) || state is null) return null;
        using var doc = Load(loadoutsPathOverride);
        if (doc is null) return null;
        if (!doc.RootElement.TryGetProperty("loadouts", out var loadouts) || loadouts.ValueKind != JsonValueKind.Object) return null;

        JsonElement rec = default;
        var found = false;
        foreach (var prop in loadouts.EnumerateObject())
        {
            var key = ResolveKitKey(prop.Name, prop.Value);
            if (string.Equals(key, kitKey, StringComparison.OrdinalIgnoreCase) || EntryMatchesKit(prop.Name, kitKey))
            {
                rec = prop.Value;
                found = true;
                break;
            }
        }
        if (!found) return null;

        var info = new GameKitOverlayInfo { HasRecord = true };
        var overlay = info.Overlay;

        // 槽位：优先按 itemName；1.0.3 精简掉 itemName 后按 item 编号反查资产路径，在兵种可用武器中定位 BFL 槽位。
        string? primaryGuid = null;
        if (rec.TryGetProperty("slots", out var slots) && slots.ValueKind == JsonValueKind.Array)
        {
            foreach (var s in slots.EnumerateArray())
            {
                var itemName = GetStr(s, "itemName");
                var itemGuid = GetStr(s, "item");
                var slotNum = GetInt(s, "slot");
                var candidates = new List<string>();
                if (!string.IsNullOrWhiteSpace(itemName)) candidates.Add(itemName);
                foreach (var p in LoadoutHexIndex.PathsForHex(itemGuid))
                    if (p.StartsWith("gameplay/weapons/", StringComparison.OrdinalIgnoreCase) && !candidates.Contains(p, StringComparer.OrdinalIgnoreCase))
                        candidates.Add(p);
                if (candidates.Count == 0) continue;

                string? targetSlot = null;
                string? matchedName = null;
                foreach (var cand in candidates)
                {
                    if (slotNum >= 0 && kit.Weapons.TryGetValue(slotNum.ToString(), out var sameSlot))
                    {
                        var hit = sameSlot.FirstOrDefault(w => NameEq(w.Name, cand));
                        if (hit is not null) { targetSlot = slotNum.ToString(); matchedName = hit.Name; break; }
                    }
                    foreach (var kv in kit.Weapons)
                    {
                        var hit = kv.Value.FirstOrDefault(w => NameEq(w.Name, cand));
                        if (hit is not null) { targetSlot = kv.Key; matchedName = hit.Name; break; }
                    }
                    if (targetSlot is not null) break;
                }
                if (targetSlot is null)
                {
                    info.Notes.Add($"槽位 {slotNum} 的武器 {candidates[0]} 不在该兵种可用列表，已忽略");
                    continue;
                }
                overlay.Weapons[targetSlot] = matchedName!;
                info.MappedSlotCount++;
                if (targetSlot == "0") primaryGuid = itemGuid;
            }
        }

        // 主武器细节：瞄具、整枪涂装 / 分部位、专长数量。
        if (!string.IsNullOrWhiteSpace(primaryGuid)
            && doc.RootElement.TryGetProperty("weapons", out var weapons)
            && weapons.ValueKind == JsonValueKind.Object)
        {
            var wrec = FindProp(weapons, primaryGuid);
            if (!wrec.HasValue)
            {
                // v3 下 weapons 键若与 item 引用不同步，按武器资产路径再匹配一次。
                var wpaths = LoadoutHexIndex.PathsForHex(primaryGuid);
                foreach (var wp in weapons.EnumerateObject())
                {
                    if (wp.Value.ValueKind != JsonValueKind.Object) continue;
                    if (wp.Name.StartsWith("gameplay/", StringComparison.OrdinalIgnoreCase)) continue;
                    var ppaths = LoadoutHexIndex.PathsForHex(wp.Name);
                    if (ppaths.Any(pp => wpaths.Contains(pp, StringComparer.OrdinalIgnoreCase))
                        || wpaths.Any(wnameP => string.Equals(GetStr(wp.Value, "name"), wnameP, StringComparison.OrdinalIgnoreCase)))
                    {
                        wrec = wp.Value;
                        break;
                    }
                }
            }
            if (wrec.HasValue)
            {
                var wname = overlay.Weapons.GetValueOrDefault("0") ?? GetStr(wrec.Value, "name")
                    ?? LoadoutHexIndex.PathsForHex(primaryGuid).FirstOrDefault(p => p.StartsWith("gameplay/weapons/", StringComparison.OrdinalIgnoreCase));
                var winfo = LookupWeapon(state, wname);
                if (winfo is not null)
                {
                    if (wrec.Value.TryGetProperty("talents", out var tl) && tl.ValueKind == JsonValueKind.Array)
                    {
                        info.TalentCount = tl.GetArrayLength();
                        var hexes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        foreach (var t in tl.EnumerateArray())
                            if (GetStr(t, "talent") is { Length: 32 } th) hexes.Add(th);
                        var toks = winfo.SpecTree
                            .Where(n => TalentGuidService.GuidToLeHex(n.UnlockGuid) is { } h && hexes.Contains(h))
                            .OrderBy(n => n.Tier).ThenBy(n => n.Col)
                            .Select(n => n.Token).ToList();
                        info.SpecTokensByWeapon[winfo.Name] = toks;
                    }
                    ApplyWeaponSkin(winfo, wrec.Value, overlay, info);
                }
                else
                {
                    info.Notes.Add("未在目录中找到主武器 " + wname);
                }
            }
        }

        // 角色：优先 characterName（EBX 路径）；1.0.3 无该字段时用 character 编号反查路径。
        var charName = GetStr(rec, "characterName")
            ?? LoadoutHexIndex.PathsForHex(GetStr(rec, "character")).FirstOrDefault(p => p.StartsWith("characters/", StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(charName))
        {
            var ch = kit.Characters.FirstOrDefault(c => NameEq(c.Name, charName));
            if (ch is not null) overlay.Char = ch.Id;
            else info.Notes.Add("角色 " + charName + " 不在该兵种可用角色列表，已忽略");
        }

        return info;
    }

    private static void ApplyWeaponSkin(OfflineWeaponInfo w, JsonElement wrec, OfflineKitPreset overlay, GameKitOverlayInfo info)
    {
        if (!wrec.TryGetProperty("skin", out var skin) || skin.ValueKind != JsonValueKind.Array) return;
        var skinKeys = new List<string>();
        var partRel = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? sightRel = null;

        foreach (var part in skin.EnumerateArray())
        {
            var slotName = (GetStr(part, "slotName") ?? LoadoutHexIndex.SlotNameFor(GetInt(part, "slot")) ?? "").Trim().ToLowerInvariant();
            if (slotName.Length == 0) continue;
            if (slotName == "charm") continue;

            // valueName 缺失（1.0.3）时，用 value 编号反查资产路径候选，结合槽位目录自动消歧。
            var paths = new List<string>();
            var vn0 = GetStr(part, "valueName");
            if (!string.IsNullOrWhiteSpace(vn0)) paths.Add(vn0.Replace('\\', '/'));
            foreach (var p in LoadoutHexIndex.PathsForHex(GetStr(part, "value")))
                if (!paths.Contains(p, StringComparer.OrdinalIgnoreCase)) paths.Add(p);
            if (paths.Count == 0) continue;

            if (slotName == "sights")
            {
                string? matched = null;
                foreach (var vp in paths)
                {
                    matched = WeaponSightCatalogService.MatchFromValueName(w, vp);
                    if (matched is not null) break;
                }
                if (matched is not null) sightRel = matched;
                else info.Notes.Add("瞄具部件 value=" + GetStr(part, "value") + " 未在本目录中");
                continue;
            }

            var bflSlot = slotName == "grip" ? "foregrip" : slotName;
            var slotInfo = w.PartSlots.FirstOrDefault(p => string.Equals(p.Slot, bflSlot, StringComparison.OrdinalIgnoreCase));
            if (slotInfo is null) continue;
            var foundOpt = false;
            foreach (var valueName in paths)
            {
                var segs = valueName.Split('/', StringSplitOptions.RemoveEmptyEntries);
                if (segs.Length < 2) continue;
                var file = segs[^1].ToLowerInvariant();
                var skinKey = segs[^2].ToLowerInvariant();
                var candidate = skinKey + "/" + file;
                var opt = slotInfo.Options.FirstOrDefault(o => string.Equals(o.Rel, candidate, StringComparison.OrdinalIgnoreCase));
                if (opt is null) continue;
                partRel[bflSlot] = opt.Rel;
                skinKeys.Add(skinKey);
                foundOpt = true;
                break;
            }
            if (!foundOpt)
                info.Notes.Add($"部位 {slotName} 的涂装 value={GetStr(part, "value")} 未在本目录中");
        }

        if (sightRel is not null) overlay.Sight = sightRel;
        if (partRel.Count == 0) return;

        if (skinKeys.Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1)
        {
            var key = skinKeys[0];
            var s = w.Skins.FirstOrDefault(x => string.Equals(x.Key, key, StringComparison.OrdinalIgnoreCase));
            if (s is not null)
            {
                overlay.Skin = s.Key;
                return;
            }
        }
        foreach (var kv in partRel) overlay.PartSkins[kv.Key] = kv.Value;
    }

    private static string VehicleFolderToken(JsonElement rec)
    {
        foreach (var arrName in new[] { "appearance", "slots" })
        {
            if (!rec.TryGetProperty(arrName, out var arr) || arr.ValueKind != JsonValueKind.Array) continue;
            foreach (var e in arr.EnumerateArray())
            {
                var val = (GetStr(e, "valueName") ?? "").Replace('\\', '/');
                var pathList = new List<string>();
                if (val.Length > 0) pathList.Add(val);
                else foreach (var rp in LoadoutHexIndex.PathsForHex(GetStr(e, "value"))) pathList.Add(rp);
                foreach (var p in pathList)
                {
                    var segs = p.Split('/', StringSplitOptions.RemoveEmptyEntries);
                    for (var i = 0; i < segs.Length - 1; i++)
                        if (string.Equals(segs[i], "Vehicles", StringComparison.OrdinalIgnoreCase))
                            return segs[i + 1].ToLowerInvariant();
                }
            }
        }
        return "";
    }

    private static string? ResolveVehicleId(string guid, JsonElement rec, OfflineVehicleInfo v)
    {
        var g = NormalizeGuid(guid);
        if (KnownVehicleGuids.TryGetValue(g, out var known)) return known;

        // 已核实的 customization_asset 编号键（来自 vehicle_appearance_catalog.json），无需存档含外观即可识别。
        var catalogKeys = GameLoadoutWriter.GetKnownVehicleKeyToIdMap();
        if (catalogKeys.TryGetValue(g, out var catalogVid))
        {
            if (!string.Equals(catalogVid, v.Id, StringComparison.OrdinalIgnoreCase)) return null;
            return catalogVid;
        }

        if (Learned["vehicles"].TryGetValue(g, out var learned)) return learned;

        // 用外观路径中的车辆目录名（如 VEH_ArmoredCar_Puma）匹配状态目录里的载具 id。
        var folder = VehicleFolderToken(rec);
        if (!string.IsNullOrWhiteSpace(folder))
        {
            var id = v.Id.ToLowerInvariant();
            if (folder.EndsWith("_" + id) || folder == "veh_" + id)
            {
                Learn("vehicles", guid, v.Id);
                return v.Id;
            }
        }
        return null;
    }

    /// <summary>读取某载具在游戏内保存的外观（涂装 / 车体装饰 / 炮塔装饰）与专长数量；无记录返回 null。</summary>
    public static GameVehicleOverlayInfo? GetVehicleOverlay(OfflineVehicleInfo v, string? preferredKeyHex = null, string? loadoutsPathOverride = null)
    {
        if (v is null) return null;
        using var doc = Load(loadoutsPathOverride);
        if (doc is null) return null;
        if (!doc.RootElement.TryGetProperty("vehicles", out var vehs) || vehs.ValueKind != JsonValueKind.Object) return null;

        // 多子型号车辆可能同时有多个存档条目：优先读当前子型号对应的条目。
        if (!string.IsNullOrWhiteSpace(preferredKeyHex))
        {
            var want = NormalizeGuid(preferredKeyHex);
            var wantPaths = LoadoutHexIndex.PathsForHex(preferredKeyHex)
                .Where(p => p.EndsWith("_customization_asset", StringComparison.OrdinalIgnoreCase)).ToList();
            foreach (var prop in vehs.EnumerateObject())
            {
                if (NormalizeGuid(prop.Name) != want)
                {
                    if (wantPaths.Count == 0) continue;
                    var propPaths = LoadoutHexIndex.PathsForHex(prop.Name)
                        .Where(p => p.EndsWith("_customization_asset", StringComparison.OrdinalIgnoreCase));
                    if (!propPaths.Any(p => wantPaths.Contains(p, StringComparer.OrdinalIgnoreCase))) continue;
                }
                if (!string.Equals(ResolveVehicleId(prop.Name, prop.Value, v), v.Id, StringComparison.OrdinalIgnoreCase)) continue;
                return BuildVehicleOverlay(prop.Value, v, prop.Name);
            }
        }

        foreach (var prop in vehs.EnumerateObject())
        {
            var vid = ResolveVehicleId(prop.Name, prop.Value, v);
            if (!string.Equals(vid, v.Id, StringComparison.OrdinalIgnoreCase)) continue;
            return BuildVehicleOverlay(prop.Value, v, prop.Name);
        }
        return null;
    }

    private static GameVehicleOverlayInfo BuildVehicleOverlay(JsonElement rec, OfflineVehicleInfo v, string entryKey)
    {
        var info = new GameVehicleOverlayInfo { HasRecord = true, EntryKey = entryKey };
        if (rec.TryGetProperty("appearance", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var e in arr.EnumerateArray())
            {
                var slotNum = GetInt(e, "slot");
                if (slotNum is < 0 or > 2) continue; // slots 里的阵营 TEAM 项或其它未知槽位不参与涂装匹配
                var val = GetStr(e, "valueName");
                var valKey = GetStr(e, "value");

                // 1) 精确命中对照表（按槽位 + value 或 valueName），回读自己写入的内容 100% 一致。
                if (GameLoadoutWriter.TryMatchVehicleOverlayToken(v.Id, slotNum, valKey, val, out var exactTok))
                {
                    if (!info.Tokens.Contains(exactTok, StringComparer.OrdinalIgnoreCase)) info.Tokens.Add(exactTok);
                    continue;
                }

                // 2) 存档由游戏直接写入时，按该槽位各自的列表做后缀匹配（不再跨车身/炮塔混配）。
                if (string.IsNullOrWhiteSpace(val))
                {
                    // v3 无 valueName：用 value 反查到的资产路径末段作为后缀匹配输入。
                    val = LoadoutHexIndex.PathsForHex(valKey).FirstOrDefault() ?? "";
                    if (string.IsNullOrWhiteSpace(val)) continue;
                }
                var segs = val.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
                if (segs.Length == 0) continue;
                var last = segs[^1].ToLowerInvariant();
                var pool = slotNum switch
                {
                    0 => v.Skins,
                    1 => v.ChassisDressings,
                    _ => v.TurretDressings,
                };
                var hit = pool.FirstOrDefault(x => TokenMatches(x.Token, last));
                if (hit is not null && !info.Tokens.Contains(hit.Token, StringComparer.OrdinalIgnoreCase))
                    info.Tokens.Add(hit.Token);
            }
        }
        if (rec.TryGetProperty("talents", out var tl) && tl.ValueKind == JsonValueKind.Array)
        {
            info.TalentCount = tl.GetArrayLength();
            info.HasTalentsArray = true;
            foreach (var t in tl.EnumerateArray())
            {
                var hex = GetStr(t, "talent");
                if (!string.IsNullOrWhiteSpace(hex))
                    info.TalentEntries.Add((GetInt(t, "slot"), hex.Trim().ToLowerInvariant()));
            }
        }
        return info;
    }

    private static bool TokenMatches(string? token, string lastSegmentLower)
    {
        if (string.IsNullOrWhiteSpace(token)) return false;
        var t = token.ToLowerInvariant();
        return lastSegmentLower == t || lastSegmentLower.EndsWith("_" + t);
    }
}
