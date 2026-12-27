using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BFL.Models;

namespace BFL.Services;

/// <summary>
/// BFL 自有离线连队只读状态：由 BFL 内置引擎从本机游戏资料与插件数据直接组装，
/// 不依赖任何外部工作台目录，也不启动或连接本地 HTTP 服务。
/// </summary>
public static class OfflineCompanyStateService
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowReadingFromString,
    };

    private static readonly object Sync = new();
    private static OfflineCompanyState? _cached;
    private static string? _appDirectory;
    private static readonly Dictionary<string, ImageSource?> ImageCache = new(StringComparer.OrdinalIgnoreCase);

    public static string? AppDirectory
    {
        get
        {
            lock (Sync) return _appDirectory;
        }
    }

    public static void Invalidate()
    {
        lock (Sync)
        {
            _cached = null;
            ImageCache.Clear();
        }
    }

    /// <summary>上一次档案读取是否退回到本地缓存（离线连队引擎未就绪时仍可浏览档案）。</summary>
    public static bool LastLoadDegraded { get; private set; }

    /// <summary>降级读取时的提示文案；正常读取为空。</summary>
    public static string LastLoadNote { get; private set; } = "";

    /// <summary>最近一次成功由引擎生成的目录快照，供引擎异常时只读兜底。</summary>
    private static string LastGoodStatePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "BFL", "OfflineCompanyState", "state_cache.lastgood.json");

    /// <summary>
    /// 档案页专用读取：先走正常引擎；失败时依次回退到 OfflineCompany\state_cache.json 与最近一次成功快照，
    /// 保证离线连队启动失败时步兵档案/载具档案仍能显示（只读浏览），不影响手动保存。
    /// </summary>
    public static OfflineCompanyState? LoadForArchive(bool force = false)
    {
        var live = Load(force);
        if (live is not null)
        {
            LastLoadDegraded = false;
            LastLoadNote = "";
            return live;
        }

        lock (Sync)
        {
            if (_cached is not null)
            {
                LastLoadDegraded = true;
                return _cached;
            }
        }

        var appDir = OfflineCompanyPaths.RootDir;
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(appDir))
            candidates.Add(Path.Combine(appDir, "state_cache.json"));
        candidates.Add(LastGoodStatePath);
        foreach (var path in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var state = TryReadStateFile(path);
            if (state is null) continue;
            LastLoadDegraded = true;
            LastLoadNote = "离线连队服务暂时未就绪，当前显示的是上次缓存的资料；仍可浏览与保存预设。";
            lock (Sync)
            {
                if (_cached is null)
                {
                    _appDirectory = appDir;
                    _cached = state;
                }
            }
            return state;
        }
        LastLoadDegraded = false;
        LastLoadNote = "";
        return null;
    }

    private static OfflineCompanyState? TryReadStateFile(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var json = File.ReadAllText(path, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(json)) return null;
            var state = JsonSerializer.Deserialize<OfflineCompanyState>(json, JsonOpts);
            if (state is null || state.Kits.Count == 0 || state.Vehicles.Count == 0) return null;
            return state;
        }
        catch
        {
            return null;
        }
    }

    private static void RememberLastGood(string stateFile)
    {
        try
        {
            if (!File.Exists(stateFile)) return;
            var target = LastGoodStatePath;
            var dir = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var tmp = target + ".tmp";
            File.Copy(stateFile, tmp, true);
            File.Move(tmp, target, true);
        }
        catch
        {
            // 兜底快照失败不影响正常读取
        }
    }

    public static OfflineCompanyState? Load(bool force = false)
    {
        // 目录是静态官方资料：本次运行已加载过就直接复用内存对象，不再每次算签名/扫游戏目录。
        lock (Sync)
        {
            if (!force && _cached is not null) return _cached;
        }

        var appDir = OfflineCompanyPaths.RootDir;
        if (!OfflineCompanySetupService.IsReady) return null;
        try
        {
            var outJson = Path.Combine(appDir, "state_cache.json");
            // 冷启动优先直接读上次已生成且未过期的 state_cache.json，避免同步起 Python 卡界面约 1 秒。
            if (!force && IsCacheFileFresh(appDir, outJson))
            {
                var fromDisk = TryReadStateFile(outJson);
                if (fromDisk is not null)
                {
                    lock (Sync)
                    {
                        _appDirectory = appDir;
                        _cached = fromDisk;
                    }
                    return fromDisk;
                }
            }

            var python = OfflineCompanySetupService.EnsurePythonAsync(_ => { }).GetAwaiter().GetResult();
            var psi = new ProcessStartInfo(python)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                WorkingDirectory = appDir,
            };
            psi.ArgumentList.Add(Path.Combine(appDir, "state_engine.py"));
            psi.ArgumentList.Add(outJson);
            var env = psi.Environment;
            env["BFL_OFFLINE_COMPANY_DIR"] = appDir;
            var gameDir = OfflineCompanyPaths.ResolveGameDir();
            if (!string.IsNullOrWhiteSpace(gameDir)) env["BFV_GAME_DIR"] = gameDir;
            var frostyDir = OfflineCompanyPaths.ResolveFrostyDir();
            if (!string.IsNullOrWhiteSpace(frostyDir)) env["BFV_FROSTY_DIR"] = frostyDir;
            env["BFV_FROSTY_CFG"] = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Frosty", "manager_config.json");

            using var proc = new Process { StartInfo = psi };
            proc.Start();
            var stdout = proc.StandardOutput.ReadToEndAsync();
            var stderr = proc.StandardError.ReadToEndAsync();
            if (!proc.WaitForExit(30000))
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                throw new TimeoutException("本地目录引擎超时（30 秒）");
            }
            if (proc.ExitCode != 0)
                throw new InvalidOperationException("本地目录引擎失败：" + stderr.GetAwaiter().GetResult().Trim());
            _ = stdout.GetAwaiter().GetResult();
            var json = File.ReadAllText(outJson, Encoding.UTF8);
            var state = JsonSerializer.Deserialize<OfflineCompanyState>(json, JsonOpts);
            if (state is null) return null;
            RememberLastGood(outJson);
            lock (Sync)
            {
                _appDirectory = appDir;
                _cached = state;
            }
            return state;
        }
        catch (Exception ex)
        {
            try
            {
                Directory.CreateDirectory(LaunchService.LogDir);
                File.AppendAllText(Path.Combine(LaunchService.LogDir, "offline-company-engine.log"),
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {ex}\n", Encoding.UTF8);
            }
            catch { }
            return null;
        }
    }

    /// <summary>
    /// 判断 state_cache.json 是否比所有静态资料源文件新。
    /// 不把 preset.txt / status.txt / damage_log.txt 等运行期文件算入签名，避免玩游戏后切页重跑 Python 引擎。
    /// </summary>
    private static bool IsCacheFileFresh(string appDir, string cacheFile)
    {
        try
        {
            var cacheInfo = new FileInfo(cacheFile);
            if (!cacheInfo.Exists || cacheInfo.Length == 0) return false;
            var cacheTime = cacheInfo.LastWriteTimeUtc;
            var sources = new[]
            {
                Path.Combine(appDir, "official_db.json"),
                Path.Combine(appDir, "vehicle_structure.json"),
                Path.Combine(appDir, "vehicle_exact_map.json"),
                Path.Combine(appDir, "catalog_state.py"),
                Path.Combine(appDir, "state_engine.py"),
                Path.Combine(appDir, "official_resolver.py"),
                Path.Combine(appDir, "names_zh.py"),
                Path.Combine(appDir, "data", "vehicles_catalog.json"),
                Path.Combine(appDir, "data", "weapon_parts.json"),
                Path.Combine(appDir, "data", "outfit_exact_map.json"),
            };
            foreach (var f in sources)
                if (File.Exists(f) && File.GetLastWriteTimeUtc(f) > cacheTime) return false;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static string? ResolveAssetPath(string? url)
    {
        var root = OfflineCompanyPaths.RootDir;
        if (string.IsNullOrWhiteSpace(url)) return null;
        var relative = url.TrimStart('/').Replace('/', Path.DirectorySeparatorChar);
        var full = Path.GetFullPath(Path.Combine(root, relative));
        if (!full.StartsWith(Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase)) return null;
        return File.Exists(full) ? full : null;
    }

    /// <summary>游戏原生武器涂装图标本地缓存目录（%LOCALAPPDATA%\BFL\SkinIcons）。</summary>
    public static string SkinIconDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BFL", "SkinIcons");

    private static Dictionary<string, string> _skinImagePaths = new(StringComparer.OrdinalIgnoreCase);
    private static string? _skinDbStamp;

    private static void EnsureSkinPaths()
    {
        var db = Path.Combine(OfflineCompanyPaths.CatalogDir, "official_db.json");
        var stamp = db is not null && File.Exists(db) ? $"{db}|{File.GetLastWriteTimeUtc(db).Ticks}" : "";
        if (stamp == _skinDbStamp) return;
        _skinDbStamp = stamp;
        _skinImagePaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (db is null || !File.Exists(db)) return;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(db));
            if (!doc.RootElement.TryGetProperty("skinSets", out var sets)) return;
            foreach (var p in sets.EnumerateObject())
            {
                if (p.Value.TryGetProperty("imagePath", out var ip) && !string.IsNullOrWhiteSpace(ip.GetString()))
                    _skinImagePaths[p.Name] = ip.GetString()!.Replace('\\', '/');
            }
        }
        catch
        {
            // 官方资料库不可读时仅按 key 直接探测
        }
    }

    /// <summary>catalog 中的特殊变体键：游戏档案 UI/Textures/Metadata 下无对应独立涂装图标。</summary>
    private static readonly HashSet<string> NoNativeIconSkinKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "camo01", "camo08", "jungle", "nomuzzle",
    };

    public static bool HasNoNativeIcon(string? skinKey) =>
        !string.IsNullOrWhiteSpace(skinKey) && NoNativeIconSkinKeys.Contains(skinKey.Trim());

    /// <summary>加载涂装预览：优先用工作台 catalog 的 imageUrl，缺失时回退到游戏原生 WeaponSets 图标缓存。</summary>
    public static ImageSource? LoadSkinIcon(string? skinKey, string? url = null)
    {
        var direct = LoadImage(url);
        if (direct is not null || string.IsNullOrWhiteSpace(skinKey)) return direct;
        EnsureSkinPaths();
        var root = SkinIconDirectory;
        var key = skinKey.Trim().ToLowerInvariant();
        var candidates = new List<string>();
        if (_skinImagePaths.TryGetValue(skinKey, out var mapped))
            candidates.Add(mapped.TrimStart('/').Replace("UI/", "ui/"));
        candidates.Add($"ui/textures/metadata/weaponsets/{key}");
        candidates.Add($"ui/textures/metadata/weaponsets/{key}_set");
        candidates.Add($"ui/textures/metadata/weaponsets/pacific/{key}");
        // 工作台 catalog 的少数别名与游戏内 WeaponSets 资源名不一致
        if (key == "nightoperation") candidates.Add("ui/textures/metadata/weaponsets/nightops");
        if (key == "twotonebluing") candidates.Add("ui/textures/metadata/weaponsets/twotonedblue");
        // tier0（基础原始）在游戏中直接使用标准材质，没有独立贴图
        if (key == "tier0") candidates.Add("ui/textures/metadata/weaponsets/default");
        foreach (var rel in candidates)
        {
            var full = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar) + ".png");
            if (File.Exists(full)) return LoadFile(full);
        }
        return null;
    }

    public static ImageSource? LoadImage(string? url)
    {
        var path = ResolveAssetPath(url);
        return path is null ? null : LoadFile(path);
    }

    /// <summary>按相对于 SkinIcons 的路径（不含扩展名）直接读取涂装图标，不走 skinSets 别名映射。</summary>
    public static ImageSource? LoadSkinIconByRel(string? relPath)
    {
        if (string.IsNullOrWhiteSpace(relPath)) return null;
        var root = SkinIconDirectory;
        var full = Path.GetFullPath(Path.Combine(root, relPath.Replace('/', Path.DirectorySeparatorChar) + ".png"));
        if (!full.StartsWith(Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase)) return null;
        return File.Exists(full) ? LoadFile(full) : null;
    }

    private static ImageSource? LoadFile(string path)
    {
        lock (Sync)
        {
            if (ImageCache.TryGetValue(path, out var cached)) return cached;
            try
            {
                if (path.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
                {
                    var svg = SvgIconService.Load(path);
                    ImageCache[path] = svg;
                    return svg;
                }
                var image = new BitmapImage();
                image.BeginInit();
                image.UriSource = new Uri(path, UriKind.Absolute);
                image.DecodePixelWidth = 160;
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.EndInit();
                image.Freeze();
                ImageCache[path] = image;
                return image;
            }
            catch
            {
                ImageCache[path] = null;
                return null;
            }
        }
    }

    public static string DescribeUnavailable() =>
        "离线连队尚未部署或功能检测未通过。请到左侧「玩家信息」页点击「部署离线连队」，"
        + "BFL 会自动从本机正版战地 5 提取所需资料与图标。";

    public static OfflineWeaponStats? PreviewStats(OfflineWeaponInfo? weapon, IReadOnlyList<string>? selectedTokens)
    {
        if (weapon?.Stats is null) return null;
        var baseStats = weapon.Stats;
        var eff = new OfflineWeaponStats
        {
            Damage = baseStats.Damage,
            Accuracy = baseStats.Accuracy,
            HipFire = baseStats.HipFire,
            Control = baseStats.Control,
            Rpm = baseStats.Rpm,
            AmmoMag = baseStats.AmmoMag,
            AmmoTotal = baseStats.AmmoTotal,
        };
        var guids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var token in selectedTokens ?? [])
        {
            var guid = token.Split('|')[0].Trim();
            if (!string.IsNullOrWhiteSpace(guid)) guids.Add(guid);
        }
        foreach (var node in weapon.SpecTree)
        {
            if (!guids.Contains(node.UnlockGuid)) continue;
            foreach (var mod in node.Modifiers)
            {
                var sn = mod.StatName.ToLowerInvariant();
                var op = mod.Op.ToLowerInvariant();
                double? cur = null;
                if (sn.Contains("damage")) cur = eff.Damage;
                else if (sn.Contains("accuracy")) cur = eff.Accuracy;
                else if (sn.Contains("hipfire")) cur = eff.HipFire;
                else if (sn.Contains("control")) cur = eff.Control;
                else if (sn.Contains("rateoffire") || sn == "rpm") cur = eff.Rpm;
                else if (sn.Contains("ammunition") || sn.Contains("ammo")) cur = eff.AmmoMag;
                if (cur is null) continue;
                double next;
                if (op.Contains("override")) next = mod.Value;
                else if (op.Contains("add") || op.Contains("delta")) next = Math.Max(0, cur.Value + mod.Value);
                else if (op.Contains("multiply")) next = Math.Round(cur.Value * mod.Value);
                else next = mod.Value == 0 ? cur.Value : Math.Max(0, cur.Value + mod.Value);
                if (sn.Contains("damage")) eff.Damage = next;
                else if (sn.Contains("accuracy")) eff.Accuracy = next;
                else if (sn.Contains("hipfire")) eff.HipFire = next;
                else if (sn.Contains("control")) eff.Control = next;
                else if (sn.Contains("rateoffire") || sn == "rpm") eff.Rpm = next;
                else if (sn.Contains("ammunition") || sn.Contains("ammo")) eff.AmmoMag = next;
            }
        }
        return eff;
    }

    public static string FindDualRolePartner(string kitKey, IEnumerable<string> allKitKeys)
    {
        var partner = kitKey.Contains("_CombatRole2", StringComparison.Ordinal)
            ? kitKey.Replace("_CombatRole2", "", StringComparison.Ordinal)
            : kitKey.Replace("_Base", "_Base_CombatRole2", StringComparison.Ordinal);
        return partner != kitKey && allKitKeys.Contains(partner, StringComparer.Ordinal) ? partner : string.Empty;
    }

    public static string FormatStats(OfflineWeaponStats s) =>
        $"伤害 {s.Damage:0.#} · 精准 {s.Accuracy:0.#} · 腰射 {s.HipFire:0.#} · 控制 {s.Control:0.#} · {s.Rpm:0} RPM · {s.AmmoMag:0} / {s.AmmoTotal:0}";
}
