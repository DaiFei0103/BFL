using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using BFL.Models;

namespace BFL.Services;

/// <summary>
/// BF5 离线「一键直启 + 自动主持」：点一次 BFL「启动游戏」后，BFL 在后台完成：
/// 1) 找到或拉起 DISPATCH（新版 Tonga 启动器）；
/// 2) 激活 DISPATCH 窗口 → 回到主页 → 截屏定位绿色启动按钮并点击（失败自动重试）；
/// 3) 等 bfv.exe 出现 → 等 Tonga 控制通道 127.0.0.1:11790 就绪 → 建立唯一长连接；
/// 4) 等游戏到主菜单 → 下发已保存的 BF5 规则（若有）→ 发送 server 消息自动开局；
/// 5) 等 clientstate 进入对局后返回。
/// 若游戏已在运行：直接接管 11790 控制通道；已在对局则原样返回，在主菜单则自动开局。
/// </summary>
public static class Bf5DirectLaunchService
{
    private const int GameWaitTimeoutSeconds = 90;
    private const int RconConnectTimeoutSeconds = 90;
    private const int MainMenuTimeoutSeconds = 120;
    private const int MatchStartTimeoutSeconds = 120;

    private const string DefaultLevel = "Levels/MP/MP_ArcticFjord/MP_ArcticFjord";
    private const string DefaultMode = "Breakthrough0";

    public static LaunchResult Launch(GameProfile profile, IProgress<string>? progress = null)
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

            // 3. 游戏已在运行：接管控制通道
            var running = FindGameProcesses(gameExe);
            if (running.Count > 0)
            {
                Log($"游戏已在运行（PID {running[0]}），尝试接管控制通道。");
                var attached = AttachAndHost(profile, running[0], config, logPath, lines, Log, Stage);
                if (attached.Started)
                {
                    WriteLog(logPath, lines);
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

            // 5. 主页绿色启动按钮
            Stage("正在通过 DISPATCH 启动游戏…");
            bool TryTrigger(IntPtr window, int firstAttempt)
            {
                for (var attempt = firstAttempt; attempt < firstAttempt + 4; attempt++)
                {
                    var before = dispatchLog is null ? -1 : FileLength(dispatchLog);
                    TryGoHome(window, Log);
                    if (!TryClickGreenButton(window, Log, out var detail))
                    {
                        Log($"第 {attempt} 次未点到绿色启动按钮：{detail}");
                        Thread.Sleep(1200);
                        continue;
                    }
                    Log($"第 {attempt} 次点击绿色启动按钮：{detail}");
                    var clickedAt = Environment.TickCount64;
                    while (Environment.TickCount64 - clickedAt < 8000)
                    {
                        Thread.Sleep(400);
                        if (FindGameProcesses(gameExe).Count > 0)
                        {
                            return true;
                        }
                        if (dispatchLog is not null && before >= 0 && LogHasNew(dispatchLog, before, "launching"))
                        {
                            return true;
                        }
                    }
                    Log("点击后 8 秒内未见启动迹象，准备重试。");
                }
                return false;
            }

            var triggered = TryTrigger(hwnd, 1);
            if (!triggered)
            {
                // DISPATCH 退出游戏后偶发停留在旧的「客户端模式」页面：按钮仍在但点击无响应 → 重启 DISPATCH 再来一轮
                Log("多次点击无反应，尝试重启 DISPATCH 后重试…");
                Stage("重启 DISPATCH 后重试…");
                KillDispatchWindowProcess(hwnd, Log);
                Thread.Sleep(1200);
                hwnd = EnsureDispatchWindow(dispatchExe, Log, out winError);
                if (hwnd == IntPtr.Zero)
                {
                    Log($"重启后 DISPATCH 窗口不可用：{winError}");
                    return Fail($"重启 DISPATCH 后窗口未能就绪：{winError}", logPath, lines);
                }
                Log($"重启后 DISPATCH 窗口句柄 0x{hwnd.ToInt64():X}");
                triggered = TryTrigger(hwnd, 5);
            }
            if (!triggered)
            {
                return Fail("未能触发 DISPATCH 启动游戏（多次点击绿色按钮均无反应）：请确认 DISPATCH 已登录且停在主页", logPath, lines);
            }

            // 6. 等 bfv.exe 出现
            Stage("等待游戏进程出现…");
            var gamePid = WaitForGameProcess(gameExe, GameWaitTimeoutSeconds, Log, Stage);
            if (gamePid is null)
            {
                return Fail($"等待超时：{GameWaitTimeoutSeconds} 秒内未检测到 bfv.exe（请查看 DISPATCH 日志确认启动过程）", logPath, lines);
            }
            Log($"检测到游戏进程 bfv.exe，PID {gamePid}");

            var launched = AttachAndHost(profile, gamePid.Value, config, logPath, lines, Log, Stage);
            if (launched.Started)
            {
                WriteLog(logPath, lines);
            }
            return launched;
        }
        catch (Exception ex)
        {
            Log($"异常：{ex}");
            return Fail($"启动异常：{ex.Message}", logPath, lines);
        }
    }

    // ---------- 控制通道 + 自动开局 ----------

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

        log("游戏已到主菜单，开始自动主持服务器…");

        // 先下发规则（若有保存值），再开局
        var rules = profile.Bf5Rules ?? new Bf5RulesState();
        if (rules.Toggles.Count > 0 || rules.Scales.Count > 0)
        {
            stage("正在应用 BF5 服务器规则…");
            try
            {
                var (sent, failed) = Bf5Session.ApplyRulesAsync(rules).GetAwaiter().GetResult();
                log($"规则下发：成功 {sent} 项，失败 {failed} 项");
            }
            catch (Exception ex)
            {
                log($"规则下发异常：{ex.Message}");
            }
            if (config.AttackerTickets > 0)
            {
                log("突破模式进攻方兵力：底层暂未暴露写入接口，本次未下发（见实测结论 §7）。");
            }
        }

        var mapName = Bf5CatalogService.MapDisplayName(config.Level);
        var modeName = Bf5CatalogService.ModeDisplayName(config.Mode);
        stage($"正在开局：{mapName} · {modeName}…");
        try
        {
            Bf5Session.SendServerAsync(config).GetAwaiter().GetResult();
            log($"已发送 server 消息：{config.Level} / {config.Mode}（{mapName} · {modeName}）");
        }
        catch (Exception ex)
        {
            log($"发送 server 消息失败：{ex.Message}");
            return Fail($"发送开局指令失败：{ex.Message}", logPath, lines);
        }

        var match = WaitForState(s => s.InMatch, MatchStartTimeoutSeconds, log, stage, "进入对局");
        if (match is null)
        {
            return Fail("已发送开局指令，但等待进入对局超时（请查看游戏画面与 Tonga 日志）", logPath, lines);
        }

        log($"已进入对局：{match.LevelName}/{match.ModeName}");
        return new LaunchResult(true,
            $"游戏已启动并自动开局：{Bf5CatalogService.MapDisplayName(match.Level)} · {Bf5CatalogService.ModeDisplayName(match.Mode, match.ModeName)}（PID {gamePid}）",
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
        if (!alreadyRunning)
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
        else
        {
            log("DISPATCH 进程已在运行，等待主窗口…");
        }

        var timeoutSeconds = alreadyRunning ? 20 : 40;
        var deadline = Environment.TickCount64 + timeoutSeconds * 1000L;
        while (Environment.TickCount64 < deadline)
        {
            hwnd = FindDispatchWindow();
            if (hwnd != IntPtr.Zero)
            {
                // 新拉起时多等一会儿让 WebView2 完成首屏渲染
                Thread.Sleep(alreadyRunning ? 600 : 2500);
                return hwnd;
            }
            Thread.Sleep(400);
        }
        error = $"等待 DISPATCH 主窗口超时（{timeoutSeconds} 秒）";
        return IntPtr.Zero;
    }

    /// <summary>结束指定窗口所属的 DISPATCH 进程树（仅当该进程确为 Dispatch.exe 时）。</summary>
    private static void KillDispatchWindowProcess(IntPtr hwnd, Action<string> log)
    {
        try
        {
            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == 0)
            {
                return;
            }
            using var proc = Process.GetProcessById((int)pid);
            if (!string.Equals(proc.ProcessName, "Dispatch", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            proc.Kill(entireProcessTree: true);
            log($"已结束无响应的 DISPATCH 进程（PID {pid}）");
        }
        catch (Exception ex)
        {
            log($"结束 DISPATCH 进程失败：{ex.Message}");
        }
    }

    private static IntPtr FindDispatchWindow()
    {
        var best = IntPtr.Zero;
        var bestScore = 0L;
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h))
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
            // 非最小化窗口优先（按面积取最大），最小化窗口兜底
            var score = iconic ? 1L : (long)w * hgt + 1;
            if (score > bestScore)
            {
                bestScore = score;
                best = h;
            }
            return true;
        }, IntPtr.Zero);
        return best;
    }

    /// <summary>把 DISPATCH 窗口置前并临时置顶，保证截屏与鼠标点击落在它上面。</summary>
    private static void ActivateWindow(IntPtr hwnd)
    {
        var fg = GetForegroundWindow();
        var curTid = GetCurrentThreadId();
        var fgTid = fg != IntPtr.Zero ? GetWindowThreadProcessId(fg, out _) : 0;
        var tgtTid = GetWindowThreadProcessId(hwnd, out _);
        if (fgTid != 0 && fgTid != curTid)
        {
            AttachThreadInput(curTid, fgTid, true);
        }
        if (tgtTid != 0 && tgtTid != curTid)
        {
            AttachThreadInput(curTid, tgtTid, true);
        }
        keybd_event(VkMenu, 0, 0, UIntPtr.Zero);
        keybd_event(VkMenu, 0, KeyEventKeyUp, UIntPtr.Zero);
        ShowWindow(hwnd, SwRestore);
        SetWindowPos(hwnd, HwndTopmost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpShowWindow);
        BringWindowToTop(hwnd);
        SetForegroundWindow(hwnd);
        SetFocus(hwnd);
        Thread.Sleep(350);
        if (fgTid != 0 && fgTid != curTid)
        {
            AttachThreadInput(curTid, fgTid, false);
        }
        if (tgtTid != 0 && tgtTid != curTid)
        {
            AttachThreadInput(curTid, tgtTid, false);
        }
    }

    private static void UntopWindow(IntPtr hwnd) =>
        SetWindowPos(hwnd, HwndNotTopmost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);

    /// <summary>点击顶部导航「主页」（相对客户区约 62.8% × 3.8%，按 1920×1170 实测），无论当前停在哪个页面都先回到有绿色启动按钮的首页。</summary>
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
        ActivateWindow(hwnd);
        var origin = new POINT();
        if (!ClientToScreen(hwnd, ref origin))
        {
            return;
        }
        var x = origin.X + (int)Math.Round(w * 0.628);
        var y = origin.Y + (int)Math.Round(h * 0.038);
        ClickAt(x, y);
        Thread.Sleep(1300);
        log($"已点击 DISPATCH「主页」导航（{x},{y}）");
    }

    private static readonly System.Drawing.Imaging.PixelFormat CaptureFormat = System.Drawing.Imaging.PixelFormat.Format32bppArgb;

    private static bool TryClickGreenButton(IntPtr hwnd, Action<string> log, out string detail)
    {
        detail = string.Empty;
        ActivateWindow(hwnd);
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
            return false;
        }
        var origin = new POINT();
        if (!ClientToScreen(hwnd, ref origin))
        {
            detail = "无法换算屏幕坐标";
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

        var tx = origin.X + (box.X0 + box.X1) / 2;
        var ty = origin.Y + (box.Y0 + box.Y1) / 2;
        ClickAt(tx, ty);
        UntopWindow(hwnd);
        detail = $"({tx},{ty})，绿色区域 {box.Count} 像素，窗口 {w}×{h}";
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

    private static void ClickAt(int x, int y)
    {
        GetCursorPos(out var old);
        SetCursorPos(x, y);
        Thread.Sleep(260);
        // 轻微抖动一次，确保界面引擎收到指针移动/悬浮事件后再按下
        SetCursorPos(x + 1, y);
        Thread.Sleep(140);
        SetCursorPos(x, y);
        Thread.Sleep(120);
        mouse_event(MouseEventLeftDown, 0, 0, 0, UIntPtr.Zero);
        Thread.Sleep(130);
        mouse_event(MouseEventLeftUp, 0, 0, 0, UIntPtr.Zero);
        Thread.Sleep(400);
        SetCursorPos(old.X, old.Y);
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
        config.MaxPlayers = Math.Clamp(config.MaxPlayers, 1, 64);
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
        config.AttackerTickets = Math.Max(0, config.AttackerTickets);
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

    private const int SwRestore = 9;
    private const byte VkMenu = 0x12;
    private const uint KeyEventKeyUp = 0x0002;
    private const uint MouseEventLeftDown = 0x0002;
    private const uint MouseEventLeftUp = 0x0004;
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
    private static extern IntPtr SetFocus(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern void mouse_event(uint dwFlags, uint dx, uint dy, uint dwData, UIntPtr dwExtraInfo);
}
