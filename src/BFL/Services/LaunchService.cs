using System.Diagnostics;
using System.IO;
using System.Text;
using BFL.Models;

namespace BFL.Services;

public sealed record LaunchResult(
    bool Started,
    string Message,
    string? LogPath,
    int? ProcessId);

/// <summary>
/// 启动前检查 → 组装进程 → 执行并落盘日志。
/// 只启动用户已登记的游戏或离线底座程序，不写入/修改游戏目录。
/// </summary>
public static class LaunchService
{
    /// <summary>日志目录：优先落在 BFL 仓库根目录下的 Logs（便于人手查看/调整），非源码运行时退回配置目录。</summary>
    public static string LogDir => Path.Combine(ResolveRepoRoot() ?? ProfileStore.ConfigDir, "Logs");

    private static string? ResolveRepoRoot()
    {
        try
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            for (var i = 0; i < 8 && dir is not null; i++, dir = dir.Parent)
            {
                if (Directory.Exists(Path.Combine(dir.FullName, ".git")) ||
                    File.Exists(Path.Combine(dir.FullName, "BFL.sln")) ||
                    Directory.Exists(Path.Combine(dir.FullName, "src", "BFL")))
                {
                    return dir.FullName;
                }
            }
        }
        catch
        {
            // 路径不可读时退回配置目录
        }
        return null;
    }

    public static LaunchResult Launch(GameProfile profile, bool offlineMode)
    {
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var logPath = Path.Combine(LogDir, $"launch-{stamp}.log");
        var lines = new StringBuilder();
        void Log(string text)
        {
            lines.AppendLine($"[{DateTime.Now:HH:mm:ss}] {text}");
        }

        Log($"启动请求：{profile.Name}（{profile.Family}），模式：{(offlineMode ? "离线" : "正版")}");

        var report = VersionScanner.Detect(profile);
        Log($"游戏本体：{report.Game.State} - {report.Game.Message}");
        Log($"离线底座：{report.Base.State} - {report.Base.Message}");
        Log($"寒霜管理器：{report.Frosty.State} - {report.Frosty.Message}");

        if (report.Game.State != CheckState.Ready)
        {
            Log("中止：游戏主程序缺失或无效，请先在「版本选择」完成检测。");
            WriteLog(logPath, lines);
            return new LaunchResult(false, report.Game.Message, logPath, null);
        }
        if (offlineMode && report.Base.State == CheckState.Missing)
        {
            Log("中止：离线模式缺少离线底座，请导入本地底座或切换正版模式。");
            WriteLog(logPath, lines);
            return new LaunchResult(false, "未检测到离线底座，无法以离线模式启动", logPath, null);
        }
        if (offlineMode && report.Base.State == CheckState.Unrecognized)
        {
            Log("提示：底座目录未识别为已知指纹，按用户手动指定继续。");
        }

        var target = offlineMode && !string.IsNullOrWhiteSpace(profile.BaseExecutable) && File.Exists(profile.BaseExecutable)
            ? profile.BaseExecutable
            : report.Game.Path;
        if (offlineMode && target == report.Game.Path &&
            !string.IsNullOrWhiteSpace(profile.BaseExecutable) && !File.Exists(profile.BaseExecutable))
        {
            Log("提示：已配置的底座启动程序不存在，退回启动游戏主程序。");
        }

        var workingDir = !string.IsNullOrWhiteSpace(profile.WorkingDirectory) && Directory.Exists(profile.WorkingDirectory)
            ? profile.WorkingDirectory
            : Path.GetDirectoryName(target) ?? string.Empty;

        var isBf1AlphaSolo = profile.Family == GameFamily.BF1 && IsBf1AlphaSoloHost(target);
        var psi = new ProcessStartInfo
        {
            FileName = target,
            Arguments = profile.LaunchArguments ?? string.Empty,
            WorkingDirectory = isBf1AlphaSolo ? Path.GetDirectoryName(target)! : workingDir,
            UseShellExecute = false,
            RedirectStandardOutput = !isBf1AlphaSolo,
            RedirectStandardError = !isBf1AlphaSolo,
            CreateNoWindow = !isBf1AlphaSolo,
        };
        if (isBf1AlphaSolo)
        {
            // Alpha 底座的 dinput8.dll 只有在 BF1BOT_ALPHA_SOLO=1 时才以单机 Solo 模式加载 bf1bot.dll
            // 并接管 EA 平台许可校验；缺该变量会直接弹「Please launch the game from your distribution platform」并以 50 退出。
            foreach (var key in psi.Environment.Keys.Where(k => k.StartsWith("BF1BOT_ALPHA_", StringComparison.OrdinalIgnoreCase)).ToList())
            {
                psi.Environment.Remove(key);
            }
            psi.Environment["BF1BOT_ALPHA_SOLO"] = "1";
            Log("检测到 BF1 Alpha Solo 底座，注入环境变量 BF1BOT_ALPHA_SOLO=1（绕过发行平台校验的单人模式）。");

            // BFL 自有模组方案（ModData\BFL）：部署有效且开启「启动时加载 BFL 模组」时由 BFL 自己加 -dataPath
            var bf1ModArg = Bf1Mods.Bf1ModDeployService.ResolveSoloLaunchArgument(Path.GetDirectoryName(target)!);
            if (!string.IsNullOrWhiteSpace(bf1ModArg))
            {
                psi.Arguments = string.IsNullOrWhiteSpace(psi.Arguments)
                    ? bf1ModArg
                    : psi.Arguments.TrimEnd() + " " + bf1ModArg;
                Log("加载 BFL 模组方案：" + bf1ModArg);
            }

            // 重生时间与线程数在上游属于启动命令行参数（读 Solo\config.txt 的 [OfflineAI] 生成），首页「启动」也必须带上。
            var aiSoloArgs = Bf1Ai.Bf1AiService.SoloLaunchArgumentsFromConfig(Path.GetDirectoryName(target)!);
            if (!string.IsNullOrWhiteSpace(aiSoloArgs))
            {
                psi.Arguments = string.IsNullOrWhiteSpace(psi.Arguments)
                    ? aiSoloArgs
                    : psi.Arguments.TrimEnd() + " " + aiSoloArgs;
                Log("加载功能调节启动参数：" + aiSoloArgs);
            }
        }
        Log($"命令：\"{psi.FileName}\" {psi.Arguments}");
        Log($"工作目录：{psi.WorkingDirectory}");

        try
        {
            var process = Process.Start(psi);
            if (process is null)
            {
                Log("失败：系统未返回进程句柄。");
                WriteLog(logPath, lines);
                return new LaunchResult(false, "启动失败：未创建进程", logPath, null);
            }
            Log($"已启动，PID {process.Id}");
            if (!isBf1AlphaSolo)
            {
                process.OutputDataReceived += (_, e) =>
                {
                    if (!string.IsNullOrWhiteSpace(e.Data))
                    {
                        AppendLogLine(logPath, $"[输出] {e.Data}");
                    }
                };
                process.ErrorDataReceived += (_, e) =>
                {
                    if (!string.IsNullOrWhiteSpace(e.Data))
                    {
                        AppendLogLine(logPath, $"[错误] {e.Data}");
                    }
                };
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
            }
            process.EnableRaisingEvents = true;
            process.Exited += (_, _) =>
            {
                try
                {
                    AppendLogLine(logPath, $"进程退出，退出码 {process.ExitCode}");
                }
                catch
                {
                    // 进程已释放时忽略
                }
                process.Dispose();
            };
            WriteLog(logPath, lines);
            return new LaunchResult(true, $"已启动（PID {process.Id}）", logPath, process.Id);
        }
        catch (Exception ex)
        {
            Log($"失败：{ex.Message}");
            WriteLog(logPath, lines);
            return new LaunchResult(false, $"启动失败：{ex.Message}", logPath, null);
        }
    }

    /// <summary>
    /// 启动 BF5 离线底座（用户本机已安装、已登记的程序）。
    /// 只读探测底座与候选启动程序，不下载、不复制、不注入、不修改游戏目录；
    /// 可选在底座启动后联动拉起游戏本体。
    /// </summary>
    public static LaunchResult LaunchOfflineBot(GameProfile profile, bool alsoLaunchGame = false)
    {
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var logPath = Path.Combine(LogDir, $"bf5bot-{stamp}.log");
        var lines = new StringBuilder();
        void Log(string text) => lines.AppendLine($"[{DateTime.Now:HH:mm:ss}] {text}");

        Log($"离线底座启动请求：{profile.Name}（{profile.Family}）");

        var baseDir = profile.BaseDirectory;
        var gameExe = !string.IsNullOrWhiteSpace(profile.GameExecutable)
            ? profile.GameExecutable
            : VersionScanner.ScanGameCandidates(profile.Family).FirstOrDefault();
        var gameDir = Path.GetDirectoryName(gameExe);

        if (string.IsNullOrWhiteSpace(baseDir) || !Directory.Exists(baseDir))
        {
            baseDir = VersionScanner.ScanBaseCandidates(profile.Family, gameDir).FirstOrDefault();
        }
        var baseCheck = VersionScanner.ValidateBase(baseDir, profile.Family);
        Log($"离线底座目录：{baseCheck.State} - {baseCheck.Message} - {baseCheck.Path}");
        if (baseCheck.State == CheckState.Missing)
        {
            Log("中止：未找到离线底座，请先在「版本选择」导入本地底座目录。");
            WriteLog(logPath, lines);
            return new LaunchResult(false, "未检测到离线底座，无法启动离线 bot", logPath, null);
        }
        if (baseCheck.State == CheckState.Unrecognized)
        {
            Log("提示：底座目录未识别为已知指纹，按用户手动指定继续。");
        }

        // 优先使用用户登记的程序；未登记时从底座目录中只读挑选评分最高的候选
        var autoSelected = false;
        var target = VersionScanner.ResolveBaseLauncher(profile.Family, profile.BaseExecutable, baseDir, gameDir);
        if (string.IsNullOrWhiteSpace(profile.BaseExecutable) || !File.Exists(profile.BaseExecutable))
        {
            autoSelected = target is not null;
            Log(autoSelected
                ? $"未指定启动程序，已自动选择候选：{target}"
                : "未指定启动程序，且已识别底座目录内未发现 exe/bat/cmd 候选。");
        }
        var exeCheck = VersionScanner.ValidateBaseLauncher(target);
        Log($"底座启动程序：{exeCheck.State} - {exeCheck.Message} - {exeCheck.Path}");
        if (exeCheck.State != CheckState.Ready)
        {
            Log("中止：请在「版本设置 → 概览」指定有效的底座启动程序。");
            WriteLog(logPath, lines);
            return new LaunchResult(false, "未找到有效的底座启动程序，请手动指定", logPath, null);
        }

        var existing = FindProcessByPath(target!);
        if (existing is { } runningPid)
        {
            Log($"已存在运行中的离线底座进程，PID {runningPid}，跳过重复启动。");
            WriteLog(logPath, lines);
            return new LaunchResult(true, $"离线底座已在运行（PID {runningPid}）", logPath, runningPid);
        }

        var workingDir = !string.IsNullOrWhiteSpace(profile.WorkingDirectory) && Directory.Exists(profile.WorkingDirectory)
            ? profile.WorkingDirectory
            : Path.GetDirectoryName(target) ?? baseDir ?? string.Empty;
        var (psi, displayCommand) = BuildBaseStartInfo(target!, profile.BaseLaunchArguments, workingDir);
        Log($"命令：{displayCommand}");
        Log($"工作目录：{workingDir}");

        int pid;
        try
        {
            var process = Process.Start(psi);
            if (process is null)
            {
                Log("失败：系统未返回进程句柄。");
                WriteLog(logPath, lines);
                return new LaunchResult(false, "启动失败：未创建进程", logPath, null);
            }
            pid = process.Id;
            AttachProcessLogging(process, logPath);
            Log($"离线底座已启动，PID {pid}");
        }
        catch (Exception ex)
        {
            Log($"失败：{ex.Message}");
            WriteLog(logPath, lines);
            return new LaunchResult(false, $"启动失败：{ex.Message}", logPath, null);
        }

        var message = $"离线底座已启动（PID {pid}）" + (autoSelected ? "，已自动选择启动程序" : string.Empty);
        if (IsScript(target!))
        {
            message += "（批处理脚本无法按路径追踪运行态，建议在「版本设置 → 概览」登记 exe）";
        }

        if (alsoLaunchGame || profile.LaunchGameWithBot)
        {
            var gameCheck = VersionScanner.ValidateExecutable(gameExe, "游戏本体");
            Log($"联动启动游戏本体：{gameCheck.State} - {gameCheck.Message}");
            if (gameCheck.State == CheckState.Ready)
            {
                try
                {
                    var gamePsi = new ProcessStartInfo
                    {
                        FileName = gameCheck.Path,
                        Arguments = profile.LaunchArguments ?? string.Empty,
                        WorkingDirectory = !string.IsNullOrWhiteSpace(profile.WorkingDirectory) && Directory.Exists(profile.WorkingDirectory)
                            ? profile.WorkingDirectory
                            : Path.GetDirectoryName(gameCheck.Path) ?? string.Empty,
                        UseShellExecute = false,
                    };
                    var gameProcess = Process.Start(gamePsi);
                    if (gameProcess is not null)
                    {
                        Log($"游戏本体已启动，PID {gameProcess.Id}");
                        message += $"，游戏已启动（PID {gameProcess.Id}）";
                        gameProcess.Dispose();
                    }
                    else
                    {
                        Log("游戏本体启动失败：系统未返回进程句柄。");
                        message += "，游戏本体未能启动";
                    }
                }
                catch (Exception ex)
                {
                    Log($"游戏本体启动失败：{ex.Message}");
                    message += "，游戏本体未能启动";
                }
            }
            else
            {
                message += "，未检测到游戏本体";
            }
        }

        WriteLog(logPath, lines);
        return new LaunchResult(true, message, logPath, pid);
    }

    /// <summary>按可执行文件路径查询同名进程是否已在运行，返回 PID；无法读取时返回 null。</summary>
    public static int? IsBaseRunning(string? executable)
    {
        if (string.IsNullOrWhiteSpace(executable) || !File.Exists(executable))
        {
            return null;
        }
        return FindProcessByPath(executable);
    }

    /// <summary>停止指定路径的离线底座进程树；仅作用于路径精确匹配的进程。</summary>
    public static bool StopBase(string? executable, out string message)
    {
        if (string.IsNullOrWhiteSpace(executable) || !File.Exists(executable))
        {
            message = "未指定有效的底座启动程序";
            return false;
        }
        var target = Path.GetFullPath(executable);
        var stopped = 0;
        var failed = 0;
        foreach (var process in Process.GetProcesses())
        {
            try
            {
                var path = process.MainModule?.FileName;
                if (string.IsNullOrWhiteSpace(path) ||
                    !string.Equals(Path.GetFullPath(path), target, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                try
                {
                    process.Kill(entireProcessTree: true);
                    stopped++;
                }
                catch
                {
                    // 仅当匹配目标路径的进程无法结束时才计入失败
                    failed++;
                }
            }
            catch
            {
                // 无关进程、系统进程或权限不足时跳过，不干扰统计
            }
            finally
            {
                process.Dispose();
            }
        }
        message = stopped > 0
            ? $"已停止 {stopped} 个离线底座进程" + (failed > 0 ? $"（{failed} 个无法结束）" : string.Empty)
            : "未找到运行中的离线底座进程";
        return stopped > 0;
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

    private static bool IsScript(string path)
    {
        var ext = Path.GetExtension(path);
        return string.Equals(ext, ".bat", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(ext, ".cmd", StringComparison.OrdinalIgnoreCase);
    }

    private static (ProcessStartInfo Psi, string Display) BuildBaseStartInfo(string target, string? arguments, string workingDir)
    {
        var args = arguments ?? string.Empty;
        if (IsScript(target))
        {
            var quoted = $"\"{target}\"";
            var fullArgs = string.IsNullOrWhiteSpace(args) ? $"/c {quoted}" : $"/c {quoted} {args}";
            return (new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = fullArgs,
                WorkingDirectory = workingDir,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            }, $"cmd.exe {fullArgs}");
        }
        // 底座启动程序通常是 GUI 助手（PE subsystem = Windows GUI），
        // CreateNoWindow=true 会隐藏其主窗口，导致用户「启动成功却看不到界面」。
        return (new ProcessStartInfo
        {
            FileName = target,
            Arguments = args,
            WorkingDirectory = workingDir,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = false,
        }, $"\"{target}\" {args}".TrimEnd());
    }

    private static void AttachProcessLogging(Process process, string logPath)
    {
        process.OutputDataReceived += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Data))
            {
                AppendLogLine(logPath, $"[输出] {e.Data}");
            }
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Data))
            {
                AppendLogLine(logPath, $"[错误] {e.Data}");
            }
        };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        process.EnableRaisingEvents = true;
        process.Exited += (_, _) =>
        {
            try
            {
                AppendLogLine(logPath, $"进程退出，退出码 {process.ExitCode}");
            }
            catch
            {
                // 进程已释放时忽略
            }
            process.Dispose();
        };
    }

    /// <summary>是否为 BF1 Alpha 单人独立底座目录里的宿主程序（含 .bf1bot-alpha-solo 标记与 Alpha 模块对）。</summary>
    private static bool IsBf1AlphaSoloHost(string target)
    {
        var dir = Path.GetDirectoryName(target);
        return !string.IsNullOrWhiteSpace(dir)
            && File.Exists(Path.Combine(dir, ".bf1bot-alpha-solo"))
            && File.Exists(Path.Combine(dir, "bf1bot.dll"))
            && File.Exists(Path.Combine(dir, "dinput8.dll"));
    }

    private static void WriteLog(string path, StringBuilder lines)
    {
        try
        {
            Directory.CreateDirectory(LogDir);
            File.WriteAllText(path, lines.ToString(), new UTF8Encoding(false));
        }
        catch
        {
            // 日志不可写时不阻塞启动
        }
    }

    private static void AppendLogLine(string path, string line)
    {
        try
        {
            File.AppendAllText(path, $"[{DateTime.Now:HH:mm:ss}] {line}{Environment.NewLine}", new UTF8Encoding(false));
        }
        catch
        {
            // 进程退出时日志可能已不可写
        }
    }
}
