using System.IO;
using System.Text.Json;
using BFL.Models;

namespace BFL.Services.Bf5Mods;

/// <summary>一条 BF5 模组方案中的条目（按列表顺序加载，靠后覆盖靠前）。</summary>
public sealed class Bf5ModPlanItem
{
    public string File { get; set; } = string.Empty;
    public bool Enabled { get; set; }
}

/// <summary>
/// BFL 自有 BF5 模组配置（&lt;BFL根目录&gt;\BF5\Mods\config.json）。
/// 模组原件库在 &lt;BFL根目录&gt;\BF5\Mods；实际构建与 -dataPath 加载由 DISPATCH 1.0.2 底座完成，
/// BFL 只负责库、排序、资源级冲突检查与同步到底座配置。
/// </summary>
public sealed class Bf5ModConfig
{
    public string SelectedPack { get; set; } = "默认方案";
    public bool LoadModsOnLaunch { get; set; } = true;
    public Dictionary<string, List<Bf5ModPlanItem>> Packs { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public static class Bf5ModStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    public static string StoreDir => BflDataPaths.GameRoot(GameFamily.BF5);
    public static string LibraryDir => Path.Combine(StoreDir, "Mods");
    public static string ConfigPath => Path.Combine(LibraryDir, "config.json");
    public static string BackupDir => Path.Combine(LibraryDir, "Backups");

    public static Bf5ModConfig Load()
    {
        Bf5ModConfig cfg = new();
        try
        {
            if (File.Exists(ConfigPath))
            {
                var loaded = JsonSerializer.Deserialize<Bf5ModConfig>(File.ReadAllText(ConfigPath), JsonOptions);
                if (loaded is not null)
                {
                    loaded.Packs ??= new Dictionary<string, List<Bf5ModPlanItem>>(StringComparer.OrdinalIgnoreCase);
                    loaded.Packs = new Dictionary<string, List<Bf5ModPlanItem>>(loaded.Packs, StringComparer.OrdinalIgnoreCase);
                    foreach (var key in loaded.Packs.Keys.ToList())
                    {
                        loaded.Packs[key] ??= [];
                        loaded.Packs[key] = loaded.Packs[key]
                            .Where(x => x is not null && !string.IsNullOrWhiteSpace(x.File))
                            .ToList();
                    }
                    cfg = loaded;
                }
            }
        }
        catch
        {
            // 配置损坏时不阻塞页面打开，保持空配置
        }

        if (string.IsNullOrWhiteSpace(cfg.SelectedPack)) cfg.SelectedPack = "默认方案";
        if (!cfg.Packs.ContainsKey(cfg.SelectedPack)) cfg.Packs[cfg.SelectedPack] = [];
        if (!cfg.Packs.ContainsKey("默认方案")) cfg.Packs["默认方案"] = [];
        return cfg;
    }

    public static void Save(Bf5ModConfig cfg)
    {
        Directory.CreateDirectory(LibraryDir);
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

    public static List<Bf5ModPlanItem> CurrentPlan(Bf5ModConfig cfg)
    {
        if (!cfg.Packs.TryGetValue(cfg.SelectedPack, out var list) || list is null)
        {
            list = [];
            cfg.Packs[cfg.SelectedPack] = list;
        }
        return list;
    }
}
