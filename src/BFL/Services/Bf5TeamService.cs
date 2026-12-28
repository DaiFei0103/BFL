using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace BFL.Services;

/// <summary>
/// BF5 离线服务器「进入阵营 / 换队」辅助：
/// - 通过 11790 原生 switchteam 指令（m_Player 为玩家名，在队伍 1 与队伍 2 之间切换）换队；
/// - 结合 11790 switchteam 广播（m_Name / m_TeamId）与 TONGA 日志（assigned to team #N）确认当前队伍；
/// - 日军只存在于 4 张太平洋地图，非太平洋图选日军时自动切到硫磺岛。
/// </summary>
public static class Bf5TeamService
{
    public const string DefaultPreference = "default";
    public const string JapanPreference = "jpn";
    public const string Team1Preference = "team1";
    public const string Team2Preference = "team2";

    public const string IwoJimaLevel = "Live/Pacific/Levels/MP/MP_IwoJima/MP_IwoJima";
    public const string DefaultJapanMode = "Breakthrough0";

    private static readonly ConcurrentDictionary<string, (int Team, DateTime LocalTime)> RuntimeTeams =
        new(StringComparer.OrdinalIgnoreCase);

    private static CancellationTokenSource? _autoCts;
    private static readonly object AutoLock = new();

    static Bf5TeamService()
    {
        Bf5Session.PlayerTeamSwitched += (name, teamId) =>
        {
            RuntimeTeams[name] = (teamId, DateTime.Now);
        };
    }

    public static bool IsPacificMap(string? level) =>
        !string.IsNullOrWhiteSpace(level) &&
        level.Contains("Live/Pacific/", StringComparison.OrdinalIgnoreCase);

    public static int ResolveTargetTeam(string? preference) => preference switch
    {
        Team1Preference => 1,
        JapanPreference or Team2Preference => 2,
        _ => 0,
    };

    public static string PreferenceLabel(string? preference) => preference switch
    {
        JapanPreference => "日军（队伍 2 · 太平洋战场）",
        Team1Preference => "队伍 1（进攻方）",
        Team2Preference => "队伍 2（防守方）",
        _ => "地图默认",
    };

    private static string LogDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Dispatch", "TONGA", "logs");

    private static string? FindLatestLogFile()
    {
        try
        {
            if (!Directory.Exists(LogDirectory))
            {
                return null;
            }
            return Directory.EnumerateFiles(LogDirectory, "*-TONGA.log")
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>读取最新 TONGA 日志末尾若干行（不独占文件，TONGA 写入中也可读）。</summary>
    public static List<string> ReadRecentLogLines(int maxBytes = 512 * 1024, int maxLines = 4000)
    {
        var result = new List<string>();
        var path = FindLatestLogFile();
        if (path is null)
        {
            return result;
        }
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var start = fs.Length > maxBytes ? fs.Length - maxBytes : 0;
            fs.Seek(start, SeekOrigin.Begin);
            using var sr = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            if (start > 0)
            {
                sr.ReadLine();
            }
            while (sr.ReadLine() is { } line)
            {
                result.Add(line);
            }
            if (result.Count > maxLines)
            {
                return result.Skip(result.Count - maxLines).ToList();
            }
        }
        catch
        {
            // 日志暂不可读时忽略
        }
        return result;
    }

    public static string ResolvePlayerName(string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return configured.Trim();
        }
        var lines = ReadRecentLogLines();
        return ParseLocalPlayerName(lines) ?? string.Empty;
    }

    public static string? ParseLocalPlayerName(IEnumerable<string> lines)
    {
        string? fromConnected = null;
        foreach (var line in lines)
        {
            var mHuman = Regex.Match(line, @"\[Tonga-Bots\]\s+human\s+(\S+)\s+joining\s*\(team", RegexOptions.IgnoreCase);
            if (mHuman.Success)
            {
                return mHuman.Groups[1].Value.Trim();
            }
            var mConn = Regex.Match(line, @"Player ""([^""]+)"" connected \(game id:");
            if (mConn.Success)
            {
                fromConnected = mConn.Groups[1].Value.Trim();
            }
        }
        return fromConnected;
    }

    public static int? GetCurrentTeam(string playerName, DateTime? notBeforeLocal = null)
    {
        if (string.IsNullOrWhiteSpace(playerName))
        {
            return null;
        }
        DateTime bestTime = DateTime.MinValue;
        int bestTeam = 0;

        if (RuntimeTeams.TryGetValue(playerName, out var rt) &&
            (notBeforeLocal is null || rt.LocalTime >= notBeforeLocal.Value.AddSeconds(-3)))
        {
            bestTime = rt.LocalTime;
            bestTeam = rt.Team;
        }

        foreach (var entry in ParseTeamAssignments(ReadRecentLogLines()))
        {
            if (!string.Equals(entry.Name, playerName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (notBeforeLocal is not null && entry.Time < notBeforeLocal.Value.AddSeconds(-3))
            {
                continue;
            }
            if (entry.Time >= bestTime)
            {
                bestTime = entry.Time;
                bestTeam = entry.Team;
            }
        }
        return bestTeam is 1 or 2 ? bestTeam : null;
    }

    public static List<(DateTime Time, string Name, int Team)> ParseTeamAssignments(IEnumerable<string> lines)
    {
        var list = new List<(DateTime, string, int)>();
        foreach (var line in lines)
        {
            var m = Regex.Match(line, @"^\[(\d{2}:\d{2}:\d{2})\].*Player ""([^""]+)"" assigned to team #(\d+)");
            var timeGroup = 1;
            var nameGroup = 2;
            var teamGroup = 3;
            if (!m.Success)
            {
                // Tonga-Bots 的进图/加载完成行：human <name> joining (team 1) / human <name> has loaded in (team 1, ...)
                m = Regex.Match(line, @"^\[(\d{2}:\d{2}:\d{2})\].*\[Tonga-Bots\]\s+human\s+(\S+)\s+(?:joining|has loaded in)\s*\(team\s+(\d)");
            }
            if (!m.Success || !int.TryParse(m.Groups[teamGroup].Value, out var team) || team is not (1 or 2))
            {
                continue;
            }
            if (TimeSpan.TryParseExact(m.Groups[timeGroup].Value, "hh\\:mm\\:ss", CultureInfo.InvariantCulture, out var tod))
            {
                var dt = DateTime.Today + tod;
                if (dt > DateTime.Now.AddMinutes(5))
                {
                    dt = dt.AddDays(-1);
                }
                list.Add((dt, m.Groups[nameGroup].Value, team));
            }
        }
        return list;
    }

    /// <summary>取消正在进行的自动换队后台任务。</summary>
    public static void CancelAutoTeam()
    {
        lock (AutoLock)
        {
            _autoCts?.Cancel();
            _autoCts?.Dispose();
            _autoCts = null;
        }
    }

    /// <summary>在后台把本机玩家确保到目标队伍（targetTeam=1 或 2）。notBefore 用于开局后只认新回合的队伍记录。</summary>
    public static void StartAutoEnsureTeam(int targetTeam, string? configuredPlayerName, string targetLevel, DateTime notBeforeLocal, Action<string> report)
    {
        CancelAutoTeam();
        if (targetTeam is not (1 or 2))
        {
            return;
        }
        var cts = new CancellationTokenSource(TimeSpan.FromSeconds(75));
        lock (AutoLock)
        {
            _autoCts = cts;
        }
        _ = Task.Run(async () =>
        {
            var ct = cts.Token;
            try
            {
                await EnsureTeamCoreAsync(targetTeam, configuredPlayerName, targetLevel, notBeforeLocal, report, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // 被新的选择或关闭取代
            }
            catch (Exception ex)
            {
                report($"自动换队中断：{ex.Message}");
            }
            finally
            {
                lock (AutoLock)
                {
                    if (ReferenceEquals(_autoCts, cts))
                    {
                        _autoCts = null;
                    }
                }
                cts.Dispose();
            }
        });
    }

    private static async Task EnsureTeamCoreAsync(
        int targetTeam, string? configuredPlayerName, string targetLevel,
        DateTime? notBeforeLocal, Action<string> report, CancellationToken ct)
    {
        var start = DateTime.Now;
        var lastAttempt = DateTime.MinValue;
        var attempts = 0;
        var announcedName = false;

        while (DateTime.Now - start < TimeSpan.FromSeconds(60))
        {
            ct.ThrowIfCancellationRequested();
            if (!Bf5Session.IsConnected)
            {
                report("控制通道未连接，自动换队暂停。");
                return;
            }

            var state = Bf5Session.State;
            var inTargetMap = state is { InMatch: true } &&
                (string.IsNullOrEmpty(targetLevel) ||
                 string.Equals(Path.GetFileName(state.Level), Path.GetFileName(targetLevel), StringComparison.OrdinalIgnoreCase));

            var playerName = ResolvePlayerName(configuredPlayerName);
            if (!announcedName && !string.IsNullOrEmpty(playerName))
            {
                announcedName = true;
            }

            int? currentTeam = null;
            if (!string.IsNullOrEmpty(playerName))
            {
                currentTeam = GetCurrentTeam(playerName, notBeforeLocal);
            }

            if (inTargetMap && currentTeam.HasValue)
            {
                if (currentTeam.Value == targetTeam)
                {
                    report($"已进入目标阵营：{playerName} 当前在队伍 #{targetTeam}（{FactionTeamDesc(targetTeam, targetLevel)}）。");
                    return;
                }
                if (DateTime.Now - lastAttempt >= TimeSpan.FromSeconds(5))
                {
                    lastAttempt = DateTime.Now;
                    attempts++;
                    await Bf5Session.SendSwitchTeamAsync(playerName).ConfigureAwait(false);
                    report(attempts <= 3
                        ? $"正在把 {playerName} 从队伍 #{currentTeam} 切到队伍 #{targetTeam}（{FactionTeamDesc(targetTeam, targetLevel)}）…"
                        : $"已多次请求切到队伍 #{targetTeam}，若仍未生效请点「对局中换到另一方」或检查游戏内换队按钮。");
                    if (attempts >= 5)
                    {
                        return;
                    }
                }
            }
            else if (inTargetMap && !currentTeam.HasValue && DateTime.Now - start > TimeSpan.FromSeconds(22) && attempts == 0)
            {
                // 迟迟没读到队伍号：兜底盲切一次，并继续观察 11790 推送 / 日志回执
                attempts++;
                lastAttempt = DateTime.Now;
                if (!string.IsNullOrEmpty(playerName))
                {
                    await Bf5Session.SendSwitchTeamAsync(playerName).ConfigureAwait(false);
                }
                report($"已发送换队请求（目标队伍 #{targetTeam}），若未换到请点「对局中换到另一方」。");
            }

            await Task.Delay(1500, ct).ConfigureAwait(false);
        }
    }

    /// <summary>立即把玩家换到另一方（手动按钮用）。</summary>
    public static async Task<bool> SwitchLocalPlayerNowAsync(string? configuredPlayerName, Action<string> report)
    {
        if (!Bf5Session.IsConnected)
        {
            report("控制通道未连接：请先启动游戏并进入主菜单或对局。");
            return false;
        }
        var playerName = ResolvePlayerName(configuredPlayerName);
        if (string.IsNullOrWhiteSpace(playerName))
        {
            report("未能自动识别玩家名，请在「玩家名」框中填入游戏内 ID（TONGA 日志里 Player \"...\" 的名字）。");
            return false;
        }
        var before = GetCurrentTeam(playerName);
        await Bf5Session.SendSwitchTeamAsync(playerName).ConfigureAwait(false);
        for (var i = 0; i < 6; i++)
        {
            await Task.Delay(700).ConfigureAwait(false);
            var after = GetCurrentTeam(playerName);
            if (after.HasValue && after != before)
            {
                report($"换队成功：{playerName} 现在在队伍 #{after}（{FactionTeamDesc(after.Value, Bf5Session.State?.Level)}）。");
                return true;
            }
        }
        report(before.HasValue
            ? $"已发送换队指令（{playerName} 原在队伍 #{before}）。若正在部署界面，请点一下「换队 / Switch Team」或重新部署确认。"
            : $"已发送换队指令给 {playerName}。");
        return true;
    }

    public static string FactionTeamDesc(int team, string? level) =>
        IsPacificMap(level)
            ? (team == 2 ? "太平洋图防守方为日军" : "太平洋图进攻方为美军")
            : (team == 2 ? "欧陆图防守方为德军/轴心" : "欧陆图进攻方为盟军");
}
