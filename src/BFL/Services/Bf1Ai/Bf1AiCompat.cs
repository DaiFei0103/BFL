using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace BFL.Services.Bf1Ai;

/// <summary>游戏目录兼容性检测结果（BF1 Alpha 原生单人视角）。</summary>
public sealed class Bf1AiCompatInfo
{
    public string GameDir { get; init; } = "";
    /// <summary>ready / missing_upstream / unknown_upstream / host_mismatch / companion_mismatch / unsupported_layout / mixed_upstream / navigation_mismatch</summary>
    public string State { get; init; } = "missing";
    /// <summary>native（原生 Alpha / 测试版）/ legacy_v03（旧版 v0.3 补丁模式）/ blocked</summary>
    public string Mode { get; init; } = "blocked";
    public string? Upstream { get; init; }
    public string? Host { get; init; }
    public string Reason { get; init; } = "";
    public string Dinput8Kind { get; init; } = "missing";
    public string Bf1BotKind { get; init; } = "missing";
    public string HostKind { get; init; } = "missing";
    public string HostFile { get; init; } = "bf1_no_drm.exe";
    public string GameBuild { get; init; } = "";
    public string SoloDir { get; init; } = "";
    public bool SoloExists { get; init; }
    public bool SoloReady { get; init; }
    public string SoloReason { get; init; } = "";
    public string SoloConfigPath { get; init; } = "";

    public bool Ready => State == "ready" && Reason.Length == 0;
    public bool IsAlphaNative => Ready && Mode == "native" && Bf1AiData.IsAlphaVersion(Upstream);
    public bool IsLegacyV03 => Ready && Mode == "legacy_v03";

    public string UpstreamDisplay => Upstream switch
    {
        "v0.3" => "v0.3（旧版代理）",
        "v0.4-test4" => "v0.4 测试4",
        "v0.4-test5" => "v0.4 测试5",
        "v0.4-alpha" => "v0.4 Alpha",
        "v0.5-alpha" => "v0.5 Alpha",
        "v0.5.1-alpha" => "v0.5.1 Alpha",
        null => "未知",
        _ => Upstream!,
    };
}

/// <summary>
/// 兼容性检测（等价移植自 BF1BOT-AI-Patch v0.8.1 <c>compatibility.py</c> 的核心判定）：
/// 哈希识别 dinput8.dll / bf1bot.dll / 宿主 exe、2042LSX.dll 与 navigation.bf1pack 目录计数，
/// 得出状态、上游版本与入口模式；并检测 Alpha 单人目录（BF1BOT_Alpha_Solo）是否就绪。
/// </summary>
public static class Bf1AiCompat
{
    private const string V03 = "v0.3";
    private const string V04 = "v0.4";
    private const string Test4 = "v0.4-test4";
    private const string Test5 = "v0.4-test5";
    private const string Alpha = "v0.4-alpha";

    private static readonly Dictionary<string, string> DllHashes = ToMap("dll");
    private static readonly Dictionary<string, string> HostHashes = ToMap("host");
    private static readonly Dictionary<string, string> Hosts = ToMap("hosts");
    private static readonly HashSet<string> Alphas = ToSet("alphas");
    private static readonly HashSet<string> Native = ToSet("native");
    private static readonly string LsxHash = Bf1AiData.Text(Bf1AiData.Identity["lsx"]) ?? "";
    private static readonly string ProxyHash = Bf1AiData.Text(Bf1AiData.Identity["proxy"]) ?? "";
    private static readonly Dictionary<string, int> NavEntries = ReadNavEntries();

    private static Dictionary<string, string> ToMap(string key)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (Bf1AiData.Identity[key] is JsonObject obj)
        {
            foreach (var (k, v) in obj)
            {
                if (Bf1AiData.Text(v) is { Length: > 0 } text) map[k] = text;
            }
        }
        return map;
    }

    private static HashSet<string> ToSet(string key)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (Bf1AiData.Identity[key] is JsonArray arr)
        {
            foreach (var item in arr)
            {
                if (Bf1AiData.Text(item) is { Length: > 0 } text) set.Add(text);
            }
        }
        return set;
    }

    private static Dictionary<string, int> ReadNavEntries()
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (Bf1AiData.Identity["nav"] is JsonObject obj)
        {
            foreach (var (k, v) in obj)
            {
                if (Bf1AiData.TryNumber(v, out var number)) map[k] = (int)number;
            }
        }
        return map;
    }

    // ---------------------------------------------------------------- 哈希缓存

    private sealed record HashEntry(long Length, long WriteTicks, string Hash);

    private static readonly Dictionary<string, HashEntry> HashCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object HashLock = new();

    /// <summary>文件 SHA-256（十六进制小写；不存在或读取失败返回 null）。</summary>
    public static string? HashFile(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) return null;
            lock (HashLock)
            {
                if (HashCache.TryGetValue(info.FullName, out var cached) &&
                    cached.Length == info.Length && cached.WriteTicks == info.LastWriteTimeUtc.Ticks)
                {
                    return cached.Hash;
                }
            }
            string hash;
            using (var stream = File.OpenRead(info.FullName))
            {
                hash = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
            }
            lock (HashLock)
            {
                HashCache[info.FullName] = new HashEntry(info.Length, info.LastWriteTimeUtc.Ticks, hash);
            }
            return hash;
        }
        catch
        {
            return null;
        }
    }

    private sealed record FileIdentity(string FileName, string Kind, string? Sha256);

    /// <summary>识别上游 DLL / 资源文件（dinput8.dll、bf1bot.dll、2042LSX.dll）。</summary>
    private static FileIdentity IdentifyUpstream(string path)
    {
        var name = Path.GetFileName(path);
        var sha = HashFile(path);
        if (sha is null) return new FileIdentity(name, "missing", null);
        var kind = "unknown";
        foreach (var (key, value) in DllHashes)
        {
            if (string.Equals(value, sha, StringComparison.OrdinalIgnoreCase))
            {
                kind = key;
                break;
            }
        }
        if (string.Equals(name, "2042LSX.dll", StringComparison.OrdinalIgnoreCase))
        {
            if (kind == "unknown" || string.Equals(sha, LsxHash, StringComparison.OrdinalIgnoreCase))
            {
                kind = string.Equals(sha, LsxHash, StringComparison.OrdinalIgnoreCase) ? "lsx" : "unknown";
            }
        }
        else if (kind == "unknown")
        {
            if (ProxyHash.Length > 0 && string.Equals(sha, ProxyHash, StringComparison.OrdinalIgnoreCase))
            {
                kind = "proxy";
            }
            else if (LooksLikeProxy(path))
            {
                kind = "proxy";
            }
        }
        return new FileIdentity(name, kind, sha);
    }

    private static bool LooksLikeProxy(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > 2 * 1024 * 1024) return false;
            var image = File.ReadAllBytes(path);
            return image.Length > 2 && image[0] == (byte)'M' && image[1] == (byte)'Z' &&
                   ContainsBytes(image, "dinput8 proxy attach"u8) && ContainsBytes(image, "patch summary:"u8);
        }
        catch
        {
            return false;
        }
    }

    private static bool ContainsBytes(byte[] haystack, ReadOnlySpan<byte> needle)
    {
        return haystack.AsSpan().IndexOf(needle) >= 0;
    }

    /// <summary>识别宿主 exe：哈希命中且文件名与宿主族一致。</summary>
    private static FileIdentity IdentifyHost(string path)
    {
        var name = Path.GetFileName(path);
        var sha = HashFile(path);
        if (sha is null) return new FileIdentity(name, "missing", null);
        foreach (var (upstream, value) in HostHashes)
        {
            if (!string.Equals(value, sha, StringComparison.OrdinalIgnoreCase)) continue;
            var family = HostFamily(upstream);
            if (Hosts.TryGetValue(family, out var expected) &&
                string.Equals(expected, name, StringComparison.OrdinalIgnoreCase))
            {
                return new FileIdentity(name, upstream, sha);
            }
        }
        return new FileIdentity(name, "unknown", sha);
    }

    private static string HostFamily(string upstream) => Native.Contains(upstream) ? V04 : upstream;

    private static string RequiredHost(string upstream) => Alphas.Contains(upstream) ? Alpha : HostFamily(upstream);

    /// <summary>检查 navigation.bf1pack 头与条目数（v0.8.1 navigation_error 文案一致）。</summary>
    private static string? NavigationError(string path, string upstream)
    {
        var expected = NavEntries.TryGetValue(upstream, out var entries) ? entries : -1;
        var hint = $"请从 {upstream} 原包恢复 navigation.bf1pack（{expected} 项），再重新扫描。";
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) return "缺少菜单与导航资源包。" + hint;
            var header = new byte[32];
            using (var stream = File.OpenRead(path))
            {
                if (stream.Read(header, 0, header.Length) != header.Length)
                {
                    return "资源包头不完整。" + hint;
                }
            }
            var magic = Encoding.ASCII.GetString(header, 0, 8);
            var version = BitConverter.ToUInt32(header, 8);
            var build = BitConverter.ToUInt32(header, 12);
            var count = BitConverter.ToUInt32(header, 16);
            var catalogSize = BitConverter.ToUInt32(header, 20);
            var size = BitConverter.ToUInt64(header, 24);
            if (magic != "BF1NAVP2" || version != 2 || build != 3779779 ||
                catalogSize != (ulong)count * 96 || size != (ulong)info.Length ||
                size <= 32UL + catalogSize)
            {
                return "资源包格式或长度异常。" + hint;
            }
            if (expected >= 0 && count != (uint)expected)
            {
                return $"当前资源包有 {count} 项，与 {upstream} 不匹配，可能导致主菜单黑卡片或缺字。" + hint;
            }
            return null;
        }
        catch
        {
            return "资源包无法读取。" + hint;
        }
    }

    private static bool IsProxyTuned(string dllPath, string sha)
    {
        try
        {
            if (ProxyHash.Length > 0 && !string.Equals(sha, ProxyHash, StringComparison.OrdinalIgnoreCase)) return false;
            var image = File.ReadAllBytes(dllPath);
            return ContainsBytes(image, "test5 AI start "u8);
        }
        catch
        {
            return false;
        }
    }

    public static Bf1AiCompatInfo Inspect(string? gameDir)
    {
        if (string.IsNullOrWhiteSpace(gameDir) || !Directory.Exists(gameDir))
        {
            return new Bf1AiCompatInfo
            {
                GameDir = gameDir ?? "",
                State = "missing",
                Mode = "blocked",
                Reason = "未检测到战地 1 游戏目录（缺少 bf1.exe）：请到「版本选择 → 游戏本体安装目录」完成检测，或点「浏览…」手动指定 bf1.exe。",
            };
        }
        gameDir = Path.GetFullPath(gameDir);

        var entry = IdentifyUpstream(Path.Combine(gameDir, "dinput8.dll"));
        var neighbour = IdentifyUpstream(Path.Combine(gameDir, "bf1bot.dll"));
        var hostV03 = IdentifyHost(Path.Combine(gameDir, Hosts.GetValueOrDefault(V03, "BF1OFFLINE.exe")));
        var hostV04 = IdentifyHost(Path.Combine(gameDir, Hosts.GetValueOrDefault(V04, "bf1_no_drm.exe")));
        var dll = entry.Kind;
        var bot = neighbour.Kind;
        var tuned = dll == "proxy" && bot == Test5 && IsProxyTuned(Path.Combine(gameDir, "dinput8.dll"), entry.Sha256 ?? "");
        var mixed = dll != bot && DllHashes.ContainsKey(dll) && DllHashes.ContainsKey(bot);
        var upstream = dll is "proxy" or "missing" ? bot : dll;
        var family = HostFamily(upstream);
        var hostFile = Hosts.GetValueOrDefault(family, "");
        var familyHost = family == V03 ? hostV03 : family == V04 ? hostV04 : new FileIdentity(hostFile, "missing", null);
        var paired = hostFile.Length > 0 && familyHost.Kind == RequiredHost(upstream);

        var state = "ready";
        var reason = "";
        if (dll == "missing")
        {
            state = "missing_upstream";
            reason = "缺少 dinput8.dll，请导入配套上游包或运行一键安装。";
        }
        else if (dll == "proxy" && Alphas.Contains(bot))
        {
            state = "unsupported_layout";
            reason = "Alpha 需要原生入口。请运行新版一键安装，备份旧优化入口。";
        }
        else if (dll == "proxy" && bot == Test5 && !tuned)
        {
            state = "unsupported_layout";
            reason = "请使用与当前测试5 优化入口配套的控制台，旧版代理不支持测试5。";
        }
        else if (dll == "proxy" && bot != V03 && !tuned)
        {
            state = "unsupported_layout";
            reason = "项目代理仅支持已校验的 v0.3 bf1bot.dll，请检查一键安装目录。";
        }
        else if (!DllHashes.ContainsKey(dll) && dll != "proxy")
        {
            state = "unknown_upstream";
            reason = "无法认证 dinput8.dll，已阻止自动部署和启动。";
        }
        else if (!paired)
        {
            state = "host_mismatch";
            reason = $"缺少配套 {hostFile} 或其 SHA-256 不符，禁止混用宿主。";
            if (Alphas.Contains(upstream) || hostV04.Kind == Alpha)
            {
                reason = "Alpha 的 bf1_no_drm.exe 和 dinput8.dll 必须来自同一份 Alpha 原包，请完整导入。";
            }
        }
        else if ((upstream == Test5 || Alphas.Contains(upstream)) &&
                 IdentifyUpstream(Path.Combine(gameDir, "2042LSX.dll")).Kind != "lsx")
        {
            state = "companion_mismatch";
            reason = $"请从 {upstream} 原包恢复配套的 2042LSX.dll。";
        }
        else if (mixed && !Alphas.Contains(dll) && (!Native.Contains(dll) || bot != V03))
        {
            state = "mixed_upstream";
            reason = "检测到两种上游，已阻止旧版代理和补丁部署。";
        }
        else if (dll == V03 && bot is not ("missing" or V03))
        {
            state = "unknown_upstream";
            reason = "无法认证相邻 bf1bot.dll，已阻止自动部署和启动。";
        }

        if (mixed && !Alphas.Contains(dll) && reason.Length == 0)
        {
            state = "mixed_upstream";
        }
        if (paired && (reason.Length == 0 || (dll == "missing" && bot == V03)))
        {
            var problem = NavigationError(Path.Combine(gameDir, "navigation.bf1pack"), upstream);
            if (problem is not null)
            {
                state = "navigation_mismatch";
                reason = problem;
            }
        }

        var launch = reason.Length == 0;
        var legacy = launch && upstream == V03 && bot is "missing" or V03;
        var native = launch && Native.Contains(upstream);

        var soloDir = Path.Combine(gameDir, Bf1AiData.Text(Bf1AiData.Identity["alpha_solo"]) ?? "BF1BOT_Alpha_Solo");
        var soloExists = Directory.Exists(soloDir);
        var soloConfig = Path.Combine(soloDir, "config.txt");
        var soloReady = false;
        var soloReason = "";
        if (!native)
        {
            soloReason = legacy ? "旧版 v0.3 补丁模式没有 Alpha 单人目录。" : (reason.Length > 0 ? reason : "当前不是原生 Alpha / 测试版。");
        }
        else if (!Alphas.Contains(upstream))
        {
            soloReason = $"当前上游 {upstream} 不支持 Alpha 单人目录（仅 v0.4 Alpha / v0.5.x 支持）。";
        }
        else if (!soloExists)
        {
            soloReason = "尚未安装 Alpha 单人目录（BF1BOT_Alpha_Solo）：请先在 AI-Patch 控制台完成一次「Alpha 单人」部署。";
        }
        else
        {
            var marker = Path.Combine(soloDir, Bf1AiData.Text(Bf1AiData.Identity["marker"]) ?? ".bf1bot-alpha-solo");
            var markerText = Bf1AiData.Text(Bf1AiData.Identity["solo_marker_text"]) ?? "MSK 5161504 Alpha\n";
            if (!File.Exists(marker) || ReadText(marker) != markerText)
            {
                soloReason = "BF1BOT_Alpha_Solo 目录缺少有效的 Alpha 标记文件，可能被其它程序占用，已拒绝写入。";
            }
            else if (!File.Exists(soloConfig))
            {
                soloReason = "BF1BOT_Alpha_Solo 中还没有 config.txt：请先在 AI-Patch 控制台应用一次单人配置。";
            }
            else if (!File.Exists(Path.Combine(soloDir, hostFile)))
            {
                soloReason = $"BF1BOT_Alpha_Solo 缺少主程序 {hostFile}。";
            }
            else if (!File.Exists(Path.Combine(soloDir, "dinput8.dll")) ||
                     IdentifyUpstream(Path.Combine(soloDir, "dinput8.dll")).Kind != "proxy")
            {
                soloReason = "BF1BOT_Alpha_Solo 的优化组件（dinput8.dll）不是配套的 AI-Patch 优化入口，请先用 AI-Patch 完成一次单人部署。";
            }
            else
            {
                soloReady = true;
            }
        }

        return new Bf1AiCompatInfo
        {
            GameDir = gameDir,
            State = state,
            Mode = native ? "native" : legacy ? "legacy_v03" : "blocked",
            Upstream = DllHashes.ContainsKey(upstream) ? upstream : null,
            Host = paired ? hostFile : null,
            Reason = reason,
            Dinput8Kind = dll,
            Bf1BotKind = bot,
            HostKind = familyHost.Kind,
            HostFile = hostFile.Length > 0 ? hostFile : "bf1_no_drm.exe",
            GameBuild = hostV04.Kind == Alpha ? ReadGameBuild(Path.Combine(gameDir, "version.json")) : "",
            SoloDir = soloDir,
            SoloExists = soloExists,
            SoloReady = soloReady,
            SoloReason = soloReason,
            SoloConfigPath = soloConfig,
        };
    }

    private static string ReadText(string path)
    {
        try
        {
            return File.ReadAllText(path, Encoding.UTF8);
        }
        catch
        {
            return "";
        }
    }

    private static string ReadGameBuild(string path)
    {
        try
        {
            if (!File.Exists(path)) return "";
            var info = new FileInfo(path);
            if (info.Length > 4096) return "";
            var node = JsonNode.Parse(File.ReadAllText(path));
            if (node is not JsonObject obj) return "";
            var build = Bf1AiData.Text(obj["build"]) ?? "";
            return build.Length is > 0 and <= 10 && build.All(char.IsAsciiDigit) ? build : "";
        }
        catch
        {
            return "";
        }
    }
}
