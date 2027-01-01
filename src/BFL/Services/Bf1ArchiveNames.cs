namespace BFL.Services;

/// <summary>转译结果：Name 为中文显示名，Kind 为中文类别，Specific 表示是否定位到具体型号。</summary>
public sealed record Bf1Term(string Name, string Kind, bool Specific);

/// <summary>
/// BF1 档案显示层的中文转译表（只影响 BFL 界面显示，不写任何游戏或存档文件）。
/// 数据来源：
/// 1) 地图 / 模式：与游戏内官方中文名一致（社区 BF1ClientAPI 的 MapDB / ModeDB 对照表）；
/// 2) 武器 / 载具 / 嘉奖：按存档代码语素（如 wSMGBerg→MP 18、wSPMaxim→哨兵 MG 08/15、taLaMark→Mark V）
///    对照 BF1 官方中文译名整理，仅作展示参考；未收录的代码回退为「中文类别」，原码始终保留在提示里以便溯源。
/// </summary>
public static class Bf1ArchiveNames
{
    public const string TranslateTip = "中文名按存档代码语素对照 BF1 官方中文译名整理，仅供展示参考；原码见下以便溯源。";

    // ── 地图（32 张，键 = 关卡名去掉 MP_ 后的大写字母数字） ──────────────────────────

    private static readonly Dictionary<string, string> Maps = new(StringComparer.OrdinalIgnoreCase)
    {
        ["MOUNTAINFORT"] = "格拉巴山",
        ["FOREST"] = "阿尔贡森林",
        ["ITALIANCOAST"] = "帝国边境",
        ["CHATEAU"] = "流血宴厅",
        ["SCAR"] = "圣康坦的伤痕",
        ["DESERT"] = "西奈沙漠",
        ["AMIENS"] = "亚眠",
        ["SUEZ"] = "苏伊士",
        ["FAOFORTRESS"] = "法欧堡",
        ["GIANT"] = "庞然暗影",
        ["FIELDS"] = "苏瓦松",
        ["GRAVEYARD"] = "决裂",
        ["UNDERWORLD"] = "法乌克斯要塞",
        ["VERDUN"] = "凡尔登高地",
        ["TRENCH"] = "尼维尔之夜",
        ["SHOVELTOWN"] = "攻占托尔",
        ["BRIDGE"] = "勃鲁希洛夫关口",
        ["ISLANDS"] = "阿尔比恩",
        ["RAVINES"] = "武普库夫山口",
        ["VALLEY"] = "加利西亚",
        ["TSARITSYN"] = "察里津",
        ["VOLGA"] = "窝瓦河",
        ["BEACHHEAD"] = "海丽丝岬",
        ["HARBOR"] = "泽布吕赫",
        ["NAVAL"] = "黑尔戈兰湾",
        ["RIDGE"] = "阿奇巴巴",
        ["OFFENSIVE"] = "索姆河",
        ["HELL"] = "帕斯尚尔",
        ["RIVER"] = "卡波雷托",
        ["ALPS"] = "剃刀边缘",
        ["BLITZ"] = "伦敦的呼唤：夜袭",
        ["LONDON"] = "伦敦的呼唤：灾祸",
    };

    // ── 模式（键 = ModeDB 的 Mark） ────────────────────────────────────────────

    private static readonly Dictionary<string, string> Modes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Conquest0"] = "征服",
        ["Breakthrough0"] = "闪击行动",
        ["BreakthroughLarge0"] = "行动模式",
        ["Domination0"] = "抢攻",
        ["Possession0"] = "战争信鸽",
        ["Rush0"] = "突袭",
        ["TeamDeathMatch0"] = "团队死斗",
        ["TugOfWar0"] = "前线",
        ["ZoneControl0"] = "空降补给",
        ["AirAssault0"] = "空中突袭",
    };

    // ── 武器 / 配备（前缀匹配，长前缀优先） ──────────────────────────────────────

    private static readonly (string Prefix, string Name, string Kind)[] WeaponRules =
    {
        // 冲锋枪（突击兵）
        ("wSMGBerg", "MP 18", "冲锋枪"),
        ("wSMGB", "M1918 自动冲锋枪", "冲锋枪"),
        ("wSMGHell", "Hellriegel 1915", "冲锋枪"),
        ("wSMGMax", "SMG 08/18", "冲锋枪"),
        ("wSMGRib", "利贝罗勒 1918", "冲锋枪"),
        ("wSMGThom", "Annihilator 冲锋枪", "冲锋枪"),
        ("wSMGSte", "M1912/P.16 冲锋枪", "冲锋枪"),
        ("wSMGStX", "M1912/P.16 冲锋枪", "冲锋枪"),
        ("wSMGCSR", "RSC 冲锋枪", "冲锋枪"),
        ("wSMGMau", "M1917 战壕卡宾枪", "冲锋枪"),
        ("wSMG", "冲锋枪", "冲锋枪"),
        ("wSIR", "冲锋枪", "冲锋枪"),
        ("wMG", "机枪", "机枪"),

        // 轻机枪（支援兵）
        ("wLMG0818", "轻机枪 08/18", "轻机枪"),
        ("wLMGBAR", "M1918 白朗宁自动步枪", "轻机枪"),
        ("wLMGBerg", "MG15 n.A.", "轻机枪"),
        ("wLMGBro", "M1917 机枪", "轻机枪"),
        ("wLMGBurt", "波顿 LMR", "轻机枪"),
        ("wLMGCh", "绍沙轻机枪", "轻机枪"),
        ("wLMGHot", "M1909 贝内特·梅西耶机枪", "轻机枪"),
        ("wLMGHuot", "Huot 自动步枪", "轻机枪"),
        ("wLMGLew", "路易士机枪", "轻机枪"),
        ("wLMGMads", "麦德森机枪", "轻机枪"),
        ("wLMGPara", "Parabellum MG14/17", "轻机枪"),
        ("wLMGPer", "Perino Model 1908", "轻机枪"),
        ("wLMG", "轻机枪", "轻机枪"),

        // 霰弹枪
        ("wShotBA5", "12g 自动霰弹枪", "霰弹枪"),
        ("wShot19", "M97 战壕枪", "霰弹枪"),
        ("wShotRem", "Model 10-A", "霰弹枪"),
        ("wShotSjo", "Sjögren 惯性霰弹枪", "霰弹枪"),
        ("wShotSj", "Sjögren 惯性霰弹枪", "霰弹枪"),
        ("wShotWin", "Model 1900", "霰弹枪"),
        ("wShot", "霰弹枪", "霰弹枪"),

        // 栓动步枪（侦察兵）
        ("wRSinWin", "Russian 1895", "栓动步枪"),
        ("wRSinLeb", "勒贝尔 M1886", "栓动步枪"),
        ("wRSinLee", "SMLE MKIII", "栓动步枪"),
        ("wRSinEnf", "M1917 Enfield", "栓动步枪"),
        ("wRSin1917", "M1917 Enfield", "栓动步枪"),
        ("wRSinMH", "马提尼·亨利步枪", "栓动步枪"),
        ("wRSinMos", "莫辛-纳甘 M91", "栓动步枪"),
        ("wRSinSpr", "M1903", "栓动步枪"),
        ("wRSinSty", "Gewehr M.95", "栓动步枪"),
        ("wRSinTyp", "三八式步枪", "栓动步枪"),
        ("wRSinVet", "Vetterli-Vitali M1870/87", "栓动步枪"),
        ("wRSinRo", "罗斯 MKIII", "栓动步枪"),
        ("wRSinCar", "卡尔卡诺 M91 卡宾枪", "栓动步枪"),
        ("wRSin", "栓动步枪", "栓动步枪"),
        ("wRSing", "栓动步枪", "栓动步枪"),
        ("wRIR03", "M1903", "栓动步枪"),
        ("wRIR95", "Russian 1895", "栓动步枪"),
        ("wRIR98", "Gewehr 98", "栓动步枪"),
        ("wRIRLe", "勒贝尔 M1886", "栓动步枪"),
        ("wRIRLebel", "勒贝尔 M1886", "栓动步枪"),
        ("wRIRMH", "马提尼·亨利步枪", "栓动步枪"),
        ("wRIRMN", "莫辛-纳甘 M91", "栓动步枪"),
        ("wRIRWi", "Russian 1895", "栓动步枪"),
        ("wRIR", "步枪", "栓动步枪"),
        ("wRE", "步枪", "步枪"),
        ("wR", "步枪", "步枪"),

        // 半自动步枪（医疗兵）
        ("wRSemBSA", "Howell 自动步枪", "半自动步枪"),
        ("wRSemCei", "Cei-Rigotti", "半自动步枪"),
        ("wRSemFar", "Farquhar-Hill 步枪", "半自动步枪"),
        ("wRSemFed", "费德洛夫自动步枪", "半自动步枪"),
        ("wRSemLiu", "刘将军步枪", "半自动步枪"),
        ("wRSemLug", "Selbstlader 1906", "半自动步枪"),
        ("wRSemMau", "Selbstlader M1916", "半自动步枪"),
        ("wRSemMon", "蒙德拉贡步枪", "半自动步枪"),
        ("wRSemR8", "自动装填步枪 8.35", "半自动步枪"),
        ("wRSemRSC", "RSC 1917", "半自动步枪"),
        ("wRSemWin", "M1907 半自动步枪", "半自动步枪"),
        ("wRSem", "半自动步枪", "半自动步枪"),
        ("wRSiMa", "半自动步枪", "半自动步枪"),

        // 手枪 / 卡宾手枪
        ("wHBObrez", "Obrez 手枪", "手枪"),
        ("wHSBer", "Modello 1915", "手枪"),
        ("wHSBodeo", "Bodeo 1889", "手枪"),
        ("wHSBull", "斗牛犬左轮手枪", "手枪"),
        ("wHSC93", "C93", "手枪"),
        ("wHSColtA", "M1911A1", "手枪"),
        ("wHSColtH", "地狱战士 M1911", "手枪"),
        ("wHSColt", "M1911", "手枪"),
        ("wHSFN1903", "Mle 1903", "手枪"),
        ("wHSFS", "费罗梅尔停止手枪", "手枪"),
        ("wHSGasser", "加塞 M1870", "手枪"),
        ("wHSKoli", "Kolibri", "手枪"),
        ("wHSLHow", "Howdah 手枪", "手枪"),
        ("wHSLugRB", "红男爵的 P08", "手枪"),
        ("wHSLuger", "P08 手枪", "手枪"),
        ("wHSM14", "Taschenpistole M1914", "手枪"),
        ("wHSM1912", "Repetierpistole M1912", "手枪"),
        ("wHSMars", "Mars 自动手枪", "手枪"),
        ("wHSMauser", "C96", "手枪"),
        ("wHSNag", "纳甘左轮手枪", "手枪"),
        ("wHSSAA", "维和左轮 Peacekeeper", "手枪"),
        ("wHSWMVI", "Mk VI 左轮手枪", "手枪"),
        ("wHSWeb", "自动左轮手枪", "手枪"),
        ("wHS", "手枪", "手枪"),
        ("wH", "手枪", "手枪"),
        ("wPCA1911", "M1911（加长）", "手枪"),
        ("wPCAFrom", "费罗梅尔停止手枪（自动）", "手枪"),
        ("wPCSP08", "P08 Artillerie", "手枪"),
        ("wPCSPiep", "皮珀 M1893", "手枪"),
        ("wPCSC96", "C96（卡宾枪）", "手枪"),
        ("wPCSC93", "C93（卡宾枪）", "手枪"),
        ("wPCSFN", "Mle 1903（加长）", "手枪"),
        ("wPC", "手枪（卡宾型）", "手枪"),
        ("wPri", "主武器", "主武器"),

        // 近战武器
        ("wMTrKnf", "战壕刀", "近战武器"),
        ("wMSho", "工兵铲", "近战武器"),
        ("wMHat", "手斧", "近战武器"),
        ("wMClub", "棍棒", "近战武器"),
        ("wMKukri", "廓尔喀弯刀", "近战武器"),
        ("wMCavS", "骑兵军刀", "近战武器"),
        ("wMCavL", "骑兵长刀", "近战武器"),
        ("wMBolo", "博洛刀", "近战武器"),
        ("wMYata", "亚特坎弯刀", "近战武器"),
        ("mWPry", "撬棍", "近战武器"),
        ("wM", "近战武器", "近战武器"),

        // 手榴弹 / 爆炸物 / 配备
        ("wXGAT", "轻型反坦克手榴弹", "手榴弹"),
        ("wXATG", "反坦克手榴弹", "手榴弹"),
        ("wXATM", "反坦克地雷", "爆炸物"),
        ("wXCBHE", "十字弓发射器（高爆）", "配备"),
        ("wXCB", "十字弓发射器（破片）", "配备"),
        ("wXD", "炸药", "爆炸物"),
        ("wXGF", "破片手榴弹", "手榴弹"),
        ("wXGG", "毒气手榴弹", "手榴弹"),
        ("wXGS", "烟雾手榴弹", "手榴弹"),
        ("wXLM", "磁吸地雷", "爆炸物"),
        ("wXMines", "地雷", "爆炸物"),
        ("wXRGHE", "步枪手榴弹（高爆）", "配备"),
        ("wXRGS", "步枪手榴弹（烟雾）", "配备"),
        ("wXRGF", "步枪手榴弹（破片）", "配备"),
        ("wXRG", "步枪手榴弹", "配备"),
        ("wXG", "手榴弹", "手榴弹"),
        ("wX", "爆炸物与配备", "爆炸物与配备"),

        // 特殊装备（精英兵种 / 兵种配备）
        ("wSPMaxim", "哨兵 MG 08/15", "特殊装备"),
        ("wSPVP", "维拉·佩罗萨冲锋枪", "特殊装备"),
        ("wSPFlame", "喷火兵 Wex", "特殊装备"),
        ("wSPFlare", "信号枪", "特殊装备"),
        ("wSPFlShot", "信号枪（信号）", "特殊装备"),
        ("wSPTG", "坦克猎手 Tankgewehr M1918", "特殊装备"),
        ("wSPMHGL", "马提尼·亨利步枪榴弹发射器", "特殊装备"),
        ("wSPFK", "短管霰弹枪", "特殊装备"),
        ("wSPRepair", "维修工具", "特殊装备"),
        ("wSPKb", "K 弹", "特殊装备"),
        ("wSPMask", "防毒面具", "特殊装备"),
        ("wSPDefib", "医疗用针筒", "特殊装备"),
        ("wSP", "特殊装备", "特殊装备"),
    };

    // ── 载具 / 固定武器 / 巨兽（前缀匹配，长前缀优先） ─────────────────────────────

    private static readonly (string Prefix, string Name, string Kind)[] VehicleRules =
    {
        ("swField", "FK 96 野战炮", "固定武器"),
        ("swVick", "维克斯重机枪", "固定武器"),
        ("swQF1", "QF 1 防空炮", "固定武器"),
        ("swFort", "堡垒火炮", "固定武器"),
        ("swBL9", "BL 9.2 攻城榴弹炮", "固定武器"),
        ("swCC", "岸防炮", "固定武器"),
        ("swCB", "岸防炮台", "固定武器"),
        ("sw", "固定武器", "固定武器"),

        ("taLt", "FT-17 轻型坦克", "坦克"),
        ("taHt", "A7V 重型坦克", "坦克"),
        ("taLa", "Mark V 巡航坦克", "坦克"),
        ("taAT", "圣沙蒙突击坦克", "坦克"),
        ("taTrPUGAR", "朴帝洛夫-加福德装甲车", "装甲车"),
        ("taTr", "火炮装甲车", "装甲车"),
        ("taAa", "防空装甲车", "装甲车"),
        ("taAA", "防空装甲车", "装甲车"),
        ("ta", "坦克", "坦克"),

        ("BeZe", "齐柏林飞艇 L30", "飞艇巨兽"),
        ("abeh", "齐柏林飞艇 L30", "飞艇巨兽"),
        ("BeArT", "装甲列车", "巨兽"),
        ("BeDr", "无畏舰", "巨兽"),
        ("Be", "巨兽", "巨兽"),

        ("plSc", "战斗机", "飞行器"),
        ("plBo", "轰炸机", "飞行器"),
        ("plHB", "重型轰炸机", "飞行器"),
        ("pl", "飞行器", "飞行器"),
        ("trv", "运输载具", "运输载具"),
        ("horse", "战马", "骑兵"),
        ("a", "载具", "载具"),
    };

    private static readonly (string Prefix, string Name, string Kind)[] WeaponRulesSorted = SortByLength(WeaponRules);
    private static readonly (string Prefix, string Name, string Kind)[] VehicleRulesSorted = SortByLength(VehicleRules);

    private static (string Prefix, string Name, string Kind)[] SortByLength((string Prefix, string Name, string Kind)[] rules)
    {
        var list = rules.ToList();
        list.Sort((a, b) => b.Prefix.Length.CompareTo(a.Prefix.Length));
        return list.ToArray();
    }

    // ── 对外入口 ──────────────────────────────────────────────────────────────

    /// <summary>把 rounds.level（如 Levels/MP/MP_Chateau/MP_Chateau）转成中文地图名；未收录时回退为去掉 MP_ 的关卡名。</summary>
    public static string Map(string level)
    {
        var shortName = ShortLevelName(level);
        if (string.IsNullOrWhiteSpace(shortName)) return "未知地图";
        var key = new string(shortName.Where(char.IsLetterOrDigit).ToArray());
        return Maps.TryGetValue(key, out var name) ? name : shortName;
    }

    /// <summary>把 rounds.mode（如 Breakthrough0）转成中文模式名；未收录时去掉末尾编号原样返回。</summary>
    public static string Mode(string mode)
    {
        var raw = (mode ?? string.Empty).Trim();
        if (raw.Length == 0) return "未知模式";
        if (Modes.TryGetValue(raw, out var name)) return name;
        var stripped = raw.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9');
        return string.IsNullOrWhiteSpace(stripped) ? raw : stripped;
    }

    /// <summary>武器 / 兵种配备代码的中文转译（如 wSMGBergG → MP 18 · 冲锋枪）。</summary>
    public static Bf1Term Weapon(string code) => Resolve(WeaponRulesSorted, code, "武器");

    /// <summary>载具 / 固定武器 / 巨兽代码的中文转译（如 taLaMark → Mark V 巡航坦克 · 坦克）。</summary>
    public static Bf1Term Vehicle(string code) => Resolve(VehicleRulesSorted, code, "载具");

    /// <summary>嘉奖代码的中文转译（勋带 / 服役星 / 任务 / 成就 / 勋章进度 / 兵种嘉奖）。</summary>
    public static Bf1Term Award(string code, int groupId)
    {
        var raw = (code ?? string.Empty).Trim();
        switch (groupId)
        {
            case 1:
                return new Bf1Term("战斗勋带 " + raw, "战斗勋带", false);
            case 2:
                return new Bf1Term("嘉奖记录 " + raw, "嘉奖记录", false);
            case 4:
                return ServiceStar(raw);
            case 5:
                return new Bf1Term("完成任务 " + raw, "任务奖励", false);
            case 9:
                return new Bf1Term(KitReward(raw), "兵种嘉奖", false);
            case 10:
                return new Bf1Term("成就 " + StripPrefix(raw, "ach"), "成就", false);
            case 11:
                return new Bf1Term("勋章进度 " + raw, "勋章", false);
            case 12:
                return new Bf1Term("阶段任务 " + raw, "阶段任务", false);
            default:
                return new Bf1Term(raw, $"嘉奖组 {groupId}", false);
        }
    }

    private static Bf1Term ServiceStar(string code)
    {
        // 武器服役星：sswpw<武器代码>
        if (code.StartsWith("sswpw", StringComparison.OrdinalIgnoreCase) && code.Length > 5)
        {
            // 服役星键里的武器段省略了开头的 w（如 sswpwSPVP → wSPVP），先按原样识别，再补 w 重试
            var weapon = code[5..];
            var term = Weapon(weapon);
            if (!term.Specific && !weapon.StartsWith("w", StringComparison.OrdinalIgnoreCase))
            {
                var retry = Weapon("w" + weapon);
                if (retry.Specific) term = retry;
            }
            return new Bf1Term($"{term.Name} · 武器服役星", "武器服役星", term.Specific);
        }
        // 载具 / 固定武器服役星：ssvh<载具代码>、ssv<载具代码>
        var vehicleCode = code.StartsWith("ssvh", StringComparison.OrdinalIgnoreCase) ? code[4..]
            : code.StartsWith("ssv", StringComparison.OrdinalIgnoreCase) ? code[3..]
            : string.Empty;
        if (vehicleCode.Length > 0)
        {
            var term = Vehicle(vehicleCode);
            return new Bf1Term($"{term.Name} · 服役星", "载具服役星", term.Specific);
        }
        return new Bf1Term("服役星 " + code, "服役星", false);
    }

    private static string KitReward(string code)
    {
        var kit = code.StartsWith("kr_", StringComparison.OrdinalIgnoreCase) ? code[3..] : code;
        var name = kit.ToLowerInvariant() switch
        {
            "assault" => "突击兵",
            "medic" => "医疗兵",
            "support" => "支援兵",
            "scout" => "侦察兵",
            "tanker" => "坦克兵",
            "pilot" => "飞行员",
            "cavalry" => "骑兵",
            _ => kit,
        };
        return name + " · 兵种嘉奖";
    }

    private static string StripPrefix(string code, string prefix) =>
        code.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && code.Length > prefix.Length ? code[prefix.Length..] : code;

    private static Bf1Term Resolve((string Prefix, string Name, string Kind)[] rules, string code, string fallbackKind)
    {
        var raw = (code ?? string.Empty).Trim();
        if (raw.Length == 0) return new Bf1Term("未知" + fallbackKind, fallbackKind, false);
        foreach (var rule in rules)
        {
            if (raw.StartsWith(rule.Prefix, StringComparison.OrdinalIgnoreCase))
            {
                var specific = !string.Equals(rule.Name, rule.Kind, StringComparison.Ordinal);
                return new Bf1Term(rule.Name, rule.Kind, specific);
            }
        }
        return new Bf1Term("未收录" + fallbackKind, fallbackKind, false);
    }

    /// <summary>取 rounds.level 末段并去掉 MP_ 前缀（原样保留，用于提示里溯源）。</summary>
    public static string ShortLevelName(string level)
    {
        var parts = (level ?? string.Empty).Split('/', StringSplitOptions.RemoveEmptyEntries);
        var last = parts.Length > 0 ? parts[^1] : (level ?? string.Empty);
        if (last.StartsWith("MP_", StringComparison.OrdinalIgnoreCase)) last = last[3..];
        if (last.EndsWith("_", StringComparison.Ordinal)) last = last[..^1];
        return last;
    }
}
