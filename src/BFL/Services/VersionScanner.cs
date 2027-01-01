using System.IO;
using BFL.Models;
using Microsoft.Win32;

namespace BFL.Services;

public enum CheckState
{
    Ready,
    Missing,
    Unrecognized,
}

public sealed record CheckResult(CheckState State, string Path, string Message);

public sealed record GameCheckReport(
    GameFamily Family,
    CheckResult Game,
    CheckResult Base,
    CheckResult Frosty,
    CheckResult SaveData,
    IReadOnlyList<string> GameCandidates);

/// <summary>
/// 只读检测：游戏本体安装目录、离线底座、寒霜 Mod 管理器、存档位置。
/// 只枚举路径与文件名，不复制、不修改、不执行任何第三方文件。
/// </summary>
public static class VersionScanner
{
    private static readonly Dictionary<GameFamily, string[]> GameExes = new()
    {
        [GameFamily.BF1] = ["bf1.exe"],
        [GameFamily.BF2042] = ["bf2042.exe"],
        [GameFamily.BF5] = ["bfv.exe"],
    };

    private static readonly Dictionary<GameFamily, string[]> GameNames = new()
    {
        [GameFamily.BF1] = ["Battlefield 1", "战地 1"],
        [GameFamily.BF2042] = ["Battlefield 2042", "战地 2042"],
        [GameFamily.BF5] = ["Battlefield V", "Battlefield 5", "战地 5"],
    };

    // 只读文件名指纹：后续新增底座只需在此追加规则
    private static readonly Dictionary<GameFamily, string[]> BaseSignatures = new()
    {
        [GameFamily.BF1] = ["bf1bot", "fieldkit", "bf1bot_patches.txt"],
        [GameFamily.BF5] = ["tonga", "bfv-offline-company"],
    };

    private static readonly string[] FrostyExes = ["FrostyModManager.exe", "FrostyEditor.exe"];

    // 离线底座常见的启动程序类型与启发式关键词（只读枚举，不执行扫描到的文件）
    private static readonly string[] BaseLauncherExtensions = [".exe", ".bat", ".cmd"];
    private static readonly string[] BaseLauncherHints =
        ["start", "launch", "run", "bfv", "bot", "server", "offline", "tonga"];
    private static readonly string[] BaseLauncherExcludes =
        ["unins", "setup", "install", "update", "crash", "report", "debug", "frosty"];

    private static readonly string[] CommonRelativeRoots =
    [
        @"Program Files\EA Games",
        @"Program Files (x86)\Origin Games",
        @"Program Files\Origin Games",
        @"Steam\steamapps\common",
        @"Games",
    ];

    public static CheckResult ValidateExecutable(string? path, string label)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return new CheckResult(CheckState.Missing, path ?? string.Empty, $"未找到{label}");
        }
        try
        {
            using var stream = File.OpenRead(path);
            Span<byte> header = stackalloc byte[2];
            if (stream.Read(header) != 2 || header[0] != (byte)'M' || header[1] != (byte)'Z')
            {
                return new CheckResult(CheckState.Unrecognized, path, $"{label}不是有效的可执行文件");
            }
            return new CheckResult(CheckState.Ready, path, $"已检测到{label}");
        }
        catch
        {
            return new CheckResult(CheckState.Unrecognized, path, $"无法读取{label}");
        }
    }

    public static CheckResult ValidateBase(string? path, GameFamily family)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            return new CheckResult(CheckState.Missing, path ?? string.Empty, "未安装离线底座");
        }
        var matched = IdentifyBase(path);
        if (matched is null)
        {
            return new CheckResult(CheckState.Unrecognized, path, "目录存在，但未识别为已知离线底座");
        }
        if (matched != family && family != GameFamily.Other)
        {
            return new CheckResult(CheckState.Unrecognized, path, $"识别为 {matched} 底座，与当前游戏可能不匹配");
        }
        return new CheckResult(CheckState.Ready, path, $"已识别 {matched} 离线底座");
    }

    public static GameFamily? IdentifyBase(string path)
    {
        try
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(path))
            {
                var name = Path.GetFileName(entry);
                foreach (var (family, signatures) in BaseSignatures)
                {
                    if (signatures.Any(s => name.Contains(s, StringComparison.OrdinalIgnoreCase)))
                    {
                        return family;
                    }
                }
            }
        }
        catch
        {
            // 无读权限时视为未识别
        }
        return null;
    }

    /// <summary>
    /// 只读枚举底座目录及其一层子目录中的候选启动程序（.exe / .bat / .cmd）。
    /// 按常见命名启发式排序：根目录优先、含启动关键词优先、可执行文件优先。
    /// 仅返回路径，不复制、不修改、不执行任何文件。
    /// </summary>
    public static IReadOnlyList<string> ScanBaseLaunchers(string? baseDirectory)
    {
        var found = new List<string>();
        if (string.IsNullOrWhiteSpace(baseDirectory) || !Directory.Exists(baseDirectory))
        {
            return found;
        }

        var roots = new List<string> { baseDirectory };
        try
        {
            roots.AddRange(Directory.EnumerateDirectories(baseDirectory));
        }
        catch
        {
            // 无权限时仅扫描根目录
        }

        foreach (var root in roots)
        {
            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(root);
            }
            catch
            {
                continue;
            }

            foreach (var file in files)
            {
                if (!BaseLauncherExtensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase))
                {
                    continue;
                }
                var name = Path.GetFileName(file);
                if (BaseLauncherExcludes.Any(x => name.Contains(x, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }
                if (!found.Contains(file, StringComparer.OrdinalIgnoreCase))
                {
                    found.Add(file);
                }
            }
        }

        var rootPath = Path.GetFullPath(baseDirectory);
        return found
            .OrderBy(p => LauncherScore(p, rootPath))
            .ThenBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static int LauncherScore(string path, string rootPath)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        var parent = Path.GetDirectoryName(path) ?? string.Empty;
        var score = 0;
        // 分数越低越靠前；exe 始终优先于 bat/cmd（脚本无法按路径追踪运行态）
        if (!string.Equals(Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase))
        {
            score += 100;
        }
        if (!string.Equals(parent.TrimEnd(Path.DirectorySeparatorChar), rootPath.TrimEnd(Path.DirectorySeparatorChar),
            StringComparison.OrdinalIgnoreCase))
        {
            score += 10;
        }
        if (BaseLauncherHints.Any(h => name.Contains(h, StringComparison.OrdinalIgnoreCase)))
        {
            score -= 5;
        }
        return score;
    }

    /// <summary>
    /// 按版本探测底座启动程序：先查已登记/已识别底座目录，再补充同版本其他已识别底座目录。
    /// 解决「游戏目录 plugins 被识别为底座、实际启动程序在独立底座目录」的情况；全程只读。
    /// </summary>
    public static IReadOnlyList<string> ScanBaseLaunchersForFamily(
        GameFamily family, string? baseDirectory, string? gameDirectory)
    {
        var found = new List<string>();
        void AddRange(IEnumerable<string> paths)
        {
            foreach (var path in paths)
            {
                if (!found.Contains(path, StringComparer.OrdinalIgnoreCase))
                {
                    found.Add(path);
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(baseDirectory))
        {
            AddRange(ScanBaseLaunchers(baseDirectory));
        }
        if (family != GameFamily.Other)
        {
            foreach (var candidateBase in ScanBaseCandidates(family, gameDirectory))
            {
                if (!string.Equals(candidateBase, baseDirectory, StringComparison.OrdinalIgnoreCase))
                {
                    AddRange(ScanBaseLaunchers(candidateBase));
                }
            }
        }
        return found;
    }

    /// <summary>
    /// 统一解析底座启动程序：优先用户登记路径，否则按版本与目录扫描评分最高的候选。
    /// 供状态卡与启动服务共用，避免两处口径不一致。
    /// </summary>
    public static string? ResolveBaseLauncher(
        GameFamily family, string? configuredExecutable, string? baseDirectory, string? gameDirectory)
    {
        if (!string.IsNullOrWhiteSpace(configuredExecutable) && File.Exists(configuredExecutable))
        {
            return configuredExecutable;
        }
        return ScanBaseLaunchersForFamily(family, baseDirectory, gameDirectory).FirstOrDefault();
    }

    /// <summary>校验底座启动程序：exe 需通过 MZ 头检查，bat/cmd 仅需存在。</summary>
    public static CheckResult ValidateBaseLauncher(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return new CheckResult(CheckState.Missing, path ?? string.Empty, "未找到底座启动程序");
        }
        var ext = Path.GetExtension(path);
        if (string.Equals(ext, ".bat", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(ext, ".cmd", StringComparison.OrdinalIgnoreCase))
        {
            return new CheckResult(CheckState.Ready, path, "已检测到底座启动脚本");
        }
        return ValidateExecutable(path, "底座启动程序");
    }

    public static CheckResult ValidateFrosty(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return new CheckResult(CheckState.Missing, string.Empty, "未找到寒霜 Mod 管理器");
        }
        var exe = Directory.Exists(path)
            ? FrostyExes.Select(name => Path.Combine(path, name)).FirstOrDefault(File.Exists)
            : path;
        return ValidateExecutable(exe, "寒霜 Mod 管理器");
    }

    public static CheckResult ProbeSaveData(GameFamily family, string? manualPath, string? gameDirectory = null)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(manualPath))
        {
            candidates.Add(manualPath);
        }
        var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        candidates.AddRange(family switch
        {
            GameFamily.BF1 => [Path.Combine(docs, "Battlefield 1", "save", "bf1stats_v2.bin")],
            GameFamily.BF5 => new[]
            {
                !string.IsNullOrWhiteSpace(gameDirectory)
                    ? Path.Combine(gameDirectory, "plugins", "Tonga-Loadout", "data")
                    : string.Empty,
                Path.Combine(docs, "Battlefield V", "save"),
            }.Where(p => !string.IsNullOrWhiteSpace(p)),
            _ => [],
        });
        var found = candidates.FirstOrDefault(p => File.Exists(p) || Directory.Exists(p));
        return found is null
            ? new CheckResult(CheckState.Missing, string.Empty, "未检测到本地存档")
            : new CheckResult(CheckState.Ready, found, "已检测到本地存档位置");
    }

    public static GameCheckReport Detect(GameProfile profile)
    {
        var candidates = profile.GamePathManual ? [] : ScanGameCandidates(profile.Family);
        var gamePath = string.IsNullOrWhiteSpace(profile.GameExecutable) && !profile.GamePathManual
            ? candidates.FirstOrDefault()
            : profile.GameExecutable;
        var basePath = string.IsNullOrWhiteSpace(profile.BaseDirectory) && !profile.BasePathManual
            ? ScanBaseCandidates(profile.Family, Path.GetDirectoryName(gamePath)).FirstOrDefault()
            : profile.BaseDirectory;
        var frostyPath = string.IsNullOrWhiteSpace(profile.FrostyPath) && !profile.FrostyPathManual
            ? ScanFrostyCandidates(Path.GetDirectoryName(gamePath)).FirstOrDefault()
            : profile.FrostyPath;

        return new GameCheckReport(
            profile.Family,
            ValidateExecutable(gamePath, "游戏本体"),
            ValidateBase(basePath, profile.Family),
            ValidateFrosty(frostyPath),
            ProbeSaveData(profile.Family, profile.SavePath, Path.GetDirectoryName(gamePath)),
            candidates);
    }

    public static IReadOnlyList<string> ScanGameCandidates(GameFamily family)
    {
        if (!GameExes.TryGetValue(family, out var exes))
        {
            return [];
        }
        var found = new List<string>();
        foreach (var location in RegistryUninstallLocations(family))
        {
            foreach (var exe in exes)
            {
                var candidate = Path.Combine(location, exe);
                if (File.Exists(candidate) && !found.Contains(candidate, StringComparer.OrdinalIgnoreCase))
                {
                    found.Add(candidate);
                }
            }
        }
        foreach (var drive in Environment.GetLogicalDrives())
        {
            foreach (var root in CommonRelativeRoots)
            {
                foreach (var exe in exes)
                {
                    var candidate = Path.Combine(drive, root, GameFolderName(family), exe);
                    if (File.Exists(candidate) && !found.Contains(candidate, StringComparer.OrdinalIgnoreCase))
                    {
                        found.Add(candidate);
                    }
                }
            }
        }
        return found;
    }

    public static IReadOnlyList<string> ScanBaseCandidates(GameFamily family, string? gameDirectory)
    {
        if (!BaseSignatures.ContainsKey(family))
        {
            return [];
        }
        var roots = new List<string>();
        if (!string.IsNullOrWhiteSpace(gameDirectory) && Directory.Exists(gameDirectory))
        {
            roots.Add(Directory.GetParent(gameDirectory)?.FullName ?? gameDirectory);
            roots.Add(gameDirectory);
        }
        foreach (var drive in Environment.GetLogicalDrives())
        {
            roots.Add(drive);
            roots.Add(Path.Combine(drive, "Games"));
        }
        var found = new List<string>();
        foreach (var root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                foreach (var dir in Directory.EnumerateDirectories(root))
                {
                    if (IdentifyBase(dir) == family && !found.Contains(dir, StringComparer.OrdinalIgnoreCase))
                    {
                        found.Add(dir);
                    }
                }
            }
            catch
            {
                // 跳过无权限目录
            }
        }
        return found;
    }

    public static IReadOnlyList<string> ScanFrostyCandidates(string? gameDirectory)
    {
        var roots = new List<string>();
        if (!string.IsNullOrWhiteSpace(gameDirectory) && Directory.Exists(gameDirectory))
        {
            roots.Add(gameDirectory);
            roots.Add(Directory.GetParent(gameDirectory)?.FullName ?? gameDirectory);
        }
        roots.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Frosty Mod Manager"));
        roots.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Frosty Mod Manager"));
        // 各盘根目录下名字像整合工具的一层目录（例如 G:\zhandiwuBOT 内的 FrostyModManager）
        foreach (var drive in Environment.GetLogicalDrives())
        {
            try
            {
                foreach (var dir in Directory.EnumerateDirectories(drive))
                {
                    var name = Path.GetFileName(dir);
                    if (name.Contains("frosty", StringComparison.OrdinalIgnoreCase) ||
                        name.Contains("tonga", StringComparison.OrdinalIgnoreCase) ||
                        name.Contains("zhandiwu", StringComparison.OrdinalIgnoreCase) ||
                        name.Contains("bfv", StringComparison.OrdinalIgnoreCase) ||
                        name.Contains("mod", StringComparison.OrdinalIgnoreCase) ||
                        name.Contains("bfl", StringComparison.OrdinalIgnoreCase))
                    {
                        roots.Add(dir);
                    }
                }
            }
            catch
            {
                // 跳过无权限的盘或目录
            }
        }
        var found = new List<string>();
        foreach (var root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                foreach (var exe in FrostyExes)
                {
                    var candidate = Path.Combine(root, exe);
                    if (File.Exists(candidate) && !found.Contains(candidate, StringComparer.OrdinalIgnoreCase))
                    {
                        found.Add(candidate);
                    }
                }
                foreach (var dir in Directory.EnumerateDirectories(root))
                {
                    foreach (var exe in FrostyExes)
                    {
                        var candidate = Path.Combine(dir, exe);
                        if (File.Exists(candidate) && !found.Contains(candidate, StringComparer.OrdinalIgnoreCase))
                        {
                            found.Add(candidate);
                        }
                    }
                }
            }
            catch
            {
                // 跳过无权限目录
            }
        }
        return found;
    }

    private static IEnumerable<string> RegistryUninstallLocations(GameFamily family)
    {
        var names = GameNames[family];
        foreach (var view in new[] { @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
                                    @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall" })
        {
            using var root = Registry.LocalMachine.OpenSubKey(view);
            if (root is null)
            {
                continue;
            }
            foreach (var sub in root.GetSubKeyNames())
            {
                using var key = root.OpenSubKey(sub);
                if (key?.GetValue("DisplayName") is not string display ||
                    !names.Any(n => display.Contains(n, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }
                if (key.GetValue("InstallLocation") is string install && !string.IsNullOrWhiteSpace(install))
                {
                    yield return install;
                }
                if (key.GetValue("DisplayIcon") is string icon && !string.IsNullOrWhiteSpace(icon))
                {
                    var clean = icon.Trim('"');
                    var dir = Path.GetDirectoryName(clean);
                    if (!string.IsNullOrEmpty(dir))
                    {
                        yield return dir;
                    }
                }
            }
        }
    }

    private static string GameFolderName(GameFamily family) => family switch
    {
        GameFamily.BF1 => "Battlefield 1",
        GameFamily.BF2042 => "Battlefield 2042",
        GameFamily.BF5 => "Battlefield V",
        _ => string.Empty,
    };
}
