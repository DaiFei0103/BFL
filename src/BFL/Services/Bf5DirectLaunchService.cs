using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using BFL.Models;

namespace BFL.Services;

/// <summary>
/// BF5 离线「一键直启」编排：BFL 在后台完成旧流程里需要人工切换的步骤——
/// 1) 写 Frosty 默认配置与组合；2) 拉起 Tonga 启动器并自动点「启动 TONGA」进入等待注入态；
/// 3) 以 `FrostyModManager.exe -launch &lt;组合&gt;` 让 Frosty 自动应用模组并拉起 bfv.exe；
/// 4) 轮询等待游戏进程出现。
/// 不修改游戏目录文件；只改写 Frosty 配置（带一次原始备份）并向 Tonga 窗口发送一次鼠标点击。
/// </summary>
public static class Bf5DirectLaunchService
{
    private const int GameWaitTimeoutSeconds = 90;
    private const int TongaWindowTimeoutSeconds = 20;

    // Tonga 启动器「启动 TONGA」按钮在窗口客户区中的相对位置（本机 1920×1200 实测 322,466，DPI 缩放自适应）
    private const double TongaStartButtonRelX = 0.1677;
    private const double TongaStartButtonRelY = 0.3883;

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
            Stage("正在检查游戏与模组环境…");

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

            // 3. Frosty 管理器
            var frostyExe = ResolveFrostyExe(profile, gameDir, tongaExe);
            if (frostyExe is null)
            {
                Log("未找到 FrostyModManager.exe");
                return Fail("未找到 Frosty Mod 管理器（FrostyModManager.exe），请先在「版本设置 → 概览」指定路径", logPath, lines);
            }
            Log($"Frosty 管理器：{frostyExe}");

            // 4. 游戏已在运行则直接返回，避免重复拉起
            var running = FindGameProcesses(gameExe);
            if (running.Count > 0)
            {
                Log($"游戏已在运行，PID {running[0]}，跳过重复启动。");
                return new LaunchResult(true, $"游戏已在运行（PID {running[0]}）", logPath, running[0]);
            }

            // 5. Frosty 配置：默认 profile + 选中的模组组合
            Stage("正在准备 Frosty 配置…");
            if (!FrostyConfigService.EnsureAutoLaunch(gameDir, profile.FrostyPack, out var packName, out var configMessage))
            {
                Log($"Frosty 配置：{configMessage}");
                return Fail(configMessage, logPath, lines);
            }
            Log($"Frosty 配置：{configMessage}；配置路径 {FrostyConfigService.ConfigPath}");

            // 6. Tonga 进入等待注入态
            Stage("正在启动 Tonga 底座…");
            if (!EnsureTongaWaiting(tongaExe, Log))
            {
                return Fail("Tonga 启动器未能进入等待状态，详见日志", logPath, lines);
            }

            // 7. Frosty 自动 Launch
            Stage("正在应用模组并拉起游戏…");
            var steamLog = FindSteamConsoleLog();
            var steamLogOffset = 0L;
            if (steamLog is not null)
            {
                try
                {
                    steamLogOffset = new FileInfo(steamLog).Length;
                }
                catch
                {
                    // 读取长度失败时按 0 处理
                }
            }
            Log(steamLog is null
                ? "未定位到 Steam 日志：若出现 Steam「用自定义参数启动游戏」提示需要手动点「继续」"
                : $"Steam 日志：{steamLog}");
            var frostyPid = StartFrostyLaunch(frostyExe, packName, out var frostyStarted, out var frostyError);
            if (!frostyStarted)
            {
                Log($"Frosty 启动失败：{frostyError}");
                return Fail($"Frosty 启动失败：{frostyError}", logPath, lines);
            }
            Log($"Frosty 已启动（PID {frostyPid}），参数 -launch \"{packName}\"");

            // 8. 等待 bfv.exe 出现（期间自动确认 Steam 的「用自定义参数启动游戏」提示）
            Stage("等待游戏进程出现…");
            var prompt = new SteamPromptTracker(steamLog, steamLogOffset);
            var gamePid = WaitForGameProcess(gameExe, GameWaitTimeoutSeconds, Log, Stage, prompt);
            if (gamePid is null)
            {
                Log($"等待超时：{GameWaitTimeoutSeconds} 秒内未检测到 bfv.exe。");
                return Fail("等待超时：未检测到游戏进程（请查看日志确认 Frosty 是否自动执行了 Launch）", logPath, lines);
            }
            Log($"检测到游戏进程 bfv.exe，PID {gamePid}");

            // 9. 短暂观察是否秒退（例如被平台校验 / 反作弊拦截）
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
            return new LaunchResult(true, $"游戏已启动（PID {gamePid}，Frosty 组合 {packName}）", logPath, gamePid);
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

    private static string? ResolveFrostyExe(GameProfile profile, string gameDir, string tongaExe)
    {
        var configured = VersionScanner.ValidateFrosty(profile.FrostyPath);
        if (configured.State == CheckState.Ready && IsFrostyExe(configured.Path))
        {
            return configured.Path;
        }
        foreach (var candidate in VersionScanner.ScanFrostyCandidates(gameDir))
        {
            if (IsFrostyExe(candidate))
            {
                return candidate;
            }
        }
        // 与 Tonga 启动器同级的工具目录（如 G:\zhandiwuBOT\FrostyModManager）
        var tongaDir = Path.GetDirectoryName(tongaExe);
        var toolRoot = tongaDir is null ? null : Path.GetDirectoryName(tongaDir);
        foreach (var root in new[] { toolRoot, tongaDir })
        {
            var found = FindFileNear(root, "FrostyModManager.exe", 1);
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

    private static bool IsFrostyExe(string? path) =>
        !string.IsNullOrWhiteSpace(path) && File.Exists(path) &&
        (string.Equals(Path.GetFileName(path), "FrostyModManager.exe", StringComparison.OrdinalIgnoreCase) ||
         string.Equals(Path.GetFileName(path), "FrostyEditor.exe", StringComparison.OrdinalIgnoreCase));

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

    // ---------- Tonga 自动点击 ----------

    private static bool EnsureTongaWaiting(string tongaExe, Action<string> log)
    {
        var existing = FindProcessByPath(tongaExe);
        if (existing is not null)
        {
            log($"Tonga 启动器已在运行（PID {existing}），跳过拉起与自动点击。");
            return true;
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
            });
            if (tonga is null)
            {
                log("Tonga 进程未能创建。");
                return false;
            }
        }
        catch (Exception ex)
        {
            log($"Tonga 启动失败：{ex.Message}");
            return false;
        }

        log($"Tonga 已启动（PID {tonga.Id}），等待主窗口…");
        var hwnd = WaitForMainWindow(tonga, TongaWindowTimeoutSeconds);
        if (hwnd == IntPtr.Zero)
        {
            log("等待 Tonga 主窗口超时或进程已退出。");
            return false;
        }
        log($"Tonga 主窗口句柄 0x{hwnd.ToInt64():X}");

        // 等首帧渲染完成，避免点击落在界面尚未可交互时
        Thread.Sleep(1200);

        var previousForeground = GetForegroundWindow();
        try
        {
            if (!ClickTongaStart(hwnd, out var clickDetail))
            {
                log($"自动点击「启动 TONGA」失败：{clickDetail}");
                return false;
            }
            log($"已自动点击「启动 TONGA」：{clickDetail}");
        }
        finally
        {
            // 点击后最小化，不留在用户面前；把前台还给点击前的窗口
            ShowWindow(hwnd, SwRestore);
            ShowWindow(hwnd, SwMinimize);
            if (previousForeground != IntPtr.Zero)
            {
                SetForegroundWindow(previousForeground);
            }
        }

        Thread.Sleep(1000);
        try
        {
            if (tonga.HasExited)
            {
                log($"Tonga 进程在点击后退出（退出码 {tonga.ExitCode}）。");
                return false;
            }
        }
        catch
        {
            // 进程句柄不可用时按仍在运行处理
        }
        return true;
    }

    private static bool ClickTongaStart(IntPtr hwnd, out string message)
    {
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
        var x = origin.X + (int)Math.Round(width * TongaStartButtonRelX);
        var y = origin.Y + (int)Math.Round(height * TongaStartButtonRelY);

        // 置顶并激活，确保点击落在 Tonga 窗口而不是被其他窗口遮挡
        ShowWindow(hwnd, SwRestore);
        SetWindowPos(hwnd, HwndTopmost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpShowWindow);
        SetForegroundWindow(hwnd);
        Thread.Sleep(250);

        GetCursorPos(out var oldPos);
        SetCursorPos(x, y);
        Thread.Sleep(120);
        mouse_event(MouseEventLeftDown, 0, 0, 0, UIntPtr.Zero);
        Thread.Sleep(80);
        mouse_event(MouseEventLeftUp, 0, 0, 0, UIntPtr.Zero);
        Thread.Sleep(150);
        SetCursorPos(oldPos.X, oldPos.Y);
        SetWindowPos(hwnd, HwndNotTopmost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);

        message = $"({x},{y})";
        return true;
    }

    private static IntPtr WaitForMainWindow(Process process, int timeoutSeconds)
    {
        var deadline = Environment.TickCount64 + timeoutSeconds * 1000L;
        while (Environment.TickCount64 < deadline)
        {
            try
            {
                if (process.HasExited)
                {
                    return IntPtr.Zero;
                }
                process.Refresh();
                var hwnd = process.MainWindowHandle;
                if (hwnd != IntPtr.Zero && IsWindowVisible(hwnd))
                {
                    return hwnd;
                }
            }
            catch
            {
                return IntPtr.Zero;
            }
            Thread.Sleep(250);
        }
        return IntPtr.Zero;
    }

    // ---------- Frosty 与游戏进程 ----------

    private static int StartFrostyLaunch(string frostyExe, string packName, out bool started, out string error)
    {
        started = false;
        error = string.Empty;
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = frostyExe,
                WorkingDirectory = Path.GetDirectoryName(frostyExe) ?? string.Empty,
                UseShellExecute = false,
                CreateNoWindow = false,
                WindowStyle = ProcessWindowStyle.Minimized,
            };
            psi.ArgumentList.Add("-launch");
            psi.ArgumentList.Add(packName);
            var process = Process.Start(psi);
            if (process is null)
            {
                error = "系统未返回进程句柄";
                return 0;
            }
            var pid = process.Id;
            started = true;

            // Frosty 是 WPF 程序：窗口一出现就最小化，避免弹到前台抢焦点
            _ = Task.Run(() =>
            {
                try
                {
                    var deadline = Environment.TickCount64 + 15000;
                    while (Environment.TickCount64 < deadline)
                    {
                        if (process.HasExited)
                        {
                            break;
                        }
                        process.Refresh();
                        var hwnd = process.MainWindowHandle;
                        if (hwnd != IntPtr.Zero)
                        {
                            ShowWindow(hwnd, SwMinimize);
                        }
                        Thread.Sleep(120);
                    }
                }
                catch
                {
                    // 进程退出或无窗口时忽略
                }
            });
            return pid;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return 0;
        }
    }

    private sealed class SteamPromptTracker
    {
        public SteamPromptTracker(string? logPath, long offset)
        {
            LogPath = logPath;
            Offset = offset;
        }

        public string? LogPath { get; }
        public long Offset { get; }
        public bool Detected { get; set; }
        public bool Done { get; set; }
        public int Attempts { get; set; }
        public long LastAttemptTick { get; set; }
    }

    /// <summary>
    /// Frosty 通过 Steam 以自定义参数拉起 bfv.exe 时，Steam 客户端会弹出「用自定义参数启动游戏」确认框（CEF 渲染，无独立窗口句柄），
    /// 不点「继续」则 bfv.exe 永远不会启动。这里通过 Steam console_log.txt 的 ShowGameArgs 记录得知提示出现，
    /// 再在 Steam 主窗口中央偏下的固定相对位置点击蓝色「继续」按钮（像素颜色校验，避免误点）。
    /// </summary>
    private static bool HasSteamLaunchPrompt(SteamPromptTracker prompt)
    {
        if (prompt.LogPath is null)
        {
            return false;
        }
        try
        {
            using var stream = new FileStream(prompt.LogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var offset = prompt.Offset;
            if (offset > stream.Length)
            {
                offset = Math.Max(0, stream.Length - 8192);
            }
            stream.Seek(offset, SeekOrigin.Begin);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return reader.ReadToEnd().Contains("ShowGameArgs", StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    private static bool ConfirmSteamCustomArgsPrompt(Action<string> log)
    {
        try
        {
            // Steam 的 SDL_app 主界面窗口由 steamwebhelper.exe 承载（不是 steam.exe），两者都要收集
            var pids = new HashSet<int>();
            foreach (var processName in new[] { "steam", "steamwebhelper" })
            {
                foreach (var process in Process.GetProcessesByName(processName))
                {
                    pids.Add(process.Id);
                    process.Dispose();
                }
            }
            if (pids.Count == 0)
            {
                log("未找到 Steam 进程，无法自动确认启动提示。");
                return false;
            }
            // Process.MainWindowHandle 在 Steam 窗口最小化或 CEF 子窗口干扰下可能为 0，改为按 PID + SDL_app 类名枚举顶层窗口
            var hwnd = FindSteamWindow(pids);
            if (hwnd == IntPtr.Zero)
            {
                log("未找到 Steam 主窗口（SDL_app），无法自动确认启动提示。");
                return false;
            }
            // 最小化时窗口矩形会跑到屏幕外，先还原再读取尺寸
            ShowWindow(hwnd, SwRestore);
            Thread.Sleep(300);
            if (!GetWindowRect(hwnd, out var rect) ||
                rect.Right - rect.Left < 400 || rect.Bottom - rect.Top < 300)
            {
                log($"Steam 窗口尺寸异常（{rect.Left},{rect.Top},{rect.Right},{rect.Bottom}），未点击启动提示。");
                return false;
            }

            var scale = GetDpiForWindow(hwnd) / 96.0;
            if (scale <= 0)
            {
                scale = 1.0;
            }
            // Steam 确认框在其主窗口内居中；「继续」按钮中心约为窗口中心 +(4dp, 97dp)
            var x = (rect.Left + rect.Right) / 2 + (int)Math.Round(4 * scale);
            var y = (rect.Top + rect.Bottom) / 2 + (int)Math.Round(97 * scale);
            var sampleY = y - (int)Math.Round(12 * scale);
            if (!LooksLikeBlueButton(x, sampleY, out var colorText))
            {
                log($"检测到 Steam 启动确认提示，但 ({x},{sampleY}) 像素为 {colorText}，不是蓝色按钮，未自动点击；请手动点「继续」。");
                return false;
            }

            ShowWindow(hwnd, SwRestore);
            SetForegroundWindow(hwnd);
            Thread.Sleep(250);
            GetCursorPos(out var oldPos);
            SetCursorPos(x, y);
            Thread.Sleep(120);
            mouse_event(MouseEventLeftDown, 0, 0, 0, UIntPtr.Zero);
            Thread.Sleep(80);
            mouse_event(MouseEventLeftUp, 0, 0, 0, UIntPtr.Zero);
            Thread.Sleep(200);
            SetCursorPos(oldPos.X, oldPos.Y);
            log($"已自动点击 Steam 启动确认框「继续」：({x},{y})，像素 {colorText}");
            return true;
        }
        catch (Exception ex)
        {
            log($"自动确认 Steam 启动提示出错：{ex.Message}");
            return false;
        }
    }

    private static IntPtr FindSteamWindow(HashSet<int> pids)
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
            var className = new StringBuilder(64);
            GetClassNameW(h, className, className.Capacity);
            if (!string.Equals(className.ToString(), "SDL_app", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            if (!GetWindowRect(h, out var r))
            {
                return true;
            }
            var area = (long)(r.Right - r.Left) * (r.Bottom - r.Top);
            if (area > bestArea)
            {
                bestArea = area;
                best = h;
            }
            return true;
        }, IntPtr.Zero);
        return best;
    }

    private static bool LooksLikeBlueButton(int x, int y, out string colorText)
    {
        colorText = "n/a";
        var hdc = GetDC(IntPtr.Zero);
        if (hdc == IntPtr.Zero)
        {
            return false;
        }
        try
        {
            var color = GetPixel(hdc, x, y);
            if (color == 0xFFFFFFFF)
            {
                return false;
            }
            var r = (int)(color & 0xFF);
            var g = (int)((color >> 8) & 0xFF);
            var b = (int)((color >> 16) & 0xFF);
            colorText = $"RGB({r},{g},{b})";
            return b >= 120 && b - r >= 40 && b >= g + 15;
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, hdc);
        }
    }

    private static string? FindSteamConsoleLog()
    {
        foreach (var process in Process.GetProcessesByName("steam"))
        {
            try
            {
                var dir = Path.GetDirectoryName(process.MainModule?.FileName);
                if (!string.IsNullOrWhiteSpace(dir))
                {
                    var log = Path.Combine(dir, "logs", "console_log.txt");
                    if (File.Exists(log))
                    {
                        return log;
                    }
                }
            }
            catch
            {
                // 读取进程路径失败时尝试注册表
            }
            finally
            {
                process.Dispose();
            }
        }
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            if (key?.GetValue("SteamPath") is string path && !string.IsNullOrWhiteSpace(path))
            {
                var log = Path.Combine(path.Replace('/', '\\'), "logs", "console_log.txt");
                if (File.Exists(log))
                {
                    return log;
                }
            }
        }
        catch
        {
            // 注册表不可用时忽略
        }
        return null;
    }

    private static int? WaitForGameProcess(string gameExe, int timeoutSeconds, Action<string> log, Action<string> stage, SteamPromptTracker prompt)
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
            if (!prompt.Detected && HasSteamLaunchPrompt(prompt))
            {
                prompt.Detected = true;
                log("检测到 Steam「用自定义参数启动游戏」确认提示（ShowGameArgs）。");
            }
            if (prompt.Detected && !prompt.Done && Environment.TickCount64 - prompt.LastAttemptTick >= 2500)
            {
                prompt.LastAttemptTick = Environment.TickCount64;
                prompt.Attempts++;
                if (ConfirmSteamCustomArgsPrompt(log))
                {
                    prompt.Done = true;
                    stage("已确认 Steam 启动提示，等待游戏进程出现…");
                }
                else if (prompt.Attempts >= 4)
                {
                    prompt.Done = true;
                    log("多次尝试仍未能自动确认 Steam 提示；请手动点击 Steam 窗口里的「继续」。");
                    stage("请手动点击 Steam 窗口里的「继续」");
                }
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

    private static int? FindProcessByPath(string executable)
    {
        var target = Path.GetFullPath(executable);
        foreach (var process in Process.GetProcesses())
        {
            try
            {
                var path = process.MainModule?.FileName;
                if (!string.IsNullOrWhiteSpace(path) &&
                    string.Equals(Path.GetFullPath(path), target, StringComparison.OrdinalIgnoreCase))
                {
                    return process.Id;
                }
            }
            catch
            {
                // 系统进程或权限不足时跳过
            }
            finally
            {
                process.Dispose();
            }
        }
        return null;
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
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll")]
    private static extern uint GetPixel(IntPtr hdc, int x, int y);

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);
}
