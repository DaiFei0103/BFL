using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BFL.Models;
using BFL.Services.Bf1Ai;
using Microsoft.Data.Sqlite;

namespace BFL.Services;

/// <summary>BF1 启动首页展示所需的只读基础信息与人机数量。</summary>
public sealed record Bf1HomeInfo
{
    public bool Ready { get; init; }
    public string StatusText { get; init; } = "未就绪";
    public string StatusDetail { get; init; } = "";
    public string Upstream { get; init; } = "未知";
    public string GameBuild { get; init; } = "";
    public int? BotsCount { get; init; }
    public string MapName { get; init; } = "未检测到";
    public string MapSource { get; init; } = "";
    public string ModeName { get; init; } = "未知模式";
    public string PlayerName { get; init; } = "";
    public DateTimeOffset? LastLaunchedAt { get; init; }
    public string GameDir { get; init; } = "";
    public string SoloDir { get; init; } = "";
    public string ConfigPath { get; init; } = "";
    public string LogDir { get; init; } = "";
}

/// <summary>
/// BF1 启动首页数据服务：只读汇总底座版本、地图、模式、上次启动时间与 config.txt 中的人机数量；
/// 「保存为开局人数」只改 config.txt 的 [Bots] Count 一行，写前备份并保持与 AI-Patch 兼容。
/// </summary>
public static class Bf1HomeService
{
    public static readonly int[] QuickTotalCounts = [0, 32, 63, 99, 128, 254];

    /// <summary>从档案或注册表检测到的 BF1 游戏目录。</summary>
    public static string ResolveGameDir(GameProfile profile)
    {
        var explicitDir = Path.GetDirectoryName(profile.GameExecutable);
        if (!string.IsNullOrWhiteSpace(explicitDir) && Directory.Exists(explicitDir))
        {
            return Path.GetFullPath(explicitDir);
        }
        var report = VersionScanner.Detect(profile);
        var detected = Path.GetDirectoryName(report.Game.Path);
        if (!string.IsNullOrWhiteSpace(detected) && Directory.Exists(detected))
        {
            return Path.GetFullPath(detected);
        }
        foreach (var exe in VersionScanner.ScanGameCandidates(GameFamily.BF1))
        {
            var dir = Path.GetDirectoryName(exe);
            if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
            {
                return Path.GetFullPath(dir);
            }
        }
        return "";
    }

    public static Bf1HomeInfo Load(GameProfile profile)
    {
        var gameDir = ResolveGameDir(profile);
        var compat = Bf1AiCompat.Inspect(gameDir);
        int? bots = null;
        var mode = "";
        var configPath = compat.SoloReady ? compat.SoloConfigPath : "";
        var soloDir = compat.SoloReady ? compat.SoloDir : "";

        if (!string.IsNullOrWhiteSpace(configPath) && File.Exists(configPath))
        {
            try
            {
                var doc = Bf1AiGameConfig.Decode(File.ReadAllBytes(configPath));
                var mod = Bf1AiGameConfig.ParseModConfig(doc.Text);
                if (Bf1AiData.TryNumber(mod["bots"], out var count)) bots = (int)Math.Round(count);
                mode = Bf1AiData.Text(mod["match_mode"]) ?? "";
            }
            catch
            {
                // 读取失败时留空，不阻塞首页显示
            }
        }

        var (mapName, mapSource, mapMode) = ResolveMap(profile, soloDir, mode);
        var status = compat.IsAlphaNative && compat.SoloReady;
        var detail = new List<string>();
        if (!string.IsNullOrWhiteSpace(compat.GameBuild)) detail.Add("游戏版本 " + compat.GameBuild);
        if (!string.IsNullOrWhiteSpace(compat.Reason)) detail.Add(compat.Reason);
        if (!status && !string.IsNullOrWhiteSpace(compat.SoloReason)) detail.Add(compat.SoloReason);

        return new Bf1HomeInfo
        {
            Ready = status,
            StatusText = status ? "● 就绪（Alpha 原生单人）" : "● 未就绪",
            StatusDetail = string.Join("\n", detail),
            Upstream = compat.UpstreamDisplay,
            GameBuild = compat.GameBuild,
            BotsCount = bots,
            MapName = mapName,
            MapSource = mapSource,
            ModeName = Bf1ArchiveNames.Mode(string.IsNullOrWhiteSpace(mapMode) ? mode : mapMode),
            PlayerName = PlayerIdentityService.Resolve(profile)?.Name ?? "",
            LastLaunchedAt = profile.LastLaunchedAt,
            GameDir = compat.GameDir,
            SoloDir = soloDir,
            ConfigPath = configPath,
            LogDir = LaunchService.LogDir,
        };
    }

    /// <summary>保存开局人机数量：只更新 [Bots] Count，备份、原子写入并复核。</summary>
    public static (bool Ok, string Message) SetBotsCount(GameProfile profile, int count)
    {
        if (count is < 0 or > 255)
        {
            return (false, "人机人数须在 0～255 之间。");
        }
        var gameDir = ResolveGameDir(profile);
        var compat = Bf1AiCompat.Inspect(gameDir);
        if (!compat.IsAlphaNative || !compat.SoloReady)
        {
            return (false, compat.Reason.Length > 0 ? compat.Reason : compat.SoloReason);
        }

        var hostName = Path.GetFileNameWithoutExtension(compat.HostFile);
        string[] procNames = ["bf1", "bf1_no_drm", hostName];
        foreach (var name in procNames.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                if (Process.GetProcessesByName(name).Length > 0)
                {
                    return (false, "战地 1 正在运行，请先关闭游戏再修改开局人机人数。");
                }
            }
            catch
            {
                // 忽略无法查询的进程名
            }
        }

        var configPath = compat.SoloConfigPath;
        if (!File.Exists(configPath))
        {
            return (false, "未找到单人配置文件：" + configPath);
        }
        try
        {
            var doc = Bf1AiGameConfig.Decode(File.ReadAllBytes(configPath));
            if (!doc.RoundTrips)
            {
                return (false, "config.txt 不是有效的 UTF-8 / UTF-16 文本，为免损坏未写入。");
            }
            var patch = new JsonObject { ["bots"] = count };
            var updated = Bf1AiGameConfig.UpdateModConfig(doc.Text, patch, compat.Upstream ?? "v0.5.1-alpha");
            if (string.Equals(updated, doc.Text, StringComparison.Ordinal))
            {
                return (true, $"当前开局人机人数已是 {count}，无需改动。");
            }
            var newBytes = Bf1AiGameConfig.Encode(updated, doc);

            // 与 AI-Patch 互认的备份结构：.bf1bot_gui_backups/<stamp>/manifest.json + config.txt.<stamp>.bak
            var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            var backupRoot = Path.Combine(compat.SoloDir,
                Bf1AiData.Text(Bf1AiData.Identity["backup_root"]) ?? ".bf1bot_gui_backups");
            Directory.CreateDirectory(backupRoot);
            var backupId = stamp;
            var suffix = 0;
            while (Directory.Exists(Path.Combine(backupRoot, backupId)))
            {
                suffix++;
                backupId = $"{stamp}_{suffix:000}";
            }
            var before = File.ReadAllBytes(configPath);
            File.WriteAllBytes(Path.Combine(compat.SoloDir, $"{Bf1AiService.ModFile}.{backupId}.bak"), before);
            var backupDir = Path.Combine(backupRoot, backupId);
            Directory.CreateDirectory(backupDir);
            var manifest = new JsonObject
            {
                ["files"] = new JsonArray(JsonValue.Create(Bf1AiService.ModFile)),
                ["absent"] = new JsonArray(),
                ["config_bak"] = true,
                ["upstream"] = compat.Upstream,
                ["identities"] = new JsonArray(),
                ["sha256"] = new JsonObject
                {
                    [Bf1AiService.ModFile] = Convert.ToHexString(SHA256.HashData(before)).ToLowerInvariant(),
                },
            };
            File.WriteAllText(Path.Combine(backupDir, "manifest.json"),
                manifest.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));

            var tmp = configPath + ".bfl.tmp";
            try
            {
                File.WriteAllBytes(tmp, newBytes);
                File.Move(tmp, configPath, overwrite: true);
            }
            finally
            {
                if (File.Exists(tmp))
                {
                    try { File.Delete(tmp); } catch { /* 保留原文件 */ }
                }
            }
            if (!File.ReadAllBytes(configPath).AsSpan().SequenceEqual(newBytes))
            {
                return (false, $"写入后复核不一致，备份已保留在 .bf1bot_gui_backups\\{backupId}。");
            }

            // 同步 BFL AI 调校页本地状态，避免下次点「应用」把人数改回旧值
            try
            {
                var presetId = (string?)null;
                var state = Bf1AiService.LoadStateConfig(out presetId);
                if (state["mod_config"] is JsonObject mod)
                {
                    mod["bots"] = count;
                    Bf1AiService.SaveStateConfig(state, presetId);
                }
            }
            catch
            {
                // 状态同步失败不影响 config.txt 已生效
            }
            return (true, $"已保存开局人机人数：{count}（备份 {backupId}）");
        }
        catch (Exception ex)
        {
            return (false, "写入失败：" + ex.Message);
        }
    }

    /// <summary>地图来源优先级：MapList.txt 轮换首图 → 最近对局记录（bf1stats_v2.bin）。</summary>
    private static (string Map, string Source, string Mode) ResolveMap(
        GameProfile profile, string soloDir, string fallbackMode)
    {
        var mapPath = Path.Combine(soloDir, Bf1AiService.MapFile);
        if (File.Exists(mapPath))
        {
            try
            {
                var doc = Bf1AiGameConfig.Decode(File.ReadAllBytes(mapPath));
                foreach (var raw in doc.Text.Split('\n'))
                {
                    var m = Bf1AiGameConfig.MapLinePattern.Match(raw.TrimEnd('\r'));
                    if (!m.Success) continue;
                    var map = Bf1ArchiveNames.Map(m.Groups[1].Value);
                    return (map, "MapList.txt 地图轮换首图", m.Groups["mode"].Value);
                }
            }
            catch
            {
                // 解析失败时回退战绩库
            }
        }

        var save = Bf1ArchiveService.ResolveSavePath(profile);
        if (!string.IsNullOrWhiteSpace(save) && File.Exists(save))
        {
            try
            {
                using var conn = new SqliteConnection($"Data Source={save};Mode=ReadOnly");
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT level, mode FROM rounds ORDER BY rowid DESC LIMIT 1";
                using var reader = cmd.ExecuteReader();
                if (reader.Read())
                {
                    var level = reader.GetString(0);
                    var mode = reader.GetString(1);
                    return (Bf1ArchiveNames.Map(level), "最近对局记录（bf1stats_v2.bin）",
                        string.IsNullOrWhiteSpace(fallbackMode) ? mode : fallbackMode);
                }
            }
            catch
            {
                // 战绩库不可读时留空
            }
        }
        return ("未检测到", "", fallbackMode);
    }
}
