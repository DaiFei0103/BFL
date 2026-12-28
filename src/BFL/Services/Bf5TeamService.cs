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
/// - 每张地图的进攻/防守阵营来自游戏官方 EBX（VeniceGameplayLevelDescriptionComponent 的 DefaultTeam1/2Faction）；
/// - 只负责换队，绝不因选择阵营而更改地图。
/// </summary>
public static class Bf5TeamService
{
    public const string DefaultPreference = "default";
    public const string Team1Preference = "team1";
    public const string Team2Preference = "team2";

    /// <summary>DISPATCH catalog 全部 30 张地图的队伍 1 / 队伍 2 阵营（来自游戏官方关卡 EBX）。队伍 1 为进攻方，队伍 2 为防守方。</summary>
    private static readonly Dictionary<string, (string Team1, string Team2)> MapFactions =
        new(StringComparer.OrdinalIgnoreCase)
        {
            { "Dakar/Levels/DK_Norway/DK_Norway", ("混战", "混战") }, // 火风暴（HALVØY）为混战无攻守阵营
            { "Levels/MP/MP_ArcticFjell/MP_ArcticFjell", ("英军", "德军") }, // FJELL 652
            { "Levels/MP/MP_ArcticFjord/MP_ArcticFjord", ("英军", "德军") }, // NARVIK
            { "Levels/MP/MP_Arras/MP_Arras", ("德军", "英军") }, // ARRAS
            { "Levels/MP/MP_Devastation/MP_Devastation", ("德军", "英军") }, // DEVASTATION
            { "Levels/MP/MP_Escaut/MP_Escaut", ("德军", "英军") }, // TWISTED STEEL
            { "Levels/MP/MP_Foxhunt/MP_Foxhunt", ("英军", "德军") }, // AERODROME
            { "Levels/MP/MP_Halfaya/MP_Halfaya", ("英军", "德军") }, // HAMADA
            { "Levels/MP/MP_Rotterdam/MP_Rotterdam", ("德军", "英军") }, // ROTTERDAM
            { "Live/Bunker/Levels/MP/MP_Bunker/MP_Bunker", ("英军", "德军") }, // OPERATION UNDERGROUND
            { "Live/Cairo/Levels/CMP_Libya/MP_Libya", ("美军", "德军") }, // AL MARJ ENCAMPMENT
            { "Live/Cairo/Levels/CMP_Norway/MP_Norway", ("英军", "德军") }, // LOFOTEN ISLANDS
            { "Live/Cairo/Levels/CMP_Provence/MP_Provence", ("美军", "德军") }, // PROVENCE
            { "Live/FactionSwap/MP_Escaut_US/MP_Escaut_US", ("德军", "美军") }, // TWISTED STEEL US
            { "Live/FactionSwap/MP_Hannut_US/MP_Hannut_US", ("美军", "德军") }, // PANZERSTORM US
            { "Live/Greece/Crete/Levels/MP/MP_Crete/MP_Crete", ("德军", "英军") }, // MERCURY
            { "Live/Greece/Kalamas/Levels/MP/MP_Kalamas/MP_Kalamas", ("德军", "英军") }, // MARITA
            { "Live/Pacific/Levels/MP/MP_IwoJima/MP_IwoJima", ("美军", "日军") }, // IWO JIMA 硫磺岛
            { "Live/Pacific/Levels/MP/MP_Jungle/MP_Jungle", ("美军", "日军") }, // SOLOMON ISLANDS 所罗门群岛
            { "Live/Pacific/Levels/MP/MP_TropicIslands/MP_TropicIslands", ("美军", "日军") }, // PACIFIC STORM 太平洋风暴
            { "Live/Pacific/Levels/MP/MP_WakeIsland/MP_WakeIsland", ("美军", "日军") }, // WAKE ISLAND 威克岛
            { "Live/SandAndSea/Levels/MP_SandAndSea/MP_SandAndSea", ("美军", "德军") }, // AL SUNDAN
            { "Season1/Levels/MP/MP_Hannut/MP_Hannut", ("德军", "英军") }, // PANZERSTORM 战车风暴
            { "WeeklyExperiences/Levels/MP/MP_GOps_Chapter2_Arras/MP_GOps_Chapter2_Arras", ("德军", "英军") }, // ARRAS (CHAPTER 2)
            { "WeeklyExperiences/Levels/MP/MP_WE_Fortress_Devastation/MP_WE_Fortress_Devastation", ("德军", "英军") }, // DEVASTATION (FORTRESS)
            { "WeeklyExperiences/Levels/MP/MP_WE_Fortress_Halfaya/MP_WE_Fortress_Halfaya", ("英军", "德军") }, // HAMADA (FORTRESS)
            { "WeeklyExperiences/Levels/MP/MP_WE_Grind_ArcticFjord/MP_WE_Grind_ArcticFjord", ("英军", "德军") }, // NARVIK (GRIND)
            { "WeeklyExperiences/Levels/MP/MP_WE_Grind_Devastation/MP_WE_Grind_Devastation", ("德军", "英军") }, // DEVASTATION (GRIND)
            { "WeeklyExperiences/Levels/MP/MP_WE_Grind_Escaut/MP_WE_Grind_Escaut", ("德军", "英军") }, // TWISTED STEEL (GRIND)
            { "WeeklyExperiences/Levels/MP/MP_WE_Grind_Rotterdam/MP_WE_Grind_Rotterdam", ("德军", "英军") }, // ROTTERDAM (GRIND)
        };

    private static readonly ConcurrentDictionary<string, (int Team, DateTime LocalTime)> RuntimeTeams =
        new(StringComparer.OrdinalIgnoreCase);

    private static CancellationTokenSource? _autoCts;
    private static readonly object AutoLock = new();
    private static readonly object DiagLock = new();

    /// <summary>换队诊断日志落盘路径（Logs\bf5-team-switch.log），用于实机核对每次发送与回执。</summary>
    public static string DiagLogPath => Path.Combine(LaunchService.LogDir, "bf5-team-switch.log");

    private static void WriteDiag(string message)
    {
        try
        {
            var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {message}{Environment.NewLine}";
            lock (DiagLock)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(DiagLogPath)!);
                File.AppendAllText(DiagLogPath, line, Encoding.UTF8);
            }
        }
        catch
        {
            // 日志写失败不影响换队流程
        }
    }

    static Bf5TeamService()
    {
        Bf5Session.PlayerTeamSwitched += (name, teamId) =>
        {
            RuntimeTeams[name] = (teamId, DateTime.Now);
            WriteDiag($"收到 11790 switchteam 广播：{name} -> 队伍 #{teamId}");
        };
        Bf5Session.Log += msg => WriteDiag($"[session] {msg}");
    }

    public static (string Team1, string Team2) GetMapFactions(string? level) =>
        level is not null && MapFactions.TryGetValue(level.Trim(), out var f) ? f : (string.Empty, string.Empty);

    /// <summary>下拉框选项文字：例如「进攻方 - 美军」「防守方 - 日军」；火风暴混战图退回「队伍 1 / 队伍 2」。</summary>
    public static string TeamOptionLabel(int team, string? level)
    {
        var (t1, t2) = GetMapFactions(level);
        if (team == 1)
        {
            return string.IsNullOrEmpty(t1) || t1 == "混战" ? "队伍 1" : $"进攻方 - {t1}";
        }
        return string.IsNullOrEmpty(t2) || t2 == "混战" ? "队伍 2" : $"防守方 - {t2}";
    }

    public static int ResolveTargetTeam(string? preference) => preference switch
    {
        Team1Preference => 1,
        Team2Preference => 2,
        _ => 0,
    };

    public static string PreferenceLabel(string? preference, string? level = null) => preference switch
    {
        Team1Preference => $"{TeamOptionLabel(1, level)}（队伍 1）",
        Team2Preference => $"{TeamOptionLabel(2, level)}（队伍 2）",
        _ => "地图默认（不自动换队）",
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
    public static void StartAutoEnsureTeam(int targetTeam, string? configuredPlayerName, string targetLevel, DateTime? notBeforeLocal, Action<string> report)
    {
        CancelAutoTeam();
        if (targetTeam is not (1 or 2))
        {
            return;
        }
        var cts = new CancellationTokenSource(TimeSpan.FromSeconds(150));
        lock (AutoLock)
        {
            _autoCts = cts;
        }
        WriteDiag($"启动自动换队：targetTeam={targetTeam}，configuredName={configuredPlayerName ?? ""}，targetLevel={targetLevel}，notBefore={notBeforeLocal:HH:mm:ss.fff}");
        _ = Task.Run(async () =>
        {
            var ct = cts.Token;
            try
            {
                await EnsureTeamCoreAsync(targetTeam, configuredPlayerName, targetLevel, notBeforeLocal, report, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                WriteDiag("自动换队被取消（新选择或主动取消）。");
            }
            catch (Exception ex)
            {
                WriteDiag($"自动换队异常：{ex}");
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

    /// <summary>从 TONGA 日志确认该玩家在 notBeforeLocal 之后有进图/分队记录（不依赖 clientstate 的具体状态码）。</summary>
    private static bool HasPlayerJoinedSince(string playerName, DateTime? notBeforeLocal)
    {
        if (string.IsNullOrWhiteSpace(playerName))
        {
            return false;
        }
        foreach (var entry in ParseTeamAssignments(ReadRecentLogLines()))
        {
            if (!string.Equals(entry.Name, playerName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (notBeforeLocal is null || entry.Time >= notBeforeLocal.Value.AddSeconds(-3))
            {
                return true;
            }
        }
        return false;
    }

    private static async Task EnsureTeamCoreAsync(
        int targetTeam, string? configuredPlayerName, string targetLevel,
        DateTime? notBeforeLocal, Action<string> report, CancellationToken ct)
    {
        var start = DateTime.Now;
        var lastAttempt = DateTime.MinValue;
        var lastReconnectTry = DateTime.MinValue;
        var lastStatusLog = DateTime.MinValue;
        var attempts = 0;
        string? lastStateKey = null;

        while (DateTime.Now - start < TimeSpan.FromSeconds(120))
        {
            ct.ThrowIfCancellationRequested();

            if (!Bf5Session.IsConnected)
            {
                if (DateTime.Now - lastReconnectTry >= TimeSpan.FromSeconds(4))
                {
                    lastReconnectTry = DateTime.Now;
                    WriteDiag("控制通道未连接，尝试通过 EnsureConnectedAsync 重连…");
                    try
                    {
                        await Bf5Session.EnsureConnectedAsync(timeoutMs: 3000).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        WriteDiag($"重连失败：{ex.Message}");
                    }
                }
                report("控制通道重连中，连上后将继续自动换队…");
                await Task.Delay(1500, ct).ConfigureAwait(false);
                continue;
            }

            var state = Bf5Session.State;
            var stateKey = state is null ? "<null>" : $"{state.State}|{state.Level}|{state.Mode}";
            if (!string.Equals(stateKey, lastStateKey, StringComparison.Ordinal))
            {
                lastStateKey = stateKey;
                WriteDiag($"clientstate 变化：State={state?.State ?? ""}，Level={state?.Level ?? ""}，Mode={state?.Mode ?? ""}，InMatch={state?.InMatch}");
            }

            var playerName = ResolvePlayerName(configuredPlayerName);
            int? currentTeam = string.IsNullOrEmpty(playerName) ? null : GetCurrentTeam(playerName, notBeforeLocal);
            var latestTeamAny = string.IsNullOrEmpty(playerName) ? null : GetCurrentTeam(playerName, null);
            var joinedInWindow = HasPlayerJoinedSince(playerName, notBeforeLocal);
            var mapMatches = state is { Level.Length: > 0 } &&
                (string.IsNullOrEmpty(targetLevel) ||
                 string.Equals(Path.GetFileName(state.Level), Path.GetFileName(targetLevel), StringComparison.OrdinalIgnoreCase));
            var nonFrontendLevel = state is { Level.Length: > 0 } &&
                !state.Level.StartsWith("Levels/FrontEnd", StringComparison.OrdinalIgnoreCase);

            // 不再把 clientstate.State=="12" 或精确文件名当作发送硬门槛：
            // 只要日志确认玩家本轮已进图（或客户端已在非前端关卡且地图匹配/超时兜底），且当前队伍不是目标队伍就发送。
            var elapsed = DateTime.Now - start;
            var readyByLog = joinedInWindow;
            var readyByClient = nonFrontendLevel && (mapMatches || elapsed > TimeSpan.FromSeconds(20));
            var readyToSwitch = !string.IsNullOrEmpty(playerName) && (readyByLog || readyByClient);

            if (DateTime.Now - lastStatusLog >= TimeSpan.FromSeconds(5))
            {
                lastStatusLog = DateTime.Now;
                WriteDiag($"轮询：player={playerName}，currentTeam(窗口内)={currentTeam}，latestTeam={latestTeamAny}，joinedInWindow={joinedInWindow}，mapMatches={mapMatches}，nonFrontend={nonFrontendLevel}，ready={readyToSwitch}，attempts={attempts}");
            }

            if (readyToSwitch)
            {
                var effectiveTeam = currentTeam ?? latestTeamAny;
                if (effectiveTeam == targetTeam && (notBeforeLocal is null || currentTeam == targetTeam))
                {
                    WriteDiag($"确认已达目标队伍 #{targetTeam}，结束自动换队。");
                    report($"已进入目标阵营：{playerName} 当前在队伍 #{targetTeam}（{FactionTeamDesc(targetTeam, targetLevel)}）。");
                    return;
                }
                if (attempts < 8 && DateTime.Now - lastAttempt >= TimeSpan.FromSeconds(5))
                {
                    lastAttempt = DateTime.Now;
                    attempts++;
                    try
                    {
                        await Bf5Session.SendSwitchTeamAsync(playerName).ConfigureAwait(false);
                        WriteDiag($"第 {attempts} 次 SendSwitchTeamAsync({playerName}) 已发送（当前读数 currentTeam={effectiveTeam}，目标 #{targetTeam}）。");
                    }
                    catch (Exception ex)
                    {
                        WriteDiag($"第 {attempts} 次 SendSwitchTeamAsync 发送异常：{ex.Message}");
                    }
                    report(attempts <= 3
                        ? $"正在把 {playerName} 切到队伍 #{targetTeam}（{FactionTeamDesc(targetTeam, targetLevel)}）…"
                        : $"已第 {attempts} 次请求切到队伍 #{targetTeam}，等待服务器确认…");
                }
                else if (attempts >= 8 && DateTime.Now - lastAttempt > TimeSpan.FromSeconds(10))
                {
                    WriteDiag($"已尝试 {attempts} 次仍未换到队伍 #{targetTeam}（当前读数 {effectiveTeam}），结束本轮。");
                    report($"自动换队未获服务器确认（{playerName} 当前读数队伍 #{effectiveTeam}，目标 #{targetTeam}）。可点「对局中换到另一方」重试，或查看 Logs\\bf5-team-switch.log。");
                    return;
                }
            }

            await Task.Delay(1200, ct).ConfigureAwait(false);
        }
        WriteDiag("自动换队到达 120 秒超时退出。");
        report("自动换队等待超时（未确认换队完成），可在对局中点「对局中换到另一方」手动切换。");
    }

    /// <summary>立即把玩家换到另一方（手动按钮用）。</summary>
    public static async Task<bool> SwitchLocalPlayerNowAsync(string? configuredPlayerName, Action<string> report)
    {
        if (!Bf5Session.IsConnected)
        {
            WriteDiag("手动换队：控制通道未连接。");
            try
            {
                await Bf5Session.EnsureConnectedAsync(timeoutMs: 3000).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                WriteDiag($"手动换队重连失败：{ex.Message}");
            }
            if (!Bf5Session.IsConnected)
            {
                report("控制通道未连接：请先启动游戏并进入主菜单或对局。");
                return false;
            }
        }
        var playerName = ResolvePlayerName(configuredPlayerName);
        if (string.IsNullOrWhiteSpace(playerName))
        {
            WriteDiag("手动换队：未能识别玩家名。");
            report("未能自动识别玩家名，请在「玩家名」框中填入游戏内 ID（TONGA 日志里 Player \"...\" 的名字）。");
            return false;
        }
        var before = GetCurrentTeam(playerName);
        WriteDiag($"手动换队开始：{playerName}，before={before}");
        try
        {
            await Bf5Session.SendSwitchTeamAsync(playerName).ConfigureAwait(false);
            WriteDiag($"手动换队 SendSwitchTeamAsync({playerName}) 发送完成。");
        }
        catch (Exception ex)
        {
            WriteDiag($"手动换队发送异常：{ex.Message}");
            report($"换队指令发送失败：{ex.Message}");
            return false;
        }
        for (var i = 0; i < 10; i++)
        {
            await Task.Delay(700).ConfigureAwait(false);
            var after = GetCurrentTeam(playerName);
            if (after.HasValue && after != before)
            {
                WriteDiag($"手动换队确认成功：{playerName} -> 队伍 #{after}。");
                report($"换队成功：{playerName} 现在在队伍 #{after}（{FactionTeamDesc(after.Value, Bf5Session.State?.Level)}）。");
                return true;
            }
        }
        WriteDiag($"手动换队 7 秒内未观察到队伍变化（before={before}，仍为 {GetCurrentTeam(playerName)}）。");
        report(before.HasValue
            ? $"已发送换队指令（{playerName} 原在队伍 #{before}），但服务器未确认换队。请查看 Logs\\bf5-team-switch.log 反馈给我。"
            : $"已发送换队指令给 {playerName}，但未读到队伍回执。请查看 Logs\\bf5-team-switch.log。");
        return false;
    }

    public static string FactionTeamDesc(int team, string? level)
    {
        var label = TeamOptionLabel(team, level);
        return team == 1 ? $"{label} · 队伍 1" : $"{label} · 队伍 2";
    }
}
