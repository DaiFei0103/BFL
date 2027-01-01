using System.IO;
using BFL.Models;

namespace BFL.Services;

/// <summary>
/// BFL 根目录下按游戏族归置的用户资产目录（BF1 / BF5 / BF2042）。
/// 只放模组原件库、方案配置、AI 预设、离线连队资料、装备配置与备份等用户资产；
/// 编译产物（&lt;游戏目录&gt;\ModData\BFL）、底座运行文件、构建工具缓存仍留在各自原位。
/// </summary>
public static class BflDataPaths
{
    private static readonly object MigrationLock = new();
    private static bool _ocMigrated;
    private static bool _loadoutMigrated;

    /// <summary>
    /// 解析 BFL 安装根目录：开发态向上找到仓库根（含 .git / BFL.sln / src\BFL），发布态即 BFL.exe 所在目录。
    /// </summary>
    public static string InstallRoot => ResolveInstallRoot();

    private static string LocalAppDataBfl =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BFL");

    public static string GameRoot(GameFamily family)
    {
        string folder = family switch
        {
            GameFamily.BF1 => "BF1",
            GameFamily.BF5 => "BF5",
            GameFamily.BF2042 => "BF2042",
            _ => "Other",
        };
        return Path.Combine(InstallRoot, folder);
    }

    // ---------------- BF5 离线连队 ----------------

    public static string Bf5OfflineCompanyRoot
    {
        get { EnsureOfflineCompanyMigrated(); return Path.Combine(GameRoot(GameFamily.BF5), "OfflineCompany"); }
    }

    public static string Bf5OfflineCompanyLastGoodPath
    {
        get { EnsureOfflineCompanyMigrated(); return Path.Combine(GameRoot(GameFamily.BF5), "OfflineCompany", "state", "state_cache.lastgood.json"); }
    }

    /// <summary>把根目录旧 OfflineCompany 与 %LOCALAPPDATA%\BFL\OfflineCompanyState 迁移到 BF5\OfflineCompany 下。</summary>
    public static void EnsureOfflineCompanyMigrated()
    {
        lock (MigrationLock)
        {
            if (_ocMigrated) return;
            try
            {
                string newRoot = Path.Combine(GameRoot(GameFamily.BF5), "OfflineCompany");
                string oldRoot = Path.Combine(InstallRoot, "OfflineCompany");
                if (Directory.Exists(oldRoot) &&
                    !string.Equals(Path.GetFullPath(oldRoot), Path.GetFullPath(newRoot), StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(newRoot)!);
                        // 同盘目录直接改名移动，完整保留子目录、时间戳与运行时结构
                        Directory.Move(oldRoot, newRoot);
                    }
                    catch
                    {
                        MoveDirectoryContents(oldRoot, newRoot);
                        DeleteIfEmptyTree(oldRoot);
                    }
                }

                string oldLastGoodDir = Path.Combine(LocalAppDataBfl, "OfflineCompanyState");
                string oldLastGood = Path.Combine(oldLastGoodDir, "state_cache.lastgood.json");
                if (File.Exists(oldLastGood))
                {
                    string newLastGood = Path.Combine(newRoot, "state", "state_cache.lastgood.json");
                    MoveFileIfTargetMissing(oldLastGood, newLastGood);
                }
                if (Directory.Exists(oldLastGoodDir) && !Directory.EnumerateFileSystemEntries(oldLastGoodDir).Any())
                    Directory.Delete(oldLastGoodDir);

                _ocMigrated = true;
            }
            catch
            {
                // 尽力而为：不阻塞功能，下次访问继续尝试
            }
        }
    }

    // ---------------- BF5 装备与外观 ----------------

    public static string Bf5LoadoutBackupsDir
    {
        get { EnsureBf5LoadoutMigrated(); return Path.Combine(GameRoot(GameFamily.BF5), "Loadout", "Backups"); }
    }

    public static string Bf5LoadoutMapPath
    {
        get { EnsureBf5LoadoutMigrated(); return Path.Combine(GameRoot(GameFamily.BF5), "Loadout", "game_loadout_map.json"); }
    }

    public static string Bf5WeaponAppearancePath
    {
        get { EnsureBf5LoadoutMigrated(); return Path.Combine(GameRoot(GameFamily.BF5), "Loadout", "weapon_appearance.json"); }
    }

    /// <summary>把 %LOCALAPPDATA%\BFL 下的 LoadoutBackups、game_loadout_map.json、weapon_appearance.json 迁入 BF5\Loadout。</summary>
    public static void EnsureBf5LoadoutMigrated()
    {
        lock (MigrationLock)
        {
            if (_loadoutMigrated) return;
            try
            {
                string newLoadout = Path.Combine(GameRoot(GameFamily.BF5), "Loadout");
                string oldBackups = Path.Combine(LocalAppDataBfl, "LoadoutBackups");
                if (Directory.Exists(oldBackups))
                {
                    MoveDirectoryContents(oldBackups, Path.Combine(newLoadout, "Backups"));
                    DeleteIfEmptyTree(oldBackups);
                }

                foreach (string name in new[] { "game_loadout_map.json", "weapon_appearance.json" })
                {
                    string oldFile = Path.Combine(LocalAppDataBfl, name);
                    if (File.Exists(oldFile))
                        MoveFileIfTargetMissing(oldFile, Path.Combine(newLoadout, name));
                }

                _loadoutMigrated = true;
            }
            catch
            {
                // 尽力而为：下次访问继续尝试
            }
        }
    }

    // ---------------- 共享迁移小工具 ----------------

    /// <summary>递归搬运 srcDir 内容到 dstDir；目标已有同名文件时保留目标不覆盖，源文件原样留下。绝不丢失文件。</summary>
    internal static void MoveDirectoryContents(string srcDir, string dstDir)
    {
        if (!Directory.Exists(srcDir)) return;
        Directory.CreateDirectory(dstDir);

        foreach (string file in Directory.GetFiles(srcDir))
        {
            string dst = Path.Combine(dstDir, Path.GetFileName(file));
            if (!File.Exists(dst)) MoveFileIfTargetMissing(file, dst);
        }

        foreach (string dir in Directory.GetDirectories(srcDir))
        {
            string dstSub = Path.Combine(dstDir, Path.GetFileName(dir));
            MoveDirectoryContents(dir, dstSub);
            if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
            {
                try { Directory.Delete(dir); } catch { /* 忽略占用 */ }
            }
        }
    }

    internal static void DeleteIfEmptyTree(string rootDir)
    {
        try
        {
            if (!Directory.Exists(rootDir)) return;
            foreach (string sub in Directory.GetDirectories(rootDir)) DeleteIfEmptyTree(sub);
            if (!Directory.EnumerateFileSystemEntries(rootDir).Any()) Directory.Delete(rootDir);
        }
        catch { /* 忽略非空或占用 */ }
    }

    internal static void MoveFileIfTargetMissing(string src, string dst)
    {
        try
        {
            if (File.Exists(dst)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            File.Copy(src, dst, overwrite: false);
            File.Delete(src);
        }
        catch
        {
            // 跨盘/占用等失败时保留原文件，不影响后续重试
        }
    }

    private static string ResolveInstallRoot()
    {
        try
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            for (int i = 0; i < 8 && dir is not null; i++, dir = dir.Parent)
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
        // 未找到源码仓库且宿主不是 BFL.exe 同级目录（例如外部测试宿主）时，回退到稳定的 LocalAppData\BFL，
        // 绝不回退到可能被清理的临时构建目录。
        if (File.Exists(Path.Combine(AppContext.BaseDirectory, "BFL.exe")))
            return AppContext.BaseDirectory;
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BFL");
    }
}
