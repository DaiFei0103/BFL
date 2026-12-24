namespace BFL.Models;

/// <summary>
/// 一个可部署的模组条目：只记录用户登记的来源与目标目录，
/// 部署状态与备份位置用于安全回退；不解析二进制模组格式。
/// </summary>
public sealed class ModPackage
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string ProfileId { get; set; } = string.Empty;
    public string PlanName { get; set; } = "默认方案";
    public string Name { get; set; } = string.Empty;
    public string SourcePath { get; set; } = string.Empty;
    public string TargetDirectory { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    public string Author { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public int Order { get; set; }
    public bool Enabled { get; set; } = true;
    public string Notes { get; set; } = string.Empty;
    public List<string> DeployedFiles { get; set; } = [];
    public string? BackupDirectory { get; set; }
    public DateTimeOffset? DeployedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
}
