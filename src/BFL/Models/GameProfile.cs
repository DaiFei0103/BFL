namespace BFL.Models;

/// <summary>版本所属游戏系列，用于界面标记与后续规则分流。</summary>
public enum GameFamily
{
    BF1,
    BF4,
    BF5,
    Other,
}

/// <summary>
/// 一个可启动的战地版本配置。BFL 只登记路径与启动参数，
/// 不替代游戏本体，也不替代任何离线 bot 底座。
/// </summary>
public sealed class GameProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    public GameFamily Family { get; set; } = GameFamily.BF1;
    public string GameExecutable { get; set; } = string.Empty;
    public string BaseDirectory { get; set; } = string.Empty;
    public string BaseExecutable { get; set; } = string.Empty;
    public string BaseLaunchArguments { get; set; } = string.Empty;
    public bool LaunchGameWithBot { get; set; }
    public string FrostyPath { get; set; } = string.Empty;
    /// <summary>一键直启使用的 Frosty 模组组合名；为空时沿用 Frosty 当前选中（SelectedPack）的组合。</summary>
    public string FrostyPack { get; set; } = string.Empty;
    public string SavePath { get; set; } = string.Empty;
    public string LaunchArguments { get; set; } = string.Empty;
    public string WorkingDirectory { get; set; } = string.Empty;
    public bool GamePathManual { get; set; }
    public bool BasePathManual { get; set; }
    public bool FrostyPathManual { get; set; }
    // ---- BF5 离线服务器（DISPATCH + Tonga）配置 ----
    /// <summary>BF5 离线服务器参数（开局/换图/人数/票数/回合时间等）。</summary>
    public Bf5ServerConfig Bf5Server { get; set; } = new();
    /// <summary>版本设置 → BF5 规则页的开关与倍率。</summary>
    public Bf5RulesState Bf5Rules { get; set; } = new();

    public string Notes { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset? LastLaunchedAt { get; set; }
}
