using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace BFL.Services.Bf1Mods;

/// <summary>本机缺少已核验的 Frosty 1.0.6.3 构建工具包时抛出，由界面提示下载或手动选择。</summary>
public sealed class Bf1ModToolMissingException : Exception
{
    public Bf1ModToolMissingException(string message) : base(message) { }
}

/// <summary>
/// BFL 自有构建工具运行环境：工具与缓存全部位于 %LOCALAPPDATA%\BFL\ModTools\1063。
/// 构建器只使用官方 Frosty 1.0.6.3 原包中经 SHA-256 核验的必要组件，解压到每次构建的隔离私有目录，构建完即清理。
/// </summary>
public static class Bf1ModBuildTools
{
    private const string OfficialZipUrl = "https://github.com/CadeEvs/FrostyToolsuite/releases/download/v1.0.6.3/FrostyModManager.zip";
    private const string OfficialZipSha256 = "C7CF94239BCFEB9203330DEBE7C68C8A02C07BB24DF44DDE8D69ACE934C69B19";
    private const long OfficialZipBytes = 83316582L;

    public static string ToolsRoot => Path.Combine(ProfileStore.ConfigDir, "ModTools", "1063");

    public static string DefaultCachedZip => Path.Combine(ToolsRoot, "FrostyModManager.zip");

    /// <summary>只在本机查找已通过官方 SHA-256 校验的原包，不下载、不修改来源文件。</summary>
    public static string? LocateLocalZip()
    {
        var candidates = new List<string>
        {
            DefaultCachedZip,
            Path.Combine(AppContext.BaseDirectory, "FrostyModManager.zip"),
        };
        // 本机其它工具可能已下载过同一份官方原包，仅复用该 zip 文件字节本身（仍需通过官方哈希校验）
        var localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        candidates.Add(Path.Combine(localApp, "FieldKit", "Tools", "1063", "FrostyModManager.zip"));

        foreach (var path in candidates)
        {
            try
            {
                if (File.Exists(path) && VerifyZip(path)) return path;
            }
            catch
            {
                // 继续尝试下一个候选
            }
        }
        return null;
    }

    public static void VerifyOrThrow(string zipPath)
    {
        var fi = new FileInfo(zipPath);
        if (!fi.Exists) throw new FileNotFoundException("找不到指定的 FrostyModManager.zip", zipPath);
        if (fi.Length != OfficialZipBytes || !string.Equals(Sha256File(zipPath), OfficialZipSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("所选压缩包不是官方 Frosty 1.0.6.3 原包（大小或 SHA-256 不符），未使用。");
    }

    private static bool VerifyZip(string zipPath)
    {
        try { VerifyOrThrow(zipPath); return true; }
        catch { return false; }
    }

    /// <summary>将已核验的官方原包收进 BFL 自有工具缓存目录。</summary>
    public static string StageZipIntoCache(string verifiedZipPath)
    {
        VerifyOrThrow(verifiedZipPath);
        Directory.CreateDirectory(ToolsRoot);
        if (!string.Equals(Path.GetFullPath(verifiedZipPath), Path.GetFullPath(DefaultCachedZip), StringComparison.OrdinalIgnoreCase))
        {
            var tmp = DefaultCachedZip + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.Copy(verifiedZipPath, tmp, overwrite: true);
                VerifyOrThrow(tmp);
                File.Move(tmp, DefaultCachedZip, overwrite: true);
            }
            finally
            {
                if (File.Exists(tmp)) File.Delete(tmp);
            }
        }
        return DefaultCachedZip;
    }

    /// <summary>从官方发布页下载原包（仅用户确认后由界面调用），下载后先做 SHA-256 校验。</summary>
    public static async Task<string> DownloadOfficialZipAsync(IProgress<string> progress, CancellationToken ct)
    {
        Directory.CreateDirectory(ToolsRoot);
        var tmp = DefaultCachedZip + "." + Guid.NewGuid().ToString("N") + ".download";
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("BFL-BF1-ModTools/1.0");
            progress.Report("正在从官方 GitHub 下载 Frosty 1.0.6.3 构建组件（约 80 MB）…");
            using (var resp = await http.GetAsync(OfficialZipUrl, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                resp.EnsureSuccessStatusCode();
                await using var input = await resp.Content.ReadAsStreamAsync(ct);
                await using var output = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                await input.CopyToAsync(output, ct);
            }
            VerifyOrThrow(tmp);
            File.Move(tmp, DefaultCachedZip, overwrite: true);
            return DefaultCachedZip;
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    private static readonly (string ZipEntry, string RelativeOut)[] RuntimeFiles =
    [
        ("FrostyModManager/FrostyCore.dll", @"FrostyCore.dll"),
        ("FrostyModManager/FrostySdk.dll", @"FrostySdk.dll"),
        ("FrostyModManager/FrostyControls.dll", @"FrostyControls.dll"),
        ("FrostyModManager/FrostyHash.dll", @"FrostyHash.dll"),
        ("FrostyModManager/Profiles/BF1SDK.dll", @"Profiles\BF1SDK.dll"),
        ("FrostyModManager/ThirdParty/liblz4.so.1.8.0.dll", @"ThirdParty\liblz4.so.1.8.0.dll"),
        ("FrostyModManager/ThirdParty/libzstd.0.0.6.dll", @"ThirdParty\libzstd.0.0.6.dll"),
        ("FrostyModManager/ThirdParty/libzstd.1.1.5.dll", @"ThirdParty\libzstd.1.1.5.dll"),
        ("FrostyModManager/ThirdParty/libzstd.1.2.0.dll", @"ThirdParty\libzstd.1.2.0.dll"),
        ("FrostyModManager/ThirdParty/libzstd.1.3.4.dll", @"ThirdParty\libzstd.1.3.4.dll"),
        ("FrostyModManager/ThirdParty/LZMA.dll", @"ThirdParty\LZMA.dll"),
        ("FrostyModManager/ThirdParty/zlibwapi.dll", @"ThirdParty\zlibwapi.dll"),
        ("FrostyModManager/ThirdParty/Newtonsoft.Json.dll", @"ThirdParty\Newtonsoft.Json.dll"),
    ];

    public static async Task RunBuilderAsync(string gameDir, string libraryDir, string stagingDir,
        IReadOnlyList<string> orderedFiles, IProgress<string> progress, CancellationToken ct)
    {
        var zipPath = LocateLocalZip() ?? throw new Bf1ModToolMissingException("尚未准备官方 Frosty 1.0.6.3 构建组件包。");

        string runDir = Path.Combine(ToolsRoot, "run-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(runDir);
        try
        {
            progress.Report("正在准备 BFL 构建工具组件…");
            VerifyOrThrow(zipPath);
            using (var zip = ZipFile.OpenRead(zipPath))
            {
                foreach (var (entryPath, relativeOut) in RuntimeFiles)
                {
                    var entry = zip.GetEntry(entryPath) ?? throw new InvalidDataException("官方工具包缺少组件：" + entryPath);
                    string target = Path.Combine(runDir, relativeOut);
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    entry.ExtractToFile(target, overwrite: true);
                }
            }
            File.Copy(Path.Combine(runDir, @"ThirdParty\Newtonsoft.Json.dll"), Path.Combine(runDir, "Newtonsoft.Json.dll"), overwrite: true);

            string builderExe = Path.Combine(runDir, "BFL.ModBuilder.exe");
            await ExtractBuilderResourceAsync(builderExe, ct);

            // 预热索引缓存（BFL 自有缓存优先；首次若本机已有同游戏同 layout 的缓存则只读复制，不依赖它运行）
            string? bflCache = GetWarmCachePath(gameDir);
            string runCacheDir = Path.Combine(runDir, "Caches");
            string runCache = Path.Combine(runCacheDir, "bf1.cache");
            Directory.CreateDirectory(runCacheDir);
            bool warm = false;
            if (bflCache is not null)
            {
                if (TryCopyValidCache(bflCache, runCache)) warm = true;
                else
                {
                    var seed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "FieldKit", "Tools", "1063", Path.GetFileName(bflCache));
                    if (TryCopyValidCache(seed, runCache)) warm = true;
                }
            }

            var requestLines = new List<string> { gameDir, libraryDir, stagingDir };
            requestLines.AddRange(orderedFiles);
            File.WriteAllLines(Path.Combine(runDir, "request.txt"), requestLines, new UTF8Encoding(false));

            progress.Report(warm ? "正在生成 BFL 方案资源…" : "正在读取游戏资源并构建（首次索引可能需要几分钟）…");

            var psi = new ProcessStartInfo(builderExe)
            {
                WorkingDirectory = runDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };

            using var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
            var stderrTask = new StringBuilder();
            process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data is not null)
                {
                    lock (stderrTask)
                    {
                        if (stderrTask.Length < 32000) stderrTask.AppendLine(e.Data);
                    }
                }
            };
            process.OutputDataReceived += (_, e) =>
            {
                var line = e.Data;
                if (string.IsNullOrWhiteSpace(line)) return;
                if (line.Contains("Creating ModData", StringComparison.Ordinal)) progress.Report("正在生成 BFL 方案资源…");
                else if (line.Contains("Writing to cache", StringComparison.Ordinal)) progress.Report("正在整理资源索引…");
                else if (line.Contains("Applying Mods", StringComparison.Ordinal)) progress.Report("正在应用模组修改…");
                else if (line.Contains("Writing Manifest", StringComparison.Ordinal)) progress.Report("正在写入资源清单…");
            };

            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            await process.WaitForExitAsync(ct);
            process.WaitForExit();

            if (process.ExitCode != 0)
            {
                string err;
                lock (stderrTask) err = stderrTask.ToString().Trim();
                var lines = err.Split('\n', StringSplitOptions.RemoveEmptyEntries);
                string tail = string.Join('\n', lines.TakeLast(6)).Trim();
                if (tail.Length > 600) tail = tail[^600..];
                throw new InvalidDataException("模组构建未完成，请核对模组是否适配当前游戏版本。\n" + tail);
            }

            if (!warm && bflCache is not null && File.Exists(runCache))
            {
                try
                {
                    var tmpCache = bflCache + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    File.Copy(runCache, tmpCache, overwrite: true);
                    File.WriteAllText(tmpCache + ".sha256", Sha256File(tmpCache));
                    File.Move(tmpCache, bflCache, overwrite: true);
                    File.Move(tmpCache + ".sha256", bflCache + ".sha256", overwrite: true);
                }
                catch
                {
                    // 缓存写失败不影响已生成的方案
                }
            }
        }
        finally
        {
            try { DeleteDirSafe(runDir); } catch { /* 尽力清理 */ }
        }
    }

    private static string? GetWarmCachePath(string gameDir)
    {
        try
        {
            string p = Path.Combine(gameDir, "Patch", "layout.toc");
            string d = Path.Combine(gameDir, "Data", "layout.toc");
            if (!File.Exists(p) || !File.Exists(d)) return null;
            string pHash = Sha256File(p)[..16].ToUpperInvariant();
            string dHash = Sha256File(d)[..16].ToUpperInvariant();
            return Path.Combine(ToolsRoot, $"bf1-{pHash}-{dHash}.cache");
        }
        catch
        {
            return null;
        }
    }

    private static bool TryCopyValidCache(string cacheFile, string dest)
    {
        try
        {
            string shaFile = cacheFile + ".sha256";
            if (!File.Exists(cacheFile) || !File.Exists(shaFile)) return false;
            var fi = new FileInfo(shaFile);
            if (fi.Length == 0 || fi.Length > 128) return false;
            string expected = File.ReadAllText(shaFile).Trim().ToUpperInvariant();
            string actual = Sha256File(cacheFile).ToUpperInvariant();
            if (!string.Equals(expected, actual, StringComparison.Ordinal)) return false;
            File.Copy(cacheFile, dest, overwrite: true);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static async Task ExtractBuilderResourceAsync(string dest, CancellationToken ct)
    {
        var asm = Assembly.GetExecutingAssembly();
        const string resourceName = "BFL.Bf1ModBuilder.BFL.ModBuilder.exe";
        await using var input = asm.GetManifestResourceStream(resourceName)
            ?? throw new FileNotFoundException("BFL 内嵌模组构建器缺失。");
        await using var output = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None);
        await input.CopyToAsync(output, ct);
    }

    internal static string Sha256File(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var sha = SHA256.Create();
        return BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "", StringComparison.Ordinal);
    }

    internal static void DeleteDirSafe(string dir)
    {
        if (!Directory.Exists(dir)) return;
        var info = new DirectoryInfo(dir);
        // 绝不进入 Junction / 符号链接内部删除，保护游戏本体资源
        if ((info.Attributes & FileAttributes.ReparsePoint) == 0)
        {
            foreach (var entry in info.EnumerateFileSystemInfos())
            {
                if (entry is DirectoryInfo subDir) DeleteDirSafe(subDir.FullName);
                else entry.Delete();
            }
        }
        Directory.Delete(dir, false);
    }
}
