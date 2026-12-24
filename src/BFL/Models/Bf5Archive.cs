namespace BFL.Models;

public enum Bf5ItemCategory
{
    Weapon,
    Vehicle,
    Combat,
}

/// <summary>BF5 离线连队单条精通度记录，由 mastery.txt 只读汇总而来。</summary>
public sealed record Bf5MasteryItem(
    string RawKey,
    string DisplayName,
    Bf5ItemCategory Category,
    int Kills,
    int Headshots,
    double HeadshotRate,
    int Rank,
    int MaxRank,
    string RankLabel,
    double ProgressPct,
    int NextRankKills);

/// <summary>单个玩家的战绩与精通度摘要。</summary>
public sealed record Bf5PlayerStats(
    string Name,
    int TotalKills,
    int TotalHeadshots,
    double HeadshotRate,
    int WeaponKills,
    int VehicleKills,
    int CombatKills,
    int KitCount,
    IReadOnlyList<Bf5MasteryItem> Items);

/// <summary>BF5 离线连队档案只读快照。</summary>
public sealed record Bf5ArchiveSnapshot(
    string DataDirectory,
    string? StatusPlayer,
    string? StatusVersion,
    string? StatusMap,
    DateTime? MasteryModifiedAt,
    DateTime? PresetModifiedAt,
    bool HasMastery,
    bool HasPreset,
    IReadOnlyList<Bf5PlayerStats> Players);
