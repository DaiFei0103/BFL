using System.Globalization;
using System.IO;
using System.Text;
using BFL.Models;

namespace BFL.Services;

/// <summary>
/// 战地 5 离线连队预设读写与热重载。
/// 只操作 <游戏目录>\plugins\Tonga-Loadout\data 下的预设文本（preset.txt / veh_deploy.txt），
/// 不写 sync_trigger.txt（不做强制热注入），Tonga 插件轮询到 preset.txt 变化后自动重载；
/// 写入前自动备份到 %LOCALAPPDATA%\BFL\LoadoutBackups，支持一键回退；不触碰游戏二进制与底座文件。
/// </summary>
public static class LoadoutPresetService
{
    private static readonly object Sync = new();

    public static string BackupDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BFL", "LoadoutBackups");

    public static (Dictionary<string, Dictionary<string, OfflineKitPreset>> Kits,
                   Dictionary<string, Dictionary<string, List<string>>> Vehicles) Read(string dataDirectory)
    {
        var kits = new Dictionary<string, Dictionary<string, OfflineKitPreset>>(StringComparer.Ordinal);
        var vehicles = new Dictionary<string, Dictionary<string, List<string>>>(StringComparer.Ordinal);
        var path = Path.Combine(dataDirectory, "preset.txt");
        if (!File.Exists(path)) return (kits, vehicles);

        static OfflineKitPreset GetKit(Dictionary<string, Dictionary<string, OfflineKitPreset>> map, string player, string key)
        {
            if (!map.TryGetValue(player, out var byKit))
            {
                byKit = new Dictionary<string, OfflineKitPreset>(StringComparer.Ordinal);
                map[player] = byKit;
            }
            if (!byKit.TryGetValue(key, out var preset))
            {
                preset = new OfflineKitPreset();
                byKit[key] = preset;
            }
            return preset;
        }

        foreach (var raw in File.ReadAllLines(path, Encoding.UTF8))
        {
            var parts = raw.Split('\t');
            if (parts.Length < 3) continue;
            var kind = parts[0];
            if (kind == "WK" && parts.Length >= 5)
                GetKit(kits, parts[1], parts[2]).Weapons[parts[3]] = parts[4];
            else if (kind == "SK" && parts.Length >= 4)
                GetKit(kits, parts[1], parts[2]).Sight = parts[3];
            else if (kind == "KK" && parts.Length >= 4)
                GetKit(kits, parts[1], parts[2]).Skin = parts[3];
            else if (kind == "PK" && parts.Length >= 5)
                GetKit(kits, parts[1], parts[2]).PartSkins[parts[3]] = parts[4];
            else if (kind == "SPK" && parts.Length >= 4)
                GetKit(kits, parts[1], parts[2]).Specs = SplitTokens(parts[3]);
            else if (kind == "CK" && parts.Length >= 4 && int.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var chr))
                GetKit(kits, parts[1], parts[2]).Char = chr;
            else if (kind == "OK" && parts.Length >= 5
                     && int.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var oslot)
                     && int.TryParse(parts[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out var oid))
                GetKit(kits, parts[1], parts[2]).Outfits[oslot.ToString(CultureInfo.InvariantCulture)] = oid;
            else if (kind == "VP" && parts.Length >= 4)
            {
                var toks = SplitTokens(parts[3]);
                if (toks.Count == 0) continue;
                if (!vehicles.TryGetValue(parts[1], out var vmap))
                {
                    vmap = new Dictionary<string, List<string>>(StringComparer.Ordinal);
                    vehicles[parts[1]] = vmap;
                }
                vmap[parts[2]] = toks;
            }
            else if (kind == "W" && parts.Length >= 4)
                GetKit(kits, parts[1], "*").Weapons[parts[2]] = parts[3];
            else if (kind == "S" && parts.Length >= 3)
                GetKit(kits, parts[1], "*").Sight = parts[2];
            else if (kind == "K" && parts.Length >= 3)
                GetKit(kits, parts[1], "*").Skin = parts[2];
            else if (kind == "C" && parts.Length >= 3 && int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var c2))
                GetKit(kits, parts[1], "*").Char = c2;
        }
        return (kits, vehicles);
    }

    private static List<string> SplitTokens(string csv) =>
        csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    private static string Serialize(
        Dictionary<string, Dictionary<string, OfflineKitPreset>> kits,
        Dictionary<string, Dictionary<string, List<string>>> vehicles)
    {
        var lines = new List<string>();
        foreach (var player in kits.Keys.OrderBy(k => k, StringComparer.Ordinal))
        {
            foreach (var kitKey in kits[player].Keys.OrderBy(k => k, StringComparer.Ordinal))
            {
                var p = kits[player][kitKey];
                foreach (var slot in p.Weapons.Keys.OrderBy(k => int.TryParse(k, out var n) ? n : 99))
                {
                    var val = p.Weapons[slot];
                    if (!string.IsNullOrWhiteSpace(val))
                        lines.Add($"WK\t{player}\t{kitKey}\t{slot}\t{val}");
                }
                if (!string.IsNullOrWhiteSpace(p.Sight)) lines.Add($"SK\t{player}\t{kitKey}\t{p.Sight}");
                if (!string.IsNullOrWhiteSpace(p.Skin)) lines.Add($"KK\t{player}\t{kitKey}\t{p.Skin}");
                foreach (var partSlot in p.PartSkins.Keys.OrderBy(k => k, StringComparer.Ordinal))
                {
                    var rel = p.PartSkins[partSlot];
                    if (!string.IsNullOrWhiteSpace(rel))
                        lines.Add($"PK\t{player}\t{kitKey}\t{partSlot}\t{rel}");
                }
                if (p.Specs.Count > 0)
                    lines.Add($"SPK\t{player}\t{kitKey}\t{string.Join(",", p.Specs.Select(s => s.Trim()))}");
                if (p.Char is { } ch)
                    lines.Add($"CK\t{player}\t{kitKey}\t{ch}");
                foreach (var idx in p.Outfits.Keys.OrderBy(k => int.TryParse(k, out var n) ? n : 99))
                    lines.Add($"OK\t{player}\t{kitKey}\t{idx}\t{p.Outfits[idx]}");
            }
        }
        foreach (var player in vehicles.Keys.OrderBy(k => k, StringComparer.Ordinal))
        {
            foreach (var vid in vehicles[player].Keys.OrderBy(k => k, StringComparer.Ordinal))
            {
                var toks = vehicles[player][vid].Where(t => !string.IsNullOrWhiteSpace(t)).ToList();
                if (toks.Count > 0)
                    lines.Add($"VP\t{player}\t{vid}\t{string.Join(",", toks)}");
            }
        }
        return lines.Count == 0 ? string.Empty : string.Join("\n", lines) + "\n";
    }

    public static string SerializePreset(OfflineKitPreset preset)
    {
        var kits = new Dictionary<string, Dictionary<string, OfflineKitPreset>>(StringComparer.Ordinal)
        {
            [""] = new(StringComparer.Ordinal) { [""] = preset }
        };
        return Serialize(kits, new Dictionary<string, Dictionary<string, List<string>>>(StringComparer.Ordinal));
    }

    /// <summary>把一套配装按目标兵种实际可用武器/角色适配，避免写入该兵种根本不支持的资源。</summary>
    public static OfflineKitPreset AdaptKit(OfflineKitPreset source, OfflineKitInfo target)
    {
        var result = new OfflineKitPreset();
        foreach (var (slot, weapon) in source.Weapons)
        {
            var available = target.Weapons.GetValueOrDefault(slot);
            if (available is null || !available.Any(w => string.Equals(w.Name, weapon, StringComparison.OrdinalIgnoreCase)))
                continue;
            result.Weapons[slot] = weapon;
        }
        if (result.Weapons.ContainsKey("0"))
        {
            result.Sight = source.Sight;
            result.Skin = source.Skin;
            foreach (var (slot, rel) in source.PartSkins) result.PartSkins[slot] = rel;
            result.Specs = [.. source.Specs];
        }
        if (source.Char.HasValue && target.Characters.Any(c => c.Id == source.Char.Value))
        {
            result.Char = source.Char;
            foreach (var (slot, oid) in source.Outfits) result.Outfits[slot] = oid;
        }
        return result;
    }

    private static string CreateBackup(string dataDirectory, string reason)
    {
        Directory.CreateDirectory(BackupDirectory);
        var src = Path.Combine(dataDirectory, "preset.txt");
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
        var dest = Path.Combine(BackupDirectory, $"preset-{stamp}-{reason}.txt");
        if (File.Exists(src)) File.Copy(src, dest, true);
        var files = Directory.GetFiles(BackupDirectory, "preset-*.txt")
            .OrderByDescending(File.GetLastWriteTimeUtc).Skip(20).ToList();
        foreach (var old in files)
        {
            try { File.Delete(old); } catch { /* 忽略占用 */ }
        }
        return dest;
    }

    private static void WriteAtomic(string path, string content)
    {
        var tmp = path + ".bfl.tmp";
        File.WriteAllText(tmp, content, new UTF8Encoding(false));
        File.Move(tmp, path, true);
    }

    public static List<string> ListBackups()
    {
        if (!Directory.Exists(BackupDirectory)) return [];
        return Directory.GetFiles(BackupDirectory, "preset-*.txt")
            .OrderByDescending(File.GetLastWriteTimeUtc).ToList();
    }

    public static string? RestoreBackup(string backupPath, string dataDirectory)
    {
        if (!File.Exists(backupPath) || !Directory.Exists(dataDirectory)) return null;
        lock (Sync)
        {
            CreateBackup(dataDirectory, "before-restore");
            WriteAtomic(Path.Combine(dataDirectory, "preset.txt"), File.ReadAllText(backupPath, Encoding.UTF8));
            return Path.Combine(dataDirectory, "preset.txt");
        }
    }

    public static List<string> SaveKit(
        string dataDirectory,
        string player,
        string kitKey,
        OfflineKitPreset entry,
        bool syncDualRole,
        IReadOnlyList<string> allKitKeys,
        bool mirrorAllKits = false,
        IReadOnlyList<OfflineKitInfo>? catalogKits = null)
    {
        lock (Sync)
        {
            var (kits, vehicles) = Read(dataDirectory);
            CreateBackup(dataDirectory, "kit");
            var targets = new List<string> { kitKey };
            if (syncDualRole)
            {
                var partner = OfflineCompanyStateService.FindDualRolePartner(kitKey, allKitKeys);
                if (!string.IsNullOrWhiteSpace(partner) && !targets.Contains(partner)) targets.Add(partner);
            }
            if (!kits.TryGetValue(player, out var byKit))
            {
                byKit = new Dictionary<string, OfflineKitPreset>(StringComparer.Ordinal);
                kits[player] = byKit;
            }
            foreach (var target in targets)
                byKit[target] = entry.Clone();
            if (mirrorAllKits && catalogKits is not null)
            {
                // 修复：原先遇到 byKit 里已存在的兵种会跳过，导致已保存过旧枪的兵种无法被“同步全部”覆盖。
                foreach (var kit in catalogKits)
                {
                    if (string.IsNullOrWhiteSpace(kit.Key)) continue;
                    var adapted = AdaptKit(entry, kit);
                    if (adapted.Weapons.Count == 0) continue;
                    byKit[kit.Key] = adapted;
                    if (!targets.Contains(kit.Key)) targets.Add(kit.Key);
                }
            }
            WriteAtomic(Path.Combine(dataDirectory, "preset.txt"), Serialize(kits, vehicles));
            return targets;
        }
    }

    public static void ClearKit(
        string dataDirectory,
        string player,
        string kitKey,
        bool syncDualRole,
        IReadOnlyList<string> allKitKeys)
    {
        lock (Sync)
        {
            var (kits, vehicles) = Read(dataDirectory);
            CreateBackup(dataDirectory, "kit-clear");
            if (kits.TryGetValue(player, out var byKit))
            {
                byKit.Remove(kitKey);
                if (syncDualRole)
                {
                    var partner = OfflineCompanyStateService.FindDualRolePartner(kitKey, allKitKeys);
                    if (!string.IsNullOrWhiteSpace(partner)) byKit.Remove(partner);
                }
            }
            WriteAtomic(Path.Combine(dataDirectory, "preset.txt"), Serialize(kits, vehicles));
        }
    }

    public static int SaveVehicle(string dataDirectory, string player, string vehicleId, List<string> tokens)
    {
        lock (Sync)
        {
            var (kits, vehicles) = Read(dataDirectory);
            CreateBackup(dataDirectory, "vehicle");
            if (!vehicles.TryGetValue(player, out var vmap))
            {
                vmap = new Dictionary<string, List<string>>(StringComparer.Ordinal);
                vehicles[player] = vmap;
            }
            if (tokens.Count > 0) vmap[vehicleId] = tokens;
            else vmap.Remove(vehicleId);
            WriteAtomic(Path.Combine(dataDirectory, "preset.txt"), Serialize(kits, vehicles));
            return tokens.Count;
        }
    }

    public static int DeployVehicle(string dataDirectory, string player, string vehicleId, List<string> tokens)
    {
        var count = SaveVehicle(dataDirectory, player, vehicleId, tokens);
        var deployTokens = tokens.Where(t => !t.StartsWith("pf_tank_", StringComparison.OrdinalIgnoreCase)
                                            && !t.StartsWith("pf_armoredcar_", StringComparison.OrdinalIgnoreCase)).ToList();
        lock (Sync)
        {
            WriteAtomic(Path.Combine(dataDirectory, "veh_deploy.txt"),
                $"{player}\t{vehicleId}\t{string.Join(",", deployTokens)}\n");
        }
        return deployTokens.Count;
    }
}
