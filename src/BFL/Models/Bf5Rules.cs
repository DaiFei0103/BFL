namespace BFL.Models;

public enum Bf5RuleGroup
{
    /// <summary>高级（开关）。</summary>
    Misc,
    /// <summary>规则（倍率滑杆）。</summary>
    Scale,
    Weapons,
    Vehicles,
    Kits,
}

public enum Bf5RuleKind
{
    Toggle,
    Scale,
}

/// <summary>
/// 一条 BF5 服务器规则：界面中文名 ↔ 引擎设置名（写入 serversettings 用）↔ 默认值。
/// 引擎设置名来自 DISPATCH 内置映射表并经实机写入验证（BFServer.EnableAlwaysFog）。
/// </summary>
public sealed record Bf5RuleDefinition(
    string Key,
    string InternalName,
    string Label,
    Bf5RuleGroup Group,
    Bf5RuleKind Kind,
    bool DefaultToggle = false,
    double DefaultScale = 1.0,
    bool Inverted = false,
    double Min = 0.5,
    double Max = 2.0,
    double Step = 0.05,
    bool NextRound = false)
{
    /// <summary>界面值 → 写入 serversettings 的取值文本。</summary>
    public string ToWireValue(bool toggle) => (Inverted ? !toggle : toggle) ? "true" : "false";

    public string ToWireValue(double scale) => scale.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>
/// BF5 服务器规则（可写入项 40 = 18 开关 + 5 倍率 + 10 武器 + 2 载具 + 5 兵种）。
/// 「禁用观战延迟」(SyncedGame.SpectatorDelay) 经实测控制台拒绝写入（true/false 均失败），已从目录移除。
/// 中文名取自 DISPATCH 中文语言包；默认值取自实测 mainsettings 快照。
/// </summary>
public static class Bf5RulesCatalog
{
    public static IReadOnlyList<Bf5RuleDefinition> Rules { get; } =
    [
        // ---- 高级（misc）18 项（已移除不可写的「禁用观战延迟」） ----
        new("minimap spotting", "SyncedBFSettings.EnableMinimapSpotting", "小地图标记", Bf5RuleGroup.Misc, Bf5RuleKind.Toggle, true),
        new("nametags", "SyncedBFSettings.EnableNameTag", "名称标签", Bf5RuleGroup.Misc, Bf5RuleKind.Toggle, true),
        new("hud", "SyncedBFSettings.NoHud", "HUD", Bf5RuleGroup.Misc, Bf5RuleKind.Toggle, true, Inverted: true),
        new("3d spotting", "SyncedBFSettings.Enable3dSpotting", "3D 标记", Bf5RuleGroup.Misc, Bf5RuleKind.Toggle, true),
        new("unlimited magazines", "Game.HasUnlimitedMags", "无限弹匣", Bf5RuleGroup.Misc, Bf5RuleKind.Toggle, false),
        new("aim assist slowdown", "SyncedSoldierSettings.AimAssistSlowdownEnabled", "瞄准辅助减速", Bf5RuleGroup.Misc, Bf5RuleKind.Toggle, true),
        new("always fog", "BFServer.EnableAlwaysFog", "始终有雾", Bf5RuleGroup.Misc, Bf5RuleKind.Toggle, false),
        new("friendly fire", "SyncedGame.EnableFriendlyFire", "友军伤害", Bf5RuleGroup.Misc, Bf5RuleKind.Toggle, false),
        new("kill cam", "BFServer.EnableKillCam", "击杀镜头", Bf5RuleGroup.Misc, Bf5RuleKind.Toggle, true),
        new("only squad leader spawn", "SyncedBFSettings.OnlySquadLeaderSpawn", "仅在小队长处重生", Bf5RuleGroup.Misc, Bf5RuleKind.Toggle, false),
        new("disable pre-round", "Game.DisablePreRound", "禁用预备回合", Bf5RuleGroup.Misc, Bf5RuleKind.Toggle, false),
        new("map voting", "SyncedBFSettings.EnableMapVoting", "地图投票", Bf5RuleGroup.Misc, Bf5RuleKind.Toggle, false),
        new("disable team balancer", "BFServer.AutoBalance", "禁用队伍平衡", Bf5RuleGroup.Misc, Bf5RuleKind.Toggle, true),
        new("regenerate health", "SyncedGame.EnableRegenerateHealth", "生命恢复", Bf5RuleGroup.Misc, Bf5RuleKind.Toggle, true),
        new("vehicle 3p camera", "SyncedGame.Enable3PVehicleCamera", "载具第三人称", Bf5RuleGroup.Misc, Bf5RuleKind.Toggle, true),
        new("latency lock", "SyncedGame.LockLatency", "延迟锁定", Bf5RuleGroup.Misc, Bf5RuleKind.Toggle, false),
        new("behemoths", "BFServer.BehemothsEnabled", "巨兽", Bf5RuleGroup.Misc, Bf5RuleKind.Toggle, true),
        new("reload full mags", "SyncedGame.ForceReloadWholeMags", "整弹匣装填", Bf5RuleGroup.Misc, Bf5RuleKind.Toggle, false),

        // ---- 规则（scales）5 项 ----
        new("vehicle respawn time", "Server.VehicleRespawnTimeScale", "载具重生时间", Bf5RuleGroup.Scale, Bf5RuleKind.Scale, DefaultScale: 1.0, Min: 0.5, Max: 2.0),
        new("round time limit", "SyncedBFSettings.RoundTimeLimit", "回合时间", Bf5RuleGroup.Scale, Bf5RuleKind.Scale, DefaultScale: 0.0, Min: 0.0, Max: 5.0, Step: 0.05, NextRound: true),
        new("bullet damage", "SyncedGame.BulletDamageModifier", "子弹伤害", Bf5RuleGroup.Scale, Bf5RuleKind.Scale, DefaultScale: 1.0, Min: 0.5, Max: 2.0),
        new("ticket count", "SyncedBFSettings.TicketCountScale", "票数", Bf5RuleGroup.Scale, Bf5RuleKind.Scale, DefaultScale: 1.0, Min: 0.5, Max: 2.0, NextRound: true),
        new("respawn time", "Server.SoldierRespawnTimeScale", "重生时间", Bf5RuleGroup.Scale, Bf5RuleKind.Scale, DefaultScale: 1.0, Min: 0.5, Max: 2.0),

        // ---- 武器（weapons）10 项 ----
        new("melee", "SyncedBFSettings.EnableMeleeWeapons", "近战", Bf5RuleGroup.Weapons, Bf5RuleKind.Toggle, true),
        new("handgun", "SyncedBFSettings.EnableHandguns", "手枪", Bf5RuleGroup.Weapons, Bf5RuleKind.Toggle, true),
        new("class gadgets", "SyncedBFSettings.EnableGadgets", "兵种装备", Bf5RuleGroup.Weapons, Bf5RuleKind.Toggle, true),
        new("standard issue rifles", "SyncedBFSettings.EnableWeaponsForAll", "制式步枪", Bf5RuleGroup.Weapons, Bf5RuleKind.Toggle, false),
        new("lmg", "SyncedBFSettings.EnableLightMachineGun", "轻机枪", Bf5RuleGroup.Weapons, Bf5RuleKind.Toggle, true),
        new("self-loading rifles", "SyncedBFSettings.EnableSemiAutoRifle", "半自动步枪", Bf5RuleGroup.Weapons, Bf5RuleKind.Toggle, true),
        new("shotgun", "SyncedBFSettings.EnableShotguns", "霰弹枪", Bf5RuleGroup.Weapons, Bf5RuleKind.Toggle, true),
        new("smg", "SyncedBFSettings.EnableSubMachineGun", "冲锋枪", Bf5RuleGroup.Weapons, Bf5RuleKind.Toggle, true),
        new("explosives", "SyncedBFSettings.EnableExplosives", "爆炸物", Bf5RuleGroup.Weapons, Bf5RuleKind.Toggle, true),
        new("single-action rifles", "SyncedBFSettings.EnableSingleActionRifle", "栓动步枪", Bf5RuleGroup.Weapons, Bf5RuleKind.Toggle, true),

        // ---- 载具（vehicles）2 项 ----
        new("land vehicles", "SyncedBFSettings.EnableLandVehicles", "地面载具", Bf5RuleGroup.Vehicles, Bf5RuleKind.Toggle, true),
        new("air vehicles", "SyncedBFSettings.EnableAirVehicles", "空中载具", Bf5RuleGroup.Vehicles, Bf5RuleKind.Toggle, true),

        // ---- 兵种（kits）5 项 ----
        new("elite classes", "BFServer.EliteKitEnabled", "精英兵种", Bf5RuleGroup.Kits, Bf5RuleKind.Toggle, true),
        new("scouts", "SyncedBFSettings.Kit1Enabled", "侦察兵", Bf5RuleGroup.Kits, Bf5RuleKind.Toggle, true),
        new("support", "SyncedBFSettings.Kit2Enabled", "支援兵", Bf5RuleGroup.Kits, Bf5RuleKind.Toggle, true),
        new("assault", "SyncedBFSettings.Kit3Enabled", "突击兵", Bf5RuleGroup.Kits, Bf5RuleKind.Toggle, true),
        new("medic", "SyncedBFSettings.Kit4Enabled", "医疗兵", Bf5RuleGroup.Kits, Bf5RuleKind.Toggle, true),
    ];

    public static string GroupTitle(Bf5RuleGroup group) => group switch
    {
        Bf5RuleGroup.Misc => "高级",
        Bf5RuleGroup.Scale => "规则",
        Bf5RuleGroup.Weapons => "武器",
        Bf5RuleGroup.Vehicles => "载具",
        Bf5RuleGroup.Kits => "兵种",
        _ => group.ToString(),
    };

    public static IEnumerable<Bf5RuleDefinition> ByGroup(Bf5RuleGroup group) => Rules.Where(r => r.Group == group);
}
