using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using BFL.Models;

namespace BFL.Services;

/// <summary>
/// BF5 离线「一键直启」编排：点一次「启动游戏」后，由 BFL 在后台走通 Tonga 启动器的原生路径——
/// 1) 拉起 Tonga 启动器（已在运行则直接复用）；
/// 2) 点击首页「启动 TONGA」进入二级页；
/// 3) 点击「开始游戏」，由 Tonga 重启底座进程并经 EA / Steam 原生拉起 bfv.exe（无需 Frosty，无自定义参数弹窗）；
/// 4) 轮询等待 bfv.exe 出现并确认存活。
/// 不修改游戏目录文件；只向 Tonga 启动器窗口发送两次鼠标点击，并把它的窗口最小化，避免抢焦点。
/// </summary>
public static class Bf5DirectLaunchService
{
    private const int GameWaitTimeoutSeconds = 120;
    private const int TongaWindowTimeoutSeconds = 20;

    // Tonga 启动器按钮在窗口客户区中的相对位置（本机 1920×1200 实测：首页「启动 TONGA」≈(322,466)、二级页「开始游戏」≈(308,549)）
    private const double TongaStartButtonRelX = 0.1677;
    private const double TongaStartButtonRelY = 0.3883;
    private const double TongaPlayButtonRelX = 0.1604;
    private const double TongaPlayButtonRelY = 0.4575;

    public static LaunchResult Launch(GameProfile profile, IProgress<string>? progress = null)
    {
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var logPath = Path.Combine(LaunchService.LogDir, $"bf5direct-{stamp}.log");
        var lines = new StringBuilder();
        void Log(string text) => lines.AppendLine($"[{DateTime.Now:HH:mm:ss}] {text}");
        void Stage(string text) => progress?.Report(text);

        try
        {
            Log($"BF5 离线一键直启：{profile.Name}（{profile.Family}）");
            Stage("正在检查游戏与 Tonga 底座…");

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
            var gameDir = Path.GetDirectoryName(gameExe) ?? string.Empty;

            // 2. Tonga 启动器
            var baseDir = !string.IsNullOrWhiteSpace(profile.BaseDirectory) && Directory.Exists(profile.BaseDirectory)
                ? profile.BaseDirectory
                : VersionScanner.ScanBaseCandidates(GameFamily.BF5, gameDir).FirstOrDefault();
            var tongaExe = ResolveTongaLauncher(profile, baseDir, gameDir);
            if (tongaExe is null)
            {
                Log("未找到 TongaLauncher.exe");
                return Fail("未找到 Tonga 启动器（TongaLauncher.exe），请先在「版本设置 → 概览」登记离线底座", logPath, lines);
            }
            Log($"Tonga 启动器：{tongaExe}");

            // 3. 游戏已在运行则直接返回，避免重复拉起
            var running = FindGameProcesses(gameExe);
            if (running.Count > 0)
            {
                Log($"游戏已在运行，PID {running[0]}，跳过重复启动。");
                return new LaunchResult(true, $"游戏已在运行（PID {running[0]}）", logPath, running[0]);
            }

            // 4. Tonga 启动器进入可点击状态
            Stage("正在启动 Tonga 底座…");
            var launcherPid = EnsureTongaWindow(tongaExe, Log, out var window, out var startError);
            if (window == IntPtr.Zero || launcherPid == 0)
            {
                Log($"Tonga 启动器窗口不可用：{startError}");
                return Fail($"Tonga 启动器未能就绪：{startError}", logPath, lines);
            }
            Log($"Tonga 启动器窗口就绪（PID {launcherPid}，句柄 0x{window.ToInt64():X}）");

            // 5. 首页「启动 TONGA」→ 二级页「开始游戏」
            Stage("正在通过 Tonga 启动游戏…");
            var previousForeground = GetForegroundWindow();
            if (!ClickTongaButtons(window, Log, out var clickError))
            {
                Log($"自动点击 Tonga 按钮失败：{clickError}");
                return Fail($"自动操作 Tonga 启动器失败：{clickError}", logPath, lines);
            }
            if (previousForeground != IntPtr.Zero && previousForeground != window)
            {
                SetForegroundWindow(previousForeground);
            }
            // 二级页点击「开始游戏」后 Tonga 会重启自身并弹出新窗口，后台静默最小化，不干扰用户
            StartTongaMinimizeWatcher(Log);

            // 6. 等待 bfv.exe 出现（期间若 Tonga 窗口仍在原位，说明第二次点击可能未生效，自动重试一次）
            Stage("等待游戏进程出现…");
            var gamePid = WaitForGameProcess(gameExe, launcherPid, tongaExe, GameWaitTimeoutSeconds, Log, Stage, previousForeground);
            if (gamePid is null)
            {
                Log($"等待超时：{GameWaitTimeoutSeconds} 秒内未检测到 bfv.exe。");
                return Fail("等待超时：未检测到游戏进程（请查看日志确认 Tonga 启动器是否完成了启动）", logPath, lines);
            }
            Log($"检测到游戏进程 bfv.exe，PID {gamePid}");

            // 7. 短暂观察是否秒退（例如被平台校验 / 反作弊拦截）
            Thread.Sleep(2500);
            if (!IsProcessAlive(gamePid.Value))
            {
                Log($"游戏进程 PID {gamePid} 在 2.5 秒内退出，判定为启动失败。");
                WriteLog(logPath, lines);
                return new LaunchResult(false,
                    "游戏进程已拉起但随即退出，通常是被平台校验拦截：请先确认 Steam / EA 已登录，并能从平台正常启动原版游戏",
                    logPath, null);
            }

            Log("游戏进程存活，启动成功。");
            WriteLog(logPath, lines);
            return new LaunchResult(true, $"游戏已启动（PID {gamePid}，由 Tonga 底座托管）", logPath, gamePid);
        }
        catch (Exception ex)
        {
            Log($"异常：{ex.Message}");
            return Fail($"启动异常：{ex.Message}", logPath, lines);
        }
    }

    // ---------- 路径解析 ----------

    private static string? ResolveTongaLauncher(GameProfile profile, string? baseDir, string? gameDir)
    {
        if (IsTongaLauncher(profile.BaseExecutable))
        {
            return profile.BaseExecutable;
        }
        var resolved = VersionScanner.ResolveBaseLauncher(GameFamily.BF5, profile.BaseExecutable, baseDir, gameDir);
        if (IsTongaLauncher(resolved))
        {
            return resolved;
        }
        foreach (var root in new[] { baseDir, resolved is null ? null : Path.GetDirectoryName(resolved) })
        {
            var found = FindFileNear(root, "TongaLauncher.exe", 1);
            if (found is not null)
            {
                return found;
            }
        }
        return null;
    }

    private static bool IsTongaLauncher(string? path) =>
        !string.IsNullOrWhiteSpace(path) && File.Exists(path) &&
        string.Equals(Path.GetFileName(path), "TongaLauncher.exe", StringComparison.OrdinalIgnoreCase);

    private static string? FindFileNear(string? root, string fileName, int subDirDepth)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
        {
            return null;
        }
        var direct = Path.Combine(root, fileName);
        if (File.Exists(direct))
        {
            return direct;
        }
        if (subDirDepth <= 0)
        {
            return null;
        }
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(root))
            {
                var deeper = FindFileNear(dir, fileName, subDirDepth - 1);
                if (deeper is not null)
                {
                    return deeper;
                }
            }
        }
        catch
        {
            // 无权限的子目录跳过
        }
        return null;
    }

    // ---------- Tonga 启动器窗口 ----------

    /// <summary>
    /// 返回 Tonga 启动器主窗口与其 PID：已有实例则复用（并还原最小化），否则新拉起并等待首帧。
    /// </summary>
    private static int EnsureTongaWindow(string tongaExe, Action<string> log, out IntPtr window, out string error)
    {
        error = string.Empty;
        window = IntPtr.Zero;

        var existingPid = FindTongaLauncherPidWithWindow(tongaExe);
        if (existingPid != 0)
        {
            var existingWindow = FindMainWindowOfPids(new HashSet<int> { existingPid });
            if (existingWindow != IntPtr.Zero)
            {
                log($"Tonga 启动器已在运行（PID {existingPid}），复用现有窗口。");
                if (!RestoreTongaWindow(existingWindow, log))
                {
                    error = "还原 Tonga 启动器窗口失败";
                    return 0;
                }
                window = existingWindow;
                return existingPid;
            }
        }

        Process? tonga;
        try
        {
            tonga = Process.Start(new ProcessStartInfo
            {
                FileName = tongaExe,
                WorkingDirectory = Path.GetDirectoryName(tongaExe) ?? string.Empty,
                UseShellExecute = false,
                CreateNoWindow = false,
                WindowStyle = ProcessWindowStyle.Normal,
            });
            if (tonga is null)
            {
                error = "系统未返回进程句柄";
                return 0;
            }
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return 0;
        }

        var pid = tonga.Id;
        log($"Tonga 启动器已启动（PID {pid}），等待主窗口…");
        var hwnd = WaitForMainWindow(tonga, TongaWindowTimeoutSeconds, log);
        if (hwnd == IntPtr.Zero)
        {
            error = "等待 Tonga 主窗口超时或进程已退出";
            return 0;
        }
        log($"Tonga 主窗口句柄 0x{hwnd.ToInt64():X}");

        // 由本进程拉起的 Tonga 可能以最小化/隐藏态出现（继承启动参数），先还原到正常窗口再等首帧
        RestoreTongaWindow(hwnd, log);
        Thread.Sleep(1200);
        window = hwnd;
        return pid;
    }

    /// <summary>把（可能被最小化的）Tonga 启动器窗口还原到正常尺寸，等动画落定后再返回。</summary>
    private static bool RestoreTongaWindow(IntPtr hwnd, Action<string> log)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            ShowWindow(hwnd, SwRestore);
            Thread.Sleep(450);
            if (!GetWindowRect(hwnd, out var rect))
            {
                return false;
            }
            var w = rect.Right - rect.Left;
            var h = rect.Bottom - rect.Top;
            if (!IsIconic(hwnd) && w >= 400 && h >= 300)
            {
                if (attempt > 0)
                {
                    log($"Tonga 启动器窗口已还原（{w}×{h}，第 {attempt + 1} 次尝试）。");
                }
                return true;
            }
        }
        log("Tonga 启动器窗口多次还原后仍处于最小化/异常尺寸。");
        return false;
    }

    private static int FindTongaLauncherPidWithWindow(string tongaExe)
    {
        var target = Path.GetFullPath(tongaExe);
        foreach (var process in Process.GetProcessesByName("TongaLauncher"))
        {
            try
            {
                var path = process.MainModule?.FileName;
                if (!string.IsNullOrWhiteSpace(path) &&
                    string.Equals(Path.GetFullPath(path), target, StringComparison.OrdinalIgnoreCase) &&
                    FindMainWindowOfPids(new HashSet<int> { process.Id }) != IntPtr.Zero)
                {
                    return process.Id;
                }
            }
            catch
            {
                // 读不到模块路径时跳过
            }
            finally
            {
                process.Dispose();
            }
        }
        return 0;
    }

    private static IntPtr FindMainWindowOfPids(HashSet<int> pids)
    {
        var best = IntPtr.Zero;
        var bestArea = 0L;
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h))
            {
                return true;
            }
            GetWindowThreadProcessId(h, out var pid);
            if (!pids.Contains((int)pid))
            {
                return true;
            }
            if (!GetWindowRect(h, out var r))
            {
                return true;
            }
            var w = r.Right - r.Left;
            var hgt = r.Bottom - r.Top;
            // 最小化窗口的矩形会缩到屏幕外的小尺寸，放行 iconic 状态的窗口（随后会 ShowWindow 还原）
            if (!IsIconic(h) && (w < 200 || hgt < 200))
            {
                return true;
            }
            var area = (long)w * hgt;
            if (area > bestArea)
            {
                bestArea = area;
                best = h;
            }
            return true;
        }, IntPtr.Zero);
        return best;
    }

    private static IntPtr WaitForMainWindow(Process process, int timeoutSeconds, Action<string> log)
    {
        var deadline = Environment.TickCount64 + timeoutSeconds * 1000L;
        while (Environment.TickCount64 < deadline)
        {
            try
            {
                if (process.HasExited)
                {
                    log($"Tonga 进程已退出（退出码 {(TryGetExitCode(process))}）。");
                    return IntPtr.Zero;
                }
                process.Refresh();
                var hwnd = process.MainWindowHandle;
                if (hwnd != IntPtr.Zero && IsWindowVisible(hwnd))
                {
                    return hwnd;
                }
                // 某些启动阶段 Process.MainWindowHandle 为 0，按 PID 枚举顶层窗口兜底
                var fallback = FindMainWindowOfPids(new HashSet<int> { process.Id });
                if (fallback != IntPtr.Zero)
                {
                    return fallback;
                }
            }
            catch (Exception ex)
            {
                log($"等待 Tonga 主窗口异常：{ex.GetType().Name} {ex.Message}");
                return IntPtr.Zero;
            }
            Thread.Sleep(250);
        }
        log($"等待 Tonga 主窗口超时（{timeoutSeconds} 秒）。");
        return IntPtr.Zero;
    }

    private static string TryGetExitCode(Process process)
    {
        try
        {
            return process.ExitCode.ToString();
        }
        catch (Exception ex)
        {
            return $"未知（{ex.GetType().Name}）";
        }
    }

    private static bool ClickTongaButtons(IntPtr window, Action<string> log, out string error)
    {
        error = string.Empty;
        // 点击期间（含页面切换动画）暂停后台最小化，避免把待点击的窗口提前最小化
        Volatile.Write(ref _minimizePauseUntil, Environment.TickCount64 + 6000);
        if (!ClickAtRelative(window, TongaStartButtonRelX, TongaStartButtonRelY, out var firstDetail))
        {
            error = $"点击「启动 TONGA」失败：{firstDetail}";
            return false;
        }
        log($"已点击「启动 TONGA」：{firstDetail}");

        // 等二级页切换动画稳定后再点「开始游戏」
        Thread.Sleep(1500);

        if (!ClickAtRelative(window, TongaPlayButtonRelX, TongaPlayButtonRelY, out var secondDetail))
        {
            error = $"点击「开始游戏」失败：{secondDetail}";
            return false;
        }
        log($"已点击「开始游戏」：{secondDetail}");
        return true;
    }

    private static bool ClickAtRelative(IntPtr hwnd, double relX, double relY, out string message)
    {
        // 先还原并激活窗口：最小化/隐藏状态下的窗口坐标与客户区不可靠，必须在还原后再测量点击位置
        ShowWindow(hwnd, SwRestore);
        SetWindowPos(hwnd, HwndTopmost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpShowWindow);
        SetForegroundWindow(hwnd);
        Thread.Sleep(450);

        if (!GetClientRect(hwnd, out var rc))
        {
            message = "无法读取 Tonga 窗口尺寸";
            return false;
        }
        var width = rc.Right - rc.Left;
        var height = rc.Bottom - rc.Top;
        if (width < 200 || height < 200)
        {
            message = $"Tonga 窗口尺寸异常（{width}×{height}）";
            return false;
        }
        var origin = new POINT();
        if (!ClientToScreen(hwnd, ref origin))
        {
            message = "无法换算屏幕坐标";
            return false;
        }
        var x = origin.X + (int)Math.Round(width * relX);
        var y = origin.Y + (int)Math.Round(height * relY);

        GetCursorPos(out var oldPos);
        SetCursorPos(x, y);
        Thread.Sleep(120);
        mouse_event(MouseEventLeftDown, 0, 0, 0, UIntPtr.Zero);
        Thread.Sleep(80);
        mouse_event(MouseEventLeftUp, 0, 0, 0, UIntPtr.Zero);
        Thread.Sleep(150);
        SetCursorPos(oldPos.X, oldPos.Y);
        SetWindowPos(hwnd, HwndNotTopmost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);

        message = $"({x},{y})，窗口 {width}×{height}";
        return true;
    }

    /// <summary>
    /// 后台把点击「开始游戏」后 Tonga 重启弹出的新窗口最小化（约 40 秒），避免盖住桌面或抢焦点。
    /// </summary>
    private static long _minimizePauseUntil;

    private static void StartTongaMinimizeWatcher(Action<string> log)
    {
        _ = Task.Run(() =>
        {
            var deadline = Environment.TickCount64 + 40000;
            try
            {
                while (Environment.TickCount64 < deadline)
                {
                    if (Environment.TickCount64 < Volatile.Read(ref _minimizePauseUntil))
                    {
                        Thread.Sleep(150);
                        continue;
                    }
                    var pids = new HashSet<int>();
                    foreach (var process in Process.GetProcessesByName("TongaLauncher"))
                    {
                        pids.Add(process.Id);
                        process.Dispose();
                    }
                    if (pids.Count > 0)
                    {
                        EnumWindows((h, _) =>
                        {
                            if (!IsWindowVisible(h) || IsIconic(h))
                            {
                                return true;
                            }
                            GetWindowThreadProcessId(h, out var pid);
                            if (!pids.Contains((int)pid))
                            {
                                return true;
                            }
                            if (GetWindowRect(h, out var r) && r.Right - r.Left >= 200 && r.Bottom - r.Top >= 200)
                            {
                                ShowWindow(h, SwMinimize);
                            }
                            return true;
                        }, IntPtr.Zero);
                    }
                    Thread.Sleep(300);
                }
            }
            catch
            {
                // 后台最小化失败不影响启动
            }
        });
    }

    private static int? WaitForGameProcess(string gameExe, int launcherPid, string tongaExe, int timeoutSeconds,
        Action<string> log, Action<string> stage, IntPtr previousForeground)
    {
        var startTick = Environment.TickCount64;
        var deadline = startTick + timeoutSeconds * 1000L;
        var lastReport = startTick;
        var lastRetryTick = startTick;
        var retries = 0;
        var launcherGone = false;
        while (Environment.TickCount64 < deadline)
        {
            var pids = FindGameProcesses(gameExe);
            if (pids.Count > 0)
            {
                return pids[0];
            }

            // 原启动器进程退出 = Tonga 已接管并重启了底座，接下来只需等游戏进程
            if (!launcherGone && !IsProcessAlive(launcherPid))
            {
                launcherGone = true;
                log("Tonga 启动器已切换到启动流程，继续等待游戏进程。");
                stage("Tonga 正在拉起游戏，等待游戏进程出现…");
            }

            // 点击后 8 秒仍无任何进展（原启动器还活着）→ 说明「开始游戏」可能没点到，重新找窗口再点一次
            var now = Environment.TickCount64;
            if (!launcherGone && retries < 2 && now - lastRetryTick >= 8000)
            {
                retries++;
                lastRetryTick = now;
                var pid = FindTongaLauncherPidWithWindow(tongaExe);
                var window = pid != 0 ? FindMainWindowOfPids(new HashSet<int> { pid }) : IntPtr.Zero;
                var retryError = string.Empty;
                if (window != IntPtr.Zero && ClickTongaButtons(window, log, out retryError))
                {
                    log($"未检测到启动迹象，已重试点击「开始游戏」（第 {retries} 次）。");
                    if (previousForeground != IntPtr.Zero && previousForeground != window)
                    {
                        SetForegroundWindow(previousForeground);
                    }
                }
                else
                {
                    log($"重试点击未执行：{retryError}");
                }
            }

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

    // ---------- 进程工具 ----------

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
                // 读不到模块路径（权限/位数不同）时按同名进程计入
                pids.Add(process.Id);
            }
            finally
            {
                process.Dispose();
            }
        }
        return pids;
    }

    private static bool IsProcessAlive(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch
        {
            return false;
        }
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
    private const int SwMinimize = 6;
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

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern void mouse_event(uint dwFlags, uint dx, uint dy, uint dwData, UIntPtr dwExtraInfo);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);
}
