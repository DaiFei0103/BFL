using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace BFL.Services.Bf1Ai;

/// <summary>人机呼号名单设置（BFL 本地）：三套模式 + 自定义名单池 + 上次抽取记录。</summary>
public sealed class Bf1AiNameSettings
{
    public string Mode { get; set; } = Bf1AiNames.ModeOriginal;
    public List<string> Custom { get; set; } = [];
    public string CustomSource { get; set; } = "";
    public string LastMode { get; set; } = "";
    public List<string> LastPick { get; set; } = [];
    public int LastCount { get; set; }
    public int LastBots { get; set; }
    public DateTimeOffset? LastAppliedAt { get; set; }
}

/// <summary>
/// 人机呼号名单：原版（不改名）/ 随机英文名（内嵌 500 个预生成呼号）/ 自定义导入（上限 500）。
/// 名单池保存在 BFL 本地（names.json）；每次开局按人机数量抽取需要数量写入 bf1bot_names.txt
/// （写入上限 255 个，与 v0.8.1 / MSK 一致）；池容量 500 不受写文件上限影响。
/// </summary>
public static class Bf1AiNames
{
    public const int PoolLimit = 500;
    public const int FileLimit = 255;
    public const string ModeOriginal = "original";
    public const string ModeRandom = "random";
    public const string ModeCustom = "custom";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static List<string>? _randomPool;

    public static string SettingsPath => Path.Combine(Bf1AiService.RootDir, "names.json");

    /// <summary>内嵌的 500 个预生成英文呼号（纯文本资源 names_en.txt）。</summary>
    public static IReadOnlyList<string> RandomPool => _randomPool ??= LoadRandomPool();

    public static string NormalizeMode(string? mode) => mode switch
    {
        ModeRandom => ModeRandom,
        ModeCustom => ModeCustom,
        _ => ModeOriginal,
    };

    private static List<string> LoadRandomPool()
    {
        try
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("BFL.Bf1Ai.names_en.txt");
            if (stream is null) return [];
            using var reader = new StreamReader(stream, Encoding.UTF8, true);
            var text = reader.ReadToEnd();
            return Bf1AiGameConfig.TryNormalizeNames(text, out var names, out _, maxCount: PoolLimit, truncate: true)
                ? names
                : [];
        }
        catch
        {
            return [];
        }
    }

    /// <summary>把任意来源的名字列表清理成合法名单池：去空、校验、大小写不敏感去重、截到上限。</summary>
    public static List<string> CleanPool(IEnumerable<string?> source, int limit = PoolLimit)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in source)
        {
            if (item is null) continue;
            if (!Bf1AiGameConfig.TryNormalizeNames(item, out var one, out _)) continue;
            if (one.Count != 1) continue;
            var name = one[0];
            if (!seen.Add(name)) continue;
            result.Add(name);
            if (result.Count >= limit) break;
        }
        return result;
    }

    public static Bf1AiNameSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var settings = JsonSerializer.Deserialize<Bf1AiNameSettings>(
                    File.ReadAllText(SettingsPath, Encoding.UTF8), JsonOptions);
                if (settings is not null)
                {
                    settings.Mode = NormalizeMode(settings.Mode);
                    settings.Custom = CleanPool(settings.Custom ?? []);
                    settings.CustomSource ??= "";
                    settings.LastMode = settings.LastMode is ModeRandom or ModeCustom ? settings.LastMode : "";
                    settings.LastPick = CleanPool(settings.LastPick ?? [], FileLimit);
                    if (settings.LastCount != settings.LastPick.Count) settings.LastCount = settings.LastPick.Count;
                    return settings;
                }
            }
        }
        catch
        {
            // 名单设置损坏时退回默认（原版）。
        }
        return new Bf1AiNameSettings();
    }

    public static void Save(Bf1AiNameSettings? settings)
    {
        if (settings is null) return;
        try
        {
            Directory.CreateDirectory(Bf1AiService.RootDir);
            var temp = SettingsPath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(settings, JsonOptions), new UTF8Encoding(false));
            File.Move(temp, SettingsPath, true);
        }
        catch
        {
            // 保存失败不应打断界面操作。
        }
    }

    /// <summary>从池中随机抽取 count 个不重复呼号（部分洗牌）。</summary>
    public static List<string> Draw(IReadOnlyList<string> pool, int count, Random? rng = null)
    {
        if (pool.Count == 0 || count <= 0) return [];
        var copy = pool.ToList();
        rng ??= Random.Shared;
        var take = Math.Min(count, copy.Count);
        for (var i = 0; i < take; i++)
        {
            var j = rng.Next(i, copy.Count);
            (copy[i], copy[j]) = (copy[j], copy[i]);
        }
        return copy.GetRange(0, take);
    }

    /// <summary>本次需要写入的数量：人机数量（1..255）与池容量取较小值。</summary>
    public static int TakeCount(int bots, int poolCount)
    {
        if (bots <= 0) bots = 63; // v0.8.1 未配置人机数时的初始值
        var want = Math.Clamp(bots, 1, FileLimit);
        return Math.Min(want, Math.Min(poolCount, PoolLimit));
    }

    public static byte[] Encode(IReadOnlyList<string> names)
    {
        var text = string.Concat(names.Select(n => n + "\n"));
        return new UTF8Encoding(false).GetBytes(text);
    }

    public static string ModeLabel(string? mode) => NormalizeMode(mode) switch
    {
        ModeRandom => "随机英文名",
        ModeCustom => "自己导入",
        _ => "原版呼号",
    };
}
