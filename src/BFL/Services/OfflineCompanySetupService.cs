using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using BFL.Models;

namespace BFL.Services;

/// <summary>
/// 离线连队首次初始化：准备 Frosty SDK、安装内置 Tonga-Loadout 插件、
/// 释放内置提取脚本，并从玩家本机正版战地 5 只读提取官方资料与图标。
/// 不依赖任何外部工作台目录或本地 HTTP 服务。
/// </summary>
public static class OfflineCompanySetupService
{
    private const string FrostyZipUrl =
        "https://github.com/CadeEvs/FrostyToolsuite/releases/download/v1.0.6.3/FrostyModManager.zip";

    private static readonly string[] ExtractScripts =
    [
        "export_set_previews.ps1",
        "export_ui_icons.ps1",
        "extract_official_data.ps1",
        "extract_vehicle_structure.ps1",
        "build_exact_vehicle_map.ps1",
    ];

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(5) };

    /// <summary>离线连队所需官方资料是否已提取完成。</summary>
    public static bool IsReady =>
        File.Exists(Path.Combine(OfflineCompanyPaths.RootDir, "official_db.json")) &&
        File.Exists(Path.Combine(OfflineCompanyPaths.RootDir, "names_zh.py")) &&
        Directory.Exists(Path.Combine(OfflineCompanyPaths.RootDir, "assets"));

    public static async Task PrepareAsync(Action<string> progress, CancellationToken ct = default)
    {
        progress("检测正版战地 5 安装目录…");
        var gameDir = OfflineCompanyPaths.ResolveGameDir()
            ?? throw new InvalidOperationException("未检测到正版战地 5（bfv.exe）。请先在「版本选择」中指定游戏目录。");
        Log($"gameDir={gameDir}");

        progress("准备 Frosty SDK…");
        var frostyDir = await EnsureFrostyAsync(gameDir, progress, ct);
        Log($"frostyDir={frostyDir}");

        progress("安装内置 Tonga-Loadout 插件…");
        var (_, pluginMsg) = OfflineCompanyPaths.InstallBundledPlugin(gameDir);
        progress(pluginMsg);
        Log(pluginMsg);

        ReleaseEmbedded();
        foreach (var script in ExtractScripts)
        {
            ct.ThrowIfCancellationRequested();
            progress($"正在提取：{script}");
            await RunPowerShellAsync(script, gameDir, frostyDir, progress, ct);
        }
        if (!IsReady)
            throw new InvalidOperationException("提取结束但未生成完整资料（official_db.json / names_zh.py / assets）。请查看 " + LogPath);
        progress("离线连队资源已就绪");
        Log("READY");
    }

    private static async Task<string> EnsureFrostyAsync(string gameDir, Action<string> progress, CancellationToken ct)
    {
        var existing = OfflineCompanyPaths.ResolveFrostyDir();
        if (existing is not null && File.Exists(Path.Combine(existing, "Caches", "bfv.cache")))
            return existing;

        if (existing is null)
        {
            var target = OfflineCompanyPaths.FrostyDir;
            Directory.CreateDirectory(target);
            var zip = Path.Combine(target, "FrostyModManager.zip");
            progress("首次使用：下载 FrostyModManager SDK…");
            using (var resp = await Http.GetAsync(FrostyZipUrl, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                resp.EnsureSuccessStatusCode();
                await using var src = await resp.Content.ReadAsStreamAsync(ct);
                await using var dst = new FileStream(zip, FileMode.Create, FileAccess.Write, FileShare.None);
                await src.CopyToAsync(dst, ct);
            }
            progress("解压 FrostyModManager SDK…");
            ZipFile.ExtractToDirectory(zip, target, overwriteFiles: true);
            File.Delete(zip);
            existing = target;
        }

        EnsureFrostyConfig(gameDir);
        var cache = Path.Combine(existing, "Caches", "bfv.cache");
        if (!File.Exists(cache))
        {
            var exe = Path.Combine(existing, "FrostyModManager.exe");
            if (!File.Exists(exe))
                throw new InvalidOperationException($"FrostyModManager 目录缺少 FrostyModManager.exe：{existing}");
            progress("正在让 Frosty 建立本机游戏缓存（bfv.cache，约 1~2 分钟）…");
            Process.Start(new ProcessStartInfo(exe) { WorkingDirectory = existing, UseShellExecute = true });
            var sw = Stopwatch.StartNew();
            while (!File.Exists(cache) && sw.Elapsed < TimeSpan.FromMinutes(3))
            {
                ct.ThrowIfCancellationRequested();
                await Task.Delay(2000, ct);
            }
            if (!File.Exists(cache))
                throw new InvalidOperationException("Frosty 尚未生成 bfv.cache。请在弹出的 FrostyModManager 中选择战地 5 建立缓存后，重新点「启动离线连队」。");
        }
        return existing;
    }

    private static void EnsureFrostyConfig(string gameDir)
    {
        var cfg = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Frosty", "manager_config.json");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(cfg)!);
            JsonNode? root = File.Exists(cfg) ? JsonNode.Parse(File.ReadAllText(cfg)) : null;
            root ??= new JsonObject();
            var games = root["Games"] as JsonObject ?? new JsonObject();
            var bfv = games["bfv"] as JsonObject ?? new JsonObject();
            bfv["GamePath"] = gameDir;
            games["bfv"] = bfv;
            root["Games"] = games;
            var global = root["GlobalOptions"] as JsonObject ?? new JsonObject();
            global["UseDefaultProfile"] = true;
            global["DefaultProfile"] = "bfv";
            root["GlobalOptions"] = global;
            File.WriteAllText(cfg, root.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }),
                new UTF8Encoding(false));
        }
        catch (Exception ex)
        {
            Log("Frosty config: " + ex.Message);
        }
    }

    private static void ReleaseEmbedded()
    {
        var asm = Assembly.GetExecutingAssembly();
        var files = new (string Resource, string Relative)[]
        {
            ("BFL.OfflineCompany.names_zh.py", "names_zh.py"),
            ("BFL.OfflineCompany.scripts._CommonPaths.ps1", @"scripts\_CommonPaths.ps1"),
            ("BFL.OfflineCompany.scripts.export_set_previews.ps1", @"scripts\export_set_previews.ps1"),
            ("BFL.OfflineCompany.scripts.export_ui_icons.ps1", @"scripts\export_ui_icons.ps1"),
            ("BFL.OfflineCompany.scripts.extract_official_data.ps1", @"scripts\extract_official_data.ps1"),
            ("BFL.OfflineCompany.scripts.extract_vehicle_structure.ps1", @"scripts\extract_vehicle_structure.ps1"),
            ("BFL.OfflineCompany.scripts.build_exact_vehicle_map.ps1", @"scripts\build_exact_vehicle_map.ps1"),
        };
        foreach (var (resource, relative) in files)
        {
            using var stream = asm.GetManifestResourceStream(resource);
            if (stream is null) throw new InvalidOperationException($"BFL 内置资源缺失：{resource}");
            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            var bytes = ms.ToArray();
            var target = Path.Combine(OfflineCompanyPaths.RootDir, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (!File.Exists(target) || !File.ReadAllBytes(target).SequenceEqual(bytes))
                File.WriteAllBytes(target, bytes);
        }
    }

    private static async Task RunPowerShellAsync(
        string script, string gameDir, string frostyDir, Action<string> progress, CancellationToken ct)
    {
        var path = Path.Combine(OfflineCompanyPaths.ScriptsDir, script);
        var args = $"-NoProfile -ExecutionPolicy Bypass -File \"{path}\" -GameDir \"{gameDir}\" " +
                   $"-FrostyDir \"{frostyDir}\" -OutDir \"{OfflineCompanyPaths.RootDir}\"";
        var psi = new ProcessStartInfo("powershell.exe", args)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = OfflineCompanyPaths.ScriptsDir,
        };
        using var proc = new Process { StartInfo = psi };
        var errors = new StringBuilder();
        proc.OutputDataReceived += (_, e) =>
        {
            if (string.IsNullOrWhiteSpace(e.Data)) return;
            var line = e.Data.Trim();
            Log($"{script}: {line}");
            progress(line);
        };
        proc.ErrorDataReceived += (_, e) =>
        {
            if (string.IsNullOrWhiteSpace(e.Data)) return;
            errors.AppendLine(e.Data.Trim());
            Log($"{script} [ERR]: {e.Data.Trim()}");
        };
        proc.Start();
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();
        await proc.WaitForExitAsync(ct);
        if (proc.ExitCode != 0)
            throw new InvalidOperationException($"{script} 执行失败（退出码 {proc.ExitCode}）：{errors.ToString().Trim()}");
    }

    private static string LogPath => Path.Combine(LaunchService.LogDir, "offline-company-setup.log");

    private static void Log(string message)
    {
        try
        {
            Directory.CreateDirectory(LaunchService.LogDir);
            File.AppendAllText(LogPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {message}\n", new UTF8Encoding(false));
        }
        catch { }
    }
}
