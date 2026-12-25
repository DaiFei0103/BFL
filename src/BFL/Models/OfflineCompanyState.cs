using System.Text.Json.Serialization;

namespace BFL.Models;

/// <summary>
/// 本机「战地 5 离线连队」工作台 /api/state 的只读快照模型。
/// BFL 只读取该本地接口用于渲染目录与当前预设；写入由 LoadoutPresetService 直接原子写 preset.txt 等文本完成。
/// </summary>
public sealed class OfflineCompanyState
{
    [JsonPropertyName("version")] public string Version { get; set; } = "";
    [JsonPropertyName("player")] public string Player { get; set; } = "";
    [JsonPropertyName("status")] public OfflineLiveStatus Status { get; set; } = new();
    [JsonPropertyName("activeMods")] public Dictionary<string, object> ActiveMods { get; set; } = new();
    [JsonPropertyName("mapsSeen")] public List<OfflineMapInfo> MapsSeen { get; set; } = [];
    [JsonPropertyName("lastMapZh")] public string LastMapZh { get; set; } = "";
    [JsonPropertyName("kits")] public List<OfflineKitInfo> Kits { get; set; } = [];
    [JsonPropertyName("weaponsCatalog")] public Dictionary<string, OfflineWeaponInfo> WeaponsCatalog { get; set; } = new();
    [JsonPropertyName("characters")] public Dictionary<string, OfflineCharacterSlots> Characters { get; set; } = new();
    [JsonPropertyName("vehicles")] public List<OfflineVehicleInfo> Vehicles { get; set; } = [];
    [JsonPropertyName("presets")] public Dictionary<string, OfflineKitPreset> Presets { get; set; } = new();
    [JsonPropertyName("vehiclePresets")] public Dictionary<string, List<string>> VehiclePresets { get; set; } = new();
    [JsonPropertyName("weaponSlotZh")] public Dictionary<string, string> WeaponSlotZh { get; set; } = new();
}

public sealed class OfflineLiveStatus
{
    [JsonPropertyName("running")] public bool Running { get; set; }
    [JsonPropertyName("mapZh")] public string MapZh { get; set; } = "";
    [JsonPropertyName("kit")] public string Kit { get; set; } = "";
}

public sealed class OfflineMapInfo
{
    [JsonPropertyName("raw")] public string Raw { get; set; } = "";
    [JsonPropertyName("zh")] public string Zh { get; set; } = "";
}

public sealed class OfflineKitMeta
{
    [JsonPropertyName("faction")] public string Faction { get; set; } = "";
    [JsonPropertyName("factionZh")] public string FactionZh { get; set; } = "";
    [JsonPropertyName("class")] public string Class { get; set; } = "";
    [JsonPropertyName("classZh")] public string ClassZh { get; set; } = "";
    [JsonPropertyName("isRole2")] public bool IsRole2 { get; set; }
    [JsonPropertyName("roleZh")] public string RoleZh { get; set; } = "";
    [JsonPropertyName("label")] public string Label { get; set; } = "";
}

public sealed class OfflineKitInfo
{
    [JsonPropertyName("key")] public string Key { get; set; } = "";
    [JsonPropertyName("meta")] public OfflineKitMeta Meta { get; set; } = new();
    [JsonPropertyName("weapons")] public Dictionary<string, List<OfflineWeaponRef>> Weapons { get; set; } = new();
    [JsonPropertyName("characters")] public List<OfflineCharacterRef> Characters { get; set; } = [];
}

public sealed class OfflineWeaponRef
{
    [JsonPropertyName("id")] public int Id { get; set; }
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("short")] public string Short { get; set; } = "";
    [JsonPropertyName("label")] public string Label { get; set; } = "";
    [JsonPropertyName("imageUrl")] public string? ImageUrl { get; set; }
}

public sealed class OfflineWeaponStats
{
    [JsonPropertyName("damage")] public double Damage { get; set; }
    [JsonPropertyName("accuracy")] public double Accuracy { get; set; }
    [JsonPropertyName("hipFire")] public double HipFire { get; set; }
    [JsonPropertyName("control")] public double Control { get; set; }
    [JsonPropertyName("rpm")] public double Rpm { get; set; }
    [JsonPropertyName("ammoMag")] public double AmmoMag { get; set; }
    [JsonPropertyName("ammoTotal")] public double AmmoTotal { get; set; }
}

public sealed class OfflineWeaponInfo
{
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("short")] public string Short { get; set; } = "";
    [JsonPropertyName("wkey")] public string Wkey { get; set; } = "";
    [JsonPropertyName("label")] public string Label { get; set; } = "";
    [JsonPropertyName("desc")] public string Desc { get; set; } = "";
    [JsonPropertyName("imageUrl")] public string? ImageUrl { get; set; }
    [JsonPropertyName("isBoltAction")] public bool IsBoltAction { get; set; }
    [JsonPropertyName("stats")] public OfflineWeaponStats? Stats { get; set; }
    [JsonPropertyName("sightsLoaded")] public int SightsLoaded { get; set; }
    [JsonPropertyName("sights")] public List<OfflineSightInfo> Sights { get; set; } = [];
    [JsonPropertyName("skins")] public List<OfflineSkinInfo> Skins { get; set; } = [];
    [JsonPropertyName("partSlots")] public List<OfflinePartSlotInfo> PartSlots { get; set; } = [];
    [JsonPropertyName("specTree")] public List<OfflineSpecNode> SpecTree { get; set; } = [];
}

public sealed class OfflineSightInfo
{
    [JsonPropertyName("rel")] public string Rel { get; set; } = "";
    [JsonPropertyName("short")] public string Short { get; set; } = "";
    [JsonPropertyName("label")] public string Label { get; set; } = "";
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("zoom")] public string Zoom { get; set; } = "";
    [JsonPropertyName("desc")] public string Desc { get; set; } = "";
    [JsonPropertyName("reticleUrl")] public string? ReticleUrl { get; set; }
    [JsonPropertyName("loaded")] public bool Loaded { get; set; } = true;
}

public sealed class OfflineSkinInfo
{
    [JsonPropertyName("key")] public string Key { get; set; } = "";
    [JsonPropertyName("label")] public string Label { get; set; } = "";
    [JsonPropertyName("imageUrl")] public string? ImageUrl { get; set; }
}

public sealed class OfflinePartSlotInfo
{
    [JsonPropertyName("slot")] public string Slot { get; set; } = "";
    [JsonPropertyName("labelZh")] public string LabelZh { get; set; } = "";
    [JsonPropertyName("options")] public List<OfflinePartOption> Options { get; set; } = [];
}

public sealed class OfflinePartOption
{
    [JsonPropertyName("rel")] public string Rel { get; set; } = "";
    [JsonPropertyName("label")] public string Label { get; set; } = "";
}

public sealed class OfflineSpecNode
{
    [JsonPropertyName("index")] public int Index { get; set; }
    [JsonPropertyName("tier")] public int Tier { get; set; }
    [JsonPropertyName("col")] public int Col { get; set; }
    [JsonPropertyName("parents")] public List<int> Parents { get; set; } = [];
    [JsonPropertyName("unlockGuid")] public string UnlockGuid { get; set; } = "";
    [JsonPropertyName("unlockPath")] public string UnlockPath { get; set; } = "";
    [JsonPropertyName("token")] public string Token { get; set; } = "";
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("desc")] public string Desc { get; set; } = "";
    [JsonPropertyName("imageUrl")] public string? ImageUrl { get; set; }
    [JsonPropertyName("modifiers")] public List<OfflineSpecModifier> Modifiers { get; set; } = [];
}

public sealed class OfflineSpecModifier
{
    [JsonPropertyName("statName")] public string StatName { get; set; } = "";
    [JsonPropertyName("op")] public string Op { get; set; } = "";
    [JsonPropertyName("value")] public double Value { get; set; }
}

public sealed class OfflineCharacterRef
{
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("label")] public string Label { get; set; } = "";
    [JsonPropertyName("desc")] public string Desc { get; set; } = "";
    [JsonPropertyName("isElite")] public bool IsElite { get; set; }
    [JsonPropertyName("imageUrl")] public string? ImageUrl { get; set; }
    [JsonPropertyName("id")] public int Id { get; set; }
}

public sealed class OfflineCharacterSlots
{
    [JsonPropertyName("slots")] public List<OfflineOutfitSlot> Slots { get; set; } = [];
}

public sealed class OfflineOutfitSlot
{
    [JsonPropertyName("slot")] public int Slot { get; set; }
    [JsonPropertyName("label")] public string Label { get; set; } = "";
    [JsonPropertyName("labelZh")] public string LabelZh { get; set; } = "";
    [JsonPropertyName("items")] public List<OfflineOutfitItem> Items { get; set; } = [];
}

public sealed class OfflineOutfitItem
{
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("label")] public string Label { get; set; } = "";
    [JsonPropertyName("imageUrl")] public string? ImageUrl { get; set; }
    [JsonPropertyName("bgImageUrl")] public string? BgImageUrl { get; set; }
    [JsonPropertyName("rarity")] public string Rarity { get; set; } = "";
    [JsonPropertyName("id")] public int Id { get; set; }
}

public sealed class OfflineKitPreset
{
    [JsonPropertyName("weapons")] public Dictionary<string, string> Weapons { get; set; } = new();
    [JsonPropertyName("sight")] public string? Sight { get; set; }
    [JsonPropertyName("skin")] public string? Skin { get; set; }
    [JsonPropertyName("partSkins")] public Dictionary<string, string> PartSkins { get; set; } = new();
    [JsonPropertyName("specs")] public List<string> Specs { get; set; } = [];
    [JsonPropertyName("char")] public int? Char { get; set; }
    [JsonPropertyName("outfits")] public Dictionary<string, int> Outfits { get; set; } = new();

    public OfflineKitPreset Clone() => new()
    {
        Weapons = new Dictionary<string, string>(Weapons, StringComparer.Ordinal),
        Sight = Sight,
        Skin = Skin,
        PartSkins = new Dictionary<string, string>(PartSkins, StringComparer.Ordinal),
        Specs = [.. Specs],
        Char = Char,
        Outfits = new Dictionary<string, int>(Outfits, StringComparer.Ordinal),
    };
}

public sealed class OfflineVehicleInfo
{
    [JsonPropertyName("key")] public string Key { get; set; } = "";
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("faction")] public string Faction { get; set; } = "";
    [JsonPropertyName("factionZh")] public string FactionZh { get; set; } = "";
    [JsonPropertyName("category")] public string Category { get; set; } = "";
    [JsonPropertyName("categoryZh")] public string CategoryZh { get; set; } = "";
    [JsonPropertyName("label")] public string Label { get; set; } = "";
    [JsonPropertyName("desc")] public string Desc { get; set; } = "";
    [JsonPropertyName("imageUrl")] public string? ImageUrl { get; set; }
    [JsonPropertyName("stats")] public OfflineVehicleStats? Stats { get; set; }
    [JsonPropertyName("variants")] public List<OfflineVehicleVariant> Variants { get; set; } = [];
    [JsonPropertyName("onCurrentMap")] public bool OnCurrentMap { get; set; }
    [JsonPropertyName("chassisDressings")] public List<OfflineVehicleDressing> ChassisDressings { get; set; } = [];
    [JsonPropertyName("turretDressings")] public List<OfflineVehicleDressing> TurretDressings { get; set; } = [];
    [JsonPropertyName("skins")] public List<OfflineVehicleDressing> Skins { get; set; } = [];
}

public sealed class OfflineVehicleStats
{
    [JsonPropertyName("acceleration")] public double Acceleration { get; set; }
    [JsonPropertyName("defense")] public double Defense { get; set; }
    [JsonPropertyName("offense")] public double Offense { get; set; }
    [JsonPropertyName("seats")] public double Seats { get; set; }
}

public sealed class OfflineVehicleVariant
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("label")] public string Label { get; set; } = "";
    [JsonPropertyName("asset")] public string Asset { get; set; } = "";
    [JsonPropertyName("slots")] public List<OfflineVehicleSlot> Slots { get; set; } = [];
    [JsonPropertyName("specTree")] public OfflineVehicleSpecTree? SpecTree { get; set; }
}

public sealed class OfflineVehicleSpecTree
{
    [JsonPropertyName("tiers")] public int Tiers { get; set; } = 4;
    [JsonPropertyName("nodes")] public List<OfflineVehicleSpecNode> Nodes { get; set; } = [];
}

public sealed class OfflineVehicleSpecNode
{
    [JsonPropertyName("index")] public int Index { get; set; }
    [JsonPropertyName("tier")] public int Tier { get; set; }
    [JsonPropertyName("col")] public int Col { get; set; }
    [JsonPropertyName("parents")] public List<int> Parents { get; set; } = [];
    [JsonPropertyName("token")] public string Token { get; set; } = "";
    [JsonPropertyName("slot")] public string Slot { get; set; } = "";
    [JsonPropertyName("label")] public string Label { get; set; } = "";
    [JsonPropertyName("desc")] public string Desc { get; set; } = "";
    [JsonPropertyName("imageUrl")] public string? ImageUrl { get; set; }
    [JsonPropertyName("bundled")] public List<string> Bundled { get; set; } = [];
}

public sealed class OfflineVehicleSlot
{
    [JsonPropertyName("slot")] public string Slot { get; set; } = "";
    [JsonPropertyName("title")] public string Title { get; set; } = "";
    [JsonPropertyName("hint")] public string Hint { get; set; } = "";
    [JsonPropertyName("allowNone")] public bool AllowNone { get; set; }
    [JsonPropertyName("defaultToken")] public string? DefaultToken { get; set; }
    [JsonPropertyName("items")] public List<OfflineVehicleAccessory> Items { get; set; } = [];
}

public sealed class OfflineVehicleAccessory
{
    [JsonPropertyName("token")] public string Token { get; set; } = "";
    [JsonPropertyName("label")] public string Label { get; set; } = "";
    [JsonPropertyName("desc")] public string Desc { get; set; } = "";
    [JsonPropertyName("imageUrl")] public string? ImageUrl { get; set; }
    [JsonPropertyName("bundled")] public List<string> Bundled { get; set; } = [];
    [JsonPropertyName("legacyTokens")] public List<string> LegacyTokens { get; set; } = [];
}

public sealed class OfflineVehicleDressing
{
    [JsonPropertyName("token")] public string Token { get; set; } = "";
    [JsonPropertyName("label")] public string Label { get; set; } = "";
    [JsonPropertyName("imageUrl")] public string? ImageUrl { get; set; }
    [JsonPropertyName("isDefault")] public bool IsDefault { get; set; }
}
