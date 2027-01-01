using System.Globalization;
using System.IO;
using System.Text;

namespace BFL.Services.Bf5Mods;

public sealed record Bf5BotSyncResult(bool Ok, string Message, string? BackupPath = null);

/// <summary>
/// 把 BFL 的 BF5「最大玩家数」同步到 Tonga-Bots 插件。
/// Tonga-Bots 的假玩家通过 PlayerManager:CreatePlayer 创建，与真人一起占用服务器客户端槽位：
/// 1. 插件侧 MaxBots / AutoBotCount 限制数量上限；
/// 2. 引擎 Network.MaxClientCount（DISPATCH max_players 与 RCON m_MaxClientCount）限制总槽位。
/// 只改官方运行时配置文件 plugins\Tonga-Bots\data\settings.txt（插件每次启动读取一次），
/// 不改带哈希签名的插件源码。settings.txt 优先级高于 Shared/Config.lua。
/// </summary>
public static class Bf5BotSyncService
{
    public const string PluginName = "Tonga-Bots";

    public sealed record BotSettings(int MaxBots, int AutoBotCount, int MaxSquads, int BotWorkBudgetMs);

    public static BotSettings BuildSettings(int maxPlayers)
    {
        maxPlayers = Math.Clamp(maxPlayers, 1, 128);
        if (maxPlayers > 64)
        {
            // 高容量模式与实机验证参数一致：MaxBots/AutoBotCount 为纯 bot 数，1 真人 + 127 bot = 128 人。
            int maxBots = maxPlayers - 1;
            int maxSquads128 = 64;
            int budgetMs128 = maxPlayers >= 120 ? 450 : 400;
            return new BotSettings(maxBots, maxBots, maxSquads128, budgetMs128);
        }
        int maxSquads = Math.Max(32, maxPlayers / 4 + 8);
        return new BotSettings(maxPlayers, maxPlayers, maxSquads, 300);
    }

    public static string? ResolveSettingsPath(string? gameDir)
    {
        if (string.IsNullOrWhiteSpace(gameDir)) return null;
        return Path.Combine(gameDir, "plugins", PluginName, "data", "settings.txt");
    }

    public static bool IsPluginListed(string gameDir)
    {
        var modlistPath = Path.Combine(gameDir, "plugins", "modlist.txt");
        if (!File.Exists(modlistPath)) return false;
        return File.ReadAllLines(modlistPath).Any(line =>
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith('#') || trimmed.StartsWith("--", StringComparison.Ordinal)) return false;
            var name = trimmed.Split('#')[0].Trim();
            return string.Equals(name, PluginName, StringComparison.OrdinalIgnoreCase);
        });
    }

    /// <summary>把人数上限写入 Tonga-Bots 的 settings.txt（保留文件里已有的其它设置项）。</summary>
    public static Bf5BotSyncResult SyncBots(string? gameDir, int maxPlayers)
    {
        if (string.IsNullOrWhiteSpace(gameDir) || !Directory.Exists(gameDir))
        {
            return new Bf5BotSyncResult(false, "未定位到战地 5 游戏目录，未能同步人机插件配置。");
        }
        string pluginDir = Path.Combine(gameDir, "plugins", PluginName);
        if (!Directory.Exists(pluginDir))
        {
            return new Bf5BotSyncResult(false, "未安装 Tonga-Bots 插件（plugins\\Tonga-Bots 不存在），人机上限未同步。");
        }

        var s = BuildSettings(maxPlayers);
        bool highCap = maxPlayers > 64;

        // 先保留已有行中的其它配置键（与 Commands.lua 的 "Key Value" 行格式一致）
        var merged = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string dataDir = Path.Combine(pluginDir, "data");
        string settingsPath = Path.Combine(dataDir, "settings.txt");
        try
        {
            Directory.CreateDirectory(dataDir);
            if (File.Exists(settingsPath))
            {
                foreach (var raw in File.ReadAllLines(settingsPath))
                {
                    var line = raw.Trim();
                    if (line.Length == 0) continue;
                    int space = line.IndexOfAny([' ', '\t']);
                    if (space <= 0) continue;
                    string key = line[..space].Trim();
                    string val = line[(space + 1)..].Trim();
                    if (key.Length > 0 && val.Length > 0) merged[key] = val;
                }
            }

            merged["MaxBots"] = s.MaxBots.ToString(CultureInfo.InvariantCulture);
            merged["AutoBotCount"] = s.AutoBotCount.ToString(CultureInfo.InvariantCulture);
            merged["MaxSquads"] = s.MaxSquads.ToString(CultureInfo.InvariantCulture);
            merged["BotWorkBudgetMs"] = s.BotWorkBudgetMs.ToString(CultureInfo.InvariantCulture);
            if (maxPlayers > 64)
            {
                // 与 128 人实机验证一致的插件行为：立即自动加人、不为真人腾退已有 bot。
                merged["AutoBotsWaitForHuman"] = "false";
                merged["BotsMakeRoomForHumans"] = "false";
                merged["AutoBotDelay"] = "3";
            }

            var content = new StringBuilder();
            foreach (var kv in merged.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            {
                content.Append(kv.Key).Append(' ').Append(kv.Value).Append('\n');
            }

            string? backup = null;
            if (File.Exists(settingsPath))
            {
                var oldText = File.ReadAllText(settingsPath);
                if (string.Equals(oldText, content.ToString(), StringComparison.Ordinal))
                {
                    return new Bf5BotSyncResult(true,
                        DescribeSync(gameDir, s, changed: false, highCap: highCap));
                }
                backup = BackupSettings(settingsPath);
            }

            string tmp = settingsPath + ".bfl-" + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(tmp, content.ToString(), new UTF8Encoding(false));
                File.Move(tmp, settingsPath, overwrite: true);
            }
            finally
            {
                if (File.Exists(tmp)) File.Delete(tmp);
            }

            return new Bf5BotSyncResult(true, DescribeSync(gameDir, s, changed: true, highCap: highCap), backup);
        }
        catch (Exception ex)
        {
            return new Bf5BotSyncResult(false, "写入 Tonga-Bots 配置失败：" + ex.Message);
        }
    }

    private static string BackupSettings(string settingsPath)
    {
        Directory.CreateDirectory(Bf5ModStore.BackupDir);
        string backup = Path.Combine(Bf5ModStore.BackupDir,
            $"bot-settings-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..5]}.txt");
        File.Copy(settingsPath, backup, overwrite: false);
        var old = Directory.GetFiles(Bf5ModStore.BackupDir, "bot-settings-*.txt")
            .OrderByDescending(f => f).Skip(20).ToList();
        foreach (var f in old)
        {
            try { File.Delete(f); } catch { /* 忽略清理失败 */ }
        }
        return backup;
    }

    private static string DescribeSync(string gameDir, BotSettings s, bool changed, bool highCap = false)
    {
        var prefix = changed ? "已同步" : "配置已是最新";
        var suffix = IsPluginListed(gameDir) ? string.Empty : "（注意：modlist.txt 未启用 Tonga-Bots，插件不会加载）";
        string desc = highCap
            ? $"1 名真人 + {s.MaxBots} 人机 = {s.MaxBots + 1} 人，需由 BFL「启动游戏」启动本局生效"
            : "人数含真人，下次启动游戏生效";
        return $"{prefix} Tonga-Bots：MaxBots {s.MaxBots}、自动加人 {s.AutoBotCount}（{desc}）{suffix}";
    }
}
