using System.Globalization;
using BFL.Services;

namespace BFL.Models;

/// <summary>BF1 离线统计库中的账户记录。</summary>
public sealed record Bf1Account(string Identity, string Name);

/// <summary>BF1 单场对局记录（来自 rounds 表）。</summary>
public sealed record Bf1Round(
    string Level,
    string Mode,
    int Kills,
    int Deaths,
    int Score,
    double Seconds,
    double InitialXp,
    double FinalXp,
    bool Winner,
    bool Completed)
{
    /// <summary>中文地图名（由 level 末段转译，未收录时回退为关卡短名）。</summary>
    public string MapName => Bf1ArchiveNames.Map(Level);

    /// <summary>中文模式名（由 mode 转译，未收录时去掉末尾编号）。</summary>
    public string ModeName => Bf1ArchiveNames.Mode(Mode);
}

/// <summary>
/// 由原生统计键派生的具名数值项：Code 为存档原始标识，Label 为中文显示名（具体型号或中文类别），
/// Kind 为中文类别，Specific 表示是否定位到具体型号；原码始终保留在 ToolTip 与详情里以便溯源。
/// </summary>
public sealed record Bf1NamedValue(
    string Code,
    string Label,
    double Value,
    string? ToolTip = null,
    string? Kind = null,
    bool Specific = false);

/// <summary>BF1 awards 表中的真实嘉奖条目。</summary>
public sealed record Bf1AwardItem(
    string Code,
    int GroupId,
    int Count,
    double Score,
    long NativeTotal);

/// <summary>BF1 只读档案快照；所有字段均来自本机 bf1stats_v2.bin，不写入、不补造。</summary>
public sealed class Bf1ArchiveSnapshot
{
    public string SavePath { get; init; } = string.Empty;
    public string? LastAccount { get; set; }
    public string SelectedIdentity { get; set; } = string.Empty;
    public string? Error { get; init; }
    public List<Bf1Account> Accounts { get; } = [];
    public List<Bf1Round> Rounds { get; } = [];
    public List<Bf1AwardItem> Awards { get; } = [];
    public Dictionary<string, double> Metrics { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<Bf1NamedValue> WeaponKills { get; } = [];
    public List<Bf1NamedValue> WeaponHeadshots { get; } = [];
    public List<Bf1NamedValue> VehicleKills { get; } = [];
    public List<Bf1NamedValue> DestroyedVehicles { get; } = [];
    public List<long> Equipment { get; } = [];

    public int RankClaimed { get; set; }
    public int Cash { get; set; }
    public int Scraps { get; set; }
    public int Vouchers { get; set; }
    public int Inventory { get; set; }
    public int Opened { get; set; }
    public int Claims { get; set; }
    public int AchievementsUnlocked { get; set; }
    public int AchievementsTotal { get; set; }
    public int CampaignLevels { get; set; }

    public string? SelectedName =>
        Accounts.FirstOrDefault(a => string.Equals(a.Identity, SelectedIdentity, StringComparison.OrdinalIgnoreCase))?.Name
        ?? Accounts.FirstOrDefault()?.Name;

    public double Metric(string key) => Metrics.TryGetValue(key, out var v) ? v : 0;
    public int TotalRounds => Rounds.Count;
    public int TotalKills => Rounds.Sum(r => r.Kills);
    public int TotalDeaths => Rounds.Sum(r => r.Deaths);
    public int TotalScore => Rounds.Sum(r => r.Score);
    public double TotalSeconds => Rounds.Sum(r => r.Seconds);
    public double TotalXp => Rounds.Sum(r => r.FinalXp - r.InitialXp);
    public int BestRoundKills => Rounds.Count == 0 ? 0 : Rounds.Max(r => r.Kills);
    public double AvgKills => TotalRounds == 0 ? 0 : (double)TotalKills / TotalRounds;
    public double KillDeathRatio => TotalDeaths == 0 ? TotalKills : (double)TotalKills / TotalDeaths;
    public double AwardScore => Awards.Sum(a => a.Score);
    public int AwardCount => Awards.Sum(a => a.Count);

    public static string FormatNumber(double value, string suffix = "") =>
        $"{value.ToString("N0", CultureInfo.CurrentCulture)}{suffix}";

    public static string FormatDuration(double seconds)
    {
        var ts = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return ts.TotalHours >= 1
            ? $"{ts.TotalHours:0.0} 小时"
            : $"{ts.TotalMinutes:0.0} 分钟";
    }

    public static string FormatMap(string level) => Bf1ArchiveNames.Map(level);
}
