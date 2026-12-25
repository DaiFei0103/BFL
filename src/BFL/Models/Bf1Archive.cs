using System.Globalization;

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
    public string MapName
    {
        get
        {
            var parts = Level.Split('/', StringSplitOptions.RemoveEmptyEntries);
            var last = parts.Length > 0 ? parts[^1] : Level;
            if (last.StartsWith("MP_", StringComparison.OrdinalIgnoreCase)) last = last[3..];
            if (last.EndsWith("_", StringComparison.Ordinal)) last = last[..^1];
            return string.IsNullOrWhiteSpace(last) ? "未知地图" : last;
        }
    }
}

/// <summary>由原生统计键派生的具名数值项；Code 为存档原始标识，不臆造中文名称。</summary>
public sealed record Bf1NamedValue(
    string Code,
    string Label,
    double Value,
    string? ToolTip = null);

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

    public static string FormatMap(string level)
    {
        var parts = level.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var last = parts.Length > 0 ? parts[^1] : level;
        if (last.StartsWith("MP_", StringComparison.OrdinalIgnoreCase)) last = last[3..];
        if (last.EndsWith("_", StringComparison.Ordinal)) last = last[..^1];
        return string.IsNullOrWhiteSpace(last) ? "未知地图" : last;
    }
}
