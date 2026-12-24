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
    public static string LogDir => Path.Combine(ProfileStore.ConfigDir, "Logs");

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

        var psi = new ProcessStartInfo
        {
            FileName = target,
            Arguments = profile.LaunchArguments ?? string.Empty,
            WorkingDirectory = workingDir,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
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
