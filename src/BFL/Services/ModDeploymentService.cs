using System.IO;
using BFL.Models;

namespace BFL.Services;

public sealed record ModFileOp(
    string RelativePath,
    string SourcePath,
    string TargetPath,
    string Action,
    string? ConflictWith);

public sealed record ModDeployResult(bool Success, string Message, IReadOnlyList<string>? DeployedFiles = null,
    string? BackupDirectory = null);

/// <summary>
/// 只读预览、冲突检测、备份部署与按方案回退。
/// 只在用户登记的目标目录内写文件；源文件与游戏本体只读。
/// </summary>
public static class ModDeploymentService
{
    public static IReadOnlyList<ModFileOp> Preview(ModPackage package, IReadOnlyList<ModPackage> allPackages)
    {
        var files = EnumerateSource(package.SourcePath);
        if (files.Count == 0)
        {
            return [];
        }
        var others = allPackages
            .Where(p => p.Id != package.Id && p.Enabled &&
                        string.Equals(p.TargetDirectory, package.TargetDirectory, StringComparison.OrdinalIgnoreCase))
            .ToList();
        var otherPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var other in others)
        {
            foreach (var rel in EnumerateSource(other.SourcePath).Select(f => f.RelativePath))
            {
                otherPaths.TryAdd(rel, other.Name);
            }
        }

        var ops = new List<ModFileOp>();
        foreach (var (relative, source) in files)
        {
            var target = Path.Combine(package.TargetDirectory, relative);
            ops.Add(new ModFileOp(
                relative,
                source,
                target,
                File.Exists(target) ? "覆盖" : "新增",
                otherPaths.GetValueOrDefault(relative)));
        }
        return ops;
    }

    /// <summary>按加载顺序只读计算整个启用方案的文件操作与跨包冲突。</summary>
    public static IReadOnlyList<ModFileOp> PreviewPlan(IEnumerable<ModPackage> enabledPackages)
    {
        var ordered = enabledPackages.Where(p => p.Enabled)
            .OrderBy(p => p.Order)
            .ThenBy(p => p.CreatedAt)
            .ToList();
        var claimed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var ops = new List<ModFileOp>();
        foreach (var package in ordered)
        {
            foreach (var (relative, source) in EnumerateSource(package.SourcePath))
            {
                var target = Path.Combine(package.TargetDirectory, relative);
                var conflictWith = claimed.TryGetValue(relative, out var owner) && owner != package.Name
                    ? owner
                    : null;
                claimed.TryAdd(relative, package.Name);
                ops.Add(new ModFileOp(relative, source, target,
                    File.Exists(target) ? "覆盖" : "新增", conflictWith));
            }
        }
        return ops;
    }

    /// <summary>只读检查已有部署记录是否完整（用于「检查中断的安装」）。</summary>
    public static IReadOnlyList<string> CheckInterrupted(IEnumerable<ModPackage> packages)
    {
        var issues = new List<string>();
        foreach (var package in packages)
        {
            if (package.DeployedFiles.Count == 0 && string.IsNullOrWhiteSpace(package.BackupDirectory))
            {
                continue;
            }
            if (!Directory.Exists(package.TargetDirectory))
            {
                issues.Add($"「{package.Name}」目标目录不存在：{package.TargetDirectory}");
                continue;
            }
            var missing = package.DeployedFiles.Count(f => !File.Exists(Path.Combine(package.TargetDirectory, f)));
            if (missing > 0)
            {
                issues.Add($"「{package.Name}」有 {missing} 个已部署文件缺失");
            }
            if (package.BackupDirectory is not null && !Directory.Exists(package.BackupDirectory))
            {
                issues.Add($"「{package.Name}」的自动备份目录已丢失：{package.BackupDirectory}");
            }
        }
        return issues;
    }

    /// <summary>从指定备份目录恢复该方案的目标文件（只读备份，写目标目录）。</summary>
    public static ModDeployResult RestoreFromBackup(ModPackage package, string backupDirectory)
    {
        if (!Directory.Exists(backupDirectory))
        {
            return new ModDeployResult(false, "备份目录不存在");
        }
        try
        {
            Directory.CreateDirectory(package.TargetDirectory);
            foreach (var file in Directory.EnumerateFiles(backupDirectory, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(backupDirectory, file);
                var target = Path.Combine(package.TargetDirectory, relative);
                var parent = Path.GetDirectoryName(target);
                if (!string.IsNullOrEmpty(parent))
                {
                    Directory.CreateDirectory(parent);
                }
                File.Copy(file, target, overwrite: true);
            }
            return new ModDeployResult(true, "已从备份恢复");
        }
        catch (Exception ex)
        {
            return new ModDeployResult(false, $"恢复失败：{ex.Message}");
        }
    }

    public static ModDeployResult Deploy(ModPackage package, IReadOnlyList<ModPackage> allPackages, bool allowConflict = false)
    {
        if (!Directory.Exists(package.SourcePath) && !File.Exists(package.SourcePath))
        {
            return new ModDeployResult(false, "模组来源路径不存在");
        }
        if (string.IsNullOrWhiteSpace(package.TargetDirectory))
        {
            return new ModDeployResult(false, "未指定目标目录");
        }

        var ops = Preview(package, allPackages);
        if (ops.Count == 0)
        {
            return new ModDeployResult(false, "来源目录中没有可部署的文件");
        }
        var conflicts = ops.Where(o => o.ConflictWith is not null).Select(o => o.ConflictWith).Distinct().ToList();
        if (conflicts.Count > 0 && !allowConflict)
        {
            return new ModDeployResult(false, $"与方案「{string.Join("、", conflicts)}」存在同路径冲突，请调整目标目录或停用冲突方案");
        }

        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var backupDir = Path.Combine(ModPaths.BackupRoot, package.ProfileId, package.Id, stamp);
        var applied = new List<string>();
        var backedUp = false;

        try
        {
            Directory.CreateDirectory(package.TargetDirectory);
            foreach (var op in ops)
            {
                var parent = Path.GetDirectoryName(op.TargetPath);
                if (!string.IsNullOrEmpty(parent))
                {
                    Directory.CreateDirectory(parent);
                }
                if (File.Exists(op.TargetPath))
                {
                    var backupPath = Path.Combine(backupDir, op.RelativePath);
                    Directory.CreateDirectory(Path.GetDirectoryName(backupPath)!);
                    File.Copy(op.TargetPath, backupPath, overwrite: true);
                    backedUp = true;
                }
                File.Copy(op.SourcePath, op.TargetPath, overwrite: true);
                applied.Add(op.RelativePath);
            }
        }
        catch (Exception ex)
        {
            RollbackFiles(package.TargetDirectory, backupDir, applied);
            return new ModDeployResult(false, $"部署失败，已回滚已写入文件：{ex.Message}");
        }

        return new ModDeployResult(true,
            $"已部署 {applied.Count} 个文件" + (backedUp ? "，原文件已备份" : string.Empty),
            applied,
            backedUp ? backupDir : null);
    }

    public static ModDeployResult Rollback(ModPackage package)
    {
        if (package.DeployedFiles.Count == 0 && string.IsNullOrWhiteSpace(package.BackupDirectory))
        {
            return new ModDeployResult(false, "该方案没有部署记录，无需回退");
        }
        try
        {
            RollbackFiles(package.TargetDirectory, package.BackupDirectory, package.DeployedFiles);
        }
        catch (Exception ex)
        {
            return new ModDeployResult(false, $"回退失败：{ex.Message}");
        }
        package.DeployedFiles = [];
        package.BackupDirectory = null;
        package.DeployedAt = null;
        return new ModDeployResult(true, "已回退到部署前状态");
    }

    private static void RollbackFiles(string targetDir, string? backupDir, IReadOnlyList<string> relativePaths)
    {
        foreach (var relative in relativePaths)
        {
            var target = Path.Combine(targetDir, relative);
            var backup = backupDir is null ? null : Path.Combine(backupDir, relative);
            if (backup is not null && File.Exists(backup))
            {
                var parent = Path.GetDirectoryName(target);
                if (!string.IsNullOrEmpty(parent))
                {
                    Directory.CreateDirectory(parent);
                }
                File.Copy(backup, target, overwrite: true);
            }
            else if (File.Exists(target))
            {
                File.Delete(target);
            }
        }
    }

    /// <summary>只读统计来源文件数与总字节数，供详情卡显示。</summary>
    public static (int Count, long Bytes) SourceStats(string source)
    {
        var files = EnumerateSource(source);
        long bytes = 0;
        foreach (var (_, path) in files)
        {
            try
            {
                bytes += new FileInfo(path).Length;
            }
            catch
            {
                // 忽略无法读取的文件大小
            }
        }
        return (files.Count, bytes);
    }

    private static List<(string RelativePath, string SourcePath)> EnumerateSource(string source)
    {
        var result = new List<(string, string)>();
        try
        {
            if (File.Exists(source))
            {
                result.Add((Path.GetFileName(source), source));
                return result;
            }
            if (!Directory.Exists(source))
            {
                return result;
            }
            foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(source, file);
                if (relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Contains(".."))
                {
                    continue;
                }
                result.Add((relative, file));
            }
        }
        catch
        {
            // 无权限时忽略不可读文件
        }
        return result;
    }
}
