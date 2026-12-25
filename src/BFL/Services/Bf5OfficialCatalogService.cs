using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Text.Json;
using BFL.Models;

namespace BFL.Services;

/// <summary>
/// 只读探测离线连队工作台的官方资料库 official_db.json（中文名、描述、武器属性、
/// 4 层专精树与载具属性）。不复制文件、不写入游戏目录，按路径与修改时间缓存。
/// </summary>
public static class Bf5OfficialCatalogService
{
    private static readonly ConcurrentDictionary<string, OfficialCatalog> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static OfficialCatalog? Resolve(GameProfile profile, string? dataDirectory = null)
    {
        var namesPath = Bf5ArchiveService.ResolveNamesPath(dataDirectory ?? string.Empty, profile.BaseDirectory);
        var appDir = string.IsNullOrWhiteSpace(namesPath) ? null : Path.GetDirectoryName(namesPath);
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(appDir))
            candidates.Add(Path.Combine(appDir, "official_db.json"));

        var root = profile.BaseDirectory;
        for (var i = 0; i < 3 && !string.IsNullOrWhiteSpace(root); i++)
        {
            candidates.Add(Path.Combine(root, "official_db.json"));
            candidates.Add(Path.Combine(root, "app", "official_db.json"));
            root = Path.GetDirectoryName(root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        }
        foreach (var drive in Environment.GetLogicalDrives())
        {
            try
            {
                foreach (var dir in Directory.EnumerateDirectories(drive))
                {
                    candidates.Add(Path.Combine(dir, "BFV-Offline-Company-main", "app", "official_db.json"));
                }
            }
            catch
            {
                // 跳过无权限盘符
            }
        }

        var path = candidates.FirstOrDefault(File.Exists);
        if (path is null) return null;
        try
        {
            var info = new FileInfo(path);
            var cacheKey = $"{path}|{info.LastWriteTimeUtc.Ticks}|{info.Length}";
            return Cache.GetOrAdd(cacheKey, _ => Load(path));
        }
        catch
        {
            return null;
        }
    }

    private static OfficialCatalog Load(string path)
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
        var root = doc.RootElement;

        var meta = new Dictionary<string, (string Name, string Desc)>(StringComparer.Ordinal);
        var specMeta = new Dictionary<string, (string Name, string Desc)>(StringComparer.Ordinal);
        var vehicleMeta = new Dictionary<string, (string Name, string Desc)>(StringComparer.Ordinal);
        if (root.TryGetProperty("metaBuckets", out var buckets))
        {
            CollectMeta(buckets, "primary", meta);
            CollectMeta(buckets, "sidearm", meta);
            CollectMeta(buckets, "spec", specMeta);
            CollectMeta(buckets, "vehicle", vehicleMeta);
        }

        var aggregates = new Dictionary<string, WeaponAggregate>(StringComparer.Ordinal);
        var treeList = new List<(string NormKey, string Last, IReadOnlyList<OfficialSpecNode> Nodes)>();
        if (root.TryGetProperty("specTrees", out var trees))
        {
            foreach (var prop in trees.EnumerateObject())
            {
                var nodes = ParseSpecTree(prop.Value, specMeta);
                if (nodes.Count == 0) continue;
                var norm = Normalize(prop.Name);
                var last = Normalize(prop.Name.Split('/').LastOrDefault() ?? string.Empty);
                treeList.Add((norm, last, nodes));
            }
        }

        if (root.TryGetProperty("weaponStats", out var statArray))
        {
            foreach (var item in statArray.EnumerateArray())
            {
                var telemetry = GetString(item, "telemetryId");
                if (string.IsNullOrWhiteSpace(telemetry)) continue;
                var norm = Normalize(telemetry);
                var tree = BestTree(treeList, norm);
                var canonical = tree.HasValue ? tree.Value.Last : norm;
                var agg = GetOrAdd(aggregates, canonical);
                agg.Stats ??= ParseWeaponStats(item);
                agg.Key = telemetry;
                if (tree is not null) agg.Tree = tree.Value.Nodes;
                var foundMeta = LookupLongestPrefix(meta, norm);
                agg.Name ??= foundMeta.Name ?? telemetry;
                agg.Desc = CleanDescription(foundMeta.Desc);
                agg.Aliases.Add(norm);
                agg.Aliases.Add(canonical);
                if (tree is not null) agg.Aliases.Add(tree.Value.NormKey);
            }
        }

        foreach (var (normKey, last, nodes) in treeList)
        {
            var canonical = string.IsNullOrWhiteSpace(last) ? normKey : last;
            var agg = GetOrAdd(aggregates, canonical);
            agg.Tree = nodes;
            agg.Aliases.Add(normKey);
            agg.Aliases.Add(canonical);
            if (string.IsNullOrWhiteSpace(agg.Name))
            {
                var found = LookupLongestPrefix(meta, last);
                agg.Name = found.Name ?? canonical;
                agg.Desc = CleanDescription(found.Desc);
            }
        }

        foreach (var (id, (name, desc)) in meta)
        {
            var agg = aggregates.Values.FirstOrDefault(a =>
                a.Aliases.Contains(id) || a.Aliases.Any(x => x.EndsWith(id, StringComparison.Ordinal)));
            if (agg is null)
            {
                agg = GetOrAdd(aggregates, id);
                agg.Name = name;
                agg.Desc = CleanDescription(desc);
                agg.Aliases.Add(id);
            }
            else
            {
                agg.Name = name;
                agg.Desc = CleanDescription(desc);
                agg.Aliases.Add(id);
            }
        }

        // 同一官方中文名可能分别出现在属性表与专精树/译名表中，合并为一个条目
        var byChineseName = new Dictionary<string, WeaponAggregate>(StringComparer.Ordinal);
        var mergedKeys = new List<string>();
        foreach (var (aggKey, agg) in aggregates)
        {
            var name = agg.Name;
            if (string.IsNullOrWhiteSpace(name) || name == agg.Key) continue;
            if (!byChineseName.TryGetValue(name, out var main))
            {
                byChineseName[name] = agg;
                continue;
            }
            main.Stats ??= agg.Stats;
            if (main.Tree.Count == 0) main.Tree = agg.Tree;
            if (string.IsNullOrWhiteSpace(main.Desc)) main.Desc = agg.Desc;
            foreach (var alias in agg.Aliases) main.Aliases.Add(alias);
            mergedKeys.Add(aggKey);
        }
        foreach (var key in mergedKeys) aggregates.Remove(key);

        var weaponsByKey = new Dictionary<string, OfficialWeaponInfo>(StringComparer.Ordinal);
        var aliases = new List<(string Alias, OfficialWeaponInfo Info)>();
        // 有官方数值与专精树的聚合项优先占用精确键，避免被仅有中文名的条目遮蔽
        foreach (var agg in aggregates.Values
                     .OrderByDescending(a => a.Stats is not null)
                     .ThenByDescending(a => a.Tree.Count))
        {
            var info = new OfficialWeaponInfo(agg.Key, agg.Name ?? agg.Aliases.FirstOrDefault() ?? string.Empty,
                agg.Desc, agg.Stats, agg.Tree);
            foreach (var alias in agg.Aliases.Where(a => !string.IsNullOrWhiteSpace(a)))
            {
                weaponsByKey.TryAdd(alias, info);
                aliases.Add((alias, info));
            }
        }

        var vehicles = new Dictionary<string, OfficialVehicleInfo>(StringComparer.Ordinal);
        var vehicleAliases = new List<(string Alias, OfficialVehicleInfo Info)>();
        if (root.TryGetProperty("vehicleStats", out var vehicleArray))
        {
            foreach (var item in vehicleArray.EnumerateArray())
            {
                var telemetry = GetString(item, "telemetryId");
                if (string.IsNullOrWhiteSpace(telemetry)) continue;
                var norm = Normalize(telemetry);
                var foundMeta = LookupLongestPrefix(vehicleMeta, norm);
                var info = new OfficialVehicleInfo(
                    foundMeta.Name ?? telemetry,
                    CleanDescription(foundMeta.Desc),
                    GetInt(item, "acceleration"),
                    GetInt(item, "defense"),
                    GetInt(item, "offense"),
                    GetInt(item, "seats"));
                vehicles.TryAdd(norm, info);
                vehicleAliases.Add((norm, info));
            }
        }

        return new OfficialCatalog(
            new IndexedWeapons(weaponsByKey, aliases),
            new IndexedVehicles(vehicles, vehicleAliases),
            path);
    }

    public static OfficialWeaponInfo? FindWeapon(this OfficialCatalog? catalog, string? rawKey)
    {
        if (catalog is null || string.IsNullOrWhiteSpace(rawKey)) return null;
        var norm = Normalize(rawKey.StartsWith("U_", StringComparison.OrdinalIgnoreCase) ? rawKey[2..] : rawKey);
        if (catalog.Weapons is IndexedWeapons indexed) return indexed.Find(norm);
        return catalog.Weapons.TryGetValue(norm, out var exact) ? exact : null;
    }

    public static OfficialWeaponInfo? FindByDisplayName(this OfficialCatalog? catalog, string? displayName)
    {
        if (catalog is null || string.IsNullOrWhiteSpace(displayName)) return null;
        return catalog.Weapons.Values.FirstOrDefault(w =>
            !string.IsNullOrWhiteSpace(w.DisplayName)
            && (string.Equals(w.DisplayName, displayName, StringComparison.OrdinalIgnoreCase)
                || w.DisplayName.Contains(displayName, StringComparison.OrdinalIgnoreCase)
                || displayName.Contains(w.DisplayName, StringComparison.OrdinalIgnoreCase)));
    }

    public static OfficialVehicleInfo? FindVehicle(this OfficialCatalog? catalog, string? rawKey)
    {
        if (catalog is null || string.IsNullOrWhiteSpace(rawKey)) return null;
        var norm = Normalize(rawKey.StartsWith("VEH_", StringComparison.OrdinalIgnoreCase) ? rawKey[4..] : rawKey);
        if (catalog.Vehicles is IndexedVehicles indexed) return indexed.Find(norm);
        return catalog.Vehicles.TryGetValue(norm, out var exact) ? exact : null;
    }

    /// <summary>按选中的专精 Guid 计算数值实时预览，公式与工作台官方一致（只读，不写回）。</summary>
    public static OfficialEffectiveStats? PreviewStats(OfficialWeaponInfo? weapon,
        IReadOnlyCollection<string>? selectedGuids = null)
    {
        var stats = weapon?.Stats;
        if (stats is null) return null;
        var eff = new double[] { stats.Damage, stats.Accuracy, stats.HipFire, stats.Control, stats.Rpm, stats.AmmoMag };
        var baseValues = (double[])eff.Clone();
        var selected = new HashSet<string>(
            (selectedGuids ?? []).Where(s => !string.IsNullOrWhiteSpace(s)),
            StringComparer.OrdinalIgnoreCase);

        if (selected.Count > 0)
        {
            foreach (var node in weapon!.SpecTree)
            {
                if (!selected.Contains(node.UnlockGuid)) continue;
                foreach (var m in stats.Modifiers)
                {
                    if (!string.Equals(m.UnlockGuid, node.UnlockGuid, StringComparison.OrdinalIgnoreCase)) continue;
                    var idx = StatIndex(m.StatName);
                    if (idx < 0) continue;
                    var sn = m.Op.ToLowerInvariant();
                    if (sn.Contains("override")) eff[idx] = m.Value;
                    else if (sn.Contains("add") || sn.Contains("delta")) eff[idx] = Math.Max(0, eff[idx] + m.Value);
                    else if (sn.Contains("multiply")) eff[idx] = Math.Round(eff[idx] * m.Value);
                    else if (m.Value != 0) eff[idx] = Math.Max(0, eff[idx] + m.Value);
                }
            }
        }

        return new OfficialEffectiveStats(
            eff[0], eff[1], eff[2], eff[3], eff[4], eff[5], stats.AmmoTotal,
            eff[0] - baseValues[0], eff[1] - baseValues[1], eff[2] - baseValues[2],
            eff[3] - baseValues[3], eff[4] - baseValues[4], eff[5] - baseValues[5]);
    }

    private static int StatIndex(string statName)
    {
        var s = statName.ToLowerInvariant();
        if (s.Contains("damage")) return 0;
        if (s.Contains("accuracy")) return 1;
        if (s.Contains("hipfire")) return 2;
        if (s.Contains("control")) return 3;
        if (s.Contains("rateoffire") || s == "rpm") return 4;
        if (s.Contains("ammunition") || s.Contains("ammo")) return 5;
        return -1;
    }

    private static (string NormKey, string Last, IReadOnlyList<OfficialSpecNode> Nodes)? BestTree(
        List<(string NormKey, string Last, IReadOnlyList<OfficialSpecNode> Nodes)> trees, string normTelemetry)
    {
        (string NormKey, string Last, IReadOnlyList<OfficialSpecNode> Nodes)? best = null;
        var bestLast = 0;
        foreach (var tree in trees)
        {
            var last = tree.Last;
            if (last.Length < 3) continue;
            if (tree.NormKey != normTelemetry
                && !normTelemetry.EndsWith(last, StringComparison.Ordinal)
                && !normTelemetry.Contains(last, StringComparison.Ordinal)) continue;
            if (last.Length <= bestLast) continue;
            bestLast = last.Length;
            best = tree;
        }
        return best;
    }

    private static WeaponAggregate GetOrAdd(Dictionary<string, WeaponAggregate> map, string key)
    {
        if (!map.TryGetValue(key, out var agg))
        {
            agg = new WeaponAggregate();
            map[key] = agg;
        }
        return agg;
    }

    private sealed class WeaponAggregate
    {
        public string Key = string.Empty;
        public string? Name;
        public string Desc = string.Empty;
        public OfficialWeaponStats? Stats;
        public IReadOnlyList<OfficialSpecNode> Tree = [];
        public HashSet<string> Aliases = new(StringComparer.Ordinal);
    }

    private static List<OfficialSpecNode> ParseSpecTree(JsonElement tree,
        Dictionary<string, (string Name, string Desc)> specMeta)
    {
        var list = new List<OfficialSpecNode>();
        if (!tree.TryGetProperty("nodes", out var nodes)) return list;
        foreach (var n in nodes.EnumerateArray())
        {
            var debugId = GetString(n, "debugId") ?? string.Empty;
            var lookup = Normalize(debugId.StartsWith("U_Spec_", StringComparison.OrdinalIgnoreCase)
                ? debugId["U_Spec_".Length..] : debugId);
            var found = LookupLongestPrefix(specMeta, lookup);
            if (string.IsNullOrWhiteSpace(found.Name) && lookup.EndsWith("ads", StringComparison.Ordinal))
                found = LookupLongestPrefix(specMeta, lookup[..^3]);
            if (string.IsNullOrWhiteSpace(found.Name))
                found = LookupLongestPrefix(specMeta, Normalize(GetString(n, "unlockPath") ?? string.Empty));
            var parents = new List<int>();
            if (n.TryGetProperty("parents", out var pArr))
                foreach (var p in pArr.EnumerateArray())
                    if (p.TryGetInt32(out var pv)) parents.Add(pv);
            list.Add(new OfficialSpecNode(
                GetInt(n, "index"), GetInt(n, "tier"), GetInt(n, "col"), parents,
                GetString(n, "unlockGuid") ?? string.Empty, debugId,
                found.Name ?? debugId, CleanDescription(found.Desc)));
        }
        return list.OrderBy(x => x.Tier).ThenBy(x => x.Col).ToList();
    }

    private static OfficialWeaponStats ParseWeaponStats(JsonElement item)
    {
        var mods = new List<OfficialStatModifier>();
        if (item.TryGetProperty("modifiers", out var mArr))
        {
            foreach (var m in mArr.EnumerateArray())
            {
                mods.Add(new OfficialStatModifier(
                    GetString(m, "unlockGuid") ?? string.Empty,
                    GetString(m, "statName") ?? string.Empty,
                    GetString(m, "op") ?? string.Empty,
                    GetDouble(m, "value")));
            }
        }
        return new OfficialWeaponStats(
            GetDouble(item, "damage"), GetDouble(item, "accuracy"),
            GetDouble(item, "hipFire"), GetDouble(item, "control"),
            GetDouble(item, "rpm"), GetDouble(item, "ammoMag"),
            GetDouble(item, "ammoTotal"), mods);
    }

    private static void CollectMeta(JsonElement buckets, string name,
        Dictionary<string, (string Name, string Desc)> target)
    {
        if (!buckets.TryGetProperty(name, out var arr)) return;
        foreach (var item in arr.EnumerateArray())
        {
            var id = GetString(item, "telemetryId");
            if (string.IsNullOrWhiteSpace(id)) continue;
            var zh = GetString(item, "name") ?? string.Empty;
            if (zh.Contains("PLACEHOLDER", StringComparison.OrdinalIgnoreCase)
                || zh.Contains("VVVV", StringComparison.OrdinalIgnoreCase)) continue;
            target[Normalize(id)] = (zh, GetString(item, "desc") ?? string.Empty);
        }
    }

    private static (string? Name, string Desc) LookupLongestPrefix(
        Dictionary<string, (string Name, string Desc)> meta, string norm)
    {
        if (string.IsNullOrWhiteSpace(norm)) return (null, string.Empty);
        if (meta.TryGetValue(norm, out var exact)) return exact;
        for (var len = norm.Length - 1; len >= 4; len--)
        {
            foreach (var kv in meta)
            {
                if (kv.Key.Length == len && norm.EndsWith(kv.Key, StringComparison.Ordinal))
                    return kv.Value;
            }
        }
        return (null, string.Empty);
    }

    private static string CleanDescription(string desc)
    {
        if (string.IsNullOrWhiteSpace(desc)) return string.Empty;
        if (desc.Contains("PLACEHOLDER", StringComparison.OrdinalIgnoreCase)
            || desc.Contains("VVVV", StringComparison.OrdinalIgnoreCase)) return string.Empty;
        return desc.Replace("\r", string.Empty).Replace("\n", " ").Trim();
    }

    private static string Normalize(string s) =>
        new string(s.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();

    private static string? GetString(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static int GetInt(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.TryGetInt32(out var i) ? i : 0;

    private static double GetDouble(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.TryGetDouble(out var d) ? d : 0;

    private sealed class IndexedWeapons(
        Dictionary<string, OfficialWeaponInfo> exact,
        List<(string Alias, OfficialWeaponInfo Info)> aliases) : IReadOnlyDictionary<string, OfficialWeaponInfo>
    {
        public OfficialWeaponInfo? Find(string norm)
        {
            if (exact.TryGetValue(norm, out var hit)) return hit;
            // 结尾匹配（如 "type99rifle" 命中 "boltactiontype99rifle"）优先，其次短别名
            OfficialWeaponInfo? best = null;
            var bestScore = int.MaxValue;
            foreach (var (alias, info) in aliases)
            {
                if (!alias.Contains(norm, StringComparison.Ordinal)) continue;
                var score = (alias.EndsWith(norm, StringComparison.Ordinal) ? 0 : 100)
                            + Math.Max(0, alias.Length - norm.Length)
                            + (info.Stats is not null ? 0 : 50);
                if (score < bestScore) { bestScore = score; best = info; }
            }
            return best;
        }

        public OfficialWeaponInfo this[string key] => exact[key];
        public IEnumerable<string> Keys => exact.Keys;
        public IEnumerable<OfficialWeaponInfo> Values => exact.Values;
        public int Count => exact.Count;
        public bool ContainsKey(string key) => exact.ContainsKey(key);
        public bool TryGetValue(string key, out OfficialWeaponInfo value) => exact.TryGetValue(key, out value!);
        public IEnumerator<KeyValuePair<string, OfficialWeaponInfo>> GetEnumerator() => exact.GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => exact.GetEnumerator();
    }

    private sealed class IndexedVehicles(
        Dictionary<string, OfficialVehicleInfo> exact,
        List<(string Alias, OfficialVehicleInfo Info)> aliases) : IReadOnlyDictionary<string, OfficialVehicleInfo>
    {
        public OfficialVehicleInfo? Find(string norm)
        {
            if (exact.TryGetValue(norm, out var hit)) return hit;
            OfficialVehicleInfo? best = null;
            var bestLen = int.MaxValue;
            foreach (var (alias, info) in aliases)
            {
                if (alias.Length >= norm.Length + 16) continue;
                if (!alias.Contains(norm, StringComparison.Ordinal)) continue;
                if (alias.Length < bestLen) { bestLen = alias.Length; best = info; }
            }
            return best;
        }

        public OfficialVehicleInfo this[string key] => exact[key];
        public IEnumerable<string> Keys => exact.Keys;
        public IEnumerable<OfficialVehicleInfo> Values => exact.Values;
        public int Count => exact.Count;
        public bool ContainsKey(string key) => exact.ContainsKey(key);
        public bool TryGetValue(string key, out OfficialVehicleInfo value) => exact.TryGetValue(key, out value!);
        public IEnumerator<KeyValuePair<string, OfficialVehicleInfo>> GetEnumerator() => exact.GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => exact.GetEnumerator();
    }
}
