using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BFL.Models;

namespace BFL.Services;

/// <summary>2.2 写回游戏配装存档的结果；SkippedReasons 为可直接展示给玩家的中文说明。</summary>
public sealed class GameLoadoutWriteResult
{
    public bool Written { get; set; }
    public List<string> Applied { get; set; } = [];
    public List<string> SkippedReasons { get; set; } = [];
    public string? BackupPath { get; set; }
    public string? VehicleEntryKey { get; set; }
}

/// <summary>
/// 2.2：把步兵配装（主武器、枪皮与瞄具、副武器/配备/手雷/近战、士兵角色与精英英雄）写回 Tonga 客户端存档 loadouts.json。
/// 主武器专长 talents 按 preset.Specs 写回；不动衣物外观、载具与未知字段；绝不写 preset.txt / sync_trigger.txt。
/// 槽号映射：TONGA slot 是 UISoldierWeaponSlot（0主/1副/2配1/3配2/4雷/5近战），BFL kit.Weapons key 是 CustomizationSlotType（0/1/2/3/5/6/7）。
/// 安全规则：游戏运行中拒绝写；写前备份到 %LOCALAPPDATA%\BFL\LoadoutBackups；JsonNode 原地修改保留未知字段；原子替换。
/// </summary>
public static class GameLoadoutWriter
{
    private static readonly object Sync = new();

    /// <summary>BFL kit.Weapons 槽号 → TONGA loadouts.json slot（UISoldierWeaponSlot 0..5）。BFL "3" 为固定建造工具，不写。</summary>
    public static readonly IReadOnlyDictionary<string, int> BflSlotToTongaSlot =
        new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["0"] = 0,
            ["1"] = 1,
            ["2"] = 2,
            ["5"] = 3,
            ["6"] = 4,
            ["7"] = 5,
        };

    // 交接文档 5.6 已确认的 13 份配装编号（十六进制 n）。其余配装在编号未知前不瞎写。
    private static readonly Dictionary<string, string> KnownKitNumbers = new(StringComparer.OrdinalIgnoreCase)
    {
        ["AlliedMedic_Base"] = "1358",
        ["AlliedMedic_Base_US"] = "2027",
        ["AxisMedic_Base"] = "10d3",
        ["AlliedAssault_Base"] = "f1b",
        ["AlliedAssault_Base_US"] = "22dc",
        ["AlliedRecon_Base_US"] = "c40",
        ["AlliedSupport_Base"] = "3fc",
        ["AlliedSupport_Base_US"] = "1678",
        ["AxisAssault_Base"] = "35",
        ["AxisMedic_Base_JPN"] = "21ba",
        ["AxisRecon_Base_JPN"] = "1823",
        ["AxisSupport_Base"] = "2280",
        ["AxisSupport_Base_JPN"] = "2225",
    };

    // 已确认的存档 skin slot 编号；frontsight 编号未确认、charm 保持原样，均不主动生成。
    private static readonly (string SlotName, int Slot)[] KnownSkinSlotsOrder =
    [
        ("sights", 0),
        ("receiver", 1),
        ("stock", 2),
        ("barrel", 3),
        ("muzzle", 4),
        ("magazine", 6),
        ("grip", 7),
    ];

    private static Dictionary<string, ulong>? _assetToNum;
    private static Dictionary<string, string>? _sightValues;
    private static Dictionary<string, Dictionary<string, Dictionary<string, string>>>? _catalogSkins;
    private static string? _tablesError;

    public static GameLoadoutWriteResult WriteKitLoadout(
        string kitKey,
        OfflineKitPreset preset,
        OfflineKitInfo? kitInfo = null,
        OfflineWeaponInfo? weaponInfo = null,
        string? loadoutsPathOverride = null,
        IReadOnlyCollection<string>? clearedSlotKeys = null)
    {
        var result = new GameLoadoutWriteResult();
        var kitLabel = kitInfo?.Meta.Label ?? kitKey;

        try
        {
            if (string.IsNullOrWhiteSpace(kitKey) || preset is null)
            {
                result.SkippedReasons.Add("未选择兵种或未生成配装草稿。");
                return result;
            }

            var weaponAssetPath = preset.Weapons.GetValueOrDefault("0");
            if (string.IsNullOrWhiteSpace(weaponAssetPath))
            {
                result.SkippedReasons.Add($"「{kitLabel}」还没有选择主武器，游戏配装存档未改动。");
                return result;
            }
            weaponAssetPath = weaponAssetPath.Replace('\\', '/');

            if (IsGameRunning())
            {
                result.SkippedReasons.Add("检测到游戏正在运行。游戏退出时会用内存里的旧配装覆盖存档，请先关闭游戏再点一次保存（本次插件预设已照常保存）。");
                return result;
            }

            lock (Sync)
            {
                EnsureTables();
                if (_assetToNum is null || _sightValues is null || _catalogSkins is null)
                {
                    result.SkippedReasons.Add($"配装编号对照表加载失败：{_tablesError ?? "未知原因"}（请确认 OfflineCompany 文件夹里的三张对照表都在）。");
                    return result;
                }

                var hasWeaponNum = _assetToNum.TryGetValue(weaponAssetPath.ToLowerInvariant(), out var weaponNum);
                var newWeaponKey = hasWeaponNum ? NumKey(weaponNum) : "";

                var path = string.IsNullOrWhiteSpace(loadoutsPathOverride) ? GameLoadoutService.LoadoutsPath : loadoutsPathOverride;
                if (!File.Exists(path))
                {
                    result.SkippedReasons.Add($"未找到游戏配装存档 loadouts.json（{path}）。请先用游戏客户端正常保存过一次配装。");
                    return result;
                }

                if (JsonNode.Parse(File.ReadAllText(path, Encoding.UTF8)) is not JsonObject root)
                {
                    result.SkippedReasons.Add("游戏配装存档 loadouts.json 格式不是有效的 JSON 对象，未写入。");
                    return result;
                }

                if (root["loadouts"] is not JsonObject loadouts)
                {
                    loadouts = new JsonObject();
                    root["loadouts"] = loadouts;
                }
                if (root["weapons"] is not JsonObject weapons)
                {
                    weapons = new JsonObject();
                    root["weapons"] = weapons;
                }

                var isV3 = GetInt(root["version"]) >= 3;
                if (!isV3 && !hasWeaponNum)
                {
                    result.SkippedReasons.Add($"主武器「{weaponInfo?.Label ?? weaponAssetPath}」在物品编号表里查不到编号，为避免写坏存档已跳过。");
                    return result;
                }
                if (!TryResolveKitEntryKey(loadouts, kitKey, isV3, out var entryKey, out var canCreate, out var createKitPath))
                {
                    result.SkippedReasons.Add(
                        $"「{kitLabel}」的配装条目编号目前未知，本次未写入游戏配装存档。想开启它的写回：先在游戏里切到这个兵种改一下枪并保存一次，再回 BFL 保存即可自动学会。");
                    return result;
                }

                JsonObject kitEntry;
                if (loadouts[entryKey] is JsonObject existingEntry)
                {
                    kitEntry = existingEntry;
                }
                else if (canCreate)
                {
                    kitEntry = new JsonObject();
                    if (!string.IsNullOrWhiteSpace(createKitPath)) kitEntry["kit"] = createKitPath;
                    kitEntry["slots"] = new JsonArray();
                    loadouts[entryKey] = kitEntry;
                }
                else
                {
                    result.SkippedReasons.Add($"「{kitLabel}」在游戏配装存档里还没有条目，本次未写入。");
                    return result;
                }

                // 1) 改 loadouts.<兵种>.slots 中 slot==0 的主武器，其余槽位与 flagA/flagB 原样保留。
                if (kitEntry["slots"] is not JsonArray slots)
                {
                    slots = new JsonArray();
                    kitEntry["slots"] = slots;
                }
                JsonObject? slot0 = null;
                foreach (var node in slots)
                {
                    if (node is JsonObject so && GetInt(so["slot"]) == 0) { slot0 = so; break; }
                }
                if (slot0 is null)
                {
                    slot0 = new JsonObject
                    {
                        ["flagA"] = false,
                        ["flagB"] = true,
                        ["slot"] = 0,
                    };
                    slots.Add(slot0);
                }
                var writeWeaponKey = newWeaponKey;
                if (isV3)
                {
                    var guidKey = LoadoutHexIndex.GuidHexForPath(weaponAssetPath);
                    if (string.IsNullOrEmpty(guidKey))
                    {
                        result.SkippedReasons.Add($"主武器「{weaponInfo?.Label ?? weaponAssetPath}」的资产 GUID 在本地索引中缺失，为避免写坏 v3 存档已跳过。");
                        return result;
                    }
                    writeWeaponKey = guidKey;
                }
                slot0["item"] = writeWeaponKey;
                slot0["itemName"] = weaponAssetPath;

                // 2) 计算皮肤部件与瞄具，写入 weapons.<主武器键>。
                var folder = weaponAssetPath.Contains('/') ? weaponAssetPath[..weaponAssetPath.LastIndexOf('/')] : "";
                var desired = new Dictionary<string, (int Slot, string Value, string ValueName)>(StringComparer.OrdinalIgnoreCase);
                var missingSkinParts = 0;

                if (!string.IsNullOrWhiteSpace(preset.Skin))
                {
                    var catKey = ResolveCatalogKey(folder, weaponInfo, _catalogSkins);
                    if (catKey is not null && TryGetInsensitive(_catalogSkins[catKey], preset.Skin, out var skinParts))
                    {
                        foreach (var kv in skinParts)
                        {
                            var rel = kv.Value;
                            if (string.IsNullOrWhiteSpace(rel) || IsDefaultRel(rel)) continue;
                            var slotName = MapPartKeyToSlotName(kv.Key);
                            if (slotName is null) continue; // frontsight 等编号未确认的部位跳过
                            var fullPath = folder + "/" + rel;
                            if (isV3)
                            {
                                var gv = LoadoutHexIndex.GuidHexForPath(fullPath);
                                if (gv is not null)
                                {
                                    var (slotNum, _) = SlotInfoFor(slotName);
                                    desired[slotName] = (slotNum, gv, fullPath);
                                }
                                else missingSkinParts++;
                            }
                            else if (TryFindPartNumber(fullPath, out var partNum))
                            {
                                var (slotNum, _) = SlotInfoFor(slotName);
                                desired[slotName] = (slotNum, NumKey(partNum), fullPath);
                            }
                            else
                            {
                                missingSkinParts++;
                            }
                        }
                    }
                }

                foreach (var kv in preset.PartSkins)
                {
                    var rel = kv.Value;
                    if (string.IsNullOrWhiteSpace(rel) || IsDefaultRel(rel)) continue;
                    var slotName = MapPartKeyToSlotName(kv.Key);
                    if (slotName is null) continue;
                    var fullPath = folder + "/" + rel;
                    if (isV3)
                    {
                        var gv = LoadoutHexIndex.GuidHexForPath(fullPath);
                        if (gv is not null)
                        {
                            var (slotNum, _) = SlotInfoFor(slotName);
                            desired[slotName] = (slotNum, gv, fullPath);
                        }
                        else missingSkinParts++;
                    }
                    else if (TryFindPartNumber(fullPath, out var partNum))
                    {
                        var (slotNum, _) = SlotInfoFor(slotName);
                        desired[slotName] = (slotNum, NumKey(partNum), fullPath);
                    }
                    else
                    {
                        missingSkinParts++;
                    }
                }

                string? sightLabel = null;
                if (!string.IsNullOrWhiteSpace(preset.Sight))
                {
                    var sightRelNorm = preset.Sight.Replace('\\', '/').Trim();
                    var sightPath = sightRelNorm.StartsWith("gameplay/", StringComparison.OrdinalIgnoreCase)
                        ? sightRelNorm
                        : folder + "/" + sightRelNorm;
                    if (isV3 && LoadoutHexIndex.GuidHexForPath(sightPath) is { } sightGuid)
                    {
                        desired["sights"] = (0, sightGuid, sightPath);
                    }
                    else if (_sightValues.TryGetValue(sightPath.ToLowerInvariant(), out var sightValue))
                    {
                        desired["sights"] = (0, sightValue, sightPath);
                    }
                    else if (TryFindPartNumber(sightPath, out var sightNum))
                    {
                        // 涂装瞄具/涂装准星不在 200 条默认瞄具 GUID 表里；游戏自身会把这类解锁写成编号对 value
                        // （例如存档实测的 FG42_Commando_7e17... 与 LeeEnfieldNo5_Figurehead_f91a...）。
                        desired["sights"] = (0, NumKey(sightNum), sightPath);
                    }
                    else if (WeaponSightCatalogService.TryResolveSightWrite(weaponInfo, preset.Sight, out var sightGuidFallback, out var sightValueName))
                    {
                        // 默认机瞄及部分新枪部件不在编号表里：用游戏 UnlockAsset 自身的 __InstanceGuid 作为 value（与默认瞄具表同源）。
                        desired["sights"] = (0, sightGuidFallback, sightValueName);
                    }
                    if (desired.TryGetValue("sights", out _))
                    {
                        sightLabel = WeaponSightCatalogService.FindChoice(weaponInfo, preset.Sight)?.FullLabel
                            ?? weaponInfo?.Sights.FirstOrDefault(s =>
                                string.Equals(s.Rel, preset.Sight, StringComparison.OrdinalIgnoreCase))?.Label
                            ?? preset.Sight;
                    }
                    else
                    {
                        result.SkippedReasons.Add("所选瞄具在瞄具表与编号表里都查不到对应数值，已保留原瞄具不动。");
                    }
                }

                JsonObject weaponEntry;
                JsonArray skinArray;
                var newWeaponRecord = weapons[writeWeaponKey] is not JsonObject existingWeapon;
                if (newWeaponRecord)
                {
                    weaponEntry = new JsonObject
                    {
                        ["name"] = weaponAssetPath,
                        ["skin"] = new JsonArray(),
                        ["talents"] = new JsonArray(),
                    };
                    skinArray = (JsonArray)weaponEntry["skin"]!;
                    foreach (var (slotName, slotNum) in KnownSkinSlotsOrder)
                    {
                        if (!desired.TryGetValue(slotName, out var d)) continue;
                        skinArray.Add(new JsonObject
                        {
                            ["slot"] = slotNum,
                            ["slotName"] = slotName,
                            ["value"] = d.Value,
                            ["valueName"] = d.ValueName,
                        });
                    }
                    weapons[writeWeaponKey] = weaponEntry;
                }
                else
                {
                    weaponEntry = (JsonObject)weapons[writeWeaponKey]!;
                    if (weaponEntry["name"] is null) weaponEntry["name"] = weaponAssetPath;
                    if (weaponEntry["skin"] is not JsonArray existingSkin)
                    {
                        existingSkin = new JsonArray();
                        weaponEntry["skin"] = existingSkin;
                    }
                    skinArray = existingSkin;
                    // 已存在的武器记录：只替换原数组里已有的对应部位；瞄具若原本没有、但玩家明确选了瞄具则补上（slot 0 已确认）。
                    var replacedSlots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var node in skinArray)
                    {
                        if (node is not JsonObject item) continue;
                        var sn = item["slotName"]?.GetValue<string>();
                        if (string.IsNullOrWhiteSpace(sn)) sn = LoadoutHexIndex.SlotNameFor(GetInt(item["slot"])) ?? "";
                        if (sn.Equals("charm", StringComparison.OrdinalIgnoreCase)) continue; // 挂件原样保留
                        if (desired.TryGetValue(sn, out var d))
                        {
                            item["value"] = d.Value;
                            item["valueName"] = d.ValueName;
                            replacedSlots.Add(sn);
                        }
                    }
                    foreach (var kv in desired)
                    {
                        if (replacedSlots.Contains(kv.Key)) continue;
                        if (!kv.Key.Equals("sights", StringComparison.OrdinalIgnoreCase)) continue;
                        skinArray.Add(new JsonObject
                        {
                            ["slot"] = 0,
                            ["slotName"] = "sights",
                            ["value"] = kv.Value.Value,
                            ["valueName"] = kv.Value.ValueName,
                        });
                    }
                }

                // 2.5) 非主武器槽位：按 UISoldierWeaponSlot 换算写入 item，或按 UI 显式清空标记移除对应槽覆盖。
                if (clearedSlotKeys is not null)
                {
                    foreach (var bflKey in clearedSlotKeys)
                    {
                        if (!BflSlotToTongaSlot.TryGetValue(bflKey, out var tongaSlot) || tongaSlot == 0) continue;
                        if (kitInfo is not null && !kitInfo.Weapons.ContainsKey(bflKey)) continue;
                        var toRemove = slots
                            .Where(n => n is JsonObject so && GetInt(so["slot"]) == tongaSlot)
                            .Cast<JsonNode>()
                            .ToList();
                        if (toRemove.Count == 0) continue;
                        foreach (var n in toRemove) slots.Remove(n);
                        result.Applied.Add($"{NonPrimarySlotLabel(bflKey)}恢复默认（未装备自定义项）");
                    }
                }

                foreach (var kv in preset.Weapons.OrderBy(kv => BflSlotToTongaSlot.GetValueOrDefault(kv.Key, 99)))
                {
                    var bflKey = kv.Key;
                    if (bflKey == "0" || !BflSlotToTongaSlot.TryGetValue(bflKey, out var tongaSlot) || tongaSlot == 0) continue;
                    var assetPath = (kv.Value ?? "").Replace('\\', '/').Trim();
                    if (assetPath.Length == 0) continue;

                    // 不把不属于本兵种该槽可用列表的物品写进去（防旧 preset 残留串槽）。
                    if (kitInfo is not null && kitInfo.Weapons.TryGetValue(bflKey, out var allowed) && allowed.Count > 0)
                    {
                        if (!allowed.Any(w => string.Equals(w.Name.Replace('\\', '/'), assetPath, StringComparison.OrdinalIgnoreCase)))
                        {
                            result.SkippedReasons.Add($"{NonPrimarySlotLabel(bflKey)}的所选物品不在当前兵种可用列表中，已保留原设置。");
                            continue;
                        }
                    }

                    string itemHex;
                    if (isV3)
                    {
                        itemHex = LoadoutHexIndex.GuidHexForPath(assetPath) ?? "";
                        if (itemHex.Length == 0)
                        {
                            result.SkippedReasons.Add($"{NonPrimarySlotLabel(bflKey)}「{OptionLabelFor(kitInfo, bflKey, assetPath)}」的资产 GUID 在本地索引中缺失，已保留该槽原设置。");
                            continue;
                        }
                    }
                    else if (TryFindPartNumber(assetPath, out var itemNum))
                    {
                        itemHex = NumKey(itemNum);
                    }
                    else
                    {
                        result.SkippedReasons.Add($"{NonPrimarySlotLabel(bflKey)}「{OptionLabelFor(kitInfo, bflKey, assetPath)}」在旧版物品编号表中查不到编号，已保留该槽原设置。");
                        continue;
                    }

                    JsonObject? slotObj = null;
                    foreach (var node in slots)
                    {
                        if (node is JsonObject so && GetInt(so["slot"]) == tongaSlot) { slotObj = so; break; }
                    }
                    if (slotObj is null)
                    {
                        slotObj = new JsonObject
                        {
                            ["flagA"] = false,
                            ["flagB"] = true,
                            ["slot"] = tongaSlot,
                        };
                        slots.Add(slotObj);
                    }
                    slotObj["item"] = itemHex;
                    slotObj["itemName"] = assetPath;
                    result.Applied.Add($"{NonPrimarySlotLabel(bflKey)}「{OptionLabelFor(kitInfo, bflKey, assetPath)}」");
                }

                // 2.6) 士兵角色 / 精英英雄：写 character，并同步 characterName 供回读与人工核对。
                if (preset.Char.HasValue && kitInfo is not null)
                {
                    var ch = kitInfo.Characters.FirstOrDefault(c => c.Id == preset.Char.Value);
                    var chKind = ch is { IsElite: true } ? "精英英雄" : "士兵角色";
                    if (ch is null || string.IsNullOrWhiteSpace(ch.Name))
                    {
                        result.SkippedReasons.Add("所选士兵角色不在当前兵种可用角色列表中，角色未改动。");
                    }
                    else
                    {
                        var chPath = ch.Name.Replace('\\', '/');
                        string? charHex = null;
                        if (isV3)
                            charHex = LoadoutHexIndex.GuidHexForPath(chPath);
                        else if (TryFindPartNumber(chPath, out var chNum))
                            charHex = NumKey(chNum);

                        if (!string.IsNullOrEmpty(charHex))
                        {
                            kitEntry["character"] = charHex;
                            kitEntry["characterName"] = chPath;
                            result.Applied.Add($"{chKind}「{ch.Label}」");
                        }
                        else
                        {
                            result.SkippedReasons.Add($"{chKind}「{ch.Label}」在旧版物品编号表中查不到编号，已保留原角色。");
                        }
                    }
                }

                // 2.7) 主武器专长：talent = 节点 UnlockGuid 的 bytes_le hex，slot = 层号 Tier（0..3）。
                // preset.Specs 与界面当前勾选一致（未改动时由界面从存档回显），因此写回可原样保留或更新。
                int? talentsWritten = null;
                if (isV3 && weaponInfo is { SpecTree.Count: > 0 })
                {
                    var specTokens = new HashSet<string>(preset.Specs ?? [], StringComparer.OrdinalIgnoreCase);
                    var specGuids = new HashSet<string>(
                        (preset.Specs ?? []).Select(t => t.Split('|')[0].Trim()).Where(s => s.Length > 0),
                        StringComparer.OrdinalIgnoreCase);
                    var chosen = weaponInfo.SpecTree
                        .Where(n => specTokens.Contains(n.Token) || specGuids.Contains(n.UnlockGuid))
                        .OrderBy(n => n.Tier).ThenBy(n => n.Col)
                        .ToList();
                    var tArr = new JsonArray();
                    foreach (var n in chosen)
                    {
                        var hex = TalentGuidService.GuidToLeHex(n.UnlockGuid);
                        if (hex is null) continue;
                        tArr.Add(new JsonObject { ["slot"] = n.Tier, ["talent"] = hex });
                    }
                    weaponEntry["talents"] = tArr;
                    talentsWritten = tArr.Count;
                }

                // 3) 备份并原子写入。
                result.BackupPath = CreateBackup(path);
                WriteAtomic(path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

                result.Written = true;
                result.Applied.Add($"主武器「{weaponInfo?.Label ?? weaponAssetPath.Split('/')[^1]}」");
                if (talentsWritten.HasValue)
                    result.Applied.Add($"主武器专长 {talentsWritten.Value} 项");
                if (!string.IsNullOrWhiteSpace(preset.Skin))
                {
                    var skinLabel = weaponInfo?.Skins.FirstOrDefault(s =>
                        string.Equals(s.Key, preset.Skin, StringComparison.OrdinalIgnoreCase))?.Label;
                    result.Applied.Add($"皮肤「{skinLabel ?? preset.Skin}」");
                }
                if (sightLabel is not null) result.Applied.Add($"瞄具「{sightLabel}」");
                if (missingSkinParts > 0)
                    result.SkippedReasons.Add($"有 {missingSkinParts} 个皮肤小部件在编号表里没找到，对应部位未写入（不影响其它部位）。");
                return result;
            }
        }
        catch (Exception ex)
        {
            result.Written = false;
            result.SkippedReasons.Add("写入游戏配装存档时出错（原插件预设不受影响）：" + ex.Message);
            return result;
        }
    }

    // ---------------- 载具涂装 / 装饰写回（vehicle_appearance_catalog.json） ----------------

    private sealed class VehicleAppearanceItem
    {
        public string Kind = "";
        public string Value = "";
        public string ValueName = "";
        public string Value3 = "";
    }

    private static bool _vehCatalogTried;
    private static string? _vehCatalogError;
    private static readonly Dictionary<string, Dictionary<string, string>> _vehVariants = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, Dictionary<string, Dictionary<string, VehicleAppearanceItem>>> _vehBuckets = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, (string Value, string ValueName)> _vehTeams = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, string> _vehKey32ToVehicleId = new(StringComparer.OrdinalIgnoreCase);

    private static void EnsureVehicleCatalogLocked()
    {
        if (_vehCatalogTried) return;
        _vehCatalogTried = true;
        try
        {
            var path = Path.Combine(OfflineCompanyPaths.RootDir, "vehicle_appearance_catalog.json");
            using var doc = JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8));
            var root = doc.RootElement;
            if (root.TryGetProperty("teams", out var teams) && teams.ValueKind == JsonValueKind.Object)
            {
                foreach (var t in teams.EnumerateObject())
                {
                    if (t.Value.ValueKind != JsonValueKind.Object) continue;
                    var v = t.Value.TryGetProperty("value", out var ve) ? ve.GetString() ?? "" : "";
                    var vn = t.Value.TryGetProperty("valueName", out var vne) ? vne.GetString() ?? "" : "";
                    if (v.Length > 0) _vehTeams[t.Name] = (v, vn);
                }
            }
            if (root.TryGetProperty("vehicles", out var vehs) && vehs.ValueKind == JsonValueKind.Object)
            {
                foreach (var vp in vehs.EnumerateObject())
                {
                    var vid = vp.Name;
                    var vm = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    _vehVariants[vid] = vm;
                    if (vp.Value.TryGetProperty("variants", out var variants) && variants.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var pr in variants.EnumerateObject())
                        {
                            var hx = (pr.Value.GetString() ?? "").Trim();
                            if (hx.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) hx = hx[2..];
                            if (hx.Length == 0 || !ulong.TryParse(hx, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var vn)) continue;
                            vm[pr.Name.ToLowerInvariant()] = hx.ToLowerInvariant();
                            var nk = NumKey(vn);
                            _vehKey32ToVehicleId[nk] = vid;
                            // 同步登记 v3 的 customization_asset __InstanceGuid 键，保证 1.0.3 能识别/优先选中条目。
                            var v3Key = LoadoutHexIndex.CustomizationGuidHexFor(pr.Name);
                            if (!string.IsNullOrEmpty(v3Key)) _vehKey32ToVehicleId[v3Key] = vid;
                        }
                    }
                    var buckets = new Dictionary<string, Dictionary<string, VehicleAppearanceItem>>(StringComparer.OrdinalIgnoreCase);
                    foreach (var bname in new[] { "skins", "chassis", "turret" })
                    {
                        var bm = new Dictionary<string, VehicleAppearanceItem>(StringComparer.OrdinalIgnoreCase);
                        if (vp.Value.TryGetProperty(bname, out var bobj) && bobj.ValueKind == JsonValueKind.Object)
                        {
                            foreach (var it in bobj.EnumerateObject())
                            {
                                if (it.Value.ValueKind != JsonValueKind.Object) continue;
                                bm[it.Name.ToLowerInvariant()] = new VehicleAppearanceItem
                                {
                                    Kind = it.Value.TryGetProperty("kind", out var ke) ? ke.GetString() ?? "" : "",
                                    Value = it.Value.TryGetProperty("value", out var ve) ? ve.GetString() ?? "" : "",
                                    ValueName = it.Value.TryGetProperty("valueName", out var vne) ? vne.GetString() ?? "" : "",
                                    Value3 = it.Value.TryGetProperty("value3", out var v3e) ? v3e.GetString() ?? "" : "",
                                };
                            }
                        }
                        buckets[bname] = bm;
                    }
                    _vehBuckets[vid] = buckets;
                }
            }
            _vehCatalogError = null;
        }
        catch (Exception ex)
        {
            _vehCatalogError = ex.Message;
        }
    }

    private static string NormalizeVariantShort(string? variantAsset)
    {
        var s = (variantAsset ?? "").Replace('\\', '/').TrimEnd('/');
        if (s.Length == 0) return "";
        return s[(s.LastIndexOf('/') + 1)..].ToLowerInvariant();
    }

    /// <summary>取子型号 customization_asset 的 v3 32 位 GUID key（bytes_le hex），查不到时回退旧编号 key。</summary>
    public static string? GetCustomizationEntryKey(string? variantAssetShort)
    {
        lock (Sync)
        {
            var shortName = NormalizeVariantShort(variantAssetShort);
            if (shortName.Length == 0) return null;
            var hex = LoadoutHexIndex.CustomizationGuidHexFor(shortName);
            return string.IsNullOrWhiteSpace(hex) ? null : hex;
        }
    }

    /// <summary>读取载具外观对照表用的回读优先键（32 位 hex）；仅用于在多个同族变体条目中优先选中当前子型号。</summary>
    public static string? GetKnownVehicleEntryKey(string vehicleId, string? variantAssetShort = null)
    {
        lock (Sync)
        {
            EnsureVehicleCatalogLocked();
            if (!_vehVariants.TryGetValue(vehicleId, out var vm) || vm.Count == 0) return null;
            var shortName = NormalizeVariantShort(variantAssetShort);
            if (shortName.Length > 0 && vm.TryGetValue(shortName, out var hx)
                && ulong.TryParse(hx, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var n))
                return NumKey(n);
            var first = vm.OrderBy(kv => kv.Key, StringComparer.Ordinal).First();
            return ulong.TryParse(first.Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var fn)
                ? NumKey(fn) : null;
        }
    }

    internal static IReadOnlyDictionary<string, string> GetKnownVehicleKeyToIdMap()
    {
        lock (Sync)
        {
            EnsureVehicleCatalogLocked();
            return new Dictionary<string, string>(_vehKey32ToVehicleId, StringComparer.OrdinalIgnoreCase);
        }
    }

    /// <summary>该涂装 token 是否属于目录里混入的占位项（非本车真实涂装，不应展示/写入）。</summary>
    public static bool IsVehicleSkinUnsupported(string vehicleId, string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) return false;
        lock (Sync)
        {
            EnsureVehicleCatalogLocked();
            return _vehBuckets.TryGetValue(vehicleId, out var b) && b.TryGetValue("skins", out var skins)
                   && skins.TryGetValue(token, out var it) && it.Kind == "unsupported";
        }
    }

    public static bool IsDefaultVehicleSkin(string vehicleId, string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) return true;
        lock (Sync)
        {
            EnsureVehicleCatalogLocked();
            return _vehBuckets.TryGetValue(vehicleId, out var b) && b.TryGetValue("skins", out var skins)
                   && skins.TryGetValue(token, out var it) && it.Kind == "default";
        }
    }

    internal static bool TryMatchVehicleOverlayToken(string vehicleId, int slot, string? value, string? valueName, out string token)
    {
        token = "";
        lock (Sync)
        {
            EnsureVehicleCatalogLocked();
            var bname = slot switch { 0 => "skins", 1 => "chassis", 2 => "turret", _ => "" };
            if (bname.Length == 0 || !_vehBuckets.TryGetValue(vehicleId, out var b) || !b.TryGetValue(bname, out var bm))
                return false;
            if (!string.IsNullOrWhiteSpace(value))
            {
                foreach (var kv in bm)
                {
                    if (kv.Value.Kind is "num" or "guid"
                        && (string.Equals(kv.Value.Value, value, StringComparison.OrdinalIgnoreCase)
                            || (kv.Value.Value3.Length > 0 && string.Equals(kv.Value.Value3, value, StringComparison.OrdinalIgnoreCase))))
                    {
                        token = kv.Key;
                        return true;
                    }
                }
            }
            if (!string.IsNullOrWhiteSpace(valueName))
            {
                var vn = valueName.Replace('\\', '/');
                foreach (var kv in bm)
                {
                    if (kv.Value.Kind is "num" or "guid" && string.Equals(kv.Value.ValueName.Replace('\\', '/'), vn, StringComparison.OrdinalIgnoreCase))
                    {
                        token = kv.Key;
                        return true;
                    }
                }
            }
            return false;
        }
    }

    private static IEnumerable<string> ReadLearnedVehicleKeys(string vehicleId)
    {
        try
        {
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "BFL", "game_loadout_map.json");
            if (!File.Exists(path)) return [];
            using var doc = JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8));
            if (!doc.RootElement.TryGetProperty("vehicles", out var vehs) || vehs.ValueKind != JsonValueKind.Object) return [];
            var list = new List<string>();
            foreach (var prop in vehs.EnumerateObject())
            {
                if (prop.Value.ValueKind != JsonValueKind.String) continue;
                if (!string.Equals(prop.Value.GetString(), vehicleId, StringComparison.OrdinalIgnoreCase)) continue;
                var k = prop.Name.Replace("-", "").Trim().ToLowerInvariant();
                if (k.Length == 32) list.Add(k);
            }
            return list;
        }
        catch
        {
            return [];
        }
    }

    private static bool TryResolveWriteVehicleEntryKey(
        JsonObject vehiclesObj, string vehicleId, string? variantAssetShort,
        bool isV3, out string entryKey)
    {
        entryKey = "";
        EnsureVehicleCatalogLocked();
        var shortName = NormalizeVariantShort(variantAssetShort);
        if (shortName.Length > 0
            && _vehVariants.TryGetValue(vehicleId, out var vm)
            && vm.TryGetValue(shortName, out var hx)
            && ulong.TryParse(hx, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var n))
        {
            if (isV3)
            {
                var v3Key = LoadoutHexIndex.CustomizationGuidHexFor(shortName);
                if (!string.IsNullOrEmpty(v3Key))
                {
                    entryKey = v3Key;
                    return true;
                }
                var nk = NumKey(n);
                entryKey = nk;
                return vehiclesObj.ContainsKey(entryKey);
            }
            entryKey = NumKey(n);
            return true;
        }
        // 当前子型号编号未内置时，只使用该车辆已被学习到的存档键（来自游戏真实保存过的条目）。
        foreach (var lk in ReadLearnedVehicleKeys(vehicleId).OrderBy(x => x, StringComparer.Ordinal))
        {
            if (vehiclesObj.ContainsKey(lk) || lk.Length == 32)
            {
                entryKey = lk;
                return true;
            }
        }
        return false;
    }

    private static JsonArray BuildTeamSlotsForNewVehicle(JsonObject vehiclesObj, string faction)
    {
        var facTag = faction.ToUpperInvariant() switch
        {
            "GER" => "bfteamdata_ger",
            "US" => "bfteamdata_us",
            "GBR" => "bfteamdata_uk",
            "JPN" => "bfteamdata_jpn",
            _ => "",
        };
        if (facTag.Length > 0)
        {
            foreach (var prop in vehiclesObj)
            {
                if (prop.Value is not JsonObject ve || ve["slots"] is not JsonArray sa) continue;
                foreach (var node in sa)
                {
                    var vn = node?["valueName"]?.GetValue<string>() ?? "";
                    if (vn.ToLowerInvariant().Contains(facTag, StringComparison.Ordinal))
                        return (JsonArray)sa.DeepClone();
                }
            }
        }
        if (_vehTeams.TryGetValue(faction, out var team))
        {
            return new JsonArray(new JsonObject
            {
                ["slot"] = 0,
                ["value"] = team.Value,
                ["valueName"] = team.ValueName,
            });
        }
        return new JsonArray();
    }

    /// <summary>
    /// 把载具涂装 / 车体装饰 / 炮塔装饰（以及可选的专长勾选 specSelection）写回 loadouts.json 的 vehicles 条目。
    /// 只改对应车辆条目的 appearance 中 slot 0/1/2 与（传入时）talents，保留 slots（阵营）与其它未知字段。
    /// </summary>
    public static GameLoadoutWriteResult WriteVehicleAppearance(
        string vehicleId,
        string? variantAssetShort,
        string faction,
        string? skinToken,
        string? chassisToken,
        string? turretToken,
        string? vehicleLabel = null,
        string? skinLabel = null,
        string? chassisLabel = null,
        string? turretLabel = null,
        string? loadoutsPathOverride = null,
        IReadOnlyCollection<OfflineVehicleSpecNode>? specSelection = null)
    {
        var result = new GameLoadoutWriteResult();
        var label = vehicleLabel ?? vehicleId;
        try
        {
            if (string.IsNullOrWhiteSpace(vehicleId))
            {
                result.SkippedReasons.Add("未选择载具。");
                return result;
            }
            if (IsGameRunning())
            {
                result.SkippedReasons.Add("检测到游戏正在运行。游戏退出时会用内存里的旧配装覆盖存档，请先关闭游戏再点一次保存。");
                return result;
            }

            lock (Sync)
            {
                EnsureVehicleCatalogLocked();
                if (_vehBuckets.Count == 0 || _vehCatalogError is not null)
                {
                    result.SkippedReasons.Add($"载具外观对照表加载失败：{_vehCatalogError ?? "内容为空"}（请确认 OfflineCompany/vehicle_appearance_catalog.json 存在）。");
                    return result;
                }

                var path = string.IsNullOrWhiteSpace(loadoutsPathOverride) ? GameLoadoutService.LoadoutsPath : loadoutsPathOverride;
                if (!File.Exists(path))
                {
                    result.SkippedReasons.Add($"未找到游戏配装存档 loadouts.json（{path}）。请先用游戏客户端正常保存过一次配装。");
                    return result;
                }
                if (JsonNode.Parse(File.ReadAllText(path, Encoding.UTF8)) is not JsonObject root)
                {
                    result.SkippedReasons.Add("游戏配装存档 loadouts.json 格式不是有效的 JSON 对象，未写入。");
                    return result;
                }
                if (root["vehicles"] is not JsonObject vehiclesObj)
                {
                    vehiclesObj = new JsonObject();
                    root["vehicles"] = vehiclesObj;
                }

                var isV3 = GetInt(root["version"]) >= 3;
                if (!TryResolveWriteVehicleEntryKey(vehiclesObj, vehicleId, variantAssetShort, isV3, out var entryKey))
                {
                    result.SkippedReasons.Add(
                        $"「{label}」当前子型号在存档里的条目编号尚未确认，本次未写入游戏配装存档。可先在游戏里选中该子型号改一下涂装保存一次（让 BFL 学会编号），或换用其它已支持的子型号。");
                    return result;
                }

                // 计算三个槽位的目标值；kind == default 表示省略该槽（游戏使用默认涂装 / 无挂件）。
                var desired = new Dictionary<int, (string Value, string ValueName)>();
                var defaultsUsed = new List<string>();
                string? TryPutSlot(string bucketName, string? tok, int slotNum, string slotLabel, string? humanLabel)
                {
                    if (!_vehBuckets.TryGetValue(vehicleId, out var b) || !b.TryGetValue(bucketName, out var bm))
                        return $"{slotLabel}：对照表缺少该车数据，已跳过。";
                    if (string.IsNullOrWhiteSpace(tok))
                    {
                        defaultsUsed.Add($"{slotLabel}默认");
                        return null;
                    }
                    if (!bm.TryGetValue(tok, out var item))
                        return $"{slotLabel}「{humanLabel ?? tok}」不在载具外观对照表中，已保留原设置（其它槽位正常写入）。";
                    if (item.Kind == "default")
                    {
                        defaultsUsed.Add($"{slotLabel}默认");
                        return null;
                    }
                    if (isV3 && (item.Kind is "num" or "guid") && item.Value3.Length > 0)
                    {
                        desired[slotNum] = (item.Value3, item.ValueName);
                        return null;
                    }
                    if (!isV3 && item.Kind is "num" or "guid" && item.Value.Length > 0 && item.ValueName.Length > 0)
                    {
                        desired[slotNum] = (item.Value, item.ValueName);
                        return null;
                    }
                    return $"{slotLabel}「{humanLabel ?? tok}」是目录占位项，不是该载具的可用外观，已跳过（其它槽位正常写入）。";
                }

                foreach (var (bn, tok, sn, sl, hl) in new[]
                {
                    ("skins", skinToken, 0, "涂装", skinLabel),
                    ("chassis", chassisToken, 1, "车体装饰", chassisLabel),
                    ("turret", turretToken, 2, "炮塔装饰", turretLabel),
                })
                {
                    var warn = TryPutSlot(bn, tok, sn, sl, hl);
                    if (warn is not null) result.SkippedReasons.Add(warn);
                    else if (desired.ContainsKey(sn)) result.Applied.Add($"{sl}「{hl ?? tok}」");
                }

                JsonObject vehEntry;
                if (vehiclesObj[entryKey] is JsonObject existing) vehEntry = existing;
                else
                {
                    vehEntry = new JsonObject();
                    vehEntry["slots"] = BuildTeamSlotsForNewVehicle(vehiclesObj, faction);
                    vehiclesObj[entryKey] = vehEntry;
                }

                JsonArray? oldAppearance = vehEntry["appearance"] as JsonArray;
                var newAppearance = new JsonArray();
                foreach (var sn in new[] { 0, 1, 2 })
                {
                    if (!desired.TryGetValue(sn, out var d)) continue;
                    var entry = new JsonObject
                    {
                        ["slot"] = sn,
                        ["value"] = d.Value,
                    };
                    if (!string.IsNullOrEmpty(d.ValueName)) entry["valueName"] = d.ValueName;
                    newAppearance.Add(entry);
                }
                if (oldAppearance is not null)
                {
                    foreach (var node in oldAppearance)
                    {
                        if (node is JsonObject jo)
                        {
                            var s = GetInt(jo["slot"]);
                            if (s is 0 or 1 or 2) continue;
                            newAppearance.Add(node.DeepClone());
                        }
                    }
                }
                if (newAppearance.Count > 0) vehEntry["appearance"] = newAppearance;
                else vehEntry.Remove("appearance");

                if (specSelection is not null && isV3)
                {
                    var tArr = new JsonArray();
                    foreach (var n in specSelection.OrderBy(n => n.Tier).ThenBy(n => n.Col))
                    {
                        var hex = TalentGuidService.VehicleTalentHex(n.Token);
                        if (hex is null)
                        {
                            result.SkippedReasons.Add($"载具专长「{n.Label}」缺少官方解锁 GUID 对照，已跳过该项。");
                            continue;
                        }
                        tArr.Add(new JsonObject { ["slot"] = n.Tier, ["talent"] = hex });
                    }
                    vehEntry["talents"] = tArr;
                    result.Applied.Add($"载具专长 {tArr.Count} 项");
                }

                result.BackupPath = CreateBackup(path);
                WriteAtomic(path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

                result.VehicleEntryKey = entryKey;
                if (string.IsNullOrWhiteSpace(loadoutsPathOverride))
                    GameLoadoutService.RememberVehicle(entryKey, vehicleId);

                if (result.Applied.Count == 0)
                    result.Applied.Add(defaultsUsed.Count > 0 ? string.Join("、", defaultsUsed) : "外观恢复默认");
                result.Written = true;
                return result;
            }
        }
        catch (Exception ex)
        {
            result.Written = false;
            result.SkippedReasons.Add("写入游戏配装存档时出错：" + ex.Message);
            return result;
        }
    }

    private static bool IsGameRunning()
    {
        try
        {
            var procs = Process.GetProcessesByName("bfv");
            try { return procs.Length > 0; }
            finally { foreach (var p in procs) p.Dispose(); }
        }
        catch
        {
            return false;
        }
    }

    /// <summary>判断某个瞄具（默认或涂装变体）是否能解析出 loadouts.json sights 槽需要的 value（GUID 或编号对）。</summary>
    public static bool CanResolveSightValue(string folder, string relSightPath)
    {
        if (string.IsNullOrWhiteSpace(relSightPath)) return false;
        lock (Sync)
        {
            EnsureTables();
            if (_assetToNum is null || _sightValues is null) return false;
            var full = ((folder ?? "").TrimEnd('/') + "/" + relSightPath.TrimStart('/')).Replace('\\', '/').ToLowerInvariant();
            return _sightValues.ContainsKey(full) || TryFindPartNumber(full, out _)
                   || LoadoutHexIndex.GuidHexForPath(full) is not null;
        }
    }

    private static void EnsureTables()
    {
        if (_assetToNum is not null && _sightValues is not null && _catalogSkins is not null) return;
        try
        {
            var dir = OfflineCompanyPaths.RootDir;
            var mapText = File.ReadAllText(Path.Combine(dir, "loadout_map_final.json"), Encoding.UTF8);
            using (var doc = JsonDocument.Parse(mapText))
            {
                var root = doc.RootElement;
                var rev = new Dictionary<string, ulong>(StringComparer.Ordinal);
                if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in assets.EnumerateObject())
                    {
                        if (prop.Value.ValueKind != JsonValueKind.String) continue;
                        var p = (prop.Value.GetString() ?? "").Replace('\\', '/').ToLowerInvariant();
                        if (p.Length == 0 || rev.ContainsKey(p)) continue;
                        try { rev[p] = Convert.ToUInt64(prop.Name, 16); } catch { /* 忽略非法键 */ }
                    }
                }

                // numbers.name（内部解锁名 = 文件名去掉 _unlock）作为路径查不到时的兜底：
                // 与 assets 交叉验证 5020 条零冲突，可补齐 engravedgold 机匣等漏项；一号多名（歧义）不用于兜底。
                var nameGroups = new Dictionary<string, HashSet<ulong>>(StringComparer.OrdinalIgnoreCase);
                if (root.TryGetProperty("numbers", out var numbers) && numbers.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in numbers.EnumerateObject())
                    {
                        if (prop.Value.ValueKind != JsonValueKind.Object) continue;
                        if (!prop.Value.TryGetProperty("name", out var nameEl) || nameEl.ValueKind != JsonValueKind.String) continue;
                        var name = (nameEl.GetString() ?? "").Trim().ToLowerInvariant();
                        if (name.Length == 0) continue;
                        try
                        {
                            var n = Convert.ToUInt64(prop.Name, 16);
                            if (!nameGroups.TryGetValue(name, out var set)) { set = []; nameGroups[name] = set; }
                            set.Add(n);
                        }
                        catch { }
                    }
                }
                var uniqueNameToNum = new Dictionary<string, ulong>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in nameGroups)
                    if (kv.Value.Count == 1) uniqueNameToNum[kv.Key] = kv.Value.First();

                _uniquePartNameToNum = uniqueNameToNum;
                _assetToNum = rev;
            }

            var sights = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            using (var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "loadout_sight_values.json"), Encoding.UTF8)))
            {
                if (doc.RootElement.TryGetProperty("sightValues", out var sv) && sv.ValueKind == JsonValueKind.Object)
                    foreach (var prop in sv.EnumerateObject())
                        if (prop.Value.ValueKind == JsonValueKind.String)
                            sights[prop.Name.ToLowerInvariant()] = prop.Value.GetString()!;
            }
            _sightValues = sights;

            var skinsMap = new Dictionary<string, Dictionary<string, Dictionary<string, string>>>(StringComparer.OrdinalIgnoreCase);
            using (var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "loadout_weapon_catalog.json"), Encoding.UTF8)))
            {
                if (doc.RootElement.TryGetProperty("catalog", out var catalog) && catalog.ValueKind == JsonValueKind.Object)
                {
                    foreach (var entry in catalog.EnumerateObject())
                    {
                        var skinDict = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
                        if (entry.Value.ValueKind == JsonValueKind.Object
                            && entry.Value.TryGetProperty("skins", out var skins) && skins.ValueKind == JsonValueKind.Object)
                        {
                            foreach (var sk in skins.EnumerateObject())
                            {
                                var parts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                                if (sk.Value.ValueKind == JsonValueKind.Object)
                                    foreach (var part in sk.Value.EnumerateObject())
                                        if (part.Value.ValueKind == JsonValueKind.String)
                                            parts[part.Name] = part.Value.GetString()!;
                                skinDict[sk.Name] = parts;
                            }
                        }
                        skinsMap[entry.Name] = skinDict;
                    }
                }
            }
            _catalogSkins = skinsMap;
            _tablesError = null;
        }
        catch (Exception ex)
        {
            _assetToNum = null;
            _sightValues = null;
            _catalogSkins = null;
            _tablesError = ex.Message;
        }
    }

    private static Dictionary<string, ulong>? _uniquePartNameToNum;

    private static bool TryFindPartNumber(string fullAssetPath, out ulong num)
    {
        num = 0;
        if (_assetToNum is null) return false;
        if (_assetToNum.TryGetValue(fullAssetPath.ToLowerInvariant(), out num)) return true;
        if (_uniquePartNameToNum is null) return false;
        var file = fullAssetPath.Replace('\\', '/').Split('/')[^1];
        var baseName = file.EndsWith("_unlock", StringComparison.OrdinalIgnoreCase) ? file[..^7] : file;
        return _uniquePartNameToNum.TryGetValue(baseName, out num);
    }

    private static string? ResolveCatalogKey(
        string folder,
        OfflineWeaponInfo? weaponInfo,
        Dictionary<string, Dictionary<string, Dictionary<string, string>>> catalog)
    {
        if (!string.IsNullOrWhiteSpace(weaponInfo?.Wkey) && catalog.ContainsKey(weaponInfo.Wkey))
            return weaponInfo.Wkey.ToLowerInvariant();
        var segs = folder.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var lastTwo = segs.Length >= 2 ? (segs[^2] + "/" + segs[^1]).ToLowerInvariant() : folder.ToLowerInvariant();
        if (catalog.ContainsKey(lastTwo)) return lastTwo;
        if (!string.IsNullOrWhiteSpace(weaponInfo?.Wkey) && catalog.ContainsKey(weaponInfo.Wkey))
            return weaponInfo.Wkey.ToLowerInvariant();
        return null;
    }

    private static bool TryGetInsensitive<T>(Dictionary<string, T> dict, string key, out T value) =>
        dict.TryGetValue(key, out value!);

    private static string NonPrimarySlotLabel(string bflKey) => bflKey switch
    {
        "1" => "副武器",
        "2" => "配备1",
        "5" => "配备2",
        "6" => "手雷",
        "7" => "近战武器",
        _ => "槽位 " + bflKey,
    };

    private static string OptionLabelFor(OfflineKitInfo? kitInfo, string bflKey, string assetPath)
    {
        var hit = kitInfo?.Weapons.GetValueOrDefault(bflKey)
            ?.FirstOrDefault(w => string.Equals(w.Name.Replace('\\', '/'), assetPath, StringComparison.OrdinalIgnoreCase));
        return hit?.Label ?? assetPath.Split('/')[^1];
    }

    private static bool IsDefaultRel(string rel) => rel.TrimStart().StartsWith("default/", StringComparison.OrdinalIgnoreCase);

    private static string? MapPartKeyToSlotName(string partKey)
    {
        return partKey.Trim().ToLowerInvariant() switch
        {
            "foregrip" or "grip" => "grip",
            "receiver" => "receiver",
            "stock" => "stock",
            "barrel" => "barrel",
            "muzzle" => "muzzle",
            "magazine" => "magazine",
            _ => null,
        };
    }

    private static (int Slot, string SlotName) SlotInfoFor(string slotName)
    {
        foreach (var (sn, num) in KnownSkinSlotsOrder)
            if (sn.Equals(slotName, StringComparison.OrdinalIgnoreCase)) return (num, sn);
        return (0, slotName);
    }

    private static bool TryResolveKitEntryKey(
        JsonObject loadouts,
        string kitKey,
        bool isV3,
        out string entryKey,
        out bool canCreate,
        out string? createKitPath)
    {
        entryKey = "";
        canCreate = false;
        createKitPath = null;

        // 候选按优先级排列：1) loadouts 里 kit 末段匹配；2) AlliedMedic_Base 特判；3) 内置 13 编号；4) 已学习映射。
        var candidates = new List<(string Key, bool CreateAllowed, string? KitPath)>();

        foreach (var prop in loadouts)
        {
            if (prop.Value is not JsonObject obj) continue;
            var kitPath = obj["kit"]?.GetValue<string>();
            if (!string.IsNullOrWhiteSpace(kitPath))
            {
                var last = kitPath.Replace('\\', '/').TrimEnd('/').Split('/')[^1];
                if (last.Equals(kitKey, StringComparison.OrdinalIgnoreCase))
                    candidates.Add((prop.Key, false, null));
            }
            else if (LoadoutHexIndex.KitKeyMatches(prop.Key, kitKey))
            {
                // TONGA 1.0.3+ 不再写 kit 字段，按条目编号反查兵种匹配。
                candidates.Add((prop.Key, false, null));
            }
        }

        if (isV3)
        {
            var v3KitHex = LoadoutHexIndex.KitGuidHexFor(kitKey);
            if (!string.IsNullOrEmpty(v3KitHex))
                candidates.Add((v3KitHex, true, "Gameplay/Kits/CombatRoles/" + kitKey));
        }

        if (kitKey.Equals("AlliedMedic_Base", StringComparison.OrdinalIgnoreCase))
            candidates.Add((NumKey(0x1358), true, "Gameplay/Kits/CombatRoles/AlliedMedic_Base"));

        if (KnownKitNumbers.TryGetValue(kitKey, out var hex)
            && ulong.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var kn))
            candidates.Add((NumKey(kn), true, "Gameplay/Kits/CombatRoles/" + kitKey));

        foreach (var learnedKey in ReadLearnedKitKeys(kitKey))
            candidates.Add((learnedKey, true, "Gameplay/Kits/CombatRoles/" + kitKey));

        // 优先选存档里已经存在的条目（最可靠，不认错人）。
        foreach (var c in candidates)
        {
            if (loadouts.ContainsKey(c.Key))
            {
                entryKey = c.Key;
                canCreate = c.CreateAllowed;
                createKitPath = c.KitPath;
                return true;
            }
        }
        // 其次在已知编号候选里允许新建最小条目。
        foreach (var c in candidates)
        {
            if (c.CreateAllowed)
            {
                entryKey = c.Key;
                canCreate = true;
                createKitPath = c.KitPath;
                return true;
            }
        }
        return false;
    }

    private static IEnumerable<string> ReadLearnedKitKeys(string kitKey)
    {
        try
        {
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "BFL", "game_loadout_map.json");
            if (!File.Exists(path)) return [];
            using var doc = JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8));
            if (!doc.RootElement.TryGetProperty("kits", out var kits) || kits.ValueKind != JsonValueKind.Object) return [];
            var list = new List<string>();
            foreach (var prop in kits.EnumerateObject())
            {
                if (prop.Value.ValueKind != JsonValueKind.String) continue;
                if (!string.Equals(prop.Value.GetString(), kitKey, StringComparison.OrdinalIgnoreCase)) continue;
                var k = prop.Name.Replace("-", "").Trim().ToLowerInvariant();
                if (k.Length == 32) list.Add(k);
            }
            return list;
        }
        catch
        {
            return [];
        }
    }

    private static string CreateBackup(string sourcePath)
    {
        var dir = LoadoutPresetService.BackupDirectory;
        Directory.CreateDirectory(dir);
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
        var dest = Path.Combine(dir, $"loadouts-{stamp}-before-save.json");
        File.Copy(sourcePath, dest, true);
        foreach (var old in Directory.GetFiles(dir, "loadouts-*.json")
                     .OrderByDescending(File.GetLastWriteTimeUtc).Skip(20))
        {
            try { File.Delete(old); } catch { /* 忽略占用 */ }
        }
        return dest;
    }

    private static void WriteAtomic(string path, string content)
    {
        var tmp = path + ".bfl.tmp";
        File.WriteAllText(tmp, content, new UTF8Encoding(false));
        File.Move(tmp, path, true);
    }

    private static string NumKey(ulong n)
    {
        var b = new byte[16];
        BitConverter.GetBytes(n).CopyTo(b, 0);
        BitConverter.GetBytes(n + 1).CopyTo(b, 8);
        return Convert.ToHexString(b).ToLowerInvariant();
    }

    private static int GetInt(JsonNode? node)
    {
        if (node is null) return -1;
        try { return node.GetValue<int>(); } catch { return -1; }
    }
}
