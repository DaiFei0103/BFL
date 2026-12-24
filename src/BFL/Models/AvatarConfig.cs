namespace BFL.Models;

/// <summary>玩家档案头像与本地备注设置（仅保存在 BFL 本地配置中）。</summary>
public sealed class AvatarConfig
{
    public string Mode { get; set; } = "Initial"; // Initial | Image
    public string ImagePath { get; set; } = string.Empty;
    public string AccentHex { get; set; } = string.Empty;
    public string Note { get; set; } = string.Empty;
}
