using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using BFL.Models;
using BFL.Services.Bf5Mods;

namespace BFL.Services;

/// <summary>
/// BF5 离线「一键直启」：点一次 BFL「启动游戏」后，BFL 在后台完成：
/// 1) 找到或拉起 DISPATCH（新版 Tonga 启动器）；
/// 2) 激活 DISPATCH 窗口 → 截屏定位绿色主按钮，用窗口消息（PostMessage）直接投递点击，最多 3 次；
/// 3) 等 bfv.exe 出现 → 等 Tonga 控制通道 127.0.0.1:11790 就绪 → 建立唯一长连接；
/// 4) 等游戏到主菜单 → 返回，不自动开局。
/// 5) 检测到 bfv.exe 后立即隐藏 DISPATCH 窗口（进程保留运行以维持 EA 许可与注入），
///    下次点「启动游戏」时再恢复显示同一进程的窗口。
/// 开局 / 换图完全交给玩家在 BF5 面板手动点击（避免游戏刚启动就加载地图，导致卡顿、进不去对局）。
/// 若游戏已在运行：直接接管 11790 控制通道；已在对局则原样返回，在主菜单则直接返回。
/// </summary>
public static class Bf5DirectLaunchService
{
    private const int GameWaitTimeoutSeconds = 90;
    private const int RconConnectTimeoutSeconds = 90;
    private const int MainMenuTimeoutSeconds = 120;

    private const string DefaultLevel = "Levels/MP/MP_ArcticFjord/MP_ArcticFjord";
    private const string DefaultMode = "Breakthrough0";

    public static LaunchResult Launch(GameProfile profile, IProgress<string>? progress = null)
    {
        // DISPATCH 窗口是每显示器 DPI 感知的（150% 缩放下逻辑 1280×780、物理 1920×1170）。
        // 启动线程切到 Per-Monitor V2，保证截屏、GetClientRect 与 PostMessage 坐标统一为物理像素。
        var previous = SetThreadDpiAwarenessContext(DpiAwarenessPerMonitorV2);
        try
        {
            return LaunchCore(profile, progress);
        }
        finally
        {
            if (previous != IntPtr.Zero)
            {
                SetThreadDpiAwarenessContext(previous);
            }
        }
    }

    private static LaunchResult LaunchCore(GameProfile profile, IProgress<string>? progress)
    {
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var logPath = Path.Combine(LaunchService.LogDir, $"bf5direct-{stamp}.log");
        var lines = new StringBuilder();
        void Log(string text) => lines.AppendLine($"[{DateTime.Now:HH:mm:ss}] {text}");
        void Stage(string text) => progress?.Report(text);

        try
        {
            Log($"BF5 离线一键直启（DISPATCH）：{profile.Name}（{profile.Family}）");
            Stage("正在检查游戏与 DISPATCH 环境…");

            // 1. 游戏本体
            var gameExe = !string.IsNullOrWhiteSpace(profile.GameExecutable)
                ? profile.GameExecutable
                : VersionScanner.ScanGameCandidates(GameFamily.BF5).FirstOrDefault();
            var gameCheck = VersionScanner.ValidateExecutable(gameExe, "BF5 游戏本体");
            Log($"游戏本体：{gameCheck.State} - {gameCheck.Message} - {gameCheck.Path}");
            if (gameCheck.State != CheckState.Ready)
            {
                return Fail("未找到有效的 BF5 游戏本体（bfv.exe），请先在「版本选择 / 版本设置」完成检测", logPath, lines);
            }
            gameExe = gameCheck.Path;

            // 2. DISPATCH
            var dispatchExe = DispatchLocator.ResolveExecutable(profile);
            if (dispatchExe is null)
            {
                Log("未找到 Dispatch.exe");
                return Fail(@"未找到 DISPATCH（%LOCALAPPDATA%\Programs\Dispatch\Dispatch.exe），请先安装 DISPATCH", logPath, lines);
            }
            Log($"DISPATCH：{dispatchExe}");
            var dispatchLog = DispatchLocator.ResolveLogPath();
            Log($"DISPATCH 日志：{dispatchLog ?? "（未找到）"}");

            var config = NormalizeConfig(profile.Bf5Server);
            profile.Bf5Server = config;
            Bf5Session.UpdateConfig(config);

            // 人机与人数上限同步：先把 DISPATCH 建服上限与 Tonga-Bots 配置落盘，避免超槽位加 bot 崩服。
            var gameDir = Path.GetDirectoryName(gameExe);
            bool highCap = Bf5HighCapService.IsHighCapRequested(config.MaxPlayers);
            // 高容量（>64）模式：DISPATCH max_players 必须保持 64（Tonga nset40=70），否则 EA 认证 nonceSize=0 失败；
            // 真正的 128 槽位与两端 PM 位宽由 Bf5HighCapService 内存服务实现。
            var mpSync = DispatchModSync.SyncMaxPlayers(highCap ? Bf5HighCapService.EaSafeMaxClientCount : config.MaxPlayers);
            Log("人数上限同步（DISPATCH）：" + mpSync.Message + (highCap ? "（128 人模式：启动槽位固定 64 保 EA 认证，内存扩容至 134）" : string.Empty));
            if (config.SyncBotsWithMaxPlayers || highCap)
            {
                var botSync = Bf5BotSyncService.SyncBots(gameDir, config.MaxPlayers);
                Log("人机上限同步（Tonga-Bots）：" + botSync.Message);
            }

            // 3. 游戏已在运行：接管控制通道
            var running = FindGameProcesses(gameExe);
            if (running.Count > 0)
            {
                Log($"游戏已在运行（PID {running[0]}），尝试接管控制通道。");
                if (highCap)
                {
                    Bf5HighCapService.StartEarly(running[0], config.MaxPlayers, Log);
                }
                // 游戏已在运行但 DISPATCH 窗口还露在外面：顺手隐藏
                var visibleDispatch = FindDispatchWindow();
                if (visibleDispatch != IntPtr.Zero)
                {
                    HideDispatchWindow(visibleDispatch, Log);
                }
                var attached = AttachAndHost(profile, running[0], config, logPath, lines, Log, Stage);
                if (attached.Started)
                {
                    WriteLog(logPath, lines);
                    StartExitWatcher(attached.ProcessId ?? running[0], logPath);
                }
                return attached;
            }

            // 4. DISPATCH 窗口
            Stage("正在准备 DISPATCH 窗口…");
            var hwnd = EnsureDispatchWindow(dispatchExe, Log, out var winError);
            if (hwnd == IntPtr.Zero)
            {
                Log($"DISPATCH 窗口不可用：{winError}");
                return Fail($"DISPATCH 窗口未能就绪：{winError}", logPath, lines);
            }
            Log($"DISPATCH 窗口句柄 0x{hwnd.ToInt64():X}");

            // 在点击绿色启动按钮之前先挂上 PID 预监视线程：bfv.exe 一创建就立即进入紧循环写 cfg20，
            // 保证客户端 PM（约 2.1 秒构造）必然读到目标容量，不被 500ms 轮询间隔耽误。
            if (highCap)
            {
                Bf5HighCapService.PrewarmForNextLaunch(config.MaxPlayers, Log);
                Log("已启动 bfv.exe PID 预监视线程（优先于主菜单与按钮检测挂载高容量写入）");
            }

            // 5. 主页绿色主按钮：窗口消息点击，最多 2 次（绝不循环重启 DISPATCH）
            Stage("正在通过 DISPATCH 启动游戏…");
            if (!TryTriggerLaunch(hwnd, gameExe, dispatchLog, Log, Stage, out var triggerError))
            {
                Log($"未能触发启动：{triggerError}");
                return Fail(triggerError, logPath, lines);
            }

            // 6. 等 bfv.exe 出现
            Stage("等待游戏进程出现…");
            var gamePid = WaitForGameProcess(gameExe, GameWaitTimeoutSeconds, Log, Stage);
            if (gamePid is null)
            {
                return Fail($"等待超时：{GameWaitTimeoutSeconds} 秒内未检测到 bfv.exe（请查看 DISPATCH 日志确认启动过程）", logPath, lines);
            }
            Log($"检测到游戏进程 bfv.exe，PID {gamePid}");

            // 客户端 PM 在进程启动约 2.1 秒时即按 cfg20 构造，必须最先挂上紧循环直写线程（早于隐藏 DISPATCH 窗口）。
            if (highCap)
            {
                Stage("正在挂载 128 人高容量内存服务…");
                Bf5HighCapService.StartEarly(gamePid.Value, config.MaxPlayers, Log);
            }

            // 游戏已经起来了：把 DISPATCH 窗口藏起来，进程继续在后台运行（EA 许可 / Tonga 注入不受影响）
            HideDispatchWindow(hwnd, Log);

            var launched = AttachAndHost(profile, gamePid.Value, config, logPath, lines, Log, Stage);
            if (launched.Started)
            {
                WriteLog(logPath, lines);
                StartExitWatcher(launched.ProcessId ?? gamePid.Value, logPath);
            }
            return launched;
        }
        catch (Exception ex)
        {
            Log($"异常：{ex}");
            return Fail($"启动异常：{ex.Message}", logPath, lines);
        }
    }

    // ---------- 控制通道（连接并等待主菜单，不自动开局） ----------

    private static LaunchResult AttachAndHost(
        GameProfile profile, int gamePid, Bf5ServerConfig config,
        string logPath, StringBuilder lines, Action<string> log, Action<string> stage)
    {
        stage("正在连接 Tonga 控制通道…");
        var client = ConnectRcon(RconConnectTimeoutSeconds, log);
        if (client is null)
        {
            return Fail("游戏进程已在运行，但连接 Tonga 控制通道（127.0.0.1:11790）超时：请确认 DISPATCH 已把 Tonga.dll 注入游戏", logPath, lines);
        }
        log("已连接 Tonga 控制通道（127.0.0.1:11790）");
        Bf5Session.UpdateConfig(config);

        stage("等待游戏进入主菜单…");
        var state = WaitForState(s => s.InMainMenu || s.InMatch, MainMenuTimeoutSeconds, log, stage, "游戏进入主菜单");
        if (state is null)
        {
            return Fail("控制通道已连接，但等待游戏进入主菜单超时（请查看游戏画面与 Tonga 日志）", logPath, lines);
        }

        if (state.InMatch)
        {
            log($"游戏已在对局中：{state.LevelName}/{state.ModeName}");
            return new LaunchResult(true,
                $"游戏已在运行（PID {gamePid}，当前对局：{Bf5CatalogService.MapDisplayName(state.Level)} · {Bf5CatalogService.ModeDisplayName(state.Mode, state.ModeName)}）",
                logPath, gamePid);
        }

        // 128 人高容量模式：到主菜单、自检完成之后才能写 .text / Tonga 内存补丁（启动早期改代码会被自检退出）。
        string highCapHint = string.Empty;
        if (Bf5HighCapService.IsHighCapRequested(config.MaxPlayers))
        {
            stage("正在应用 128 人高容量补丁…");
            Thread.Sleep(500);
            bool ok = Bf5HighCapService.EnsureMenuPatches(gamePid, log);
            highCapHint = ok
                ? "；128 人高容量内存补丁已就位，点「开局 / 换图」即可开打（1 真人 + 127 人机）"
                : "；高容量补丁未完全就位（详见启动日志，可重试「开局 / 换图」或重启游戏）";
        }

        // 只把游戏送到主菜单，不再自动发 server 消息开局：
        // 开局 / 换图由玩家在 BF5 面板点「开局 / 换图」触发，避免游戏刚启动就加载地图导致卡顿、进不去对局。
        log("游戏已到主菜单，不自动开局；等待玩家在 BF5 面板点击「开局 / 换图」。");

        return new LaunchResult(true,
            $"游戏已启动并到达主菜单（PID {gamePid}）：请在 BF5 面板选择地图与模式后点「开局 / 换图」{highCapHint}",
            logPath, gamePid);
    }

    private static DispatchRconClient? ConnectRcon(int timeoutSeconds, Action<string> log)
    {
        var deadline = Environment.TickCount64 + timeoutSeconds * 1000L;
        var lastLog = 0L;
        Exception? lastError = null;
        while (Environment.TickCount64 < deadline)
        {
            try
            {
                return Bf5Session.EnsureConnectedAsync(1800).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                lastError = ex;
                if (Environment.TickCount64 - lastLog > 8000)
                {
                    lastLog = Environment.TickCount64;
                    log($"控制通道尚未就绪（{ex.Message}），继续等待…");
                }
                Thread.Sleep(700);
            }
        }
        log($"连接控制通道超时：{lastError?.Message}");
        return null;
    }

    private static Bf5ClientState? WaitForState(Func<Bf5ClientState, bool> predicate, int timeoutSeconds,
        Action<string> log, Action<string> stage, string what)
    {
        var start = Environment.TickCount64;
        var deadline = start + timeoutSeconds * 1000L;
        var lastReport = start;
        var disconnectLogged = false;
        while (Environment.TickCount64 < deadline)
        {
            var state = Bf5Session.State;
            if (state is not null && predicate(state))
            {
                return state;
            }
            if (!Bf5Session.IsConnected && !disconnectLogged && Environment.TickCount64 - start > 3000)
            {
                disconnectLogged = true;
                log("控制通道当前不可用，继续等待恢复…");
            }
            if (Environment.TickCount64 - lastReport >= 8000)
            {
                lastReport = Environment.TickCount64;
                var waited = (Environment.TickCount64 - start) / 1000;
                log($"…仍在等待{what}（已等待 {waited} 秒）");
                stage($"等待{what}（已等待 {waited} 秒）…");
            }
            Thread.Sleep(400);
        }
        return null;
    }

    // ---------- DISPATCH 窗口自动化 ----------

    private static IntPtr EnsureDispatchWindow(string dispatchExe, Action<string> log, out string error)
    {
        error = string.Empty;
        var hwnd = FindDispatchWindow();
        if (hwnd != IntPtr.Zero)
        {
            log("DISPATCH 已在运行，复用现有窗口");
            return hwnd;
        }

        var alreadyRunning = Process.GetProcessesByName("Dispatch").Length > 0;
        if (alreadyRunning)
        {
            // 上一次启动后窗口被 BFL 隐藏了：恢复同一进程的窗口，不重复拉起进程
            var hidden = FindDispatchWindow(includeHidden: true);
            if (hidden != IntPtr.Zero)
            {
                ShowWindow(hidden, SwShow);
                if (IsIconic(hidden))
                {
                    ShowWindow(hidden, SwRestore);
                }
                log("DISPATCH 进程已在运行，已恢复此前隐藏的窗口");
                Thread.Sleep(900);
                return hidden;
            }
            log("DISPATCH 进程已在运行，等待主窗口…");
        }
        else
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = dispatchExe,
                    WorkingDirectory = Path.GetDirectoryName(dispatchExe) ?? string.Empty,
                    UseShellExecute = true,
                });
            }
            catch (Exception ex)
            {
                error = $"无法启动 DISPATCH：{ex.Message}";
                return IntPtr.Zero;
            }
            log("已启动 DISPATCH，等待窗口出现…");
        }

        var timeoutSeconds = alreadyRunning ? 20 : 40;
        var deadline = Environment.TickCount64 + timeoutSeconds * 1000L;
        while (Environment.TickCount64 < deadline)
        {
            hwnd = FindDispatchWindow();
            if (hwnd != IntPtr.Zero)
            {
                // 新拉起时多等一会儿让界面完成首屏绘制
                Thread.Sleep(alreadyRunning ? 600 : 2500);
                return hwnd;
            }
            Thread.Sleep(400);
        }
        error = $"等待 DISPATCH 主窗口超时（{timeoutSeconds} 秒）";
        return IntPtr.Zero;
    }

    /// <summary>
    /// 游戏进程已经起来后把 DISPATCH 窗口隐藏（SW_HIDE），让用户看不到它的界面。
    /// 实测隐藏后 Dispatch.exe 继续存活，EA 许可与已注入的 Tonga.dll / 11790 控制通道不受影响；
    /// 下次点「启动游戏」时 <see cref="EnsureDispatchWindow"/> 会把同一进程的窗口恢复显示。
    /// </summary>
    private static void HideDispatchWindow(IntPtr hwnd, Action<string> log)
    {
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd))
        {
            return;
        }
        if (!IsWindowVisible(hwnd))
        {
            log("DISPATCH 窗口已处于隐藏状态");
            return;
        }
        ShowWindow(hwnd, SwHide);
        log("已隐藏 DISPATCH 窗口（进程继续在后台运行）");
    }

    // ---------- 游戏退出后的收尾：恢复显示 DISPATCH 窗口，随即关闭 DISPATCH ----------

    private static readonly object ExitWatchLock = new();
    private static int _watchedGamePid;

    /// <summary>
    /// 游戏成功启动后挂一个后台监视线程：等 bfv.exe 退出 → 把之前被隐藏的 DISPATCH 窗口
    /// 恢复显示（SW_SHOW）→ 立即关闭 DISPATCH 进程。
    /// 目的：不留下「隐藏的后台单实例」——否则用户单独双击 DISPATCH 快捷方式时没有窗口，
    /// 会表现为“DISPATCH 打不开”。
    /// </summary>
    private static void StartExitWatcher(int gamePid, string logPath)
    {
        lock (ExitWatchLock)
        {
            if (_watchedGamePid == gamePid)
            {
                return;
            }
            _watchedGamePid = gamePid;
        }

        var thread = new Thread(() =>
        {
            try
            {
                while (IsGameAlive(gamePid))
                {
                    Thread.Sleep(1500);
                }
                Bf5HighCapService.NotifyGameExited(gamePid);

                // 已被更新的启动流程接管（玩家又开了一局）：不处理，交给新监视线程
                if (Volatile.Read(ref _watchedGamePid) != gamePid)
                {
                    return;
                }

                // 稍等，避免玩家刚关闭后又立刻重开一局时误关 DISPATCH
                Thread.Sleep(1200);
                if (Process.GetProcessesByName("bfv").Length > 0)
                {
                    AppendWatchLog(logPath, "bfv.exe 已退出，但又有新的游戏进程在运行，保持 DISPATCH 不动");
                    return;
                }

                CloseDispatchAfterGameExit(logPath);
            }
            catch (Exception ex)
            {
                AppendWatchLog(logPath, $"游戏退出监视线程异常：{ex.Message}");
            }
        })
        {
            IsBackground = true,
            Name = "BFL-BF5-GameExitWatch",
        };
        thread.Start();
    }

    private static bool IsGameAlive(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return !p.HasExited;
        }
        catch
        {
            return false;
        }
    }

    private static void CloseDispatchAfterGameExit(string logPath)
    {
        // 1) 把之前隐藏的 DISPATCH 窗口恢复显示
        var hwnd = FindDispatchWindow(includeHidden: true);
        if (hwnd != IntPtr.Zero)
        {
            ShowWindow(hwnd, SwShow);
            if (IsIconic(hwnd))
            {
                ShowWindow(hwnd, SwRestore);
            }
            AppendWatchLog(logPath, "游戏已退出：已恢复显示 DISPATCH 窗口");
            Thread.Sleep(400);
        }

        var procs = Process.GetProcessesByName("Dispatch");
        if (procs.Length == 0)
        {
            AppendWatchLog(logPath, "游戏已退出：DISPATCH 进程已不在运行");
            return;
        }

        // 2) 先正常关闭（WM_CLOSE），5 秒内没退出再强杀
        foreach (var p in procs)
        {
            try
            {
                if (!p.HasExited)
                {
                    p.CloseMainWindow();
                }
            }
            catch
            {
                // 忽略：后面统一兜底
            }
        }

        var deadline = Environment.TickCount64 + 5000;
        while (Environment.TickCount64 < deadline && Process.GetProcessesByName("Dispatch").Length > 0)
        {
            Thread.Sleep(300);
        }

        var remaining = Process.GetProcessesByName("Dispatch");
        if (remaining.Length > 0)
        {
            foreach (var p in remaining)
            {
                try
                {
                    if (!p.HasExited)
                    {
                        p.Kill(entireProcessTree: true);
                    }
                }
                catch
                {
                    // 进程可能刚好自行退出
                }
            }
            AppendWatchLog(logPath, "游戏已退出：已关闭 DISPATCH 进程（强制结束）");
        }
        else
        {
            AppendWatchLog(logPath, "游戏已退出：已关闭 DISPATCH 进程");
        }
    }

    private static void AppendWatchLog(string logPath, string message)
    {
        try
        {
            var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {message}{Environment.NewLine}";
            File.AppendAllText(logPath, line, new UTF8Encoding(false));
        }
        catch
        {
            // 日志不可写时不阻塞收尾
        }
    }

    private static IntPtr FindDispatchWindow(bool includeHidden = false)
    {
        var best = IntPtr.Zero;
        var bestScore = 0L;
        EnumWindows((h, _) =>
        {
            var visible = IsWindowVisible(h);
            if (!visible && !includeHidden)
            {
                return true;
            }
            var len = GetWindowTextLength(h);
            if (len <= 0)
            {
                return true;
            }
            var sb = new StringBuilder(len + 1);
            GetWindowText(h, sb, sb.Capacity);
            var title = sb.ToString().Trim();
            var cls = new StringBuilder(128);
            GetClassName(h, cls, cls.Capacity);
            // 严格匹配 DISPATCH 本体（类 Dispatch.Window / 标题恰为 DISPATCH），
            // 避免把资源管理器文件夹窗口「Dispatch - 文件资源管理器」误当成 DISPATCH。
            if (!string.Equals(title, "DISPATCH", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(cls.ToString(), "Dispatch.Window", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            if (!GetWindowRect(h, out var r))
            {
                return true;
            }
            var w = r.Right - r.Left;
            var hgt = r.Bottom - r.Top;
            var iconic = IsIconic(h);
            if (!iconic && (w < 400 || hgt < 300))
            {
                return true;
            }
            // 可见窗口一律优先（按面积取最大），隐藏/最小化窗口仅在显式允许时兜底
            var area = iconic ? 0L : (long)w * hgt;
            var score = (visible ? 1L << 40 : 0L) + area + 1;
            if (score > bestScore)
            {
                bestScore = score;
                best = h;
            }
            return true;
        }, IntPtr.Zero);
        return best;
    }

    /// <summary>
    /// 把 DISPATCH 窗口临时置顶并切到前台，保证截屏不被遮挡且窗口消息点击被界面接受。
    /// 实测 DISPATCH 只响应前台状态下的点击；AttachThreadInput/keybd_event 组合在这里反而抢不到前台，
    /// 因此只用 SetWindowPos(topmost) + SetForegroundWindow，并在失败时补一次 BringWindowToTop。
    /// </summary>
    private static void ActivateWindow(IntPtr hwnd)
    {
        if (IsIconic(hwnd))
        {
            ShowWindow(hwnd, SwRestore);
        }
        SetWindowPos(hwnd, HwndTopmost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpShowWindow);
        if (GetForegroundWindow() != hwnd)
        {
            SetForegroundWindow(hwnd);
            Thread.Sleep(220);
            if (GetForegroundWindow() != hwnd)
            {
                BringWindowToTop(hwnd);
                SetForegroundWindow(hwnd);
            }
        }
        Thread.Sleep(320);
    }

    private static void UntopWindow(IntPtr hwnd) =>
        SetWindowPos(hwnd, HwndNotTopmost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);

    /// <summary>
    /// 触发 DISPATCH 启动游戏：截屏定位绿色主按钮，用窗口消息直接投递点击，最多 3 次。
    /// DISPATCH 的启动是两步状态机：若停在产品入口（绿色「游玩 TONGA」），点一次只进入客户端模式
    /// （日志出现 "TONGA: enter client mode"），页面切换动画结束后再点绿色「启动游戏」才真正拉起 bfv.exe；
    /// 刚启动或刚切页时界面可能尚未接受点击，因此允许再补点一次。最多 3 次，绝不重启 DISPATCH 循环重试。
    /// </summary>
    private static bool TryTriggerLaunch(IntPtr hwnd, string gameExe, string? dispatchLog,
        Action<string> log, Action<string> stage, out string error)
    {
        error = string.Empty;
        var lastDetail = "点击无响应";
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            var before = dispatchLog is null ? -1 : FileLength(dispatchLog);
            var found = TryClickGreenButton(hwnd, log, out var detail);
            if (!found)
            {
                lastDetail = detail;
                log($"第 {attempt} 次未找到绿色按钮：{detail}");
                if (attempt == 1)
                {
                    // 可能停在别的页面：用窗口消息点一下顶部「主页」导航后重新定位
                    TryGoHome(hwnd, log);
                    found = TryClickGreenButton(hwnd, log, out detail);
                    if (!found)
                    {
                        lastDetail = detail;
                        log($"回到主页后仍未找到绿色按钮：{detail}");
                    }
                }
                if (!found)
                {
                    Thread.Sleep(800);
                    continue;
                }
            }
            stage($"正在触发游戏启动（第 {attempt} 次点击）…");
            log($"第 {attempt} 次点击绿色按钮：{detail}");
            var clickedAt = Environment.TickCount64;
            var modeSwitch = false;
            while (Environment.TickCount64 - clickedAt < 8000)
            {
                Thread.Sleep(300);
                if (FindGameProcesses(gameExe).Count > 0)
                {
                    return true;
                }
                if (dispatchLog is not null && before >= 0)
                {
                    if (LogHasNew(dispatchLog, before, "launching"))
                    {
                        return true;
                    }
                    if (!modeSwitch && LogHasNew(dispatchLog, before, "enter client mode"))
                    {
                        modeSwitch = true;
                        // 等页面切换动画与按钮激活完成再点「启动游戏」，过早点击会被界面忽略
                        Thread.Sleep(2500);
                        break;
                    }
                }
            }
            if (modeSwitch)
            {
                log("已进入 TONGA 客户端模式，等待页面切换完成后继续点击绿色「启动游戏」按钮。");
                continue;
            }
            log($"第 {attempt} 次点击后 8 秒内未见启动迹象。");
        }
        error = $"未能触发 DISPATCH 启动游戏（最多尝试 3 次，{lastDetail}）：请确认 DISPATCH 已登录 EA 账号并停在 TONGA 页面";
        return false;
    }

    /// <summary>用窗口消息点击顶部导航「主页」（相对客户区约 62.8% × 3.8%），不移动真实鼠标。</summary>
    private static void TryGoHome(IntPtr hwnd, Action<string> log)
    {
        if (!GetClientRect(hwnd, out var rc))
        {
            return;
        }
        var w = rc.Right - rc.Left;
        var h = rc.Bottom - rc.Top;
        if (w < 600 || h < 400)
        {
            return;
        }
        var x = (int)Math.Round(w * 0.628);
        var y = (int)Math.Round(h * 0.038);
        PostClick(hwnd, x, y);
        Thread.Sleep(1100);
        log($"已点击 DISPATCH「主页」导航（客户区 {x},{y}）");
    }

    private static readonly System.Drawing.Imaging.PixelFormat CaptureFormat = System.Drawing.Imaging.PixelFormat.Format32bppArgb;

    /// <summary>
    /// 截取 DISPATCH 窗口客户区画面，找最大的绿色连通块（主按钮），换算成客户区坐标后用窗口消息投递点击。
    /// 不使用真实鼠标/光标，也不要求窗口处于前台焦点；只在截屏瞬间把窗口临时置前避免被遮挡。
    /// </summary>
    private static bool TryClickGreenButton(IntPtr hwnd, Action<string> log, out string detail)
    {
        detail = string.Empty;
        ActivateWindow(hwnd);
        if (GetForegroundWindow() != hwnd)
        {
            log("提示：DISPATCH 窗口未能切到前台，本次点击可能不生效。");
        }
        if (!GetClientRect(hwnd, out var rc))
        {
            detail = "无法读取窗口客户区";
            return false;
        }
        var w = rc.Right - rc.Left;
        var h = rc.Bottom - rc.Top;
        if (w < 200 || h < 200)
        {
            detail = $"窗口尺寸异常（{w}×{h}）";
            UntopWindow(hwnd);
            return false;
        }
        var origin = new POINT();
        if (!ClientToScreen(hwnd, ref origin))
        {
            detail = "无法换算屏幕坐标";
            UntopWindow(hwnd);
            return false;
        }

        GreenBox? box = null;
        try
        {
            using var bmp = new System.Drawing.Bitmap(w, h, CaptureFormat);
            using (var g = System.Drawing.Graphics.FromImage(bmp))
            {
                g.CopyFromScreen(origin.X, origin.Y, 0, 0, new System.Drawing.Size(w, h), System.Drawing.CopyPixelOperation.SourceCopy);
            }
            var data = bmp.LockBits(new System.Drawing.Rectangle(0, 0, w, h), System.Drawing.Imaging.ImageLockMode.ReadOnly, CaptureFormat);
            try
            {
                var px = new byte[data.Stride * h];
                Marshal.Copy(data.Scan0, px, 0, px.Length);
                box = FindLargestGreenBox(px, data.Stride, w, h);
            }
            finally
            {
                bmp.UnlockBits(data);
            }
        }
        catch (Exception ex)
        {
            detail = $"截屏失败：{ex.Message}";
            UntopWindow(hwnd);
            return false;
        }

        if (box is null || box.Count < 1500)
        {
            detail = box is null ? "未找到绿色按钮" : $"绿色连通块过小（{box.Count} 像素），可能不在主页或按钮未渲染";
            UntopWindow(hwnd);
            return false;
        }

        var cx = (box.X0 + box.X1) / 2;
        var cy = (box.Y0 + box.Y1) / 2;
        PostClick(hwnd, cx, cy);
        UntopWindow(hwnd);
        detail = $"客户区 ({cx},{cy})，绿色区域 {box.Count} 像素，窗口 {w}×{h}";
        return true;
    }

    private sealed record GreenBox(int X0, int Y0, int X1, int Y1, int Count);

    /// <summary>与实机脚本同款规则：G&gt;110 且 G-R&gt;25 且 G-B&gt;25 的连通块，取像素数最大的（主页绿色启动按钮）。</summary>
    private static GreenBox? FindLargestGreenBox(byte[] px, int stride, int w, int h)
    {
        var mask = new byte[w * h];
        for (var y = 0; y < h; y++)
        {
            var row = y * stride;
            var mrow = y * w;
            for (var x = 0; x < w; x++)
            {
                var i = row + x * 4;
                int b = px[i];
                int g = px[i + 1];
                int r = px[i + 2];
                if (g > 110 && g > r + 25 && g > b + 25)
                {
                    mask[mrow + x] = 1;
                }
            }
        }

        var seen = new byte[w * h];
        var stack = new int[4096];
        GreenBox? best = null;
        for (var start = 0; start < mask.Length; start++)
        {
            if (mask[start] == 0 || seen[start] != 0)
            {
                continue;
            }
            var sp = 0;
            stack[sp++] = start;
            seen[start] = 1;
            int x0 = start % w, x1 = x0, y0 = start / w, y1 = y0, count = 0;
            while (sp > 0)
            {
                var cur = stack[--sp];
                count++;
                var cx = cur % w;
                var cy = cur / w;
                if (cx < x0) x0 = cx;
                if (cx > x1) x1 = cx;
                if (cy < y0) y0 = cy;
                if (cy > y1) y1 = cy;

                if (cx + 1 < w)
                {
                    var ni = cur + 1;
                    if (mask[ni] != 0 && seen[ni] == 0)
                    {
                        seen[ni] = 1;
                        PushStack(ref stack, ref sp, ni);
                    }
                }
                if (cx > 0)
                {
                    var ni = cur - 1;
                    if (mask[ni] != 0 && seen[ni] == 0)
                    {
                        seen[ni] = 1;
                        PushStack(ref stack, ref sp, ni);
                    }
                }
                if (cy + 1 < h)
                {
                    var ni = cur + w;
                    if (mask[ni] != 0 && seen[ni] == 0)
                    {
                        seen[ni] = 1;
                        PushStack(ref stack, ref sp, ni);
                    }
                }
                if (cy > 0)
                {
                    var ni = cur - w;
                    if (mask[ni] != 0 && seen[ni] == 0)
                    {
                        seen[ni] = 1;
                        PushStack(ref stack, ref sp, ni);
                    }
                }
            }
            if (count >= 625 && (best is null || count > best.Count))
            {
                best = new GreenBox(x0, y0, x1, y1, count);
            }
        }
        return best;
    }

    private static void PushStack(ref int[] stack, ref int sp, int value)
    {
        if (sp == stack.Length)
        {
            Array.Resize(ref stack, stack.Length * 2);
        }
        stack[sp++] = value;
    }

    /// <summary>
    /// 以窗口消息方式在客户区 (x, y) 投递一次左键点击，不移动/不占用真实鼠标、不需要窗口焦点。
    /// 实测 DISPATCH 的 D3D 自绘界面会响应 WM_LBUTTONDOWN/UP，与真实点击等效。
    /// </summary>
    private static void PostClick(IntPtr hwnd, int x, int y)
    {
        var lp = (IntPtr)(((y & 0xFFFF) << 16) | (x & 0xFFFF));
        PostMessage(hwnd, WmMouseMove, IntPtr.Zero, lp);
        Thread.Sleep(170);
        PostMessage(hwnd, WmLeftButtonDown, (IntPtr)MkLeftButton, lp);
        Thread.Sleep(90);
        PostMessage(hwnd, WmLeftButtonUp, IntPtr.Zero, lp);
        Thread.Sleep(220);
    }

    // ---------- 进程 / 日志工具 ----------

    private static int? WaitForGameProcess(string gameExe, int timeoutSeconds, Action<string> log, Action<string> stage)
    {
        var startTick = Environment.TickCount64;
        var deadline = startTick + timeoutSeconds * 1000L;
        var lastReport = startTick;
        while (Environment.TickCount64 < deadline)
        {
            var pids = FindGameProcesses(gameExe);
            if (pids.Count > 0)
            {
                return pids[0];
            }
            var now = Environment.TickCount64;
            if (now - lastReport >= 5000)
            {
                lastReport = now;
                var waited = (now - startTick) / 1000;
                log($"…仍在等待游戏进程（已等待 {waited} 秒）");
                stage($"等待游戏进程出现（已等待 {waited} 秒）…");
            }
            Thread.Sleep(500);
        }
        return null;
    }

    /// <summary>
    /// BFL 退出时的兜底：若 DISPATCH 窗口当前处于隐藏状态（游戏启动后被 BFL 隐藏），
    /// 把它恢复显示，避免留下「有进程、没窗口」的隐藏单实例——那种状态下用户单独双击
    /// DISPATCH 快捷方式不会有窗口，看起来像“打不开”。
    /// 只恢复显示，不关闭 DISPATCH 进程（游戏可能仍在运行；游戏退出后的关闭由监视线程负责）。
    /// </summary>
    public static void RestoreHiddenDispatchWindow()
    {
        try
        {
            var hwnd = FindDispatchWindow(includeHidden: true);
            if (hwnd == IntPtr.Zero || !IsWindow(hwnd) || IsWindowVisible(hwnd))
            {
                return;
            }
            ShowWindow(hwnd, SwShow);
            if (IsIconic(hwnd))
            {
                ShowWindow(hwnd, SwRestore);
            }
        }
        catch
        {
            // 退出兜底：失败不影响 BFL 正常关闭
        }
    }

    /// <summary>当前是否有 bfv.exe 进程在运行（用于界面实时刷新真实运行状态，不依赖历史结果）。</summary>
    public static bool GameProcessRunning()
    {
        try
        {
            var list = Process.GetProcessesByName("bfv");
            var any = list.Length > 0;
            foreach (var p in list)
            {
                p.Dispose();
            }
            return any;
        }
        catch
        {
            return false;
        }
    }

    private static List<int> FindGameProcesses(string gameExe)
    {
        var name = Path.GetFileNameWithoutExtension(gameExe);
        var fullPath = Path.GetFullPath(gameExe);
        var pids = new List<int>();
        foreach (var process in Process.GetProcessesByName(name))
        {
            try
            {
                var path = process.MainModule?.FileName;
                if (!string.IsNullOrWhiteSpace(path) &&
                    string.Equals(Path.GetFullPath(path), fullPath, StringComparison.OrdinalIgnoreCase))
                {
                    pids.Add(process.Id);
                }
                else if (string.IsNullOrWhiteSpace(path))
                {
                    // 读不到模块路径时按同名进程计入
                    pids.Add(process.Id);
                }
            }
            catch
            {
                pids.Add(process.Id);
            }
            finally
            {
                process.Dispose();
            }
        }
        return pids;
    }

    private static long FileLength(string path)
    {
        try
        {
            return new FileInfo(path).Length;
        }
        catch
        {
            return -1;
        }
    }

    private static bool LogHasNew(string path, long fromOffset, string needle)
    {
        try
        {
            if (!File.Exists(path))
            {
                return false;
            }
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fromOffset < 0 || fromOffset > fs.Length)
            {
                fromOffset = 0;
            }
            fs.Seek(fromOffset, SeekOrigin.Begin);
            using var reader = new StreamReader(fs, Encoding.UTF8);
            return reader.ReadToEnd().Contains(needle, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static Bf5ServerConfig NormalizeConfig(Bf5ServerConfig? raw)
    {
        var config = raw?.Clone() ?? new Bf5ServerConfig();
        config.ServerName = string.IsNullOrWhiteSpace(config.ServerName) ? "BFL 离线服务器" : config.ServerName.Trim();
        config.Password ??= string.Empty;
        config.MaxPlayers = Math.Clamp(config.MaxPlayers, 1, 128);
        config.TicketCountScale = Math.Clamp(config.TicketCountScale <= 0 ? 100 : config.TicketCountScale, 10, 1000);
        config.RoundTimeLimit = Math.Clamp(config.RoundTimeLimit <= 0 ? 300 : config.RoundTimeLimit, 0, 1000);
        config.Tickrate = config.Tickrate <= 0 ? 1 : config.Tickrate;
        if (string.IsNullOrWhiteSpace(config.Level))
        {
            config.Level = DefaultLevel;
        }
        if (string.IsNullOrWhiteSpace(config.Mode))
        {
            config.Mode = DefaultMode;
        }
        // 素材可用时校正地图/模式组合，避免下发游戏无法识别的模式 id
        if (Bf5CatalogService.IsAvailable)
        {
            var map = Bf5CatalogService.FindMap(config.Level)
                      ?? Bf5CatalogService.Maps.FirstOrDefault(m => m.Level.StartsWith("Levels/MP/", StringComparison.OrdinalIgnoreCase));
            if (map is not null)
            {
                config.Level = map.Level;
                if (map.Modes.Count > 0 && !map.Modes.Any(m => string.Equals(m.Id, config.Mode, StringComparison.OrdinalIgnoreCase)))
                {
                    config.Mode = map.Modes.Any(m => m.Id == DefaultMode) ? DefaultMode : map.Modes[0].Id;
                }
            }
        }
        config.Rotation = (config.Rotation ?? [])
            .Where(r => !string.IsNullOrWhiteSpace(r.Level) && !string.IsNullOrWhiteSpace(r.Mode))
            .Select(r => new Bf5RotationEntry(r.Level, r.Mode))
            .ToList();
        // 当前地图/模式也纳入轮换的“当前项”判断由 Bf5Session 负责
        return config;
    }

    private static LaunchResult Fail(string message, string logPath, StringBuilder lines)
    {
        WriteLog(logPath, lines);
        return new LaunchResult(false, message, logPath, null);
    }

    private static void WriteLog(string path, StringBuilder lines)
    {
        try
        {
            Directory.CreateDirectory(LaunchService.LogDir);
            File.WriteAllText(path, lines.ToString(), new UTF8Encoding(false));
        }
        catch
        {
            // 日志不可写时不阻塞启动
        }
    }

    // ---------- Win32 ----------

    private const int SwHide = 0;
    private const int SwShow = 5;
    private const int SwRestore = 9;
    private const uint WmMouseMove = 0x0200;
    private const uint WmLeftButtonDown = 0x0201;
    private const uint WmLeftButtonUp = 0x0202;
    private const int MkLeftButton = 0x0001;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpShowWindow = 0x0040;
    private static readonly IntPtr HwndTopmost = new(-1);
    private static readonly IntPtr HwndNotTopmost = new(-2);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLength(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool BringWindowToTop(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    private static readonly IntPtr DpiAwarenessPerMonitorV2 = new(-4);

    [DllImport("user32.dll")]
    private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr dpiContext);
}
