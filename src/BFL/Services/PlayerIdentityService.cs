using System.Globalization;
using System.IO;
using System.Text.Json;
using BFL.Models;
using Microsoft.Data.Sqlite;

namespace BFL.Services;

/// <summary>
/// 只读解析各版本存档中的活体玩家 ID：
/// BF5 取 Tonga-Loadout/data 的 status.txt / mastery.txt / preset.txt；
/// BF1 取 bf1stats_v2.bin（SQLite 只读打开）的 accounts 表。
/// 绝不写入或复制任何游戏/存档文件。
/// </summary>
public static class PlayerIdentityService
{
    public static PlayerIdentity? Resolve(GameProfile profile)
    {
        return profile.Family switch
        {
            GameFamily.BF5 => ResolveBf5(profile),
            GameFamily.BF1 => ResolveBf1(profile),
            _ => null,
        };
    }

    private static PlayerIdentity? ResolveBf5(GameProfile profile)
    {
        var dir = Bf5ArchiveService.ResolveDataDirectory(profile);
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
        {
            return null;
        }

        var statusPath = Path.Combine(dir, "status.txt");
        if (File.Exists(statusPath))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(statusPath));
                if (doc.RootElement.TryGetProperty("player", out var p) &&
                    p.ValueKind == JsonValueKind.String &&
                    !string.IsNullOrWhiteSpace(p.GetString()))
                {
                    return new PlayerIdentity(GameFamily.BF5, p.GetString()!.Trim(),
                        statusPath, File.GetLastWriteTime(statusPath));
                }
            }
            catch
            {
                // status.txt 可能正在写入，继续尝试其他文件
            }
        }

        foreach (var file in new[] { "mastery.txt", "preset.txt", "sync_log.txt" })
        {
            var path = Path.Combine(dir, file);
            if (!File.Exists(path)) continue;
            try
            {
                string? player = null;
                foreach (var line in File.ReadLines(path))
                {
                    if (file == "sync_log.txt")
                    {
                        var start = line.IndexOf("[", StringComparison.Ordinal);
                        var end = start >= 0 ? line.IndexOf(']', start) : -1;
                        if (start < 0 || end < 0) continue;
                        var inner = line[(start + 1)..end];
                        var m = System.Text.RegularExpressions.Regex.Match(inner, @"spawnDetected\s+\[([^\]]+)\]");
                        if (m.Success) { player = m.Groups[1].Value; break; }
                        continue;
                    }
                    var parts = line.Split('\t');
                    if (parts.Length >= 2 && !string.IsNullOrWhiteSpace(parts[1]))
                    {
                        player = parts[1].Trim();
                        break;
                    }
                }
                if (!string.IsNullOrWhiteSpace(player))
                {
                    return new PlayerIdentity(GameFamily.BF5, player, path, File.GetLastWriteTime(path));
                }
            }
            catch
            {
                // 忽略单个文件读取失败
            }
        }
        return null;
    }

    private static PlayerIdentity? ResolveBf1(GameProfile profile)
    {
        var db = ResolveBf1StatsPath(profile);
        if (db is null || !File.Exists(db))
        {
            return null;
        }
        try
        {
            var builder = new SqliteConnectionStringBuilder
            {
                DataSource = db,
                Mode = SqliteOpenMode.ReadOnly,
                Cache = SqliteCacheMode.Shared,
                Pooling = false,
            };
            using var conn = new SqliteConnection(builder.ToString());
            conn.Open();
            string? name = null;
            try
            {
                using var lastCmd = conn.CreateCommand();
                lastCmd.CommandText = "SELECT value FROM settings WHERE key = 'last_account' LIMIT 1";
                var identity = lastCmd.ExecuteScalar() as string;
                if (!string.IsNullOrWhiteSpace(identity))
                {
                    using var accCmd = conn.CreateCommand();
                    accCmd.CommandText = "SELECT name FROM accounts WHERE identity = $id LIMIT 1";
                    accCmd.Parameters.AddWithValue("$id", identity);
                    name = accCmd.ExecuteScalar() as string;
                }
            }
            catch
            {
                // 表结构差异时退回 accounts 首条
            }
            if (string.IsNullOrWhiteSpace(name))
            {
                using var accCmd = conn.CreateCommand();
                accCmd.CommandText = "SELECT name FROM accounts WHERE length(trim(name)) > 0 ORDER BY rowid DESC LIMIT 1";
                name = accCmd.ExecuteScalar() as string;
            }
            if (string.IsNullOrWhiteSpace(name))
            {
                return null;
            }
            return new PlayerIdentity(GameFamily.BF1, name.Trim(), db, File.GetLastWriteTime(db));
        }
        catch
        {
            // 存档被占用或损坏时不显示虚假身份
            return null;
        }
    }

    /// <summary>定位 BF1 离线统计数据库，只读探测。</summary>
    public static string? ResolveBf1StatsPath(GameProfile profile)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(profile.SavePath))
        {
            candidates.Add(profile.SavePath);
            candidates.Add(Path.Combine(profile.SavePath, "bf1stats_v2.bin"));
        }
        var gameDir = Path.GetDirectoryName(profile.GameExecutable);
        if (!string.IsNullOrWhiteSpace(gameDir))
        {
            candidates.Add(Path.Combine(gameDir, "bf1stats_v2.bin"));
        }
        var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        candidates.Add(Path.Combine(docs, "Battlefield 1", "save", "bf1stats_v2.bin"));
        candidates.Add(Path.Combine(docs, "Battlefield 1", "bf1stats_v2.bin"));
        foreach (var exe in VersionScanner.ScanGameCandidates(GameFamily.BF1))
        {
            candidates.Add(Path.Combine(Path.GetDirectoryName(exe) ?? string.Empty, "bf1stats_v2.bin"));
        }
        return candidates
            .Where(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
    }

    public static string DescribeSource(PlayerIdentity identity) =>
        identity.ModifiedAt is { } t
            ? $"{identity.SourcePath} · 更新于 {t.ToString("yyyy-MM-dd HH:mm", CultureInfo.CurrentCulture)}"
            : identity.SourcePath;
}
