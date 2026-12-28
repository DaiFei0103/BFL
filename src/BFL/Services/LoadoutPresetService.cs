using System.Globalization;
using System.IO;
using System.Text;
using BFL.Models;

namespace BFL.Services;

/// <summary>
/// 旧版 Tonga-Loadout preset.txt 的只读兼容层（仅用于打开草稿时的初值回退与脏检查基线序列化）。
/// 注意：preset.txt 热注入与 veh_deploy.txt 出击写入已废弃，本类不提供任何写入 preset.txt 的方法。
/// 配装的唯一真相源是 %LOCALAPPDATA%\Dispatch\TONGA\loadouts.json，统一由 GameLoadoutWriter 读写。
/// </summary>
public static class LoadoutPresetService
{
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
}
