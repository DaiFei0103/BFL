namespace BFL.Models;

/// <summary>
/// BF5 离线服务器（DISPATCH + Tonga）的服务器参数，对应 11790 协议的 server 消息。
/// 字段名与 Tonga.dll 实测字段一一对应，值在协议中均为字符串。
/// </summary>
public sealed class Bf5ServerConfig
{
    public string ServerName { get; set; } = "BFL 离线服务器";
    public string Password { get; set; } = string.Empty;
    public int MaxPlayers { get; set; } = 64;
    /// <summary>票数百分比（100 = 地图默认）。</summary>
    public int TicketCountScale { get; set; } = 100;
    /// <summary>回合时间百分比（300 = DISPATCH 默认值）。</summary>
    public int RoundTimeLimit { get; set; } = 300;
    /// <summary>DISPATCH 的 TICK 率档位值（实测 1 = 60 Hz）。</summary>
    public int Tickrate { get; set; } = 1;
    public bool DisablePreRound { get; set; } = true;
    public bool Spectator { get; set; }
    public bool UseProxy { get; set; }
    public string Level { get; set; } = "Levels/MP/MP_ArcticFjord/MP_ArcticFjord";
    public string Mode { get; set; } = "Breakthrough0";
    /// <summary>突破模式进攻方兵力（实验性，0 = 游戏默认；底层暂未找到写入接口，先保存与展示）。</summary>
    public int AttackerTickets { get; set; }
    /// <summary>地图轮换列表：BFL 在回合结束重载同一张图时按列表切下一张。</summary>
    public List<Bf5RotationEntry> Rotation { get; set; } = [];
    public bool RotationEnabled { get; set; }
    /// <summary>进入阵营偏好：default=跟随地图默认（不自动换队）；team1=进攻方（队伍 1）；team2=防守方（队伍 2）。只换队不改地图。</summary>
    public string FactionPreference { get; set; } = "default";
    /// <summary>本机玩家名（用于 switchteam 换队；留空时从 TONGA 日志自动识别）。</summary>
    public string PlayerName { get; set; } = string.Empty;

    public Bf5ServerConfig Clone()
    {
        return new Bf5ServerConfig
        {
            ServerName = ServerName,
            Password = Password,
            MaxPlayers = MaxPlayers,
            TicketCountScale = TicketCountScale,
            RoundTimeLimit = RoundTimeLimit,
            Tickrate = Tickrate,
            DisablePreRound = DisablePreRound,
            Spectator = Spectator,
            UseProxy = UseProxy,
            Level = Level,
            Mode = Mode,
            AttackerTickets = AttackerTickets,
            RotationEnabled = RotationEnabled,
            Rotation = Rotation.Select(r => new Bf5RotationEntry { Level = r.Level, Mode = r.Mode }).ToList(),
            FactionPreference = FactionPreference,
            PlayerName = PlayerName,
        };
    }
}

public sealed class Bf5RotationEntry
{
    public string Level { get; set; } = string.Empty;
    public string Mode { get; set; } = string.Empty;

    public Bf5RotationEntry()
    {
    }

    public Bf5RotationEntry(string level, string mode)
    {
        Level = level;
        Mode = mode;
    }
}

/// <summary>版本设置里 BF5 规则页的开关与倍率，按引擎设置名（如 SyncedBFSettings.EnableNameTag）保存。</summary>
public sealed class Bf5RulesState
{
    public Dictionary<string, bool> Toggles { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, double> Scales { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public bool GetToggle(Bf5RuleDefinition rule) =>
        Toggles.TryGetValue(rule.InternalName, out var v) ? v : rule.DefaultToggle;

    public double GetScale(Bf5RuleDefinition rule) =>
        Scales.TryGetValue(rule.InternalName, out var v) ? v : rule.DefaultScale;

    public void SetToggle(Bf5RuleDefinition rule, bool value) => Toggles[rule.InternalName] = value;

    public void SetScale(Bf5RuleDefinition rule, double value) => Scales[rule.InternalName] = value;
}
