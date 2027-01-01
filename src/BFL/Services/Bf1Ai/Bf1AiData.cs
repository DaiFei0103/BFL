using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace BFL.Services.Bf1Ai;

/// <summary>BF1 AI 预设（内置 v0.8.1 预设、AI-Patch 用户预设只读导入、BFL 自存预设）。</summary>
public sealed class Bf1AiPreset
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public string Description { get; init; } = "";
    public bool Builtin { get; init; }
    public bool FromAiPatch { get; init; }
    public required JsonObject Config { get; init; }

    public string DisplayName => Builtin ? Name + "（内置）" : FromAiPatch ? Name + "（AI-Patch）" : Name;

    public override string ToString() => DisplayName;
}

/// <summary>一个可编辑字段的规格（类型、范围、默认值、文案）。</summary>
public sealed class Bf1AiFieldSpec
{
    public required string Path { get; init; }
    public required string Key { get; init; }
    public required string Label { get; init; }
    public string Help { get; init; } = "";
    /// <summary>bool / int / float / enum / elite_classes / ids</summary>
    public string Kind { get; init; } = "bool";
    /// <summary>true 表示该键可留空（null = 不改动 config.txt 中的现有值）。</summary>
    public bool Nullable { get; init; }
    public JsonNode? DefaultValue { get; init; }
    public JsonNode? InitialValue { get; init; }
    public double? Min { get; init; }
    public double? Max { get; init; }
    public double? Step { get; init; }
    public JsonArray? Choices { get; init; }
    public string? Hint { get; init; }
}

/// <summary>参数分组（界面里一张可折叠卡片）。</summary>
public sealed class Bf1AiGroup
{
    public required string Key { get; init; }
    public required string Title { get; init; }
    public string Intro { get; init; } = "";
    public List<Bf1AiFieldSpec> Fields { get; } = new();
}

/// <summary>
/// 内嵌的 BF1 AI 元数据（全部来自 BF1BOT-AI-Patch v0.8.1 导出的 schema / identity / labels / presets，
/// 纯文本 JSON，不含任何第三方二进制）。
/// </summary>
public static class Bf1AiData
{
    public static JsonObject Schema { get; } = LoadObject("BFL.Bf1Ai.schema.json");
    public static JsonObject Identity { get; } = LoadObject("BFL.Bf1Ai.identity.json");
    private static readonly Dictionary<string, string> Labels = LoadLabels();

    public static string Release => Text(Schema["release"]) ?? "v0.8.1";
    public static string Baseline => Text(Schema["version"]) ?? "";

    /// <summary>从内嵌资源加载一份默认配置（与 v0.8.1 <c>default_config()</c> 等价）。</summary>
    public static JsonObject DefaultConfig()
    {
        var clone = Schema["default_config"]?.DeepClone() as JsonObject ?? new JsonObject();
        return clone;
    }

    public static string Label(string key)
    {
        if (Labels.TryGetValue(key, out var label) && !string.IsNullOrWhiteSpace(label))
        {
            return label;
        }
        return ExtraLabels.TryGetValue(key, out var extra) ? extra : key;
    }

    /// <summary>对预设/存档里的配置做补全：缺的键取默认值，对象的键递归合并。</summary>
    public static JsonObject NormalizeConfig(JsonObject? source)
    {
        var target = DefaultConfig();
        if (source is not null)
        {
            DeepMerge(target, source);
        }
        return target;
    }

    public static void DeepMerge(JsonObject target, JsonObject source)
    {
        foreach (var (key, value) in source.ToList())
        {
            if (value is JsonObject srcObj && target[key] is JsonObject dstObj)
            {
                DeepMerge(dstObj, srcObj);
            }
            else
            {
                target[key] = value?.DeepClone();
            }
        }
    }

    // ---- JsonNode 取值辅助（兼容 JsonElement 背面与直接写入的 JsonValue） ----

    public static string? Text(JsonNode? node)
    {
        if (node is null) return null;
        if (node is JsonValue value)
        {
            if (value.TryGetValue<string>(out var s)) return s;
            return value.ToJsonString().Trim('"');
        }
        return null;
    }

    public static bool TryNumber(JsonNode? node, out double number)
    {
        number = 0;
        if (node is not JsonValue value) return false;
        if (value.TryGetValue<double>(out var d)) { number = d; return true; }
        if (value.TryGetValue<int>(out var i)) { number = i; return true; }
        if (value.TryGetValue<long>(out var l)) { number = l; return true; }
        return double.TryParse(value.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out number);
    }

    public static bool? Bool(JsonNode? node)
    {
        if (node is null) return null;
        if (node is JsonValue value && value.TryGetValue<bool>(out var b)) return b;
        var text = Text(node);
        return text is null ? null : text is "1" or "true" or "True" or "on" or "yes";
    }

    public static bool IsNull(JsonNode? node) => node is null;

    private static JsonObject LoadObject(string resource)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource)
            ?? throw new InvalidDataException("缺少内嵌资源：" + resource);
        var node = JsonNode.Parse(stream, documentOptions: new JsonDocumentOptions { MaxDepth = 64 });
        return node as JsonObject ?? throw new InvalidDataException("内嵌资源格式无效：" + resource);
    }

    private static Dictionary<string, string> LoadLabels()
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("BFL.Bf1Ai.labels.json");
            if (stream is null) return result;
            var node = JsonNode.Parse(stream);
            if (node is JsonObject obj)
            {
                foreach (var (key, value) in obj)
                {
                    var text = Text(value);
                    if (!string.IsNullOrWhiteSpace(text)) result[key] = text!;
                }
            }
        }
        catch
        {
            // 标签表仅用于界面显示，损坏时退回字段名。
        }
        return result;
    }

    private static readonly Dictionary<string, string> ExtraLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["bots"] = "人机数量（[Bots] Count）",
        ["match_mode"] = "对局模式（[Match] Mode）",
        ["Squad"] = "人机优先小队（Squad）",
        ["AimErrorPercent"] = "瞄准误差（%）",
        ["MaxVehicleCrewPerTeam"] = "每队载具乘员上限",
        ["UnlockAll"] = "解锁全部装备（[Player] UnlockAll）",
        ["Enable60Hz"] = "60 Hz 刷新（[Network] Enable60Hz）",
        ["UseDedicatedServer"] = "独立服务器模式（[Match] UseDedicatedServer）",
        ["GrenadeTiming"] = "手雷投掷节奏（GrenadeTiming）",
        ["TeamSupport"] = "医疗与支援（TeamSupport）",
        ["MortarLimits"] = "迫击炮限制（MortarLimits）",
        ["FixedMG"] = "固定武器（FixedMG）",
        ["VaultTiming"] = "翻越节奏（VaultTiming）",
        ["ElitePlayers"] = "玩家可选择精英兵（ElitePlayers）",
        ["EliteBots"] = "人机使用精英兵（EliteBots）",
        ["ElitePerTeam"] = "每队精英兵名额（ElitePerTeam）",
        ["EliteCooldown"] = "精英兵冷却秒数（EliteCooldown）",
        ["EliteMask"] = "精英职业掩码（EliteMask，63 = 全部）",
        ["RandomBotNames"] = "随机人机呼号（RandomBotNames）",
        ["RespawnEnabled"] = "自定义重生时间（RespawnEnabled）",
        ["RespawnSeconds"] = "重生等待秒数（原版 15 秒）",
        ["bot_extra_seconds"] = "仅人机额外等待（秒）",
        ["vehicle_spawn_grace_ms"] = "载具部署宽限（毫秒）",
        ["ThrowRange"] = "投掷距离上限（米）",
        ["ThrowTargets"] = "目标数门槛",
        ["ThrowSingle"] = "单目标投掷间隔（秒）",
        ["ThrowDense"] = "集群投掷间隔（秒）",
        ["ThrowPrepare"] = "投掷准备时间（tick）",
        ["ThrowRecovery"] = "投掷恢复时间（tick）",
        ["HealBelow"] = "治疗触发血量（%）",
        ["SupportRadius"] = "支援搜索半径（米）",
        ["AmmoBelow"] = "补给触发备弹（%）",
        ["SupportCooldown"] = "支援冷却（tick）",
        ["SupportHeight"] = "支援高度差上限（米）",
        ["ExitEmpty"] = "弹尽后自动离座（ExitEmpty）",
        ["MortarCap"] = "每队迫击炮上限（MortarCap）",
        ["MortarDismount"] = "离座冷却（tick）",
        ["MortarFail"] = "部署失败冷却（tick）",
        ["MortarPoll"] = "状态轮询间隔（tick）",
        ["MortarPost"] = "射击后等待（tick）",
        ["MortarRetry"] = "未出弹重试（tick）",
        ["VaultMin"] = "翻越高度下限（米）",
        ["VaultMax"] = "翻越高度上限（米）",
        ["VaultSuccess"] = "翻越成功冷却（tick）",
        ["VaultFail"] = "翻越失败重寻路（tick）",
        ["VaultProbe"] = "探测重试（tick）",
        ["VaultStep"] = "低位移采样阈值（米）",
        ["map_list.mode"] = "地图轮换模式（MapList.txt）",
    };

    /// <summary>config.txt [Bots] 下 20 个行为开关的中文标签（与 v0.8.1 BOT_SWITCHES 顺序一致）。</summary>
    public static readonly IReadOnlyDictionary<string, string> SwitchLabels = new Dictionary<string, string>
    {
        ["Combat"] = "战斗 AI",
        ["Grenades"] = "手雷",
        ["Mortars"] = "迫击炮",
        ["BayonetCharge"] = "刺刀冲锋",
        ["Support"] = "支援（医疗 / 弹药）",
        ["ArmorResponse"] = "对载具反应",
        ["DefenderCounterattack"] = "防守反击",
        ["Vehicles"] = "使用载具",
        ["VehicleDeploy"] = "部署载具",
        ["VehicleDrive"] = "驾驶载具",
        ["Aircraft"] = "使用飞机",
        ["AircraftCombat"] = "空战",
        ["Cavalry"] = "骑兵",
        ["Behemoths"] = "战争巨兽",
        ["WaterTransport"] = "水上载具",
        ["AutoBoard"] = "自动上车",
        ["Navigate"] = "寻路",
        ["Traverse"] = "越过障碍",
        ["SwimAssault"] = "泅渡突击",
        ["MajorRoutes"] = "主要路线",
    };

    public static bool IsAlphaVersion(string? upstream) =>
        upstream is "v0.4-alpha" or "v0.5-alpha" or "v0.5.1-alpha";

    public static bool IsAlpha5Series(string? upstream) =>
        upstream is "v0.5-alpha" or "v0.5.1-alpha";

    /// <summary>v0.5.x Alpha 已内置、因而被剔除的旧版 OfflineAI 键（<c>ALPHA5_CONFLICTS</c>）。</summary>
    public static readonly IReadOnlySet<string> Alpha5Conflicts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "GrenadeTiming", "TeamSupport", "MortarLimits", "FixedMG", "VaultTiming",
        "ThrowRange", "ThrowTargets", "ThrowSingle", "ThrowDense", "ThrowPrepare", "ThrowRecovery",
        "HealBelow", "SupportRadius", "AmmoBelow", "SupportCooldown", "SupportHeight",
        "MortarCap", "MortarDismount", "MortarFail", "MortarPoll", "MortarPost", "MortarRetry",
        "VaultMin", "VaultMax", "VaultSuccess", "VaultFail", "VaultProbe", "VaultStep",
        "ExitEmpty",
        "OpsCrowding", "aa_acquisition_m", "enable_bl9_howitzer", "fixed_aa_pause_ticks",
        "aim_accuracy_pct", "use_frequency_pct",
    };

    public static readonly IReadOnlyList<string> GameModes =
    [
        "Conquest0", "Breakthrough0", "Rush0", "Domination0", "TeamDeathMatch0", "Frontlines0", "AirAssault0",
    ];

    public static string GameModeLabel(string mode) => mode switch
    {
        "Conquest0" => "征服",
        "Breakthrough0" => "行动模式",
        "Rush0" => "突袭",
        "Domination0" => "抢攻",
        "TeamDeathMatch0" => "团队死斗",
        "Frontlines0" => "前线",
        "AirAssault0" => "空中突袭",
        _ => mode,
    };

    public static readonly IReadOnlyList<(string Id, string Label)> EliteClasses =
    [
        ("Sentry", "哨兵"),
        ("Flamethrower", "喷火兵"),
        ("AntiTank", "坦克猎手"),
        ("Raider", "战壕奇兵"),
        ("Runner", "Runner"),
        ("SentrySMG", "冲锋枪哨兵"),
    ];
}
