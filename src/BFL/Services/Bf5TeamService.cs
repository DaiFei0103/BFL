using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace BFL.Services;

/// <summary>
/// BF5 离线服务器「进入阵营 / 换队」辅助：
/// - 换队通过 BFL 内置 Tonga-Loadout 插件桥接：写入插件 data 下的 bfl_team_pref.txt（持久锁定）或 bfl_team_once.txt（单次），
///   由插件在服务器 UpdateManager:Update 中调用原生 Luau ServerPlayer:SetTeam(teamId) 完成（原生 RCON switchteam 队列实测不执行，已弃用）；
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
    private static volatile string _watchedPlayerName = string.Empty;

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
            if (!string.IsNullOrEmpty(_watchedPlayerName) &&
                string.Equals(name, _watchedPlayerName, StringComparison.OrdinalIgnoreCase))
            {
                WriteDiag($"收到 11790 switchteam 广播（本机玩家）：{name} -> 队伍 #{teamId}");
            }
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

    private const string TeamPrefFileName = "bfl_team_pref.txt";
    private const string TeamOnceFileName = "bfl_team_once.txt";
    private const string PluginMarker = "BFL_TEAM_PREF_FILE";

    private static string? ResolvePluginDataDirSafe()
    {
        try
        {
            return OfflineCompanyPaths.ResolvePluginDataDir();
        }
        catch (Exception ex)
        {
            WriteDiag($"定位插件 data 目录异常：{ex.Message}");
            return null;
        }
    }

    /// <summary>确保内置新版 Tonga-Loadout（含 bfl_team_pref.txt 桥接）已安装到游戏 plugins 目录且 modlist 启用。</summary>
    public static (bool Ok, string Message) EnsureTeamPluginReady()
    {
        var dataDir = ResolvePluginDataDirSafe();
        if (string.IsNullOrWhiteSpace(dataDir))
        {
            return (false, "未找到 BF5 游戏目录，无法部署换队插件。请先确认游戏本体路径可识别。");
        }
        try
        {
            var pluginDir = Directory.GetParent(dataDir)!.FullName;
            var pluginsRoot = Directory.GetParent(pluginDir)!.FullName;
            var serverDir = Path.Combine(pluginDir, "Server");
            Directory.CreateDirectory(serverDir);
            Directory.CreateDirectory(dataDir);

            var initPath = Path.Combine(serverDir, "init.lua");
            var hasBridge = File.Exists(initPath) &&
                File.ReadAllText(initPath).Contains(PluginMarker, StringComparison.Ordinal);
            if (!hasBridge)
            {
                var asm = typeof(Bf5TeamService).Assembly;
                using var stream = asm.GetManifestResourceStream("BFL.OfflineCompany.Server.init.lua");
                if (stream is null)
                {
                    return (false, "BFL 内置插件资源缺失（init.lua）。");
                }
                using var ms = new MemoryStream();
                stream.CopyTo(ms);
                WriteFileAtomicBytes(initPath, ms.ToArray());
                WriteDiag($"已安装含阵营桥接的插件脚本到 {initPath}（下次地图加载/开局时生效）。");
            }

            var catalogPath = Path.Combine(serverDir, "Catalog.lua");
            if (!File.Exists(catalogPath))
            {
                using var cs = typeof(Bf5TeamService).Assembly.GetManifestResourceStream("BFL.OfflineCompany.Server.Catalog.lua");
                if (cs is not null)
                {
                    using var ms = new MemoryStream();
                    cs.CopyTo(ms);
                    WriteFileAtomicBytes(catalogPath, ms.ToArray());
                }
            }

            var modlistPath = Path.Combine(pluginsRoot, "modlist.txt");
            var lines = File.Exists(modlistPath) ? File.ReadAllLines(modlistPath) : Array.Empty<string>();
            if (!lines.Any(l => string.Equals(l.Trim(), "Tonga-Loadout", StringComparison.OrdinalIgnoreCase)))
            {
                var updated = (lines.Length > 0 ? string.Join("\n", lines).TrimEnd() + "\n" : string.Empty) + "Tonga-Loadout\n";
                File.WriteAllText(modlistPath, updated, new UTF8Encoding(false));
                WriteDiag("已把 Tonga-Loadout 加入 plugins/modlist.txt。");
            }
            return (true, dataDir);
        }
        catch (Exception ex)
        {
            WriteDiag($"插件准备失败：{ex}");
            return (false, $"部署换队插件失败：{ex.Message}");
        }
    }

    private static void WriteFileAtomic(string path, string content) =>
        WriteFileAtomicBytes(path, new UTF8Encoding(false).GetBytes(content));

    private static void WriteFileAtomicBytes(string path, byte[] bytes)
    {
        var tmp = path + ".bfltmp";
        File.WriteAllBytes(tmp, bytes);
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>在点开局/选下拉框时立即把目标阵营写到插件目录；选默认时删除锁定文件，恢复游戏原生分队。</summary>
    public static void WriteTeamPreferenceFile(string? preference, string? playerName, string? level)
    {
        var pref = OfflineCompanyPaths.ResolvePluginDataDir() is { } d ? Path.Combine(d, TeamPrefFileName) : null;
        var targetTeam = ResolveTargetTeam(preference);
        if (targetTeam is not (1 or 2))
        {
            if (pref is not null && File.Exists(pref))
            {
                File.Delete(pref);
            }
            CancelAutoTeam();
            WriteDiag($"阵营偏好=default，已删除 {TeamPrefFileName}（不锁阵营，原生分队/换边）。");
            return;
        }

        var (ok, info) = EnsureTeamPluginReady();
        if (!ok)
        {
            throw new InvalidOperationException(info);
        }
        var dataDir = info;
        var cleanName = (playerName ?? string.Empty).Trim().Replace("|", string.Empty).Replace("\r", string.Empty).Replace("\n", string.Empty);
        if (!string.IsNullOrEmpty(cleanName))
        {
            _watchedPlayerName = cleanName;
        }
        var content = $"1|{targetTeam}|{cleanName}";
        WriteFileAtomic(Path.Combine(dataDir, TeamPrefFileName), content);
        WriteDiag($"已写入 {TeamPrefFileName}：{content}（level={level}）");
    }

    /// <summary>在后台监控并确认本机玩家已到目标队伍；真正的换队由插件读取 bfl_team_pref.txt 执行。</summary>
    public static void StartAutoEnsureTeam(int targetTeam, string? configuredPlayerName, string targetLevel, DateTime? notBeforeLocal, Action<string> report)
    {
        CancelAutoTeam();
        if (targetTeam is not (1 or 2))
        {
            return;
        }
        try
        {
            WriteTeamPreferenceFile(targetTeam == 1 ? Team1Preference : Team2Preference, configuredPlayerName, targetLevel);
        }
        catch (Exception ex)
        {
            WriteDiag($"StartAutoEnsureTeam 写偏好失败：{ex.Message}");
            report(ex.Message);
            return;
        }

        var cts = new CancellationTokenSource(TimeSpan.FromSeconds(160));
        lock (AutoLock)
        {
            _autoCts = cts;
        }
        WriteDiag($"启动阵营确认监控：targetTeam={targetTeam}，configuredName={configuredPlayerName ?? ""}，notBefore={notBeforeLocal:HH:mm:ss.fff}");
        _ = Task.Run(async () =>
        {
            var ct = cts.Token;
            try
            {
                await MonitorTeamCoreAsync(targetTeam, configuredPlayerName, targetLevel, notBeforeLocal, report, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                WriteDiag("阵营确认监控被取消。");
            }
            catch (Exception ex)
            {
                WriteDiag($"阵营确认监控异常：{ex}");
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

    private static async Task MonitorTeamCoreAsync(
        int targetTeam, string? configuredPlayerName, string targetLevel,
        DateTime? notBeforeLocal, Action<string> report, CancellationToken ct)
    {
        var start = DateTime.Now;
        var lastLog = DateTime.MinValue;
        report($"已预设目标阵营「{FactionTeamDesc(targetTeam, targetLevel)}」：地图加载后直接按该阵营分队；若当前已在图内会在 1 秒内切入并保持。");

        while (DateTime.Now - start < TimeSpan.FromSeconds(120))
        {
            ct.ThrowIfCancellationRequested();
            var playerName = ResolvePlayerName(configuredPlayerName);
            var currentTeam = string.IsNullOrEmpty(playerName) ? null : GetCurrentTeam(playerName, notBeforeLocal);
            if (currentTeam == targetTeam)
            {
                WriteDiag($"确认玩家已在目标队伍 #{targetTeam}（player={playerName}）。");
                report($"已确认目标阵营：{playerName} 当前在队伍 #{targetTeam}（{FactionTeamDesc(targetTeam, targetLevel)}），并持续锁定该阵营。");
                return;
            }

            if (DateTime.Now - lastLog >= TimeSpan.FromSeconds(6))
            {
                lastLog = DateTime.Now;
                WriteDiag($"监控中：player={playerName}，窗口内 currentTeam={currentTeam}，任意最新队伍={GetCurrentTeam(playerName, null)}，目标 #{targetTeam}");
            }
            await Task.Delay(1200, ct).ConfigureAwait(false);
        }
        WriteDiag("120 秒监控结束，仍未确认玩家进入目标队伍（偏好文件仍在插件侧生效）。");
        report($"目标阵营「{FactionTeamDesc(targetTeam, targetLevel)}」已在偏好文件中持续锁定，进图时会自动应用（长时间监控已结束，不再刷屏）。");
    }

    /// <summary>立即把玩家换到另一方（手动按钮用）：优先走单次文件指令；若已开启阵营锁定则同步翻转锁定目标。</summary>
    public static async Task<bool> SwitchLocalPlayerNowAsync(string? configuredPlayerName, Action<string> report)
    {
        var (ok, info) = EnsureTeamPluginReady();
        if (!ok)
        {
            report(info);
            return false;
        }
        var dataDir = info;
        var playerName = ResolvePlayerName(configuredPlayerName);
        if (string.IsNullOrWhiteSpace(playerName))
        {
            WriteDiag("手动换队：未能识别玩家名。");
            report("未能自动识别玩家名，请在「玩家名」框中填入游戏内 ID（TONGA 日志里 Player \"...\" 的名字）。");
            return false;
        }
        _watchedPlayerName = playerName;
        var before = GetCurrentTeam(playerName);
        var target = before == 2 ? 1 : 2;
        WriteDiag($"手动换队（插件桥接）：{playerName}，before={before}，target={target}");

        var prefPath = Path.Combine(dataDir, TeamPrefFileName);
        var prefEnabled = File.Exists(prefPath) &&
            File.ReadAllText(prefPath).StartsWith("1|", StringComparison.Ordinal);
        try
        {
            if (prefEnabled)
            {
                WriteFileAtomic(prefPath, $"1|{target}|{playerName}");
                WriteDiag($"已更新持久锁定目标为队伍 #{target}。");
            }
            else
            {
                WriteFileAtomic(Path.Combine(dataDir, TeamOnceFileName), $"{playerName}|{target}");
                WriteDiag($"已写入 {TeamOnceFileName}：{playerName}|{target}");
            }
        }
        catch (Exception ex)
        {
            WriteDiag($"手动换队写文件失败：{ex.Message}");
            report($"换队请求写入失败：{ex.Message}");
            return false;
        }

        report($"已下发换队请求（目标队伍 #{target}），等待插件执行…");
        for (var i = 0; i < 20; i++)
        {
            await Task.Delay(500).ConfigureAwait(false);
            var after = GetCurrentTeam(playerName);
            if (after == target)
            {
                WriteDiag($"手动换队确认成功：{playerName} -> 队伍 #{target}（耗时 {(i + 1) * 0.5:0.0}s）。");
                report($"换队成功：{playerName} 现在在队伍 #{target}（{FactionTeamDesc(target, Bf5Session.State?.Level)}）。");
                return true;
            }
        }
        WriteDiag($"手动换队 10 秒内未确认队伍变化（before={before}，仍为 {GetCurrentTeam(playerName)}）。");
        report($"已写入换队请求，但 10 秒内未收到换队回执。若这是本次更新后的首次测试且你还没重新开过图，请先点一次「开局 / 换图」让新插件脚本加载；仍不行请查看 Logs\\bf5-team-switch.log。");
        return false;
    }

    public static string FactionTeamDesc(int team, string? level)
    {
        var label = TeamOptionLabel(team, level);
        return team == 1 ? $"{label} · 队伍 1" : $"{label} · 队伍 2";
    }
}
