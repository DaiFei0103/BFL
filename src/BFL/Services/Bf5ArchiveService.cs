using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using BFL.Models;

namespace BFL.Services;

/// <summary>
/// BF5 离线连队档案只读读取器：解析 Tonga-Loadout/data 下的 mastery.txt、preset.txt、status.txt。
/// 只读取并汇总，不写入、不复制、不修改任何存档或游戏文件。
/// </summary>
public static class Bf5ArchiveService
{
    private static readonly int[] WeaponThresholds = [5, 12, 22, 35, 50, 70, 95, 125, 160, 200];
    private static readonly int[] VehicleSixThresholds = [5, 12, 22, 35, 55, 80];
    private static readonly int[] VehicleFourThresholds = [5, 15, 30, 50];
    private static readonly int[] CombatThresholds = [10, 35, 100];

    private static readonly string[] SixTierVehicleHints =
        ["lvt", "sherman", "chi-nu", "ka-mi", "zero", "corsair", "p51", "p70", "a20", "greyhound", "puma"];

    private static readonly Dictionary<string, string> BuiltinNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Melee"] = "近战击杀",
        ["RoadKill"] = "载具碾压",
        ["Explosion"] = "爆炸伤害",
        ["U_KatanaDamage"] = "武士刀",
        ["U_GermanStick_Medic"] = "德军棍棒",
        ["U_ThrowingKnife_MP_Medic"] = "投掷匕首",
        ["U_FragGrenade_US_Recon"] = "破片手雷",
        ["U_Reinforcements_JB2_Rocket"] = "JB-2 飞弹（战区支援）",
        ["U_Reinforcements_SectorArtillery"] = "战区火炮支援",
        ["VEH_Stationary_Type10"] = "十年式 120mm 高射炮",
        ["VEH_Towable_6Pounder"] = "QF 6 磅反坦克炮",
    };

    private static readonly Regex DictPair = new("\"([^\"]+)\"\\s*:\\s*\"([^\"]+)\"", RegexOptions.Compiled);

    /// <summary>按版本配置定位 BF5 离线连队数据目录，找不到返回 null。</summary>
    public static string? ResolveDataDirectory(GameProfile profile)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(profile.SavePath))
        {
            candidates.Add(profile.SavePath);
            candidates.Add(Path.Combine(profile.SavePath, "plugins", "Tonga-Loadout", "data"));
        }
        var gameDir = Path.GetDirectoryName(profile.GameExecutable);
        if (!string.IsNullOrWhiteSpace(gameDir))
        {
            candidates.Add(Path.Combine(gameDir, "plugins", "Tonga-Loadout", "data"));
        }
        if (!string.IsNullOrWhiteSpace(profile.BaseDirectory))
        {
            var parent = Path.GetDirectoryName(profile.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (!string.IsNullOrWhiteSpace(parent))
            {
                candidates.Add(Path.Combine(parent, "BFV-Offline-Company-main", "config.json"));
            }
        }

        // 若候选里有离线连队 config.json，读取其中的 gameDir 派生数据目录
        foreach (var cfg in candidates.Where(p => p.EndsWith("config.json", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(cfg));
                if (doc.RootElement.TryGetProperty("gameDir", out var gd) && gd.ValueKind == JsonValueKind.String)
                {
                    var dir = gd.GetString();
                    if (!string.IsNullOrWhiteSpace(dir))
                    {
                        candidates.Add(Path.Combine(dir, "plugins", "Tonga-Loadout", "data"));
                    }
                }
            }
            catch
            {
                // 忽略损坏或不可读的配置
            }
        }

        // 用户尚未在 BFL 里配置版本时，用只读扫描兜底定位游戏目录
        foreach (var exe in VersionScanner.ScanGameCandidates(profile.Family))
        {
            candidates.Add(Path.Combine(Path.GetDirectoryName(exe) ?? string.Empty,
                "plugins", "Tonga-Loadout", "data"));
        }

        return candidates
            .Where(p => !string.IsNullOrWhiteSpace(p) && Directory.Exists(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(p => File.Exists(Path.Combine(p, "mastery.txt")) || File.Exists(Path.Combine(p, "preset.txt")));
    }

    public static Bf5ArchiveSnapshot? Load(string? dataDirectory, string? baseDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(dataDirectory) || !Directory.Exists(dataDirectory))
        {
            return null;
        }

        var masteryPath = Path.Combine(dataDirectory, "mastery.txt");
        var presetPath = Path.Combine(dataDirectory, "preset.txt");
        var statusPath = Path.Combine(dataDirectory, "status.txt");
        var hasMastery = File.Exists(masteryPath);
        var hasPreset = File.Exists(presetPath);

        var names = LoadChineseNames(dataDirectory, baseDirectory);
        var rawByPlayer = new Dictionary<string, Dictionary<string, (int Kills, int Headshots)>>(StringComparer.Ordinal);
        var kitByPlayer = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);

        if (hasMastery)
        {
            foreach (var line in File.ReadLines(masteryPath))
            {
                var parts = line.Split('\t');
                if (parts.Length < 5 || parts[0].Trim() != "M")
                {
                    continue;
                }
                var player = parts[1].Trim();
                var key = parts[2].Trim();
                if (player.Length == 0 || key.Length == 0)
                {
                    continue;
                }
                int.TryParse(parts[3].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var kills);
                int.TryParse(parts[4].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var headshots);
                if (!rawByPlayer.TryGetValue(player, out var bucket))
                {
                    bucket = new Dictionary<string, (int, int)>(StringComparer.OrdinalIgnoreCase);
                    rawByPlayer[player] = bucket;
                }
                bucket.TryGetValue(key, out var prev);
                bucket[key] = (prev.Kills + kills, prev.Headshots + headshots);
            }
        }

        if (hasPreset)
        {
            foreach (var line in File.ReadLines(presetPath))
            {
                var parts = line.Split('\t');
                if (parts.Length < 4 || parts[0].Trim() != "WK")
                {
                    continue;
                }
                var player = parts[1].Trim();
                var kit = parts[2].Trim();
                if (player.Length == 0 || kit.Length == 0)
                {
                    continue;
                }
                if (!kitByPlayer.TryGetValue(player, out var kits))
                {
                    kits = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    kitByPlayer[player] = kits;
                }
                kits.Add(kit);
            }
        }

        var players = new List<Bf5PlayerStats>();
        foreach (var (player, bucket) in rawByPlayer)
        {
            var items = bucket.Select(kv => BuildItem(kv.Key, kv.Value.Kills, kv.Value.Headshots, names))
                .OrderByDescending(i => i.Kills)
                .ThenBy(i => i.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var totalKills = items.Sum(i => i.Kills);
            var totalHeadshots = items.Sum(i => i.Headshots);
            kitByPlayer.TryGetValue(player, out var kits);
            players.Add(new Bf5PlayerStats(
                player,
                totalKills,
                totalHeadshots,
                Rate(totalHeadshots, totalKills),
                items.Where(i => i.Category == Bf5ItemCategory.Weapon).Sum(i => i.Kills),
                items.Where(i => i.Category == Bf5ItemCategory.Vehicle).Sum(i => i.Kills),
                items.Where(i => i.Category == Bf5ItemCategory.Combat).Sum(i => i.Kills),
                kits?.Count ?? 0,
                items));
        }
        players = players.OrderByDescending(p => p.TotalKills).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();

        string? statusPlayer = null;
        string? statusVersion = null;
        string? statusMap = null;
        if (File.Exists(statusPath))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(statusPath));
                if (doc.RootElement.TryGetProperty("player", out var p)) statusPlayer = p.GetString();
                if (doc.RootElement.TryGetProperty("version", out var v)) statusVersion = v.GetString();
                if (doc.RootElement.TryGetProperty("map", out var m)) statusMap = m.GetString();
            }
            catch
            {
                // status.txt 可为空或正在写入，忽略
            }
        }

        static DateTime? Modified(string path) => File.Exists(path) ? File.GetLastWriteTime(path) : null;

        return new Bf5ArchiveSnapshot(
            dataDirectory,
            statusPlayer,
            statusVersion,
            statusMap,
            Modified(masteryPath),
            Modified(presetPath),
            hasMastery,
            hasPreset,
            players);
    }

    /// <summary>导出只读快照为 JSON（仅在用户主动点击导出时调用，不改动原档案）。</summary>
    public static string ExportJson(Bf5ArchiveSnapshot snapshot, string targetPath)
    {
        var payload = new
        {
            exportedAt = DateTimeOffset.Now,
            snapshot.DataDirectory,
            snapshot.StatusPlayer,
            snapshot.StatusVersion,
            snapshot.StatusMap,
            snapshot.MasteryModifiedAt,
            snapshot.PresetModifiedAt,
            players = snapshot.Players.Select(p => new
            {
                p.Name,
                p.TotalKills,
                p.TotalHeadshots,
                p.HeadshotRate,
                p.WeaponKills,
                p.VehicleKills,
                p.CombatKills,
                p.KitCount,
                items = p.Items.Select(i => new
                {
                    key = i.RawKey,
                    name = i.DisplayName,
                    category = i.Category.ToString(),
                    i.Kills,
                    i.Headshots,
                    i.Rank,
                    i.MaxRank,
                    i.RankLabel,
                    i.ProgressPct,
                }),
            }),
        };
        var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(targetPath, json);
        return targetPath;
    }

    private static Bf5MasteryItem BuildItem(string key, int kills, int headshots, Dictionary<string, string> names)
    {
        var category = key.StartsWith("VEH_", StringComparison.OrdinalIgnoreCase)
            ? Bf5ItemCategory.Vehicle
            : key.StartsWith("U_", StringComparison.OrdinalIgnoreCase)
                ? Bf5ItemCategory.Weapon
                : Bf5ItemCategory.Combat;

        int[] thresholds;
        int maxRank;
        bool isDogtag = false;
        if (category == Bf5ItemCategory.Weapon)
        {
            thresholds = WeaponThresholds;
            maxRank = 10;
        }
        else if (category == Bf5ItemCategory.Vehicle)
        {
            var norm = Normalize(key);
            var isSix = SixTierVehicleHints.Any(h => norm.Contains(Normalize(h), StringComparison.Ordinal));
            thresholds = isSix ? VehicleSixThresholds : VehicleFourThresholds;
            maxRank = isSix ? 6 : 4;
        }
        else
        {
            thresholds = CombatThresholds;
            maxRank = 3;
            isDogtag = true;
        }

        var rank = 0;
        for (var i = 0; i < thresholds.Length; i++)
        {
            if (kills >= thresholds[i]) rank = i + 1;
            else break;
        }
        rank = Math.Min(rank, maxRank);
        var prev = rank > 0 ? thresholds[rank - 1] : 0;
        var next = rank < thresholds.Length ? thresholds[rank] : thresholds[^1];
        var isMax = rank >= maxRank;
        var pct = isMax ? 100.0
            : Math.Clamp(Math.Round((double)(kills - prev) / Math.Max(1, next - prev) * 100, 0), 0, 99);
        var rankLabel = isDogtag
            ? $"战斗等级 {rank}/{maxRank}"
            : isMax
                ? (maxRank == 10 ? "黄金精通 MAX" : "载具满级精通")
                : $"Rank {rank}/{maxRank}";

        return new Bf5MasteryItem(
            key,
            ResolveName(key, names),
            category,
            kills,
            headshots,
            Rate(headshots, kills),
            rank,
            maxRank,
            rankLabel,
            pct,
            isMax ? 0 : Math.Max(0, next - kills));
    }

    private static string ResolveName(string key, Dictionary<string, string> names)
    {
        if (BuiltinNames.TryGetValue(key, out var builtin)) return builtin;

        var trimmed = key.StartsWith("U_", StringComparison.OrdinalIgnoreCase) ? key[2..]
            : key.StartsWith("VEH_", StringComparison.OrdinalIgnoreCase) ? key[4..] : key;
        if (names.TryGetValue(trimmed, out var exact)) return exact;

        var norm = Normalize(key);
        var best = names.Where(kv => norm.Contains(Normalize(kv.Key), StringComparison.Ordinal))
            .OrderByDescending(kv => kv.Key.Length)
            .Select(kv => kv.Value)
            .FirstOrDefault();
        if (best is not null) return best;

        return trimmed.Replace('_', ' ');
    }

    public sealed record NameTables(
        Dictionary<string, string> ItemNames,
        Dictionary<string, string> Faction,
        Dictionary<string, string> Class,
        Dictionary<string, string> Slot,
        Dictionary<string, string> Skin,
        Dictionary<(string, bool), string> CombatRole);

    /// <summary>读取 preset.txt 中的兵种配装（只读）。</summary>
    public static IReadOnlyList<Bf5KitInfo> LoadKits(string? dataDirectory, string? baseDirectory = null)
    {
        var dir = dataDirectory ?? ResolveDataDirectory(new GameProfile { Family = GameFamily.BF5 });
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return [];
        var presetPath = Path.Combine(dir, "preset.txt");
        if (!File.Exists(presetPath)) return [];

        var tables = LoadNameTables(dir, baseDirectory);
        var buckets = new Dictionary<(string Player, string Kit), KitBucket>();
        foreach (var line in File.ReadLines(presetPath))
        {
            var parts = line.Split('\t');
            if (parts.Length < 3) continue;
            var kind = parts[0].Trim();
            var player = parts[1].Trim();
            var kit = parts[2].Trim();
            if (player.Length == 0 || kit.Length == 0) continue;
            var key = (player, kit);
            if (!buckets.TryGetValue(key, out var bucket))
            {
                bucket = new KitBucket();
                buckets[key] = bucket;
            }
            switch (kind)
            {
                case "WK" when parts.Length >= 5:
                    int.TryParse(parts[3].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var slot);
                    var path = parts[4].Trim();
                    var weaponKey = path.Split('/').LastOrDefault() ?? path;
                    bucket.Weapons[slot] = (weaponKey, path);
                    break;
                case "KK" when parts.Length >= 4:
                    bucket.Skin = parts[3].Trim();
                    break;
                case "CK" when parts.Length >= 4:
                    bucket.CombatRoleNumber = parts[3].Trim();
                    break;
                case "SK" when parts.Length >= 4 && !bucket.Sights.Contains(parts[3].Trim()):
                    bucket.Sights.Add(parts[3].Trim());
                    break;
                case "SPK" when parts.Length >= 4:
                    foreach (var spec in parts[3].Split(','))
                    {
                        var label = spec.Split('|').LastOrDefault()?.Trim();
                        if (!string.IsNullOrWhiteSpace(label) && !bucket.Specializations.Contains(label))
                        {
                            bucket.Specializations.Add(label);
                        }
                    }
                    break;
                case "PK" when parts.Length >= 5:
                    bucket.Attachments.Add($"{parts[3].Trim()}={parts[4].Trim()}");
                    break;
            }
        }

        return buckets.OrderBy(kv => kv.Key.Player, StringComparer.OrdinalIgnoreCase)
            .ThenBy(kv => kv.Key.Kit, StringComparer.OrdinalIgnoreCase)
            .Select(kv => BuildKit(kv.Key.Player, kv.Key.Kit, kv.Value, tables))
            .ToList();
    }

    private sealed class KitBucket
    {
        public Dictionary<int, (string Key, string Path)> Weapons { get; } = [];
        public string Skin { get; set; } = string.Empty;
        public string? CombatRoleNumber { get; set; }
        public List<string> Sights { get; } = [];
        public List<string> Specializations { get; } = [];
        public List<string> Attachments { get; } = [];
    }

    private static Bf5KitInfo BuildKit(string player, string kitKey, KitBucket bucket, NameTables tables)
    {
        var tokens = kitKey.Split('_', StringSplitOptions.RemoveEmptyEntries);
        var factionRaw = tokens.FirstOrDefault() ?? string.Empty;
        var teamKey = tables.Faction.Keys.FirstOrDefault(k =>
            (k.Equals("ALLIED", StringComparison.OrdinalIgnoreCase) || k.Equals("AXIS", StringComparison.OrdinalIgnoreCase)) &&
            kitKey.StartsWith(k, StringComparison.OrdinalIgnoreCase));
        var team = teamKey is not null && tables.Faction.TryGetValue(teamKey, out var fz) ? fz : factionRaw;
        var nation = tokens.LastOrDefault() is { } suffix && tables.Faction.TryGetValue(suffix, out var sz)
            ? sz : string.Empty;
        var faction = string.IsNullOrEmpty(nation) || nation == team
            ? team
            : $"{team} · {nation}";
        // 配装键形如 AlliedMedic_Base_CombatRole2_US，兵种嵌在阵营前缀中
        var classRaw = tables.Class.Keys
            .FirstOrDefault(c => kitKey.Contains(c, StringComparison.OrdinalIgnoreCase)) ?? string.Empty;
        var className = tables.Class.TryGetValue(classRaw, out var cz) ? cz : classRaw;
        var isCombatRole = kitKey.Contains("CombatRole2", StringComparison.OrdinalIgnoreCase);
        var role = tables.CombatRole.TryGetValue((classRaw, isCombatRole), out var rz)
            ? rz
            : isCombatRole ? "战斗角色" : "基础兵种";
        var skin = tables.Skin.TryGetValue(bucket.Skin, out var skinZh) ? skinZh : bucket.Skin;

        var slots = bucket.Weapons.OrderBy(kv => kv.Key).Select(kv =>
        {
            var slotName = tables.Slot.TryGetValue(kv.Key.ToString(CultureInfo.InvariantCulture), out var sn)
                ? sn : $"槽位 {kv.Key}";
            return new Bf5KitSlot(
                kv.Key,
                slotName,
                kv.Value.Key,
                ResolveName(kv.Value.Key, tables.ItemNames),
                string.Join(" / ", bucket.Sights.Take(2)),
                skin,
                bucket.Specializations);
        }).ToList();

        return new Bf5KitInfo(player, kitKey, faction, className, role, skin, bucket.CombatRoleNumber, slots);
    }

    /// <summary>载具按游戏内类型分类。</summary>
    public static string VehicleCategory(string rawKey)
    {
        if (rawKey.Contains("Airplane", StringComparison.OrdinalIgnoreCase)) return "战机";
        if (rawKey.Contains("Tank", StringComparison.OrdinalIgnoreCase) ||
            rawKey.Contains("Halftrack", StringComparison.OrdinalIgnoreCase)) return "装甲车辆";
        if (rawKey.Contains("Stationary", StringComparison.OrdinalIgnoreCase)) return "固定武备";
        if (rawKey.Contains("Towable", StringComparison.OrdinalIgnoreCase)) return "拖曳火炮";
        return "其他载具";
    }

    /// <summary>从 company_catalog.json 只读统计可用载具数量（按阵营编号）。</summary>
    public static IReadOnlyDictionary<string, int> LoadVehicleCatalogCounts(string? dataDirectory)
    {
        var dir = dataDirectory ?? ResolveDataDirectory(new GameProfile { Family = GameFamily.BF5 });
        var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(dir)) return result;
        var path = Path.Combine(dir, "company_catalog.json");
        if (!File.Exists(path)) return result;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.TryGetProperty("vehicles", out var vehicles) &&
                vehicles.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in vehicles.EnumerateObject())
                {
                    if (prop.Value.ValueKind == JsonValueKind.Array)
                    {
                        result[prop.Name] = prop.Value.GetArrayLength();
                    }
                }
            }
        }
        catch
        {
            // 目录文件损坏时忽略
        }
        return result;
    }

    /// <summary>只汇总 BF5 离线连队真实存在的成绩，不生成游戏内没有的勋章。</summary>
    public static IReadOnlyList<Bf5HonourItem> BuildHonours(Bf5PlayerStats player, IReadOnlyList<Bf5KitInfo> kits)
    {
        var list = new List<Bf5HonourItem>();
        int Count(string key) => player.Items.FirstOrDefault(i =>
            i.RawKey.Equals(key, StringComparison.OrdinalIgnoreCase))?.Kills ?? 0;
        var melee = Count("Melee");
        var roadKill = Count("RoadKill");
        var explosion = Count("Explosion");
        var special = melee + roadKill + explosion;
        var total = Math.Max(1, player.TotalKills);
        double Share(int v) => Math.Clamp(Math.Round(v * 100.0 / total, 1), 0, 100);
        static string Pct(double v) => v.ToString("0.0", CultureInfo.InvariantCulture) + "%";

        var weaponItems = player.Items.Where(i => i.Category == Bf5ItemCategory.Weapon).ToList();
        var vehicleItems = player.Items.Where(i => i.Category == Bf5ItemCategory.Vehicle).ToList();
        var topWeapon = weaponItems.OrderByDescending(i => i.Kills).FirstOrDefault();
        var topVehicle = vehicleItems.OrderByDescending(i => i.Kills).FirstOrDefault();
        var maxed = player.Items.Count(i => i.Rank >= i.MaxRank && i.MaxRank > 0);
        var classKits = kits.Where(k => k.Player == player.Name).ToList();
        var classes = classKits.Select(k => k.ClassName).Where(s => !string.IsNullOrWhiteSpace(s))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        list.Add(new Bf5HonourItem("总击杀与爆头",
            $"{player.TotalKills} 击杀 · {player.TotalHeadshots} 爆头 · 爆头率 {Pct(player.HeadshotRate)}",
            Pct(player.HeadshotRate),
            player.TotalKills,
            player.HeadshotRate));

        if (weaponItems.Count > 0)
        {
            var share = Share(player.WeaponKills);
            list.Add(new Bf5HonourItem("武器击杀",
                $"{player.WeaponKills} 击杀 · {weaponItems.Count} 项武器记录"
                + (topWeapon is null ? string.Empty : $" · 最高：{topWeapon.DisplayName} {topWeapon.Kills}"),
                Pct(share),
                player.WeaponKills,
                share));
        }

        if (vehicleItems.Count > 0)
        {
            var share = Share(player.VehicleKills);
            list.Add(new Bf5HonourItem("载具击杀",
                $"{player.VehicleKills} 击杀 · {vehicleItems.Count} 项载具记录"
                + (topVehicle is null ? string.Empty : $" · 最高：{topVehicle.DisplayName} {topVehicle.Kills}"),
                Pct(share),
                player.VehicleKills,
                share));
        }

        list.Add(new Bf5HonourItem("特殊击杀",
            $"近战 {melee} · 载具碾压 {roadKill} · 爆炸伤害 {explosion}（mastery.txt 原始计数）",
            special.ToString(CultureInfo.InvariantCulture),
            special,
            Share(special)));

        var maxedRatio = player.Items.Count > 0 ? maxed * 100.0 / player.Items.Count : 0;
        list.Add(new Bf5HonourItem("满级精通",
            $"{maxed} 项达到最高精通等级 / 共 {player.Items.Count} 项记录",
            $"{maxed}/{player.Items.Count}",
            maxed,
            maxedRatio));

        list.Add(new Bf5HonourItem("兵种配装覆盖",
            $"{classKits.Count} 套配装 · {classes.Count} 个兵种（{string.Join(" / ", classes)}）",
            $"{classes.Count}/4",
            classes.Count,
            Math.Clamp(classes.Count * 25.0, 0, 100)));
        return list;
    }

    private static NameTables LoadNameTables(string dataDirectory, string? baseDirectory)
    {
        var itemNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var faction = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var cls = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var slot = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var skin = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var combatRole = new Dictionary<(string, bool), string>();

        var path = ResolveNamesPath(dataDirectory, baseDirectory);
        if (path is null)
        {
            return new NameTables(itemNames, faction, cls, slot, skin, combatRole);
        }
        try
        {
            var text = File.ReadAllText(path);
            foreach (var (section, target) in new[]
                     {
                         ("WEAPON_ZH", itemNames), ("VEHICLE_ZH", itemNames), ("ELITE_ZH", itemNames),
                         ("FACTION_ZH", faction), ("CLASS_ZH", cls),
                         ("WEAPON_SLOT_ZH", slot), ("SKIN_ZH", skin),
                     })
            {
                var start = text.IndexOf(section + " = {", StringComparison.Ordinal);
                if (start < 0) continue;
                var end = text.IndexOf("\n}", start, StringComparison.Ordinal);
                if (end < 0) end = Math.Min(text.Length, start + 40000);
                foreach (Match m in DictPair.Matches(text[start..end]))
                {
                    target[m.Groups[1].Value] = m.Groups[2].Value;
                }
            }
            var crStart = text.IndexOf("COMBAT_ROLE_ZH = {", StringComparison.Ordinal);
            if (crStart >= 0)
            {
                var crEnd = text.IndexOf("\n}", crStart, StringComparison.Ordinal);
                if (crEnd < 0) crEnd = Math.Min(text.Length, crStart + 8000);
                var tuplePair = new Regex(@"\(\s*""([^""]+)""\s*,\s*(True|False)\s*\)\s*:\s*""([^""]+)""", RegexOptions.Compiled);
                foreach (Match m in tuplePair.Matches(text[crStart..crEnd]))
                {
                    combatRole[(m.Groups[1].Value, m.Groups[2].Value == "True")] = m.Groups[3].Value;
                }
            }
        }
        catch
        {
            // 译名文件不可读时退回原始键名
        }
        return new NameTables(itemNames, faction, cls, slot, skin, combatRole);
    }

    /// <summary>只读探测本机离线连队工作台 app 目录（不复制任何文件）。</summary>
    public static string? ResolveWorkbenchAppDirectory(string? dataDirectory = null, string? baseDirectory = null)
    {
        var names = ResolveNamesPath(dataDirectory ?? ResolveDataDirectory(new GameProfile { Family = GameFamily.BF5 }) ?? string.Empty, baseDirectory);
        return string.IsNullOrWhiteSpace(names) ? null : Path.GetDirectoryName(names);
    }

    internal static string? ResolveNamesPath(string dataDirectory, string? baseDirectory)
    {
        var explicitProbes = new List<string>();
        if (!string.IsNullOrWhiteSpace(baseDirectory))
        {
            var parent = Path.GetDirectoryName(baseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (!string.IsNullOrWhiteSpace(parent))
            {
                explicitProbes.Add(Path.Combine(parent, "BFV-Offline-Company-main", "app", "names_zh.py"));
            }
        }

        var roots = new List<string>();
        var current = dataDirectory;
        for (var i = 0; i < 5 && !string.IsNullOrWhiteSpace(current); i++)
        {
            roots.Add(current);
            current = Path.GetDirectoryName(current);
        }
        foreach (var scanned in VersionScanner.ScanBaseCandidates(GameFamily.BF5,
                     Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(dataDirectory)))))
        {
            explicitProbes.Add(Path.Combine(scanned, "app", "names_zh.py"));
            var parent = Path.GetDirectoryName(scanned.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (!string.IsNullOrWhiteSpace(parent))
            {
                explicitProbes.Add(Path.Combine(parent, "app", "names_zh.py"));
            }
        }
        // 离线连队工作台常与游戏/底座放在同一盘符下，只读探测一级与二级目录中的译名表
        foreach (var drive in Environment.GetLogicalDrives())
        {
            try
            {
                foreach (var dir in Directory.EnumerateDirectories(drive))
                {
                    explicitProbes.Add(Path.Combine(dir, "BFV-Offline-Company-main", "app", "names_zh.py"));
                    explicitProbes.Add(Path.Combine(dir, "app", "names_zh.py"));
                }
            }
            catch
            {
                // 跳过无权限盘符
            }
        }

        string? found = explicitProbes.FirstOrDefault(File.Exists);
        if (found is null)
        {
            foreach (var root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    var probe = Path.Combine(root, "app", "names_zh.py");
                    if (File.Exists(probe)) { found = probe; break; }
                }
                catch { }
            }
        }
        return found;
    }

    private static Dictionary<string, string> LoadChineseNames(string dataDirectory, string? baseDirectory) =>
        LoadNameTables(dataDirectory, baseDirectory).ItemNames;

    private static string Normalize(string s) =>
        new string(s.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();

    private static double Rate(int headshots, int kills) =>
        kills > 0 ? Math.Round((double)headshots / kills * 100, 1) : 0.0;
}
