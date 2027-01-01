using System.IO;
using System.Text.Json;

namespace BFL.Services.Bf1Mods;

/// <summary>一条 BFL 模组方案中的条目（按列表顺序加载）。</summary>
public sealed class Bf1ModPlanItem
{
    public string File { get; set; } = string.Empty;
    public bool Enabled { get; set; }
}

/// <summary>
/// BFL 自有 BF1 模组配置（&lt;BFL根目录&gt;\BF1\config.json）。
/// 模组原件库存放在 &lt;BFL根目录&gt;\BF1\Mods，构建产物输出到 &lt;游戏目录&gt;\ModData\BFL，完全独立于第三方工具目录。
/// </summary>
public sealed class Bf1ModConfig
{
    public string GamePath { get; set; } = string.Empty;
    public string SelectedPack { get; set; } = "默认方案";
    public bool LoadModsOnLaunch { get; set; } = true;
    public Dictionary<string, List<Bf1ModPlanItem>> Packs { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>模组计划与配置的持久化（原子替换 + 写前备份）。</summary>
public static class Bf1ModStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private static readonly object MigrationLock = new();

    public static string StoreDir => BflDataPaths.GameRoot(Models.GameFamily.BF1);
    public static string ConfigPath => Path.Combine(StoreDir, "config.json");
    public static string BackupDir => Path.Combine(StoreDir, "Backups");

    public static string LibraryDir(string gameDir)
    {
        EnsureMigrated(gameDir);
        return Path.Combine(StoreDir, "Mods");
    }

    /// <summary>
    /// 首次访问时把旧位置的模组原件库（&lt;游戏目录&gt;\BFL\Mods）和旧配置
    /// （%LOCALAPPDATA%\BFL\Bf1Mods\config.json 及 Backups）迁移到 &lt;BFL根目录&gt;\BF1\ 下。
    /// 幂等且尽力而为：新位置已有同名同内容文件才去重，冲突时改名保留，不丢用户文件。
    /// </summary>
    private static void EnsureMigrated(string gameDir)
    {
        lock (MigrationLock)
        {
            string newLib = Path.Combine(StoreDir, "Mods");
            try
            {
                Directory.CreateDirectory(newLib);
                if (!string.IsNullOrWhiteSpace(gameDir))
                {
                    string oldLib = Path.Combine(gameDir, "BFL", "Mods");
                    if (Directory.Exists(oldLib) &&
                        !string.Equals(Path.GetFullPath(oldLib), Path.GetFullPath(newLib), StringComparison.OrdinalIgnoreCase))
                    {
                        foreach (string src in Directory.GetFiles(oldLib, "*.fbmod"))
                        {
                            string dst = Path.Combine(newLib, Path.GetFileName(src));
                            MoveWithDedup(src, dst);
                        }
                        if (Directory.Exists(oldLib) && !Directory.EnumerateFileSystemEntries(oldLib).Any())
                            Directory.Delete(oldLib);
                    }

                    if (!string.IsNullOrWhiteSpace(gameDir))
                    {
                        string gameBflDir = Path.Combine(gameDir, "BFL");
                        if (Directory.Exists(gameBflDir) && !Directory.EnumerateFileSystemEntries(gameBflDir).Any())
                            Directory.Delete(gameBflDir);
                    }
                }

                string oldStore = Path.Combine(ProfileStore.ConfigDir, "Bf1Mods");
                string oldConfig = Path.Combine(oldStore, "config.json");
                if (Directory.Exists(oldStore) &&
                    !string.Equals(Path.GetFullPath(oldStore), Path.GetFullPath(StoreDir), StringComparison.OrdinalIgnoreCase))
                {
                    if (!File.Exists(ConfigPath) && File.Exists(oldConfig))
                    {
                        Directory.CreateDirectory(StoreDir);
                        File.Copy(oldConfig, ConfigPath, overwrite: false);
                        File.Delete(oldConfig);
                    }

                    string oldBackups = Path.Combine(oldStore, "Backups");
                    if (Directory.Exists(oldBackups))
                    {
                        Directory.CreateDirectory(BackupDir);
                        foreach (string src in Directory.GetFiles(oldBackups, "*.json"))
                        {
                            string dst = Path.Combine(BackupDir, Path.GetFileName(src));
                            if (File.Exists(dst))
                            {
                                if (new FileInfo(src).Length == new FileInfo(dst).Length) { File.Delete(src); continue; }
                                dst = Path.Combine(BackupDir, Path.GetFileNameWithoutExtension(src) + "-" + Guid.NewGuid().ToString("N")[..4] + ".json");
                            }
                            File.Move(src, dst);
                        }
                        if (!Directory.EnumerateFileSystemEntries(oldBackups).Any()) Directory.Delete(oldBackups);
                    }

                    if (Directory.Exists(oldStore) && !Directory.EnumerateFileSystemEntries(oldStore).Any())
                        Directory.Delete(oldStore);
                }
            }
            catch
            {
                // 迁移失败不阻塞主流程：下次访问继续尝试
            }
        }
    }

    private static void MoveWithDedup(string src, string dst)
    {
        if (!File.Exists(dst))
        {
            File.Move(src, dst);
            return;
        }
        if (new FileInfo(src).Length == new FileInfo(dst).Length &&
            string.Equals(Bf1ModPackage.Sha256File(src), Bf1ModPackage.Sha256File(dst), StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(src);
            return;
        }
        string dir = Path.GetDirectoryName(dst)!;
        string name = Path.GetFileNameWithoutExtension(dst);
        int i = 2;
        while (File.Exists(Path.Combine(dir, $"{name} ({i}).fbmod"))) i++;
        File.Move(src, Path.Combine(dir, $"{name} ({i}).fbmod"));
    }

    public static Bf1ModConfig Load(string gameDir)
    {
        EnsureMigrated(gameDir);
        Bf1ModConfig cfg = new() { GamePath = gameDir };
        try
        {
            if (File.Exists(ConfigPath))
            {
                var loaded = JsonSerializer.Deserialize<Bf1ModConfig>(File.ReadAllText(ConfigPath), JsonOptions);
                if (loaded is not null)
                {
                    loaded.Packs ??= new Dictionary<string, List<Bf1ModPlanItem>>(StringComparer.OrdinalIgnoreCase);
                    // Dictionary 反序列化后可能变为默认比较器，统一换成忽略大小写
                    loaded.Packs = new Dictionary<string, List<Bf1ModPlanItem>>(loaded.Packs, StringComparer.OrdinalIgnoreCase);
                    foreach (var key in loaded.Packs.Keys.ToList())
                    {
                        loaded.Packs[key] ??= [];
                        loaded.Packs[key] = loaded.Packs[key]
                            .Where(x => x is not null && !string.IsNullOrWhiteSpace(x.File))
                            .ToList();
                    }
                    if (string.IsNullOrWhiteSpace(loaded.SelectedPack)) loaded.SelectedPack = "默认方案";
                    cfg = loaded;
                }
            }
        }
        catch
        {
            // 配置损坏时不阻塞页面打开，保持空配置
        }

        cfg.GamePath = gameDir;
        if (string.IsNullOrWhiteSpace(cfg.SelectedPack)) cfg.SelectedPack = "默认方案";
        if (!cfg.Packs.ContainsKey(cfg.SelectedPack))
        {
            cfg.Packs[cfg.SelectedPack] = [];
        }
        if (!cfg.Packs.ContainsKey("默认方案"))
        {
            cfg.Packs["默认方案"] = [];
        }
        return cfg;
    }

    public static void Save(Bf1ModConfig cfg)
    {
        Directory.CreateDirectory(StoreDir);
        Directory.CreateDirectory(BackupDir);
        if (File.Exists(ConfigPath))
        {
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            var bak = Path.Combine(BackupDir, $"config-{stamp}-{Guid.NewGuid().ToString("N")[..5]}.json");
            File.Copy(ConfigPath, bak, overwrite: false);
            var old = Directory.GetFiles(BackupDir, "config-*.json").OrderByDescending(f => f).Skip(20).ToList();
            foreach (var f in old)
            {
                try { File.Delete(f); } catch { /* 忽略清理失败 */ }
            }
        }

        var temp = ConfigPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(cfg, JsonOptions));
            File.Move(temp, ConfigPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    public static List<Bf1ModPlanItem> CurrentPlan(Bf1ModConfig cfg)
    {
        if (!cfg.Packs.TryGetValue(cfg.SelectedPack, out var list) || list is null)
        {
            list = [];
            cfg.Packs[cfg.SelectedPack] = list;
        }
        return list;
    }
}

/// <summary>已解析的 Frosty v5 模组信息（Assets 仅驻留内存，用于资源级冲突比对，不写进配置）。</summary>
public sealed class Bf1ModInfo
{
    public string File { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Author { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public int Build { get; set; }
    public long Size { get; set; }
    public string Digest { get; set; } = string.Empty;
    public bool On { get; set; }
    public string Issue { get; set; } = string.Empty;
    public Dictionary<string, string> Assets { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, List<string>> Overlaps { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public bool HasIssue => !string.IsNullOrEmpty(Issue);
    public string DisplayTitle => string.IsNullOrWhiteSpace(Title) ? Name : Title;
}
