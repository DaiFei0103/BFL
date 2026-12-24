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
