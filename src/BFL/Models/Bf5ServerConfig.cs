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
    /// <summary>保存/启动时把 MaxPlayers 同步给 Tonga-Bots 插件的 MaxBots / AutoBotCount。</summary>
    public bool SyncBotsWithMaxPlayers { get; set; } = true;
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
    /// <summary>地图轮换列表：BFL 在回合结束重载同一张图时按列表切下一张。</summary>
    public List<Bf5RotationEntry> Rotation { get; set; } = [];
    public bool RotationEnabled { get; set; }
    /// <summary>进入阵营偏好：default=跟随地图默认（不自动换队）；team1=进攻方（队伍 1）；team2=防守方（队伍 2）。只换队不改地图。</summary>
    public string FactionPreference { get; set; } = "default";
    /// <summary>本机玩家名（用于插件换队偏好文件匹配；留空时从 TONGA 日志自动识别）。</summary>
    public string PlayerName { get; set; } = string.Empty;
    /// <summary>锁定真人所在小队的积分在固定数值（覆盖锁定后其它积分规则不再叠加）。</summary>
    public bool SquadPointsLock { get; set; }
    /// <summary>锁定积分的目标数值（0..16777215）。</summary>
    public int SquadPointsLockValue { get; set; } = 100000;
    /// <summary>按 B 召唤支援扣掉的小队积分自动补回（需当前积分够该增援价格才可通过引擎判定）。</summary>
    public bool SquadPointsNoDeduct { get; set; }
    /// <summary>小队积分获取倍率（1 = 原倍率，最大 100）。</summary>
    public double SquadPointsGainMultiplier { get; set; } = 1.0;

    public Bf5ServerConfig Clone()
    {
        return new Bf5ServerConfig
        {
            ServerName = ServerName,
            Password = Password,
            MaxPlayers = MaxPlayers,
            SyncBotsWithMaxPlayers = SyncBotsWithMaxPlayers,
            TicketCountScale = TicketCountScale,
            RoundTimeLimit = RoundTimeLimit,
            Tickrate = Tickrate,
            DisablePreRound = DisablePreRound,
            Spectator = Spectator,
            UseProxy = UseProxy,
            Level = Level,
            Mode = Mode,
            RotationEnabled = RotationEnabled,
            Rotation = Rotation.Select(r => new Bf5RotationEntry { Level = r.Level, Mode = r.Mode }).ToList(),
            FactionPreference = FactionPreference,
            PlayerName = PlayerName,
            SquadPointsLock = SquadPointsLock,
            SquadPointsLockValue = SquadPointsLockValue,
            SquadPointsNoDeduct = SquadPointsNoDeduct,
            SquadPointsGainMultiplier = SquadPointsGainMultiplier,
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
