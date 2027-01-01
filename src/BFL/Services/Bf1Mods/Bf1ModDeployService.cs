using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

namespace BFL.Services.Bf1Mods;

/// <summary>
/// BFL 自有 BF1 模组部署：输出到游戏目录 ModData\BFL（纯 ASCII 路径，BFL 专属标记），
/// 采用隔离暂存构建、生成结果核验、目录原子交换；上一版归档在 ModData\.bfl-previous 可随时一键回退。
/// 绝不触碰 ModData\FieldKit 或其它非 BFL 创建的目录。
/// </summary>
public static class Bf1ModDeployService
{
    public const string ProfileFolderName = "BFL";
    private const string MarkerName = ".bfl-mods-v1.txt";
    private const string MarkerHeader = "BFL-BF1/1";
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public static string TargetDir(string gameDir) => Path.Combine(gameDir, "ModData", ProfileFolderName);
    public static string PreviousDir(string gameDir) => Path.Combine(gameDir, "ModData", ".bfl-previous");
    public static string ModDataRoot(string gameDir) => Path.Combine(gameDir, "ModData");

    public static bool IsGameOrManagerRunning(out string? runningName)
    {
        foreach (var name in new[] { "bf1", "bf1_no_drm", "BF1OFFLINE", "FrostyModManager" })
        {
            if (Process.GetProcessesByName(name).Length > 0)
            {
                runningName = name;
                return true;
            }
        }
        runningName = null;
        return false;
    }

    private static string Record(IEnumerable<Bf1ModInfo> active) =>
        MarkerHeader + "\n" + string.Join("\n", active.Select(m => m.Digest + " " + m.File));

    private static bool IsRegularFile(string path)
    {
        if (!File.Exists(path)) return false;
        return (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0;
    }

    public static bool IsOwned(string dir)
    {
        try
        {
            if (!Directory.Exists(dir) || (File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) return false;
            string marker = Path.Combine(dir, MarkerName);
            if (!IsRegularFile(marker)) return false;
            if (new FileInfo(marker).Length is <= 0 or >= 4000000) return false;
            return string.Equals(File.ReadLines(marker).FirstOrDefault(), MarkerHeader, StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    private static void CheckOwned(string dir)
    {
        if (File.Exists(dir)) throw new IOException("目标位置已有同名文件，未覆盖：\n" + dir);
        if (Directory.Exists(dir) && !IsOwned(dir))
            throw new IOException("已有非 BFL 创建的同名内容，为保护数据未覆盖。\n" + dir);
    }

    private static void CheckAssets(string dir, string gameDir)
    {
        var required = new List<string>
        {
            Path.Combine(dir, "Data", "layout.toc"),
            Path.Combine(dir, "Patch", "layout.toc"),
            Path.Combine(dir, "Patch", "mods.json"),
        };
        string initfsLower = Path.Combine(dir, "Patch", "initfs_win32");
        string initfsUpper = Path.Combine(dir, "Patch", "initfs_Win32");
        foreach (var file in required)
        {
            if (!File.Exists(file) || new FileInfo(file).Length == 0)
                throw new IOException("生成结果不完整：" + Path.GetRelativePath(dir, file));
        }
        bool initfsOk = (File.Exists(initfsLower) && new FileInfo(initfsLower).Length > 0) ||
                        (File.Exists(initfsUpper) && new FileInfo(initfsUpper).Length > 0);
        if (!initfsOk) throw new IOException("生成结果不完整：Patch\\initfs_win32");

        if (Directory.Exists(Path.Combine(gameDir, "Update")) && !Directory.Exists(Path.Combine(dir, "Update")))
            throw new IOException("生成结果缺少 Update 资源目录。");
    }

    private static void Validate(string dir, string gameDir, IReadOnlyList<Bf1ModInfo> active)
    {
        CheckAssets(dir, gameDir);
        string json = Path.Combine(dir, "Patch", "mods.json");
        if (!IsRegularFile(json) || new FileInfo(json).Length > 8000000) throw new IOException("模组清单异常。");
        using var doc = JsonDocument.Parse(File.ReadAllText(json));
        if (doc.RootElement.ValueKind != JsonValueKind.Array) throw new IOException("模组清单格式异常。");
        int count = doc.RootElement.GetArrayLength();
        if (count == 0 || count != active.Count) throw new IOException("生成后的模组数量与勾选不一致。");

        int i = 0;
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            string fileName = item.TryGetProperty("file_name", out var fn) ? fn.GetString() ?? "" : "";
            string version = item.TryGetProperty("version", out var ver) ? ver.ToString() : "";
            if (!string.Equals(fileName, active[i].File, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(version, active[i].Version, StringComparison.Ordinal))
                throw new IOException("生成后的模组名称、顺序或版本与勾选不一致。");
            i++;
        }
    }

    public sealed record Bf1ModDeployState(string Text, string Detail, bool Current, bool HasUndo);

    public static Bf1ModDeployState Inspect(string gameDir, IReadOnlyList<Bf1ModInfo> active, bool dirtyFromIssue)
    {
        string target = TargetDir(gameDir);
        bool hasUndo = IsOwned(PreviousDir(gameDir));
        if (!IsOwned(target)) return new Bf1ModDeployState("未部署", "", false, hasUndo);

        bool matches;
        try
        {
            Validate(target, gameDir, active);
            matches = active.Count > 0 &&
                      File.ReadAllText(Path.Combine(target, MarkerName)) == Record(active);
        }
        catch
        {
            matches = false;
        }

        if (active.Count == 0) return new Bf1ModDeployState("未加载模组", "当前没有勾选的模组", false, hasUndo);
        if (dirtyFromIssue) return new Bf1ModDeployState("待处理", "存在缺失或无法读取的模组，未纳入部署", false, hasUndo);
        return matches
            ? new Bf1ModDeployState("已部署", "", true, hasUndo)
            : new Bf1ModDeployState("需重新部署", "勾选或顺序与已部署资源不一致", false, hasUndo);
    }

    public static async Task<string> DeployAsync(string gameDir, IReadOnlyList<Bf1ModInfo> activeOrdered,
        IProgress<string> progress, CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        string staging = "";
        try
        {
            Guard(gameDir);
            if (activeOrdered.Count == 0) throw new InvalidOperationException("请先勾选至少一个模组再部署。");

            foreach (var m in activeOrdered)
            {
                if (m.HasIssue) throw new InvalidOperationException($"「{m.File}」无法读取：{m.Issue}");
                string full = Path.Combine(Bf1ModStore.LibraryDir(gameDir), m.File);
                if (!File.Exists(full)) throw new InvalidOperationException($"模组文件不存在：{m.File}");
                if (!string.Equals(Bf1ModPackage.Sha256File(full), m.Digest, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"模组文件已发生变化，请刷新后重试：{m.File}");
            }

            string target = TargetDir(gameDir), previous = PreviousDir(gameDir);
            CheckOwned(target);
            CheckOwned(previous);

            Directory.CreateDirectory(ModDataRoot(gameDir));
            staging = Path.Combine(ModDataRoot(gameDir), ".bflmod-" + Guid.NewGuid().ToString("N"));
            var orderedNames = activeOrdered.Select(m => m.File).ToList();

            progress.Report("正在启动 BFL 模组构建器…");
            await Bf1ModBuildTools.RunBuilderAsync(gameDir, Bf1ModStore.LibraryDir(gameDir), staging, orderedNames, progress, ct);

            progress.Report("正在核对生成结果和模组顺序…");
            Validate(staging, gameDir, activeOrdered);
            File.WriteAllText(Path.Combine(staging, MarkerName), Record(activeOrdered), new UTF8Encoding(false));

            Swap(gameDir, staging, undo: false);
            return TargetDir(gameDir);
        }
        finally
        {
            if (!string.IsNullOrEmpty(staging) && Directory.Exists(staging))
            {
                try { Bf1ModBuildTools.DeleteDirSafe(staging); } catch { /* 尽力清理暂存目录 */ }
            }
            Gate.Release();
        }
    }

    public static async Task<string> UndoAsync(string gameDir, CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try
        {
            Guard(gameDir);
            string previous = PreviousDir(gameDir);
            if (!IsOwned(previous)) throw new InvalidOperationException("没有可恢复的上一版 BFL 模组部署。");
            CheckAssets(previous, gameDir);
            Swap(gameDir, previous, undo: true);
            return TargetDir(gameDir);
        }
        finally
        {
            Gate.Release();
        }
    }

    private static void Guard(string gameDir)
    {
        if (!File.Exists(Path.Combine(gameDir, "bf1.exe"))) throw new IOException("战地 1 游戏路径无效。");
        if (IsGameOrManagerRunning(out var running)) throw new IOException($"请先关闭游戏和 Frosty 再操作（检测到 {running} 正在运行）。");
        string root = Path.GetPathRoot(Path.GetFullPath(gameDir)) ?? "";
        if (string.IsNullOrEmpty(root) || new DriveInfo(root).DriveFormat != "NTFS")
            throw new IOException("游戏需要位于本机 NTFS 磁盘。");
    }

    private static void Swap(string gameDir, string stage, bool undo)
    {
        string target = TargetDir(gameDir), old = PreviousDir(gameDir);
        CheckOwned(target);
        CheckOwned(old);

        string scratch = Path.Combine(ModDataRoot(gameDir), ".bfl-old-" + Guid.NewGuid().ToString("N"));
        bool moved = Directory.Exists(target);
        if (moved) Directory.Move(target, scratch);
        try
        {
            Directory.Move(stage, target);
        }
        catch
        {
            if (moved && Directory.Exists(scratch) && !Directory.Exists(target)) Directory.Move(scratch, target);
            throw;
        }

        if (moved)
        {
            if (!undo && Directory.Exists(old)) Bf1ModBuildTools.DeleteDirSafe(old);
            Directory.Move(scratch, old);
        }
    }

    /// <summary>供 BFL 启动 BF1 Solo 时调用：若已部署 BFL 方案且开启「启动时加载 BFL 模组」，返回 -dataPath 参数。</summary>
    public static string ResolveSoloLaunchArgument(string soloDir)
    {
        try
        {
            string gameDir = string.Equals(Path.GetFileName(soloDir.TrimEnd('\\')), "BF1BOT_Alpha_Solo", StringComparison.OrdinalIgnoreCase)
                ? Path.GetFullPath(Path.Combine(soloDir, ".."))
                : soloDir;

            var cfg = Bf1ModStore.Load(gameDir);
            if (!cfg.LoadModsOnLaunch) return "";

            string target = TargetDir(gameDir);
            if (!IsOwned(target)) return "";
            try
            {
                CheckAssets(target, gameDir);
            }
            catch
            {
                return "";
            }

            // 游戏 -dataPath 相对路径按宿主工作目录（Solo 目录）解析，需确认 Solo 下可访问
            string relativeProbe = Path.Combine(soloDir, "ModData", ProfileFolderName, "Patch", "mods.json");
            if (!File.Exists(relativeProbe)) return "";
            return $"-dataPath \"ModData/{ProfileFolderName}\"";
        }
        catch
        {
            return "";
        }
    }
}
