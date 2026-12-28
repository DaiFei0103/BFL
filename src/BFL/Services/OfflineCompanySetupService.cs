using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;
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
    private const string PythonZipUrl =
        "https://www.python.org/ftp/python/3.11.9/python-3.11.9-embed-amd64.zip";

    private static readonly string[] ExtractScripts =
    [
        "export_set_previews.ps1",
        "export_ui_icons.ps1",
        "extract_official_data.ps1",
        "extract_vehicle_structure.ps1",
        "build_exact_vehicle_map.ps1",
        "extract_ebx_names.ps1",
    ];

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(5) };

    /// <summary>离线连队所需官方资料与目录引擎是否已就绪。</summary>
    public static bool IsReady
    {
        get
        {
            var root = OfflineCompanyPaths.RootDir;
            return File.Exists(Path.Combine(root, "official_db.json")) &&
                   File.Exists(Path.Combine(root, "names_zh.py")) &&
                   File.Exists(Path.Combine(root, "catalog_state.py")) &&
                   File.Exists(Path.Combine(root, "state_engine.py")) &&
                   File.Exists(Path.Combine(root, "data", "vehicles_catalog.json")) &&
                   File.Exists(Path.Combine(root, "data", "weapon_parts.json")) &&
                   Directory.Exists(Path.Combine(root, "assets"));
        }
    }

    /// <summary>离线连队功能自检结果：摘要直接展示，明细放在 ToolTip。</summary>
    public sealed record OfflineCompanyHealth(bool Healthy, string Summary, string Detail);

    /// <summary>检查离线连队的资料、图标、运行时、状态引擎与游戏插件是否全部正常。</summary>
    private static OfflineCompanyHealth? _healthCache;
    private static DateTime _healthCacheUtc;

    public static OfflineCompanyHealth CheckHealth()
    {
        lock (PythonCheckSync)
        {
            if (_healthCache is not null && (DateTime.UtcNow - _healthCacheUtc).TotalSeconds < 15)
                return _healthCache;
        }

        var issues = new List<string>();
        var root = OfflineCompanyPaths.RootDir;
        if (!IsReady) issues.Add("官方资料或目录引擎缺失");

        var assetsDir = Path.Combine(root, "assets");
        var iconCount = Directory.Exists(assetsDir)
            ? Directory.GetFiles(assetsDir, "*", SearchOption.AllDirectories).Length
            : 0;
        if (iconCount < 100) issues.Add($"图标资源不足（{iconCount} 个）");

        if (!IsUsablePython(Path.Combine(root, "runtime", "python.exe")) && FindUsableSystemPython() is null)
            issues.Add("缺少 Python 3.10+ 运行时");

        var gameDir = OfflineCompanyPaths.ResolveGameDir();
        if (gameDir is null)
        {
            issues.Add("未找到正版战地 5 安装目录");
        }
        else
        {
            var pluginDir = Path.Combine(gameDir, "plugins", "Tonga-Loadout");
            foreach (var rel in new[] { "plugin.json", @"Server\init.lua", @"Server\Catalog.lua" })
                if (!File.Exists(Path.Combine(pluginDir, rel))) issues.Add($"插件缺少 {rel}");
            var modlist = Path.Combine(gameDir, "plugins", "modlist.txt");
            var enabled = File.Exists(modlist) && File.ReadAllLines(modlist)
                .Any(l => string.Equals(l.Trim(), "Tonga-Loadout", StringComparison.OrdinalIgnoreCase));
            if (!enabled) issues.Add("modlist.txt 未启用 Tonga-Loadout");
        }

        var cachePath = Path.Combine(root, "state_cache.json");
        var counts = ReadStateCounts(cachePath);
        if (counts is null) issues.Add("状态引擎尚未产出状态缓存");

        var summary = issues.Count == 0 ? "功能正常" : "功能异常";
        var detail = issues.Count == 0
            ? $"离线连队全部功能就绪：{counts}；图标 {iconCount} 个；游戏插件已安装并启用。"
            : string.Join("\n", issues);
        var result = new OfflineCompanyHealth(issues.Count == 0, summary, detail);
        lock (PythonCheckSync)
        {
            _healthCache = result;
            _healthCacheUtc = DateTime.UtcNow;
        }
        return result;
    }

    private static string? ReadStateCounts(string path)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
            var root = doc.RootElement;
            int kits = root.TryGetProperty("kits", out var k) ? k.GetArrayLength() : 0;
            int weapons = root.TryGetProperty("weaponsCatalog", out var w) ? w.EnumerateObject().Count() : 0;
            int chars = root.TryGetProperty("characters", out var c) ? c.EnumerateObject().Count() : 0;
            int vehicles = root.TryGetProperty("vehicles", out var v) ? v.GetArrayLength() : 0;
            return $"{kits} 兵种 / {weapons} 武器 / {chars} 角色 / {vehicles} 载具";
        }
        catch
        {
            return null;
        }
    }

    /// <summary>离线连队档案（玩家记录）文件名，位于游戏 plugins\Tonga-Loadout\data。</summary>
    private static readonly string[] ArchiveDataFiles =
    [
        "mastery.txt", "preset.txt", "damage_log.txt", "sync_log.txt", "status.txt", "sync_trigger.txt", "veh_deploy.txt",
    ];

    /// <summary>重置离线连队档案：清空击杀/精通记录、日志、会话状态、自定义配装与状态缓存，从 0 重新记录。
    /// 重置前自动备份到 %LOCALAPPDATA%\BFL\OfflineCompanyBackups\&lt;时间&gt;；资料、图标、插件与游戏本体存档不受影响。</summary>
    public static (bool Ok, string Message) ResetArchive()
    {
        try
        {
            var dataDir = OfflineCompanyPaths.ResolvePluginDataDir();
            var root = OfflineCompanyPaths.RootDir;
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            var backupDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "BFL", "OfflineCompanyBackups", stamp);
            Directory.CreateDirectory(backupDir);

            var targets = new List<string>();
            if (dataDir is not null)
                targets.AddRange(ArchiveDataFiles.Select(name => Path.Combine(dataDir, name)));
            targets.Add(Path.Combine(root, "state_cache.json"));

            var deleted = 0;
            foreach (var file in targets)
            {
                if (!File.Exists(file)) continue;
                File.Copy(file, Path.Combine(backupDir, Path.GetFileName(file)), overwrite: true);
                File.Delete(file);
                deleted++;
            }
            if (deleted == 0)
                return (true, "离线连队档案本来就是空的，无需重置。");

            OfflineCompanyStateService.Invalidate();
            try { OfflineCompanyStateService.Load(force: true); } catch { /* 状态缓存稍后按需重建 */ }
            Log($"ARCHIVE RESET: deleted={deleted}, backup={backupDir}");
            return (true, $"离线连队档案已重置（清空 {deleted} 个记录文件），将从 0 重新记录。\n原数据已备份到：{backupDir}");
        }
        catch (Exception ex)
        {
            Log("ARCHIVE RESET FAILED: " + ex);
            return (false, ex.Message);
        }
    }

    /// <summary>卸载离线连队：删除 BFL 自有 OfflineCompany 目录与游戏内插件，保留玩家档案数据。</summary>
    public static (bool Ok, string Message) Uninstall()
    {
        try
        {
            var gameDir = OfflineCompanyPaths.ResolveGameDir();
            if (gameDir is not null)
            {
                var pluginDir = Path.Combine(gameDir, "plugins", "Tonga-Loadout");
                foreach (var rel in new[] { "plugin.json", @"Server\init.lua", @"Server\Catalog.lua" })
                {
                    var f = Path.Combine(pluginDir, rel);
                    if (File.Exists(f)) File.Delete(f);
                }
                var serverDir = Path.Combine(pluginDir, "Server");
                if (Directory.Exists(serverDir) && !Directory.EnumerateFileSystemEntries(serverDir).Any())
                    Directory.Delete(serverDir);

                var modlist = Path.Combine(gameDir, "plugins", "modlist.txt");
                if (File.Exists(modlist))
                {
                    var lines = File.ReadAllLines(modlist)
                        .Where(l => !string.Equals(l.Trim(), "Tonga-Loadout", StringComparison.OrdinalIgnoreCase))
                        .ToArray();
                    File.WriteAllText(modlist,
                        lines.Length > 0 ? string.Join("\n", lines).TrimEnd() + "\n" : string.Empty,
                        new UTF8Encoding(false));
                }
            }
            var root = OfflineCompanyPaths.RootDir;
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            OfflineCompanyStateService.Invalidate();
            Bf5OfficialCatalogService.ClearCache();
            Log("UNINSTALLED");
            return (true, "离线连队已卸载，玩家档案数据（mastery / preset 等）未改动");
        }
        catch (Exception ex)
        {
            Log("UNINSTALL FAILED: " + ex);
            return (false, ex.Message);
        }
    }

    public static async Task PrepareAsync(Action<string> progress, CancellationToken ct = default)
    {
        progress("检测正版战地 5 安装目录…");
        var gameDir = OfflineCompanyPaths.ResolveGameDir()
            ?? throw new InvalidOperationException("未检测到正版战地 5（bfv.exe）。请先在「版本选择」中指定游戏目录。");
        Log($"gameDir={gameDir}");

        progress("准备 Frosty SDK…");
        var frostyDir = await EnsureFrostyAsync(gameDir, progress, ct);
        Log($"frostyDir={frostyDir}");

        progress("准备本地 Python 运行时…");
        var python = await EnsurePythonAsync(progress, ct);
        Log($"python={python}");

        progress("安装内置 Tonga-Loadout 插件…");
        var (_, pluginMsg) = OfflineCompanyPaths.InstallBundledPlugin(gameDir);
        progress(pluginMsg);
        Log(pluginMsg);

        ReleaseEmbedded();
        LoadoutTableResources.EnsureAvailable();
        Environment.SetEnvironmentVariable("BFL_OFFLINE_COMPANY_DIR", OfflineCompanyPaths.RootDir);
        Environment.SetEnvironmentVariable("BFV_GAME_DIR", gameDir);
        Environment.SetEnvironmentVariable("BFV_FROSTY_DIR", frostyDir);
        var frostyCfg = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Frosty", "manager_config.json");
        Environment.SetEnvironmentVariable("BFV_FROSTY_CFG", frostyCfg);

        foreach (var script in ExtractScripts)
        {
            ct.ThrowIfCancellationRequested();
            progress($"正在提取：{script}");
            await RunPowerShellAsync(script, gameDir, frostyDir, progress, ct);
        }
        progress("正在生成辅助目录（武器部件 / 服装 / 载具）…");
        await RunPythonAsync(python,
            $"\"{Path.Combine(OfflineCompanyPaths.RootDir, "derive_aux_catalog.py")}\" \"{OfflineCompanyPaths.RootDir}\"",
            progress, ct);

        if (!IsReady)
            throw new InvalidOperationException("提取结束但未生成完整资料（official_db.json / data / assets）。请查看 " + LogPath);
        OfflineCompanyStateService.Invalidate();
        progress("离线连队资源已就绪");
        Log("READY");
    }

    /// <summary>解析可用的 Python 运行时（要求 ≥3.9）；缺失或版本过低时自动下载官方嵌入式运行时到 BFL 自有目录。</summary>
    public static async Task<string> EnsurePythonAsync(Action<string> progress, CancellationToken ct = default)
    {
        var runtimeDir = Path.Combine(OfflineCompanyPaths.RootDir, "runtime");
        var bundled = Path.Combine(runtimeDir, "python.exe");
        if (IsUsablePython(bundled)) return bundled;

        var system = FindUsableSystemPython();
        if (system is not null) return system;

        Directory.CreateDirectory(runtimeDir);
        var zip = Path.Combine(runtimeDir, "python-embed.zip");
        progress("准备 Python 3.11 嵌入式运行时（约 11 MB）…");
        using (var resp = await Http.GetAsync(PythonZipUrl, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            resp.EnsureSuccessStatusCode();
            await using var src = await resp.Content.ReadAsStreamAsync(ct);
            await using var dst = new FileStream(zip, FileMode.Create, FileAccess.Write, FileShare.None);
            await src.CopyToAsync(dst, ct);
        }
        ZipFile.ExtractToDirectory(zip, runtimeDir, overwriteFiles: true);
        File.Delete(zip);
        if (!IsUsablePython(bundled))
            throw new InvalidOperationException("Python 嵌入式运行时解压失败或版本过低：" + runtimeDir);
        return bundled;
    }

    private static string? FindUsableSystemPython()
    {
        var candidates = new List<string>();
        var pyLauncher = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "py.exe");
        if (File.Exists(pyLauncher)) candidates.Add(pyLauncher);
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(dir.Trim(), "python.exe");
            if (File.Exists(candidate)) candidates.Add(candidate);
        }
        return candidates.FirstOrDefault(IsUsablePython);
    }

    /// <summary>实际启动解释器验证版本，避免系统 PATH 中的 Python 3.8 等旧版本导致注解语法报错。</summary>
    private static readonly Dictionary<string, bool> PythonUsableCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object PythonCheckSync = new();

    private static bool IsUsablePython(string path)
    {
        if (!File.Exists(path)) return false;
        lock (PythonCheckSync)
        {
            if (PythonUsableCache.TryGetValue(path, out var cached)) return cached;
        }
        var ok = ProbePython(path);
        lock (PythonCheckSync) PythonUsableCache[path] = ok;
        return ok;
    }

    private static bool ProbePython(string path)
    {
        try
        {
            var psi = new ProcessStartInfo(path,
                "-c \"import sys; sys.exit(0 if sys.version_info >= (3, 10) else 1)\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
            };
            using var proc = Process.Start(psi);
            if (proc is null) return false;
            if (!proc.WaitForExit(5000))
            {
                proc.Kill(entireProcessTree: true);
                return false;
            }
            return proc.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    private static async Task RunPythonAsync(string python, string arguments, Action<string> progress, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(python, arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = OfflineCompanyPaths.RootDir,
        };
        using var proc = new Process { StartInfo = psi };
        var errors = new StringBuilder();
        proc.OutputDataReceived += (_, e) =>
        {
            if (string.IsNullOrWhiteSpace(e.Data)) return;
            Log($"python: {e.Data.Trim()}");
            progress(e.Data.Trim());
        };
        proc.ErrorDataReceived += (_, e) =>
        {
            if (string.IsNullOrWhiteSpace(e.Data)) return;
            errors.AppendLine(e.Data.Trim());
            Log($"python [ERR]: {e.Data.Trim()}");
        };
        proc.Start();
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();
        await proc.WaitForExitAsync(ct);
        if (proc.ExitCode != 0)
            throw new InvalidOperationException($"Python 处理失败（退出码 {proc.ExitCode}）：{errors.ToString().Trim()}");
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
            ("BFL.OfflineCompany.official_resolver.py", "official_resolver.py"),
            ("BFL.OfflineCompany.catalog_state.py", "catalog_state.py"),
            ("BFL.OfflineCompany.state_engine.py", "state_engine.py"),
            ("BFL.OfflineCompany.derive_aux_catalog.py", "derive_aux_catalog.py"),
            ("BFL.OfflineCompany.scripts._CommonPaths.ps1", @"scripts\_CommonPaths.ps1"),
            ("BFL.OfflineCompany.scripts.extract_ebx_names.ps1", @"scripts\extract_ebx_names.ps1"),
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
