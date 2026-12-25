namespace BFL.Models;

/// <summary>官方专精修正项，来自 official_db.json 中的 modifiers。</summary>
public sealed record OfficialStatModifier(
    string UnlockGuid,
    string StatName,
    string Op,
    double Value);

/// <summary>官方 4 层专精树节点（只读）。</summary>
public sealed record OfficialSpecNode(
    int Index,
    int Tier,
    int Col,
    IReadOnlyList<int> Parents,
    string UnlockGuid,
    string DebugId,
    string DisplayName,
    string Description);

/// <summary>官方武器基础数值。</summary>
public sealed record OfficialWeaponStats(
    double Damage,
    double Accuracy,
    double HipFire,
    double Control,
    double Rpm,
    double AmmoMag,
    double AmmoTotal,
    IReadOnlyList<OfficialStatModifier> Modifiers);

/// <summary>按专精预览计算后的武器数值。</summary>
public sealed record OfficialEffectiveStats(
    double Damage,
    double Accuracy,
    double HipFire,
    double Control,
    double Rpm,
    double AmmoMag,
    double AmmoTotal,
    double DamageDelta,
    double AccuracyDelta,
    double HipFireDelta,
    double ControlDelta,
    double RpmDelta,
    double AmmoMagDelta);

/// <summary>官方武器详情：中文名、描述、属性与专精树。</summary>
public sealed record OfficialWeaponInfo(
    string Key,
    string DisplayName,
    string Description,
    OfficialWeaponStats? Stats,
    IReadOnlyList<OfficialSpecNode> SpecTree);

/// <summary>官方载具属性。</summary>
public sealed record OfficialVehicleInfo(
    string DisplayName,
    string Description,
    int Acceleration,
    int Defense,
    int Offense,
    int Seats);

/// <summary>只读官方资料库快照，按路径缓存。</summary>
public sealed record OfficialCatalog(
    IReadOnlyDictionary<string, OfficialWeaponInfo> Weapons,
    IReadOnlyDictionary<string, OfficialVehicleInfo> Vehicles,
    string SourcePath);
