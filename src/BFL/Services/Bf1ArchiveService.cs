using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using BFL.Models;
using Microsoft.Data.Sqlite;

namespace BFL.Services;

/// <summary>
/// BF1 离线战绩只读档案服务。
/// 数据源为 BF1BOT 的 bf1stats_v2.bin（标准 SQLite），始终以 mode=ro 打开，
/// 不写入、不复制、不修改任何游戏或底座文件；与 BF5 档案链路完全隔离。
/// </summary>
public static class Bf1ArchiveService
{
    private const string SaveFileName = "bf1stats_v2.bin";
    private static readonly Regex AchievementKey = new(@"^ach(?:\d+|xp\d+)_00$", RegexOptions.Compiled);

    /// <summary>
    /// 定位 BF1 真实战绩库：优先使用用户显式登记的存档路径；否则在 BF1 游戏目录及其
    /// 一层子目录（如 BF1BOT_Alpha_Solo）中挑选数据最完整的 bf1stats_v2.bin。
    /// </summary>
    public static string? ResolveSavePath(GameProfile profile)
    {
        var explicitPath = ResolveExplicit(profile.SavePath);
        if (explicitPath is not null) return explicitPath;

        var candidates = new List<string>();
        var gameDir = Path.GetDirectoryName(profile.GameExecutable);
        if (!string.IsNullOrWhiteSpace(gameDir) && Directory.Exists(gameDir))
        {
            AddIfExists(candidates, Path.Combine(gameDir, SaveFileName));
            try
            {
                foreach (var sub in Directory.EnumerateDirectories(gameDir))
                {
                    AddIfExists(candidates, Path.Combine(sub, SaveFileName));
                }
            }
            catch
            {
                // 无权限时跳过子目录
            }
        }
        var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        AddIfExists(candidates, Path.Combine(docs, "Battlefield 1", "save", SaveFileName));
        AddIfExists(candidates, Path.Combine(docs, "Battlefield 1", SaveFileName));
        foreach (var exe in VersionScanner.ScanGameCandidates(GameFamily.BF1))
        {
            var dir = Path.GetDirectoryName(exe);
            if (string.IsNullOrWhiteSpace(dir)) continue;
            AddIfExists(candidates, Path.Combine(dir, SaveFileName));
            try
            {
                foreach (var sub in Directory.EnumerateDirectories(dir))
                {
                    AddIfExists(candidates, Path.Combine(sub, SaveFileName));
                }
            }
            catch
            {
                // 忽略无权限目录
            }
        }

        return candidates
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(p => SafeLength(p))
            .ThenByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault();
    }

    private static string? ResolveExplicit(string? savePath)
    {
        if (string.IsNullOrWhiteSpace(savePath)) return null;
        if (File.Exists(savePath)) return savePath;
        if (Directory.Exists(savePath))
        {
            var direct = Path.Combine(savePath, SaveFileName);
            if (File.Exists(direct)) return direct;
            try
            {
                return Directory.EnumerateFiles(savePath, SaveFileName, SearchOption.TopDirectoryOnly).FirstOrDefault();
            }
            catch
            {
                return null;
            }
        }
        return null;
    }

    private static void AddIfExists(List<string> list, string path)
    {
        if (File.Exists(path)) list.Add(path);
    }

    private static long SafeLength(string path)
    {
        try { return new FileInfo(path).Length; }
        catch { return 0; }
    }

    /// <summary>只读加载 BF1 档案快照；遇锁库、缺表或格式异常时优雅返回带 Error 的空快照。</summary>
    public static Bf1ArchiveSnapshot Load(GameProfile profile, string? preferredIdentity = null)
    {
        var path = ResolveSavePath(profile);
        if (path is null)
        {
            return new Bf1ArchiveSnapshot { Error = "未找到 bf1stats_v2.bin" };
        }
        try
        {
            var builder = new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Mode = SqliteOpenMode.ReadOnly,
                Cache = SqliteCacheMode.Private,
                Pooling = false,
            };
            using var conn = new SqliteConnection(builder.ToString());
            conn.Open();
            return ReadSnapshot(conn, path, preferredIdentity);
        }
        catch (Exception ex)
        {
            return new Bf1ArchiveSnapshot { SavePath = path, Error = $"读取 BF1 存档失败：{ex.Message}" };
        }
    }

    private static Bf1ArchiveSnapshot ReadSnapshot(SqliteConnection conn, string path, string? preferredIdentity)
    {
        var snap = new Bf1ArchiveSnapshot { SavePath = path };
        var tableSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var t = conn.CreateCommand())
        {
            t.CommandText = "SELECT name FROM sqlite_master WHERE type='table'";
            using var r = t.ExecuteReader();
            while (r.Read()) tableSet.Add(r.GetString(0));
        }

        if (tableSet.Contains("accounts"))
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT identity, name FROM accounts ORDER BY rowid";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                snap.Accounts.Add(new Bf1Account(r.GetString(0), r.IsDBNull(1) ? string.Empty : r.GetString(1)));
            }
        }
        var battlepacks = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (tableSet.Contains("settings"))
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT key, value FROM settings";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var key = r.GetString(0);
                var value = r.IsDBNull(1) ? string.Empty : r.GetString(1);
                if (key == "last_account") snap.LastAccount = value;
                else if (key.StartsWith("battlepacks:", StringComparison.Ordinal))
                {
                    battlepacks[key] = value;
                }
            }
        }

        var identity = preferredIdentity ?? snap.LastAccount ?? snap.Accounts.FirstOrDefault()?.Identity ?? string.Empty;
        var matched = snap.Accounts.FirstOrDefault(a =>
            string.Equals(a.Identity, identity, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(a.Name, identity, StringComparison.OrdinalIgnoreCase));
        if (matched is null && snap.Accounts.Count > 0)
        {
            matched = snap.Accounts.First();
        }
        identity = matched?.Identity ?? identity;
        snap.SelectedIdentity = identity;

        // 同一库中可能有多个账户的 battlepacks 记录，只取当前账户，避免资源与装备串号
        if (battlepacks.TryGetValue("battlepacks:" + identity, out var packJson))
        {
            ReadBattlepacks(snap, packJson);
        }

        if (tableSet.Contains("rounds"))
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT level, mode, kills, deaths, score, seconds, initial_xp, final_xp, winner, completed
                FROM rounds WHERE identity = $id ORDER BY rowid DESC
                """;
            cmd.Parameters.AddWithValue("$id", identity);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                snap.Rounds.Add(new Bf1Round(
                    r.IsDBNull(0) ? string.Empty : r.GetString(0),
                    r.IsDBNull(1) ? string.Empty : r.GetString(1),
                    r.IsDBNull(2) ? 0 : r.GetInt32(2),
                    r.IsDBNull(3) ? 0 : r.GetInt32(3),
                    r.IsDBNull(4) ? 0 : r.GetInt32(4),
                    r.IsDBNull(5) ? 0 : r.GetDouble(5),
                    r.IsDBNull(6) ? 0 : r.GetDouble(6),
                    r.IsDBNull(7) ? 0 : r.GetDouble(7),
                    !r.IsDBNull(8) && r.GetInt32(8) != 0,
                    !r.IsDBNull(9) && r.GetInt32(9) != 0));
            }
        }

        if (tableSet.Contains("awards"))
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT code, group_id, COUNT(*), SUM(score), SUM(native_total)
                FROM awards WHERE identity = $id GROUP BY code, group_id
                """;
            cmd.Parameters.AddWithValue("$id", identity);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                snap.Awards.Add(new Bf1AwardItem(
                    r.IsDBNull(0) ? string.Empty : r.GetString(0),
                    r.IsDBNull(1) ? 0 : r.GetInt32(1),
                    r.IsDBNull(2) ? 0 : r.GetInt32(2),
                    r.IsDBNull(3) ? 0 : r.GetDouble(3),
                    r.IsDBNull(4) ? 0 : r.GetInt64(4)));
            }
        }

        if (tableSet.Contains("native_stats"))
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT name, bits, storage, aggregation FROM native_stats WHERE identity = $id";
            cmd.Parameters.AddWithValue("$id", identity);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var name = r.GetString(0);
                var bits = r.IsDBNull(1) ? 0 : r.GetInt32(1);
                var storage = r.IsDBNull(2) ? 0 : r.GetInt32(2);
                var value = BitConverter.Int32BitsToSingle(bits);
                if (AchievementKey.IsMatch(name))
                {
                    snap.AchievementsTotal++;
                    if (value >= 0.5f) snap.AchievementsUnlocked++;
                }
                snap.Metrics[name] = value;
                CollectNamed(snap, name, value);
            }
        }

        if (tableSet.Contains("native_files"))
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT bytes FROM native_files WHERE name = 'meta.xml' LIMIT 1";
            var blob = cmd.ExecuteScalar() as byte[];
            if (blob is { Length: > 0 })
            {
                try
                {
                    var xml = XDocument.Parse(Encoding.UTF8.GetString(blob));
                    snap.CampaignLevels = xml.Descendants("level").Count();
                }
                catch
                {
                    // meta.xml 格式差异时忽略战役计数
                }
            }
        }

        return snap;
    }

    private static void ReadBattlepacks(Bf1ArchiveSnapshot snap, string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            snap.RankClaimed = GetInt(root, "rankClaimed");
            snap.Cash = GetInt(root, "cash");
            snap.Scraps = GetInt(root, "scraps");
            if (root.TryGetProperty("vouchers", out var v) && v.ValueKind == JsonValueKind.Array)
                snap.Vouchers = v.GetArrayLength();
            if (root.TryGetProperty("inventory", out var inv) && inv.ValueKind == JsonValueKind.Object)
                snap.Inventory = inv.EnumerateObject().Count();
            if (root.TryGetProperty("opened", out var opened) && opened.ValueKind == JsonValueKind.Object)
                snap.Opened = opened.EnumerateObject().Count();
            if (root.TryGetProperty("claims", out var claims) && claims.ValueKind == JsonValueKind.Object)
                snap.Claims = claims.EnumerateObject().Count();
            if (root.TryGetProperty("equipment", out var eq) && eq.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in eq.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.Array && item.GetArrayLength() > 0 &&
                        item[0].TryGetInt64(out var id))
                    {
                        snap.Equipment.Add(id);
                    }
                }
            }
        }
        catch
        {
            // battlepacks JSON 结构与版本差异时跳过资源统计
        }
    }

    private static int GetInt(JsonElement root, string name) =>
        root.TryGetProperty(name, out var v) && v.TryGetInt32(out var n) ? n : 0;

    /// <summary>从原生统计短键中提取具名项（如 c_wSPFK__kw_g → wSPFK）。仅做键名拆分，不臆造名称。</summary>
    private static void CollectNamed(Bf1ArchiveSnapshot snap, string name, float value)
    {
        if (value <= 0 || !name.StartsWith("c_", StringComparison.Ordinal)) return;
        var parts = name.Split('_');
        if (parts.Length != 5) return;
        var code = string.Join('_', parts[1..3]).Trim('_');
        if (string.IsNullOrWhiteSpace(code)) return;
        var suffix = parts[3];
        // c_w__kw_g / c__w_hsh_g 是全武器合计，单独从 c___kw_g / c___hsh_g 读取，避免重复计数
        if (code == "w" && (suffix == "kw" || suffix == "hsh")) return;
        var tip = $"来源：bf1stats_v2.bin · native_stats 键 {name}（原生代码未做名称映射）";
        switch (suffix)
        {
            case "kw" when parts[4] == "g":
                snap.WeaponKills.Add(new Bf1NamedValue(code, code, value, tip));
                break;
            case "hsh" when parts[4] == "g":
                snap.WeaponHeadshots.Add(new Bf1NamedValue(code, code, value, tip));
                break;
            case "ki" when parts[4] == "g":
                snap.VehicleKills.Add(new Bf1NamedValue(code, code, value, tip));
                break;
            case "di" when parts[4] == "g":
                snap.DestroyedVehicles.Add(new Bf1NamedValue(code, code, value, tip));
                break;
        }
    }

    /// <summary>最近对局按时间倒序取前 N 场。</summary>
    public static IReadOnlyList<Bf1Round> RecentRounds(Bf1ArchiveSnapshot snap, int count = 12) =>
        snap.Rounds.Take(count).ToList();

    /// <summary>按地图汇总真实对局数据。</summary>
    public static IReadOnlyList<Bf1GroupStat> GroupByMap(Bf1ArchiveSnapshot snap) => Group(snap, r => Bf1ArchiveSnapshot.FormatMap(r.Level));

    /// <summary>按模式汇总真实对局数据。</summary>
    public static IReadOnlyList<Bf1GroupStat> GroupByMode(Bf1ArchiveSnapshot snap) => Group(snap, r => string.IsNullOrWhiteSpace(r.Mode) ? "未知模式" : r.Mode);

    private static IReadOnlyList<Bf1GroupStat> Group(Bf1ArchiveSnapshot snap, Func<Bf1Round, string> keyOf)
    {
        return snap.Rounds
            .GroupBy(keyOf)
            .Select(g => new Bf1GroupStat(
                g.Key,
                g.Count(),
                g.Sum(r => r.Kills),
                g.Sum(r => r.Deaths),
                g.Sum(r => r.Score),
                g.Sum(r => r.Seconds)))
            .OrderByDescending(x => x.Rounds)
            .ThenByDescending(x => x.Kills)
            .ToList();
    }
}

/// <summary>按地图或模式汇总的真实对局组。</summary>
public sealed record Bf1GroupStat(
    string Name,
    int Rounds,
    int Kills,
    int Deaths,
    int Score,
    double Seconds);
