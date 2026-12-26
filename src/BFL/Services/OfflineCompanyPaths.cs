using System.IO;
using System.Reflection;
using System.Text;
using Microsoft.Win32;
using BFL.Models;

namespace BFL.Services;

/// <summary>
/// 离线连队自有目录与依赖探测。BFL 不依赖任何外部工作台目录或本地 HTTP 服务：
/// 随 BFL 内置的只有插件代码；官方资料与图片由本机 BF5 提取后落在 RootDir 下。
/// </summary>
public static class OfflineCompanyPaths
{
    /// <summary>BFL 自身的离线连队根目录（开发态位于仓库根，发布态位于 BFL.exe 同级）。</summary>
    public static string RootDir => Path.Combine(ResolveInstallRoot(), "OfflineCompany");

    /// <summary>提取产物所在目录（与提取脚本的 -OutDir 一致，official_db.json / names_zh.py / assets 都在此）。</summary>
    public static string CatalogDir => RootDir;
    public static string AssetsDir => Path.Combine(RootDir, "assets");
    public static string ScriptsDir => Path.Combine(RootDir, "scripts");
    public static string FrostyDir => Path.Combine(RootDir, "frosty");

    /// <summary>插件正常运行所需的 data 目录（位于游戏 plugins\Tonga-Loadout\data）。</summary>
    public static string? ResolvePluginDataDir(GameProfile? profile = null)
    {
        var game = ResolveGameDir(profile);
        return game is null ? null : Path.Combine(game, "plugins", "Tonga-Loadout", "data");
    }

    private static string ResolveInstallRoot()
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
            // 忽略不可读目录
        }
        return AppContext.BaseDirectory;
    }

    /// <summary>探测正版 BF5 安装目录（不依赖外部工作台配置文件）。</summary>
    public static string? ResolveGameDir(GameProfile? profile = null)
    {
        var candidates = new List<string>();
        if (profile is not null)
        {
            if (!string.IsNullOrWhiteSpace(profile.GameExecutable))
            {
                var dir = Path.GetDirectoryName(profile.GameExecutable);
                if (!string.IsNullOrWhiteSpace(dir)) candidates.Add(dir);
            }
            if (!string.IsNullOrWhiteSpace(profile.SavePath))
                candidates.Add(profile.SavePath);
        }
        foreach (var exe in VersionScanner.ScanGameCandidates(GameFamily.BF5))
        {
            var dir = Path.GetDirectoryName(exe);
            if (!string.IsNullOrWhiteSpace(dir)) candidates.Add(dir);
        }
        foreach (var root in SteamLibraryRoots())
        {
            candidates.Add(Path.Combine(root, "steamapps", "common", "Battlefield V"));
        }
        foreach (var regPath in new[]
                 {
                     @"SOFTWARE\WOW6432Node\EA Games\Battlefield V",
                     @"SOFTWARE\EA Games\Battlefield V",
                 })
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(regPath);
                if (key?.GetValue("Install Dir") is string dir && !string.IsNullOrWhiteSpace(dir))
                    candidates.Add(dir);
            }
            catch { }
        }
        candidates.Add(@"C:\Program Files (x86)\Steam\steamapps\common\Battlefield V");
        candidates.Add(@"C:\Program Files\EA Games\Battlefield V");

        return candidates
            .Where(d => !string.IsNullOrWhiteSpace(d))
            .Select(d => Path.GetFullPath(d))
            .FirstOrDefault(d => File.Exists(Path.Combine(d, "bfv.exe")));
    }

    private static IEnumerable<string> SteamLibraryRoots()
    {
        var roots = new List<string>();
        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            foreach (var sub in new[] { @"Software\Valve\Steam", @"SOFTWARE\WOW6432Node\Valve\Steam" })
            {
                try
                {
                    using var key = hive.OpenSubKey(sub);
                    foreach (var name in new[] { "SteamPath", "InstallPath" })
                    {
                        if (key?.GetValue(name) is string val && !string.IsNullOrWhiteSpace(val) && Directory.Exists(val))
                            roots.Add(val);
                    }
                }
                catch { }
            }
        }
        foreach (var sp in roots.Distinct(StringComparer.OrdinalIgnoreCase).ToList())
        {
            roots.Add(sp);
            try
            {
                var vdf = Path.Combine(sp, "steamapps", "libraryfolders.vdf");
                if (!File.Exists(vdf)) continue;
                var raw = File.ReadAllText(vdf);
                foreach (System.Text.RegularExpressions.Match m in
                         System.Text.RegularExpressions.Regex.Matches(raw, "\"path\"\\s*\"([^\"]+)\""))
                {
                    var lp = m.Groups[1].Value.Replace(@"\\", @"\");
                    if (!string.IsNullOrWhiteSpace(lp) && Directory.Exists(lp)) roots.Add(lp);
                }
            }
            catch { }
        }
        return roots.Distinct(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>探测本机 FrostyModManager（提取脚本需要其 SDK）。</summary>
    public static string? ResolveFrostyDir()
    {
        var candidates = new List<string> { FrostyDir };
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        candidates.Add(Path.Combine(local, "BFV-Mod-Kit-V2", "FrostyModManager"));
        candidates.Add(Path.Combine(local, "FrostyModManager"));
        candidates.Add(@"C:\FrostyModManager");
        try
        {
            foreach (var drive in Environment.GetLogicalDrives())
            {
                foreach (var dir in Directory.EnumerateDirectories(drive))
                {
                    candidates.Add(Path.Combine(dir, "FrostyModManager"));
                    candidates.Add(dir);
                }
            }
        }
        catch { }
        return candidates.FirstOrDefault(d => File.Exists(Path.Combine(d, "FrostySdk.dll")));
    }

    /// <summary>把 BFL 内置的 Tonga-Loadout 插件安装到游戏 plugins 目录，并确保 modlist.txt 已启用。</summary>
    public static (bool Changed, string Message) InstallBundledPlugin(string gameDir)
    {
        var pluginDir = Path.Combine(gameDir, "plugins", "Tonga-Loadout");
        Directory.CreateDirectory(Path.Combine(pluginDir, "Server"));
        var files = new (string Resource, string RelativePath)[]
        {
            ("BFL.OfflineCompany.plugin.json", "plugin.json"),
            ("BFL.OfflineCompany.Server.init.lua", @"Server\init.lua"),
            ("BFL.OfflineCompany.Server.Catalog.lua", @"Server\Catalog.lua"),
        };
        var asm = Assembly.GetExecutingAssembly();
        var changed = false;
        foreach (var (resource, relative) in files)
        {
            using var stream = asm.GetManifestResourceStream(resource);
            if (stream is null) return (false, $"内置插件资源缺失：{resource}");
            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            var bytes = ms.ToArray();
            var target = Path.Combine(pluginDir, relative);
            if (!File.Exists(target) || !File.ReadAllBytes(target).SequenceEqual(bytes))
            {
                File.WriteAllBytes(target, bytes);
                changed = true;
            }
        }
        var modlist = Path.Combine(gameDir, "plugins", "modlist.txt");
        var lines = File.Exists(modlist)
            ? File.ReadAllLines(modlist)
            : Array.Empty<string>();
        if (!lines.Any(l => string.Equals(l.Trim(), "Tonga-Loadout", StringComparison.OrdinalIgnoreCase)))
        {
            File.WriteAllText(modlist,
                (lines.Length > 0 ? string.Join("\n", lines).TrimEnd() + "\n" : string.Empty) + "Tonga-Loadout\n",
                new UTF8Encoding(false));
            changed = true;
        }
        return (changed, changed ? "已安装/更新内置 Tonga-Loadout 插件" : "内置 Tonga-Loadout 插件已是最新");
    }
}
