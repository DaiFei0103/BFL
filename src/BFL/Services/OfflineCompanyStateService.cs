using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BFL.Models;

namespace BFL.Services;

/// <summary>
/// 只读访问本机「战地 5 离线连队」工作台的 /api/state 明文接口与素材目录。
/// 不复制第三方文件、不修改工作台代码，仅按路径 + 内容签名缓存。
/// </summary>
public static class OfflineCompanyStateService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(3) };
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowReadingFromString,
    };

    private static readonly object Sync = new();
    private static OfflineCompanyState? _cached;
    private static string? _cacheSignature;
    private static string? _appDirectory;
    private static readonly Dictionary<string, ImageSource?> ImageCache = new(StringComparer.OrdinalIgnoreCase);

    public static string? AppDirectory
    {
        get
        {
            lock (Sync) return _appDirectory;
        }
    }

    public static OfflineCompanyState? Load(bool force = false)
    {
        var appDir = Bf5ArchiveService.ResolveWorkbenchAppDirectory();
        var port = ResolvePort(appDir);
        var url = $"http://127.0.0.1:{port}/api/state";
        try
        {
            var json = Http.GetStringAsync(url).GetAwaiter().GetResult();
            var signature = $"{appDir}|{json.Length}|{json.GetHashCode():X8}";
            lock (Sync)
            {
                _appDirectory = appDir;
                if (!force && _cached is not null && _cacheSignature == signature) return _cached;
                var state = JsonSerializer.Deserialize<OfflineCompanyState>(json, JsonOpts);
                if (state is not null)
                {
                    _cached = state;
                    _cacheSignature = signature;
                }
                return state;
            }
        }
        catch
        {
            return null;
        }
    }

    private static int ResolvePort(string? appDir)
    {
        if (string.IsNullOrWhiteSpace(appDir)) return 18555;
        try
        {
            var config = Path.Combine(Directory.GetParent(appDir)?.FullName ?? appDir, "config.json");
            if (File.Exists(config))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(config));
                if (doc.RootElement.TryGetProperty("port", out var p) && p.TryGetInt32(out var port))
                    return port;
            }
        }
        catch
        {
            // 使用默认端口
        }
        return 18555;
    }

    public static string? ResolveAssetPath(string? url)
    {
        var appDir = AppDirectory ?? Bf5ArchiveService.ResolveWorkbenchAppDirectory();
        if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(appDir)) return null;
        var relative = url.TrimStart('/').Replace('/', Path.DirectorySeparatorChar);
        var full = Path.GetFullPath(Path.Combine(appDir, relative));
        if (!full.StartsWith(Path.GetFullPath(appDir), StringComparison.OrdinalIgnoreCase)) return null;
        return File.Exists(full) ? full : null;
    }

    /// <summary>游戏原生武器涂装图标本地缓存目录（%LOCALAPPDATA%\BFL\SkinIcons）。</summary>
    public static string SkinIconDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BFL", "SkinIcons");

    private static Dictionary<string, string> _skinImagePaths = new(StringComparer.OrdinalIgnoreCase);
    private static string? _skinDbStamp;

    private static void EnsureSkinPaths()
    {
        var appDir = AppDirectory ?? Bf5ArchiveService.ResolveWorkbenchAppDirectory();
        var db = string.IsNullOrWhiteSpace(appDir) ? null
            : Path.Combine(Path.GetDirectoryName(appDir) ?? appDir, "official_db.json");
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
        "未检测到本机「战地 5 离线连队」工作台服务（127.0.0.1:18555）。"
        + "请先启动离线连队工作台，再点右上角「刷新」。BFL 只读取本机目录与预设，不复制其文件。";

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
