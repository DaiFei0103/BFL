using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace BFL.Services.Bf1Ai;

/// <summary>配置校验或写回失败（消息直接面向用户）。</summary>
public sealed class Bf1AiConfigException : Exception
{
    public Bf1AiConfigException(string message) : base(message) { }
}

/// <summary>解码后的游戏文本文件（保留原编码与 BOM，回写时按原编码写回）。</summary>
public sealed class Bf1AiTextDocument
{
    public string Text { get; init; } = "";
    public byte[] Preamble { get; init; } = [];
    public bool Wide { get; init; }
    public bool BigEndian { get; init; }
    public bool RoundTrips { get; init; } = true;
    public bool Exists { get; init; }
}

/// <summary>
/// config.txt / MapList.txt 的读写（等价移植自 BF1BOT-AI-Patch v0.8.1：
/// parse_mod_config / update_mod_config / parse_operations / update_operations / update_game_config /
/// parse_map_list / update_map_list 与 GAME_KEYS、GAME_KEYS_BY_VERSION）。
/// </summary>
public static class Bf1AiGameConfig
{
    public const string OperationsSection = "operations";
    public const string OperationsHeader = "Operations";
    public const string Test5KeysVersion = "v0.4-test5";
    private const string Test5 = Test5KeysVersion;
    public const string Test4 = "v0.4-test4";

    private static readonly Regex ModePattern = new(@"^[A-Za-z][A-Za-z0-9_]{0,63}$", RegexOptions.Compiled);
    private static readonly Regex CountPattern = new(@"^[0-9]{1,3}$", RegexOptions.Compiled);
    private static readonly Regex NumberPattern = new(@"^[0-9]{1,3}$", RegexOptions.Compiled);
    private static readonly Regex FloatPattern = new(@"^\d+(?:\.\d+)?$", RegexOptions.Compiled);
    private static readonly Regex IntegerPattern = new(@"^[+-]?[0-9]+$", RegexOptions.Compiled);
    private static readonly Regex IdPattern = new(@"^[A-Za-z0-9_-]{1,63}$", RegexOptions.Compiled);

    public static readonly Regex MapLinePattern = new(
        "^\uFEFF?[ \\t]*([^;\\s]+)(?:[ \\t]*(;)[ \\t]*|[ \\t]+)(?<mode>[A-Za-z][A-Za-z0-9_]{0,63})(?(2)[ \\t]*;[ \\t]*|[ \\t]+)[0-9]+[ \\t]*(?:(?:[;#]|//).*)?$",
        RegexOptions.Compiled);

    private static readonly JsonObject EmptyModTemplate = Bf1AiData.DefaultConfig()["mod_config"] as JsonObject ?? new JsonObject();

    /// <summary>mod_config 全部叶子键（不含 bots / match_mode / bots_switches），顺序与 v0.8.1 ALL_MOD_FIELDS 一致。</summary>
    public static readonly IReadOnlyList<string> ModFieldNames = EmptyModTemplate
        .Where(pair => pair.Key is not ("bots" or "match_mode" or "bots_switches"))
        .Select(pair => pair.Key).ToArray();

    /// <summary>[OfflineAI] 段的全部键（顺序与 v0.8.1 OFFLINE_FIELDS 一致）。</summary>
    public static readonly IReadOnlyList<string> OfflineFieldNames = ModFieldNames
        .Where(name => name is not ("Squad" or "AimErrorPercent" or "MaxVehicleCrewPerTeam" or "UnlockAll" or
            "Enable60Hz" or "UseDedicatedServer"))
        .ToArray();

    public static readonly IReadOnlyList<string> BotSwitchNames = ((EmptyModTemplate["bots_switches"] as JsonObject)
        ?.Select(pair => pair.Key) ?? []).ToArray();

    public static readonly IReadOnlyList<string> OperationsKeys = (Bf1AiData.Schema["operations"] as JsonObject)
        ?.Select(pair => pair.Key).ToArray() ?? [];

    private static readonly string[] ClassWeights =
        ["class_weight_assault", "class_weight_medic", "class_weight_support", "class_weight_scout"];

    private static readonly Dictionary<string, string> SwitchLookup = BotSwitchNames
        .ToDictionary(name => name.ToLowerInvariant(), name => name, StringComparer.Ordinal);

    private static readonly Dictionary<string, string> ExtraLookup = ModFieldNames
        .ToDictionary(name => name.ToLowerInvariant(), name => name, StringComparer.Ordinal);

    private static readonly Dictionary<string, string> OperationLookup = OperationsKeys
        .ToDictionary(name => name.ToLowerInvariant(), name => name, StringComparer.Ordinal);

    /// <summary>v0.8.1 GAME_KEYS：跨 config.txt 边界允许读写的段与键（键一律小写）。</summary>
    public static IReadOnlyDictionary<string, HashSet<string>> GameKeys { get; } = BuildGameKeys();

    private static IReadOnlyDictionary<string, HashSet<string>> BuildGameKeys()
    {
        var keys = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal)
        {
            ["bots"] = new(BotSwitchNames.Select(n => n.ToLowerInvariant())
                .Concat(["count", "squad", "aimerrorpercent", "maxvehiclecrewperteam"]), StringComparer.Ordinal),
            ["match"] = new(["mode", "usededicatedserver"], StringComparer.Ordinal),
            ["player"] = new(["unlockall"], StringComparer.Ordinal),
            ["network"] = new(["enable60hz"], StringComparer.Ordinal),
            ["offlineai"] = new(OfflineFieldNames.Select(n => n.ToLowerInvariant()), StringComparer.Ordinal),
            ["operations"] = new(OperationsKeys.Select(n => n.ToLowerInvariant()), StringComparer.Ordinal),
        };
        return keys;
    }

    private static readonly IReadOnlyDictionary<string, HashSet<string>> LegacyKeys = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal)
    {
        ["match"] = new(["mode"], StringComparer.Ordinal),
        ["bots"] = GameKeys["bots"],
        ["player"] = GameKeys["player"],
        ["operations"] = GameKeys["operations"],
    };

    private static readonly IReadOnlyDictionary<string, HashSet<string>> Test5Keys = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal)
    {
        ["match"] = new(["mode"], StringComparer.Ordinal),
        ["bots"] = GameKeys["bots"],
        ["player"] = GameKeys["player"],
        ["operations"] = GameKeys["operations"],
        ["network"] = new(["enable60hz"], StringComparer.Ordinal),
        ["offlineai"] = GameKeys["offlineai"],
    };

    private static readonly IReadOnlyDictionary<string, HashSet<string>> Test4Keys = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal)
    {
        ["bots"] = new(["count", "bayonetcharge"], StringComparer.Ordinal),
        ["match"] = new(["mode"], StringComparer.Ordinal),
        ["operations"] = GameKeys["operations"],
    };

    private static IReadOnlyDictionary<string, HashSet<string>> AlphaKeys()
    {
        var map = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var (key, value) in LegacyKeys) map[key] = value;
        map["network"] = new(["enable60hz"], StringComparer.Ordinal);
        return map;
    }

    private static IReadOnlyDictionary<string, HashSet<string>> Alpha5Keys()
    {
        var map = new Dictionary<string, HashSet<string>>(AlphaKeys(), StringComparer.Ordinal)
        {
            ["match"] = new(["mode", "usededicatedserver"], StringComparer.Ordinal),
        };
        return map;
    }

    public static readonly IReadOnlySet<string> NativeVersions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "v0.4-test4", "v0.4-test5", "v0.4-alpha", "v0.5-alpha", "v0.5.1-alpha",
    };

    public static IReadOnlyDictionary<string, HashSet<string>> AllowedFor(string upstream) => upstream switch
    {
        "v0.3" => LegacyKeys,
        Test4 => Test4Keys,
        Test5 => Test5Keys,
        "v0.4-alpha" => AlphaKeys(),
        "v0.5-alpha" or "v0.5.1-alpha" => Alpha5Keys(),
        _ => Test5Keys,
    };

    // ---------------------------------------------------------------- JSON 取值

    private static bool TryInt(JsonNode? node, out int value)
    {
        value = 0;
        if (Bf1AiData.TryNumber(node, out var d) && d == Math.Floor(d) && d >= int.MinValue && d <= int.MaxValue)
        {
            value = (int)d;
            return true;
        }
        return false;
    }

    private static bool TryDouble(JsonNode? node, out double value) => Bf1AiData.TryNumber(node, out value);

    private static bool? TryBool(JsonNode? node) => Bf1AiData.Bool(node);

    private static bool ValuesEqual(JsonNode? a, JsonNode? b)
    {
        if (a is null || b is null) return a is null && b is null;
        if (a is JsonValue av && av.GetValueKind() is JsonValueKind.True or JsonValueKind.False)
        {
            return TryBool(b) == TryBool(a);
        }
        if (a is JsonValue av2 && av2.GetValueKind() == JsonValueKind.Number)
        {
            return TryDouble(b, out var bd) && TryDouble(a, out var ad) && Math.Abs(ad - bd) < 1e-9;
        }
        return string.Equals(Bf1AiData.Text(a), Bf1AiData.Text(b), StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- mod_config 解析

    private static JsonObject EmptyMod() => (JsonObject)EmptyModTemplate.DeepClone();

    private static bool? TokenBool(string value)
    {
        return value.Trim().ToLowerInvariant() switch
        {
            "1" or "true" or "on" or "yes" => true,
            "0" or "false" or "off" or "no" => false,
            _ => null,
        };
    }

    /// <summary>解析 config.txt 里的 [Match]/[Bots]/[Player]/[Network]/[OfflineAI]（v0.8.1 parse_mod_config）。</summary>
    public static JsonObject ParseModConfig(string text, List<string>? notes = null)
    {
        var config = EmptyMod();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in Bf1AiIni.Parse(text, GameKeys))
        {
            if (!entry.Assign) continue;
            var key = entry.Key;
            var value = Bf1AiIni.Unquote(entry.Value);
            if (!seen.Add(entry.Section + "|" + key)) continue;

            if (entry.Section == "match" && key == "mode" && ModePattern.IsMatch(value))
            {
                config["match_mode"] = value;
            }
            else if (entry.Section == "bots" && key == "count" && CountPattern.IsMatch(value))
            {
                var number = int.Parse(value, CultureInfo.InvariantCulture);
                if (number <= 255) config["bots"] = number;
            }
            else if (entry.Section == "bots" && SwitchLookup.TryGetValue(key, out var canonical))
            {
                SetSwitch(config, canonical, TokenBool(value));
            }
            else if (ExtraLookup.TryGetValue(key, out var name))
            {
                var spec = (Bf1AiData.Schema["mod_config"] as JsonObject)?[name] as JsonObject;
                if (spec is null) continue;
                var type = Bf1AiData.Text(spec["type"]) ?? "";
                if (type == "bool")
                {
                    config[name] = TokenBool(value) is { } b ? JsonValue.Create(b) : null;
                }
                else if (type is "weapon_ids" or "gadget_ids")
                {
                    var limit = type == "weapon_ids" ? 256 : 64;
                    var parsed = ParseIdList(value, limit, out var why);
                    if (parsed is null)
                    {
                        notes?.Add($"[{name}] {why}，已忽略该键。");
                    }
                    else
                    {
                        config[name] = parsed;
                    }
                }
                else if (type == "enum")
                {
                    var lowered = value.ToLowerInvariant();
                    string? choice = null;
                    if (spec["choices"] is JsonArray choices)
                    {
                        foreach (var item in choices)
                        {
                            if (string.Equals(Bf1AiData.Text(item)?.ToLowerInvariant(), lowered, StringComparison.Ordinal))
                            {
                                choice = Bf1AiData.Text(item);
                                break;
                            }
                        }
                    }
                    if (choice is null) notes?.Add($"[OfflineAI] {name} 的值“{value}”不在允许选项内，已忽略。");
                    else config[name] = choice;
                }
                else
                {
                    // int / float
                    if (!FloatPattern.IsMatch(value))
                    {
                        notes?.Add($"[OfflineAI] {name} 的数值“{value}”无法解析，已忽略。");
                        continue;
                    }
                    if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
                    {
                        notes?.Add($"[OfflineAI] {name} 的数值“{value}”无法解析，已忽略。");
                        continue;
                    }
                    var min = Bf1AiData.TryNumber(spec["min"], out var mn) ? mn : double.NegativeInfinity;
                    var max = Bf1AiData.TryNumber(spec["max"], out var mx) ? mx : double.PositiveInfinity;
                    if (number < min || number > max)
                    {
                        notes?.Add($"[OfflineAI] {name} 的值 {value} 超出允许范围，已忽略。");
                        continue;
                    }
                    if (type == "int")
                    {
                        if (number != Math.Floor(number))
                        {
                            notes?.Add($"[OfflineAI] {name} 需要整数，已忽略。");
                            continue;
                        }
                        config[name] = (int)number;
                    }
                    else
                    {
                        config[name] = number;
                    }
                }
            }
        }
        return config;
    }

    private static void SetSwitch(JsonObject config, string canonical, bool? value)
    {
        if (config["bots_switches"] is JsonObject switches)
        {
            switches[canonical] = value is null ? null : JsonValue.Create(value.Value);
        }
    }

    private static string? ParseIdList(string value, int limit, out string why)
    {
        why = "";
        if (value == "")
        {
            return "";
        }
        var ids = value.Split(',').Select(part => part.Trim(' ', '\t')).ToList();
        if (ids.Count < 1 || ids.Count > limit || ids.Any(id => !IdPattern.IsMatch(id)))
        {
            why = $"须填写 1–{limit} 个英文逗号分隔的资源标识（每项限 63 个字母/数字/连字符/下划线）";
            return null;
        }
        return string.Join(",", ids.Distinct(StringComparer.Ordinal));
    }

    // ---------------------------------------------------------------- operations / map list

    public static JsonObject DefaultOperations()
    {
        var ops = new JsonObject();
        if (Bf1AiData.Schema["operations"] is JsonObject specs)
        {
            foreach (var (key, spec) in specs)
            {
                ops[key] = (spec as JsonObject)?["default"]?.DeepClone() ?? JsonValue.Create(-1);
            }
        }
        return ops;
    }

    /// <summary>解析 [Operations] 票数覆盖（v0.8.1 parse_operations）。</summary>
    public static JsonObject ParseOperations(string text)
    {
        var values = DefaultOperations();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var specs = Bf1AiData.Schema["operations"] as JsonObject ?? new JsonObject();
        foreach (var entry in Bf1AiIni.Parse(text, GameKeys))
        {
            if (!entry.Assign || entry.Section != OperationsSection) continue;
            if (!OperationLookup.TryGetValue(entry.Key, out var canonical) || !seen.Add(canonical)) continue;
            var value = Bf1AiIni.Unquote(entry.Value).Trim();
            if (!IntegerPattern.IsMatch(value) || value.Length > 9) continue;
            if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)) continue;
            var spec = specs[canonical] as JsonObject;
            var min = Bf1AiData.TryNumber(spec?["min"], out var mn) ? (int)mn : 0;
            var max = Bf1AiData.TryNumber(spec?["max"], out var mx) ? (int)mx : 65535;
            var stock = Bf1AiData.TryNumber(spec?["stock"], out var st) ? (int)st : -1;
            if (number == stock || (number >= min && number <= max))
            {
                values[canonical] = number;
            }
        }
        return values;
    }

    /// <summary>写入 [Operations]（v0.8.1 update_operations；resetExisting 与 keys 语义保持一致）。</summary>
    public static string UpdateOperations(string text, JsonObject operations, bool resetExisting = true,
        IReadOnlyCollection<string>? keys = null)
    {
        var specs = Bf1AiData.Schema["operations"] as JsonObject ?? new JsonObject();
        var existing = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in Bf1AiIni.Parse(text, GameKeys))
        {
            if (entry.Assign && entry.Section == OperationsSection) existing.Add(entry.Key);
        }
        var current = ParseOperations(text);
        var assigns = new List<Bf1AiIniAssign>();
        foreach (var (key, value) in operations)
        {
            if (keys is not null && !keys.Contains(key)) continue;
            if (!TryInt(value, out var wanted)) continue;
            if ((TryInt(current[key], out var cur) ? cur : -1) == wanted) continue;
            var spec = specs[key] as JsonObject;
            var isDefault = Bf1AiData.TryNumber(spec?["default"], out var dflt) && (int)dflt == wanted;
            if (isDefault && !(resetExisting && existing.Contains(key.ToLowerInvariant()))) continue;
            assigns.Add(new Bf1AiIniAssign(key, wanted.ToString(CultureInfo.InvariantCulture)));
        }
        return Bf1AiIni.UpdateSection(text, OperationsSection, assigns, OperationsHeader, GameKeys);
    }

    public static string? ParseMapListMode(string text)
    {
        foreach (var line in Bf1AiIni.SplitLinesKeepEnds(text))
        {
            var body = line.TrimEnd('\r', '\n');
            var stripped = body.Trim();
            if (stripped.Length == 0 || stripped.StartsWith('#') || stripped.StartsWith(';') || stripped.StartsWith("//"))
            {
                continue;
            }
            var match = MapLinePattern.Match(body);
            if (match.Success)
            {
                return match.Groups["mode"].Value;
            }
        }
        return null;
    }

    /// <summary>改写 MapList.txt 每一条地图轮换的模式字段（保留关卡名与次数）。</summary>
    public static string UpdateMapList(string text, string? mode)
    {
        if (string.IsNullOrEmpty(mode)) return text;
        var lines = Bf1AiIni.SplitLinesKeepEnds(text);
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var body = line.TrimEnd('\r', '\n');
            var stripped = body.Trim();
            if (stripped.Length == 0 || stripped.StartsWith('#') || stripped.StartsWith(';') || stripped.StartsWith("//"))
            {
                continue;
            }
            var match = MapLinePattern.Match(body);
            if (!match.Success) continue;
            var group = match.Groups["mode"];
            lines[i] = line[..group.Index] + mode + line[(group.Index + group.Length)..];
        }
        return string.Concat(lines);
    }

    // ---------------------------------------------------------------- mod_config 写回

    /// <summary>写入 config.txt 的 [Match]/[Bots]/[Player]/[Network]/[OfflineAI]（v0.8.1 update_mod_config）。</summary>
    public static string UpdateModConfig(string text, JsonObject modConfig, string upstream = Test5)
    {
        var mod = modConfig;
        var current = ParseModConfig(text);
        var allowed = AllowedFor(upstream);

        var matchMode = Bf1AiData.Text(mod["match_mode"]);
        if (!string.IsNullOrEmpty(matchMode) && !ValuesEqual(mod["match_mode"], current["match_mode"]))
        {
            text = Bf1AiIni.UpdateSection(text, "match", [new Bf1AiIniAssign("Mode", matchMode)], "Match", GameKeys);
        }

        var bots = new List<Bf1AiIniAssign>();
        var allowedBots = allowed.TryGetValue("bots", out var bset) ? bset : [];
        if (TryInt(mod["bots"], out var count) && !ValuesEqual(mod["bots"], current["bots"]))
        {
            bots.Add(new Bf1AiIniAssign("Count", count.ToString(CultureInfo.InvariantCulture)));
        }
        if (mod["bots_switches"] is JsonObject switches)
        {
            foreach (var (name, value) in switches)
            {
                var wanted = TryBool(value);
                if (wanted is null) continue;
                if (!allowedBots.Contains(name.ToLowerInvariant())) continue;
                var cur = (current["bots_switches"] as JsonObject)?[name];
                if (TryBool(cur) == wanted) continue;
                bots.Add(new Bf1AiIniAssign(name, wanted.Value ? "1" : "0"));
            }
        }
        foreach (var key in new[] { "Squad", "AimErrorPercent", "MaxVehicleCrewPerTeam" })
        {
            if (!allowedBots.Contains(key.ToLowerInvariant())) continue;
            if (!TryInt(mod[key], out var number)) continue;
            if (ValuesEqual(mod[key], current[key])) continue;
            bots.Add(new Bf1AiIniAssign(key, number.ToString(CultureInfo.InvariantCulture)));
        }
        text = Bf1AiIni.UpdateSection(text, "bots", bots, null, GameKeys);

        foreach (var (section, key) in new[] { ("Player", "UnlockAll"), ("Network", "Enable60Hz"), ("Match", "UseDedicatedServer") })
        {
            if (!allowed.TryGetValue(section.ToLowerInvariant(), out var set) || !set.Contains(key.ToLowerInvariant())) continue;
            var wanted = TryBool(mod[key]);
            if (wanted is null) continue;
            if (TryBool(current[key]) == wanted) continue;
            text = Bf1AiIni.UpdateSection(text, section.ToLowerInvariant(),
                [new Bf1AiIniAssign(key, wanted.Value ? "1" : "0")], section, GameKeys);
        }

        if (allowed.TryGetValue("offlineai", out _))
        {
            // 合并现有配置后四个兵种权重不能全部为 0（与上游一致的拦截）。
            var anyWeightSet = ClassWeights.Any(k => mod[k] is not null);
            var allZero = ClassWeights.All(k => (mod[k] is not null ? TryInt(mod[k], out var v) ? v : 0
                : TryInt(current[k], out var c) ? c : 0) == 0);
            if (anyWeightSet && allZero)
            {
                throw new Bf1AiConfigException("合并现有配置后，四个兵种的权重不能全部为 0。");
            }
            var changes = new List<Bf1AiIniAssign>();
            foreach (var name in OfflineFieldNames)
            {
                var value = mod[name];
                if (value is null) continue;
                if (ValuesEqual(value, current[name])) continue;
                changes.Add(new Bf1AiIniAssign(name, Bf1AiSchema.FormatIniValue(value)));
            }
            text = Bf1AiIni.UpdateSection(text, "offlineai", changes, "OfflineAI", GameKeys);
        }
        return text;
    }

    /// <summary>一次写入 [Bots] 开关、[OfflineAI] 与 [Operations]（v0.8.1 update_game_config）。</summary>
    public static string UpdateGameConfig(string text, JsonObject config, string upstream = Test5)
    {
        var mod = config["mod_config"] as JsonObject ?? new JsonObject();
        var operations = config["operations"] as JsonObject ?? new JsonObject();
        var updated = UpdateModConfig(text, mod, upstream);
        IReadOnlyCollection<string>? keys = NativeVersions.Contains(upstream)
            ? operations.Select(pair => pair.Key).ToArray()
            : null;
        return UpdateOperations(updated, operations, resetExisting: true, keys);
    }

    /// <summary>剔除 v0.5 已不认识的 [OfflineAI] 键（v0.8.1 _alpha5_text）。</summary>
    public static string StripAlpha5Obsolete(string text)
    {
        var lines = Bf1AiIni.SplitLinesKeepEnds(text);
        var result = new List<string>(lines.Count);
        var section = "";
        foreach (var line in lines)
        {
            var body = line.TrimEnd('\r', '\n');
            var header = Regex.Match(body, @"^\s*\[([^\]]+)\]");
            if (header.Success)
            {
                section = header.Groups[1].Value.Trim().ToLowerInvariant();
                result.Add(line);
                continue;
            }
            if (section == "offlineai")
            {
                var eq = body.IndexOf('=');
                if (eq > 0)
                {
                    var key = body[..eq].Trim();
                    if (Bf1AiData.Alpha5Conflicts.Contains(key))
                    {
                        continue;
                    }
                }
            }
            result.Add(line);
        }
        return string.Concat(result);
    }

    // ---------------------------------------------------------------- 人机呼号名单（bf1bot_names.txt）

    /// <summary>
    /// 规范化人机呼号（v0.8.1 normalize_names）：去掉首尾空格/制表符/回车，跳过空行，
    /// 不区分大小写去重，拒绝控制字符与超过 23 个 UTF-8 字节的名字，去重后最多 255 个。
    /// </summary>
    public static bool TryNormalizeNames(string? text, out List<string> names, out string error,
        int maxCount = 255, bool truncate = false)
    {
        names = new List<string>();
        error = "";
        if (string.IsNullOrEmpty(text)) return true;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var name = lines[i].Trim(' ', '\t', '\r');
            if (name.Length == 0) continue;
            if (HasNonPrintable(name) || Encoding.UTF8.GetByteCount(name) > 23)
            {
                error = $"第 {i + 1} 行名字含控制字符或超过 23 个 UTF-8 字节。";
                return false;
            }
            if (seen.Add(name)) names.Add(name);
        }
        if (names.Count > maxCount)
        {
            if (truncate)
            {
                names = names.Take(maxCount).ToList();
                return true;
            }
            error = $"去重后最多保留 {maxCount} 个人机名字。";
            return false;
        }
        return true;
    }

    private static bool HasNonPrintable(string text)
    {
        foreach (var c in text)
        {
            if (char.IsControl(c) || char.IsSurrogate(c)) return true;
            var category = char.GetUnicodeCategory(c);
            if (category is System.Globalization.UnicodeCategory.OtherNotAssigned
                or System.Globalization.UnicodeCategory.Format
                or System.Globalization.UnicodeCategory.LineSeparator
                or System.Globalization.UnicodeCategory.ParagraphSeparator) return true;
            if (category == System.Globalization.UnicodeCategory.SpaceSeparator && c != ' ') return true;
        }
        return false;
    }

    // ---------------------------------------------------------------- 文本文件编码

    /// <summary>按 BOM 识别 UTF-16 LE/BE、UTF-8（含或不含 BOM）；无法无损往返时 RoundTrips = false。</summary>
    public static Bf1AiTextDocument Decode(byte[]? data)
    {
        if (data is null || data.Length == 0)
        {
            return new Bf1AiTextDocument { Text = "", Exists = data is not null, Preamble = [], RoundTrips = true };
        }
        if (data.Length >= 2 && data[0] == 0xFF && data[1] == 0xFE)
        {
            return DecodeWide(data, preambleLength: 2, bigEndian: false, exists: true);
        }
        if (data.Length >= 2 && data[0] == 0xFE && data[1] == 0xFF)
        {
            return DecodeWide(data, preambleLength: 2, bigEndian: true, exists: true);
        }
        var preamble = data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF ? 3 : 0;
        var bytes = data.AsSpan(preamble).ToArray();
        try
        {
            var strict = new UTF8Encoding(false, true);
            var text = strict.GetString(bytes);
            return new Bf1AiTextDocument
            {
                Text = text,
                Preamble = data[..preamble],
                Wide = false,
                RoundTrips = true,
                Exists = true,
            };
        }
        catch (DecoderFallbackException)
        {
            var text = new UTF8Encoding(false, false).GetString(bytes);
            return new Bf1AiTextDocument
            {
                Text = text,
                Preamble = data[..preamble],
                Wide = false,
                RoundTrips = false,
                Exists = true,
            };
        }
    }

    private static Bf1AiTextDocument DecodeWide(byte[] data, int preambleLength, bool bigEndian, bool exists)
    {
        var bytes = data.AsSpan(preambleLength).ToArray();
        var encoding = new UnicodeEncoding(bigEndian, false, true);
        try
        {
            var text = encoding.GetString(bytes);
            return new Bf1AiTextDocument
            {
                Text = text,
                Preamble = data[..preambleLength],
                Wide = true,
                BigEndian = bigEndian,
                RoundTrips = true,
                Exists = exists,
            };
        }
        catch (DecoderFallbackException)
        {
            var text = new UnicodeEncoding(bigEndian, false, false).GetString(bytes);
            return new Bf1AiTextDocument
            {
                Text = text,
                Preamble = data[..preambleLength],
                Wide = true,
                BigEndian = bigEndian,
                RoundTrips = false,
                Exists = exists,
            };
        }
    }

    public static byte[] Encode(string text, Bf1AiTextDocument document)
    {
        var body = document.Wide
            ? (document.BigEndian ? Encoding.BigEndianUnicode : Encoding.Unicode).GetBytes(text)
            : new UTF8Encoding(false).GetBytes(text);
        var preamble = document.Wide || document.Preamble.Length == 0 ? document.Preamble : [0xEF, 0xBB, 0xBF];
        if (preamble.Length == 0)
        {
            return body;
        }
        var result = new byte[preamble.Length + body.Length];
        preamble.CopyTo(result, 0);
        body.CopyTo(result, preamble.Length);
        return result;
    }
}
