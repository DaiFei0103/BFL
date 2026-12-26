using System.Diagnostics;
using System.IO;
using BFL.Models;

namespace BFL.Services;

/// <summary>
/// 定位 DISPATCH（Tonga 启动器新版）程序、数据目录与日志：只读探测，不复制不修改。
/// 程序本体默认安装在 %LOCALAPPDATA%\Programs\Dispatch\Dispatch.exe；
/// 数据目录 %LOCALAPPDATA%\Dispatch（可能是指向任意盘符的 junction）。
/// </summary>
public static class DispatchLocator
{
    public static IEnumerable<string> InstallDirs()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        yield return Path.Combine(local, "Programs", "Dispatch");
        yield return Path.Combine(local, "Dispatch");
        yield return @"G:\zhandiwuBOT\Dispatch";
    }

    /// <summary>正在运行的 DISPATCH 进程的可执行文件路径（多个取第一个可读的）。</summary>
    public static string? RunningExecutablePath()
    {
        foreach (var process in Process.GetProcessesByName("Dispatch"))
        {
            try
            {
                var path = process.MainModule?.FileName;
                if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                {
                    return path;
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
        return null;
    }

    /// <summary>解析 DISPATCH 可执行文件路径；已登记优先，其次默认安装路径、运行中的进程。</summary>
    public static string? ResolveExecutable(GameProfile? profile = null)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(profile?.BaseExecutable) &&
            string.Equals(Path.GetFileName(profile.BaseExecutable), "Dispatch.exe", StringComparison.OrdinalIgnoreCase))
        {
            candidates.Add(profile.BaseExecutable);
        }
        var running = RunningExecutablePath();
        if (running is not null)
        {
            candidates.Add(running);
        }
        foreach (var dir in InstallDirs())
        {
            candidates.Add(Path.Combine(dir, "Dispatch.exe"));
        }
        return candidates.FirstOrDefault(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p));
    }

    /// <summary>DISPATCH 数据目录（settings.json / logs / TONGA 所在处）。</summary>
    public static string? ResolveDataDir()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var candidates = new List<string> { Path.Combine(local, "Dispatch") };
        candidates.AddRange(InstallDirs().Select(d => Path.Combine(d, "Data")));
        return candidates.FirstOrDefault(p => Directory.Exists(p) && File.Exists(Path.Combine(p, "logs", "dispatch.log")))
               ?? candidates.FirstOrDefault(Directory.Exists);
    }

    public static string? ResolveLogPath()
    {
        var data = ResolveDataDir();
        return data is null ? null : Path.Combine(data, "logs", "dispatch.log");
    }
}
