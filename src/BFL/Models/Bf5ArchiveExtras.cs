namespace BFL.Models;

/// <summary>BF5 单个配装槽位的武器/配备信息，来自 preset.txt 只读汇总。</summary>
public sealed record Bf5KitSlot(
    int Slot,
    string SlotName,
    string WeaponKey,
    string DisplayName,
    string Sight,
    string Skin,
    IReadOnlyList<string> Specializations);

/// <summary>BF5 一套兵种配装（含阵营、兵种、战斗角色与武器槽位）。</summary>
public sealed record Bf5KitInfo(
    string Player,
    string Key,
    string Faction,
    string ClassName,
    string CombatRole,
    string Skin,
    string? CombatRoleNumber,
    IReadOnlyList<Bf5KitSlot> Slots);

/// <summary>由真实数据汇总出的成绩条目，不虚构游戏内不存在的勋章；Ratio 为该条目自身口径的百分比。</summary>
public sealed record Bf5HonourItem(
    string Title,
    string Detail,
    string Badge,
    int Value,
    double Ratio);
