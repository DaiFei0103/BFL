using System.Globalization;
using System.Text.Json.Nodes;

namespace BFL.Services.Bf1Ai;

/// <summary>
/// 从 v0.8.1 导出的 schema 动态生成「原生 Alpha 单人」可编辑字段分组。
/// 只覆盖真正写进 BF1BOT_Alpha_Solo\config.txt 的内容：
/// mod_config（[Match] / [Bots] / [Player] / [Network] / [OfflineAI]）、operations（[Operations]）、map_list（MapList.txt）。
/// </summary>
public static class Bf1AiSchema
{
    private sealed record GroupDef(string Key, string Title, string Intro, string[] Keys);

    private static readonly GroupDef[] NativeGroups =
    [
        new("basic", "对局基础",
            "写入 BF1BOT_Alpha_Solo\\config.txt 的基础项；留空（不修改）时保留文件里的现有值。",
            ["mod_config.bots", "mod_config.match_mode", "mod_config.Squad", "mod_config.AimErrorPercent",
             "mod_config.MaxVehicleCrewPerTeam", "mod_config.UnlockAll", "mod_config.Enable60Hz",
             "mod_config.UseDedicatedServer", "map_list.mode"]),
        new("switches", "人机行为开关（[Bots]）",
            "",
            Switches()),
        new("elite", "精英兵与禁用名单（OfflineAI）",
            "精英兵名额、冷却与禁用武器/道具名单。",
            ["mod_config.ElitePlayers", "mod_config.EliteBots", "mod_config.ElitePerTeam",
             "mod_config.EliteCooldown", "mod_config.EliteMask", "mod_config.banned_weapons",
             "mod_config.banned_gadgets"]),
        new("class", "兵种与武器规则（OfflineAI）",
            "人机兵种权重、阵营武器池与装备偏好。",
            ["mod_config.class_weight_assault", "mod_config.class_weight_medic",
             "mod_config.class_weight_support", "mod_config.class_weight_scout",
             "mod_config.faction_weapons", "mod_config.team1_faction",
             "mod_config.prefer_antitank_gadgets", "mod_config.prefer_smoke_grenade",
             "mod_config.prefer_ammo_crate"]),
        new("damage", "伤害倍率（OfflineAI）",
            "玩家与人机的伤害倍率（百分比）。",
            ["mod_config.soldier_damage_percent", "mod_config.player_damage_dealt_percent",
             "mod_config.player_damage_taken_percent", "mod_config.ai_damage_percent"]),
        new("combat", "战斗判定（OfflineAI）",
            "",
            ["mod_config.AimErrorBoost", "mod_config.shotgun_reaction_ms", "mod_config.smoke_sight"]),
        new("cavalry", "骑兵交战（OfflineAI）",
            "骑兵吸引步兵、压枪与跟枪延迟。",
            ["mod_config.CavalryFocusLimit", "mod_config.HorseAimPercent", "mod_config.CavalryLagMs"]),
        new("crew", "驾驶与席位（OfflineAI）",
            "换座驾驶延迟、让座优先级、空驾驶位接管与固定设施让位（随机人机呼号改由「人机呼号」名单卡片管理）。",
            ["mod_config.DriverDelay", "mod_config.TeamPriority", "mod_config.SeatPriority",
             "mod_config.GlobalDriver", "mod_config.FixedYield"]),
        new("perf", "性能与线程（OfflineAI）",
            "模拟核、引擎线程数、CPU 软优选、计时精度与节能节流。",
            ["mod_config.SimulationCores", "mod_config.EngineProcessors", "mod_config.PreferFastCores",
             "mod_config.high_precision_timer", "mod_config.boost_priority",
             "mod_config.disable_power_throttling"]),
        new("respawn", "重生时间（OfflineAI）",
            "",
            ["mod_config.RespawnEnabled", "mod_config.RespawnSeconds", "mod_config.bot_extra_seconds",
             "mod_config.vehicle_spawn_grace_ms"]),
        new("vehicle_ground", "载具分配比例 · 地面载具与战马",
            "原版人机的常规部署选择该载具的比例（百分比）。",
            ["mod_config.heavy_tank", "mod_config.landship", "mod_config.light_tank",
             "mod_config.assault_tank", "mod_config.artillery_truck", "mod_config.assault_truck",
             "mod_config.armored_car", "mod_config.motorcycle", "mod_config.ground_transport",
             "mod_config.horse"]),
        new("vehicle_air", "载具分配比例 · 飞机与飞艇",
            "原版人机的常规部署选择该载具的比例（百分比）。",
            ["mod_config.fighter", "mod_config.attack_plane", "mod_config.bomber",
             "mod_config.heavy_bomber", "mod_config.coastal_airship"]),
        new("vehicle_sea", "载具分配比例 · 舰艇与战争巨兽",
            "原版人机的常规部署选择该载具的比例（百分比）。",
            ["mod_config.torpedo_boat", "mod_config.landing_craft", "mod_config.destroyer",
             "mod_config.behemoth"]),
        new("vehicle_fixed", "载具分配比例 · 固定武器",
            "原版人机的常规部署选择该固定武器的比例（百分比）。",
            ["mod_config.stationary_mg", "mod_config.stationary_aa", "mod_config.stationary_gun"]),
        new("observe", "诊断与记录（OfflineAI）",
            "仅用于排查问题：记录人机移动与受击统计。",
            ["mod_config.SampleMovement", "mod_config.observe_combat"]),
        new("operations", "行动模式兵力",
            "",
            ["operations.InitialTickets", "operations.Battalion2Tickets", "operations.Battalion3Tickets",
             "operations.Battalion4Tickets", "operations.SectorMinimumTickets", "operations.RetreatKillTickets"]),
    ];

    private static string[] Switches() =>
        Bf1AiData.SwitchLabels.Keys.Select(name => "sw:" + name).ToArray();

    public static List<Bf1AiGroup> BuildNativeGroups()
    {
        var mc = Bf1AiData.Schema["mod_config"] as JsonObject ?? new JsonObject();
        var switches = mc["bots_switches"] as JsonObject ?? new JsonObject();
        var ops = Bf1AiData.Schema["operations"] as JsonObject ?? new JsonObject();
        var mapSpec = (Bf1AiData.Schema["map_list"] as JsonObject)?["mode"] as JsonObject;

        var groups = new List<Bf1AiGroup>();
        foreach (var def in NativeGroups)
        {
            var group = new Bf1AiGroup { Key = def.Key, Title = def.Title, Intro = def.Intro };
            foreach (var rawKey in def.Keys)
            {
                var spec = BuildSpec(rawKey, mc, switches, ops, mapSpec);
                if (spec is not null)
                {
                    group.Fields.Add(spec);
                }
            }
            if (group.Fields.Count > 0)
            {
                groups.Add(group);
            }
        }
        return groups;
    }

    private static Bf1AiFieldSpec? BuildSpec(string rawKey, JsonObject mc, JsonObject switches, JsonObject ops, JsonObject? mapSpec)
    {
        if (rawKey.StartsWith("sw:", StringComparison.Ordinal))
        {
            var name = rawKey[3..];
            var spec = switches[name] as JsonObject;
            if (spec is null) return null;
            var label = Bf1AiData.SwitchLabels.TryGetValue(name, out var zh) ? zh : name;
            return new Bf1AiFieldSpec
            {
                Path = "mod_config.bots_switches." + name,
                Key = name,
                Label = label,
                Help = Describe(spec, name),
                Kind = "bool",
                Nullable = true,
                DefaultValue = spec["default"]?.DeepClone(),
                InitialValue = spec["initial"]?.DeepClone(),
            };
        }

        if (rawKey.StartsWith("operations.", StringComparison.Ordinal))
        {
            var name = rawKey["operations.".Length..];
            var spec = ops[name] as JsonObject;
            if (spec is null) return null;
            return new Bf1AiFieldSpec
            {
                Path = rawKey,
                Key = name,
                Label = Bf1AiData.Label(name),
                Help = Describe(spec, name),
                Kind = "int",
                Nullable = false,
                DefaultValue = spec["default"]?.DeepClone(),
                InitialValue = spec["default"]?.DeepClone(),
                Min = Number(spec["min"]),
                Max = Number(spec["max"]),
                Hint = "默认 -1（原版）",
            };
        }

        if (rawKey == "map_list.mode")
        {
            if (mapSpec is null) return null;
            return new Bf1AiFieldSpec
            {
                Path = "map_list.mode",
                Key = "mode",
                Label = Bf1AiData.Label("map_list.mode"),
                Help = Describe(mapSpec, "map_list.mode"),
                Kind = "enum",
                Nullable = true,
                DefaultValue = null,
                Choices = new JsonArray(Bf1AiData.GameModes.Select(m => (JsonNode?)JsonValue.Create(m)).ToArray()),
                Hint = "不修改则不改动 MapList.txt",
            };
        }

        if (rawKey.StartsWith("mod_config.", StringComparison.Ordinal))
        {
            var name = rawKey["mod_config.".Length..];
            var spec = mc[name] as JsonObject;
            if (spec is null) return null;
            var type = Bf1AiData.Text(spec["type"]) ?? "bool";
            var kind = type switch
            {
                "bool" => "bool",
                "int" => "int",
                "float" => "float",
                "enum" => "enum",
                "weapon_ids" or "gadget_ids" => "ids",
                "string" => "enum",
                _ => "bool",
            };
            var nullable = IsNullDefault(spec);
            var choices = spec["choices"] as JsonArray;
            // RespawnSeconds=0 换算出的 SoldierRespawnTimeScale=0 会被引擎忽略，最低按 1 秒填写。
            var min = name == "RespawnSeconds" ? 1.0 : Number(spec["min"]);
            var hint = kind == "ids" ? "英文逗号分隔，例如 RemingtonM10, ColtM1911"
                : name == "RespawnSeconds" ? "15 为原版基准；开启「自定义全员重生」后，从 BFL 任意入口启动都会自动带上" : null;
            return new Bf1AiFieldSpec
            {
                Path = rawKey,
                Key = name,
                Label = Bf1AiData.Label(name),
                Help = Describe(spec, name),
                Kind = kind,
                Nullable = nullable,
                DefaultValue = spec["default"]?.DeepClone(),
                InitialValue = spec["initial"]?.DeepClone(),
                Min = min,
                Max = Number(spec["max"]),
                Step = Number(spec["step"]),
                Choices = choices?.DeepClone() as JsonArray,
                Hint = hint,
            };
        }

        return null;
    }

    private static bool IsNullDefault(JsonObject spec) =>
        spec.TryGetPropertyValue("default", out var d) && d is null;

    private static string Describe(JsonObject spec, string fallback)
    {
        var description = Bf1AiData.Text(spec["description"]);
        return string.IsNullOrWhiteSpace(description) ? Bf1AiData.Label(fallback) : description!;
    }

    private static double? Number(JsonNode? node) => Bf1AiData.TryNumber(node, out var value) ? value : null;

    // ---- 可用性判定（对应 v0.8.1 capabilities；仅覆盖 Alpha 原生单人场景） ----

    /// <summary>字段在给定上游版本的原生单人中是否可用；不可用时给出原因文案。</summary>
    public static bool IsAvailable(string path, string? upstream, out string reason)
    {
        reason = "";
        var alpha = Bf1AiData.IsAlphaVersion(upstream);
        var alpha5 = Bf1AiData.IsAlpha5Series(upstream);
        if (!alpha)
        {
            return true;
        }
        if (path.StartsWith("mod_config.", StringComparison.Ordinal))
        {
            var key = path["mod_config.".Length..];
            if (alpha5)
            {
                if (Bf1AiData.Alpha5Conflicts.Contains(key))
                {
                    reason = "此项只适用于旧版 MSK（v0.5.x Alpha 已移除）。";
                    return false;
                }
                if (key == "ElitePlayers")
                {
                    return true;
                }
            }
            else
            {
                if (key == "ElitePlayers")
                {
                    reason = "部署界面直接选精英兵需要 MSK v0.5 及配套优化。";
                    return false;
                }
                if (key == "UseDedicatedServer")
                {
                    reason = "独立服务器模式仅支持 MSK v0.5 / v0.5.1。";
                    return false;
                }
            }
        }
        return true;
    }

    /// <summary>把配置值格式化成 INI 文本（bool → 1/0，整数不带小数点，浮点最短往返）。</summary>
    public static string FormatIniValue(JsonNode? value)
    {
        if (value is null) return "";
        if (value is JsonValue jv)
        {
            var kind = jv.GetValueKind();
            if (kind == System.Text.Json.JsonValueKind.True) return "1";
            if (kind == System.Text.Json.JsonValueKind.False) return "0";
            if (kind == System.Text.Json.JsonValueKind.Number)
            {
                var text = jv.ToJsonString();
                if (!text.Contains('.') && !text.Contains('e') && !text.Contains('E'))
                {
                    return text;
                }
                if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
                {
                    if (d == Math.Floor(d) && Math.Abs(d) < 1e15)
                    {
                        return ((long)d).ToString(CultureInfo.InvariantCulture);
                    }
                    return d.ToString("G", CultureInfo.InvariantCulture);
                }
                return text;
            }
        }
        return Bf1AiData.Text(value) ?? value.ToJsonString();
    }
}
