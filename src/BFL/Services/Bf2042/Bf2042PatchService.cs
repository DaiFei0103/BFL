using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace BFL.Services.Bf2042;

/// <summary>
/// 战地 2042 离线补丁一键部署 / 卸载服务（对应补丁说明 1~6 步）。
/// 严格不覆盖正版 BF2042.exe 与 Data/Patch（补丁主程序文件名本身独立），
/// 所有写入游戏目录的文件先备份再落盘，卸载按 manifest 精确回滚。
/// </summary>
public static class Bf2042PatchService
{
    public const string PatchExeName = "BF2042_NO_EA_DRM.exe";
    public const string RetailExeName = "BF2042.exe";
    public const string DefaultApiHost = "127.0.0.1";
    public const int DefaultApiPort = 20721;
    public const string BlockEaAppClientPath = @"C:\Windows\System32\sdiagnhost.exe";

    private const string OriginRegSubKey = @"SOFTWARE\WOW6432Node\Origin";
    private const string OriginRegKeyPathFull = @"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Origin";

    private static readonly string[] FallbackPatchFiles =
    [
        "2042LSX.dll", "BF2042Controller.exe", PatchExeName, "Config.txt", "Win32Game.cfg",
        "_FUCK_EA_App.reg", "_README.txt", "_说明.txt", "dinput8.dll", "dinput8_org.dll",
    ];

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    // ---------------- 路径 ----------------

    public static string StoreDir => BflDataPaths.GameRoot(Models.GameFamily.BF2042);
    public static string ActiveManifestPath => Path.Combine(StoreDir, "patch-install.json");
    public static string BackupRootDir => Path.Combine(StoreDir, "PatchBackups");

    public static string? ResolveGameDir(string? preferredGameExe = null)
    {
        if (!string.IsNullOrWhiteSpace(preferredGameExe) && File.Exists(preferredGameExe))
            return Path.GetDirectoryName(Path.GetFullPath(preferredGameExe));

        foreach (string candidate in VersionScanner.ScanGameCandidates(Models.GameFamily.BF2042))
        {
            if (File.Exists(candidate)) return Path.GetDirectoryName(candidate);
        }

        string fallback = Path.Combine("D:", "Steam", "steamapps", "common", "Battlefield 2042");
        return File.Exists(Path.Combine(fallback, RetailExeName)) ? fallback : null;
    }

    static Bf2042PatchService()
    {
        // 注册 GBK/CP936 支持，用于打开未设 UTF-8 标志位的中文 Windows zip 包
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    private static ZipArchive OpenZipRead(FileStream fs)
    {
        // entryNameEncoding 仅作用于未设置 UTF-8 标志位的条目；带 UTF-8 标志位的条目仍按 UTF-8 解。
        return new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: false, entryNameEncoding: Encoding.GetEncoding(936));
    }

    // ---------------- 补丁压缩包识别 ----------------

    public static Bf2042PackageInfo InspectPackage(string zipPath)
    {
        var info = new FileInfo(zipPath);
        if (!info.Exists) throw new FileNotFoundException("找不到补丁压缩包。", zipPath);
        if (!zipPath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("请选择 .zip 格式的离线补丁压缩包。");

        using var fs = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var zip = OpenZipRead(fs);

        // 找主程序 BF2042_NO_EA_DRM.exe 所在目录作为补丁根前缀（兼容平铺或套一层文件夹）
        string? prefix = null;
        int bestDepth = int.MaxValue;
        foreach (var entry in zip.Entries)
        {
            if (entry.Length == 0 && entry.FullName.EndsWith("/", StringComparison.Ordinal)) continue;
            string full = entry.FullName.Replace('\\', '/');
            if (full.EndsWith("/" + PatchExeName, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(full, PatchExeName, StringComparison.OrdinalIgnoreCase))
            {
                int slash = full.LastIndexOf('/');
                int depth = slash < 0 ? 0 : full[..slash].Count(c => c == '/');
                if (depth < bestDepth)
                {
                    bestDepth = depth;
                    prefix = slash < 0 ? "" : full[..(slash + 1)];
                }
            }
        }

        var relFiles = new List<string>();
        var rootNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string readmeVersion = "";
        string? prefixResolved = prefix;

        if (prefixResolved is not null)
        {
            foreach (var entry in zip.Entries)
            {
                string full = entry.FullName.Replace('\\', '/');
                if (entry.Name.Length == 0 || !full.StartsWith(prefixResolved, StringComparison.OrdinalIgnoreCase))
                    continue;
                string rel = full[prefixResolved.Length..].Normalize(NormalizationForm.FormC);
                if (string.IsNullOrWhiteSpace(rel) || rel.EndsWith('/')) continue;
                relFiles.Add(rel);
                if (!rel.Contains('/')) rootNames.Add(rel);

                if (string.Equals(rel, "_README.txt", StringComparison.OrdinalIgnoreCase) && readmeVersion.Length == 0)
                    readmeVersion = ExtractVersionFromAsciiBytes(entry);
            }
        }

        return new Bf2042PackageInfo(
            Path.GetFullPath(zipPath),
            info.Name,
            info.Length,
            prefixResolved ?? "",
            relFiles.Count,
            relFiles,
            rootNames.Contains(PatchExeName),
            rootNames.Contains("dinput8.dll"),
            rootNames.Contains("2042LSX.dll"),
            rootNames.Contains("BF2042Controller.exe"),
            rootNames.Contains("Config.txt"),
            rootNames.Contains("Win32Game.cfg"),
            rootNames.Contains("_FUCK_EA_App.reg"),
            string.IsNullOrEmpty(readmeVersion) ? "1.0.381.35619" : readmeVersion);
    }

    /// <summary>自动搜索本地常见位置（G:\bfBot、桌面、下载）中的 2042 离线补丁 zip。</summary>
    public static IReadOnlyList<Bf2042PackageInfo> DiscoverPackages()
    {
        var dirs = new List<string>();
        if (Directory.Exists(@"G:\bfBot"))
        {
            dirs.Add(@"G:\bfBot");
            try
            {
                foreach (string sub in Directory.GetDirectories(@"G:\bfBot")) dirs.Add(sub);
            }
            catch { /* 忽略 */ }
        }
        string desktop = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
        string downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        if (Directory.Exists(desktop)) dirs.Add(desktop);
        if (Directory.Exists(downloads)) dirs.Add(downloads);

        var zips = new List<string>();
        foreach (string dir in dirs.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                zips.AddRange(Directory.GetFiles(dir, "*.zip", SearchOption.TopDirectoryOnly));
            }
            catch { /* 无权限目录跳过 */ }
        }

        var found = new List<Bf2042PackageInfo>();
        foreach (string zip in zips
                     .Where(z => Path.GetFileName(z).Contains("2042", StringComparison.OrdinalIgnoreCase))
                     .OrderByDescending(z => { try { return File.GetLastWriteTime(z); } catch { return DateTime.MinValue; } })
                     .Take(25))
        {
            try
            {
                var pkg = InspectPackage(zip);
                if (pkg.IsValidPatch) found.Add(pkg);
            }
            catch { /* 非有效补丁包或损坏 zip 跳过 */ }
        }
        return found;
    }

    private static string ExtractVersionFromAsciiBytes(ZipArchiveEntry entry)
    {
        try
        {
            using var s = entry.Open();
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            string ascii = Encoding.ASCII.GetString(ms.ToArray());
            var m = Regex.Match(ascii, @"1\.0\.\d+\.\d+");
            return m.Success ? m.Value : "";
        }
        catch { return ""; }
    }

    // ---------------- 状态读取 ----------------

    public static Bf2042InstallManifest? LoadManifest()
    {
        try
        {
            if (!File.Exists(ActiveManifestPath)) return null;
            var m = JsonSerializer.Deserialize<Bf2042InstallManifest>(File.ReadAllText(ActiveManifestPath, Encoding.UTF8));
            if (m is null || string.IsNullOrWhiteSpace(m.GameDir)) return null;
            return m;
        }
        catch { return null; }
    }

    public static string? ReadClientPathRegistry()
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = baseKey.OpenSubKey(OriginRegSubKey, writable: false);
            return key?.GetValue("ClientPath") as string;
        }
        catch { return null; }
    }

    public static async Task<Bf2042PatchStatus> InspectStatusAsync(string? gameDir, int apiPort = DefaultApiPort)
    {
        string dir = gameDir ?? "";
        string? manifestGameDir = LoadManifest()?.GameDir;
        bool hasManifestForDir = LoadManifest() is { } m &&
            string.Equals(Path.GetFullPath(m.GameDir), Path.GetFullPath(dir.Length > 0 ? dir : m.GameDir), StringComparison.OrdinalIgnoreCase);

        string patchExe = Path.Combine(dir, PatchExeName);
        string retailExe = Path.Combine(dir, RetailExeName);
        string? clientPath = ReadClientPathRegistry();
        bool regActive = string.Equals(clientPath?.Trim(), BlockEaAppClientPath, StringComparison.OrdinalIgnoreCase);
        bool apiOnline = await ProbeApiAsync(apiPort).ConfigureAwait(false);

        string stateText, detail;
        if (hasManifestForDir)
        {
            stateText = "已安装离线补丁（BFL 管理，可一键卸载回正版）";
            detail = $"安装记录指向：{dir}；卸载将恢复被覆盖原件并清除新增补丁文件。";
        }
        else if (Directory.Exists(dir) && File.Exists(patchExe))
        {
            stateText = "已检测到离线补丁文件（无 BFL 安装记录 / 可能为手动安装）";
            detail = "卸载将按补丁标准文件清单删除补丁文件（无 BFL 备份时不会触碰其它文件）。";
        }
        else if (manifestGameDir is not null)
        {
            stateText = "当前目录未安装离线补丁";
            detail = $"注意：存在指向另一目录的安装记录：{manifestGameDir}。";
        }
        else
        {
            stateText = "未安装离线补丁（官方正版状态）";
            detail = "游戏目录干净，可直接从平台或 BFL 正版方式启动。";
        }

        return new Bf2042PatchStatus
        {
            GameDir = dir,
            GameExePath = retailExe,
            GameVersion = GetFileVersionSafe(retailExe),
            PatchExePath = patchExe,
            PatchExeVersion = File.Exists(patchExe) ? GetFileVersionSafe(patchExe) : "-",
            PatchExePresent = File.Exists(patchExe),
            ControllerPresent = File.Exists(Path.Combine(dir, "BF2042Controller.exe")),
            HasBflManifest = hasManifestForDir,
            ManifestGameDir = manifestGameDir ?? "",
            InstalledStateText = stateText,
            InstalledDetailText = detail,
            CurrentClientPath = clientPath,
            RegistryBlockActive = regActive,
            RegistryText = regActive ? "已生效（EA App 启动将被拦截）" : "未生效或已被 EA App 覆盖",
            ApiOnline = apiOnline,
            ApiPort = apiPort,
        };
    }

    private static string GetFileVersionSafe(string path)
    {
        try
        {
            if (!File.Exists(path)) return "-";
            string? v = FileVersionInfo.GetVersionInfo(path).FileVersion;
            return string.IsNullOrWhiteSpace(v) ? "未读取到版本号" : v.Replace(",", ".").Replace(" ", "");
        }
        catch { return "-"; }
    }

    public static async Task<bool> ProbeApiAsync(int port = DefaultApiPort, int timeoutMs = 700)
    {
        try
        {
            using var client = new TcpClient();
            Task connect = client.ConnectAsync(DefaultApiHost, port);
            Task finished = await Task.WhenAny(connect, Task.Delay(timeoutMs)).ConfigureAwait(false);
            return ReferenceEquals(finished, connect) && client.Connected;
        }
        catch { return false; }
    }

    // ---------------- Config.txt 与 Win32Game.cfg 读取 / 合并 ----------------

    public static Bf2042ConfigValues ReadConfigFromGameDir(string gameDir)
    {
        string cfg = Path.Combine(gameDir, "Config.txt");
        if (!File.Exists(cfg)) return new Bf2042ConfigValues { EaEmail = "", EaPassword = "", PlayerName = "" };
        return ParseConfigText(File.ReadAllText(cfg, Encoding.UTF8));
    }

    private static Bf2042ConfigValues ParseConfigText(string text)
    {
        var v = new Bf2042ConfigValues { ServerFrequency = 45, DisablePreRound = true, NoInteractivityTimeout = "0" };
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim();
            int eq = line.IndexOf('=');
            if (eq <= 0) continue;
            string key = line[..eq].Trim();
            string val = line[(eq + 1)..].Trim();
            if (key.Equals("EA_email", StringComparison.OrdinalIgnoreCase)) v.EaEmail = val;
            else if (key.Equals("EA_password", StringComparison.OrdinalIgnoreCase)) v.EaPassword = val;
            else if (key.Equals("player_name", StringComparison.OrdinalIgnoreCase)) v.PlayerName = val;
        }
        return v;
    }

    public static void WriteConfigFiles(string gameDir, Bf2042ConfigValues values)
    {
        // 1) Config.txt：仅覆盖非空输入项，保留未知键与原文件其它内容，日志绝不记录密码
        string cfgPath = Path.Combine(gameDir, "Config.txt");
        var lines = File.Exists(cfgPath)
            ? new List<string>(File.ReadAllLines(cfgPath, Encoding.UTF8))
            : new List<string>();

        var updates = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(values.EaEmail)) updates["EA_email"] = values.EaEmail.Trim();
        if (!string.IsNullOrWhiteSpace(values.EaPassword)) updates["EA_password"] = values.EaPassword.Trim();
        if (!string.IsNullOrWhiteSpace(values.PlayerName)) updates["player_name"] = values.PlayerName.Trim();

        var written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < lines.Count; i++)
        {
            string t = lines[i].Trim();
            if (t.StartsWith('#') || t.StartsWith(';')) continue;
            int eq = t.IndexOf('=');
            if (eq <= 0) continue;
            string key = t[..eq].Trim();
            if (updates.TryGetValue(key, out string? newVal))
            {
                lines[i] = $"{key}={newVal}";
                written.Add(key);
            }
        }
        foreach (var (k, v) in updates)
        {
            if (!written.Contains(k)) lines.Add($"{k}={v}");
        }
        if (lines.Count == 0) lines.Add($"player_name=BFL_Player");
        File.WriteAllText(cfgPath, string.Join("\r\n", lines) + "\r\n", new UTF8Encoding(false));

        // 2) Win32Game.cfg：三项核心参数可控，保留其它非注释自定义行
        string wcfgPath = Path.Combine(gameDir, "Win32Game.cfg");
        var extraLines = new List<string>();
        if (File.Exists(wcfgPath))
        {
            foreach (string raw in File.ReadAllLines(wcfgPath, Encoding.UTF8))
            {
                string t = raw.Trim();
                if (t.Length == 0 || t.StartsWith('#')) continue;
                if (t.Contains("ServerFrequency", StringComparison.OrdinalIgnoreCase) ||
                    t.Contains("DisablePreRound", StringComparison.OrdinalIgnoreCase) ||
                    t.Contains("NoInteractivityTimeoutTime", StringComparison.OrdinalIgnoreCase))
                    continue;
                extraLines.Add(raw);
            }
        }

        int freq = Math.Clamp(values.ServerFrequency <= 0 ? 45 : values.ServerFrequency, 15, 60); // 作者说明 >60Hz bot 不动
        string noInt = string.IsNullOrWhiteSpace(values.NoInteractivityTimeout) ? "0" : values.NoInteractivityTimeout.Trim();
        if (!Regex.IsMatch(noInt, @"^\d+$")) noInt = "0";

        var wlines = new List<string>
        {
            "# 由 BFL 管理的 2042 离线服务器参数",
            "#服务器刷新率（不超过 60，高于 60 人机可能不动）",
            $"-ServerFrequency {freq}",
            "#是否关闭回合准备（true 关闭；关闭后才能突破 19 人机限制）",
            $"-LicenseeGame.DisablePreRound {(values.DisablePreRound ? "true" : "false")}",
            "#挂机时间（0 为不踢挂机）",
            $"-BFServer.NoInteractivityTimeoutTime {noInt}",
        };
        wlines.AddRange(extraLines);
        File.WriteAllText(wcfgPath, string.Join("\r\n", wlines) + "\r\n", new UTF8Encoding(false));
    }

    // ---------------- 安装（说明 1~4 步） ----------------

    public static async Task<Bf2042OperationResult> InstallAsync(
        Bf2042InstallOptions options, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        return await Task.Run(() => InstallCore(options, progress, ct), ct).ConfigureAwait(false);
    }

    private static Bf2042OperationResult InstallCore(Bf2042InstallOptions options, IProgress<string>? progress, CancellationToken ct)
    {
        var result = new Bf2042OperationResult();
        string gameDir = Path.GetFullPath(options.GameDir);
        if (!Directory.Exists(gameDir)) throw new InvalidOperationException($"游戏目录不存在：{gameDir}");
        if (!File.Exists(Path.Combine(gameDir, RetailExeName)))
            throw new InvalidOperationException($"在 {gameDir} 下没有找到官方主程序 {RetailExeName}，请确认选的是 2042 安装目录。");

        EnsureGameNotRunning();

        var pkg = InspectPackage(options.ZipPath);
        if (!pkg.IsValidPatch)
            throw new InvalidOperationException("所选压缩包未通过校验：未同时包含 BF2042_NO_EA_DRM.exe 与注入组件（dinput8.dll / 2042LSX.dll）。");

        Directory.CreateDirectory(StoreDir);
        string installId = DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_" + Guid.NewGuid().ToString("N")[..6];
        string newBackupFilesDir = Path.Combine(BackupRootDir, installId, "files");
        Directory.CreateDirectory(newBackupFilesDir);

        var oldManifest = LoadManifest();
        bool sameDirManifest = oldManifest is not null &&
            string.Equals(Path.GetFullPath(oldManifest.GameDir), gameDir, StringComparison.OrdinalIgnoreCase);
        if (oldManifest is not null && !sameDirManifest)
        {
            throw new InvalidOperationException(
                $"检测到另一份尚未卸载的安装记录（目录 {oldManifest.GameDir}）。为避免备份混乱，请先在原目录卸载或确认处理后再装新目录。");
        }

        string? originalClientPath = sameDirManifest ? oldManifest!.OriginalClientPath : ReadClientPathRegistry();

        // 解压覆盖前记录磁盘已有账号，防止重复安装时 zip 默认 Config.txt 占位符把已保存账号冲掉
        Bf2042ConfigValues? beforeDiskCfg = null;
        string preConfigPath = Path.Combine(gameDir, "Config.txt");
        if (File.Exists(preConfigPath))
            beforeDiskCfg = ParseConfigText(File.ReadAllText(preConfigPath, Encoding.UTF8));

        progress?.Report($"正在解压覆盖补丁文件（共 {pkg.FileCount} 项，含主程序约 285 MB）…");
        var manifest = new Bf2042InstallManifest
        {
            Id = installId,
            InstalledAt = DateTimeOffset.Now,
            GameDir = gameDir,
            SourceZip = pkg.ZipPath,
            BackupDir = Path.Combine(BackupRootDir, installId),
            OriginalClientPath = originalClientPath,
            RegistryApplied = sameDirManifest && oldManifest!.RegistryApplied,
        };

        int index = 0;
        using (var fs = new FileStream(pkg.ZipPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        using (var zip = OpenZipRead(fs))
        {
            foreach (var entry in zip.Entries)
            {
                ct.ThrowIfCancellationRequested();
                if (entry.Name.Length == 0) continue; // 目录条目
                string full = entry.FullName.Replace('\\', '/');
                if (!full.StartsWith(pkg.Prefix, StringComparison.OrdinalIgnoreCase)) continue;
                string rel = full[pkg.Prefix.Length..].Normalize(NormalizationForm.FormC);
                if (string.IsNullOrWhiteSpace(rel)) continue;

                string dest = GetSafeTargetPath(gameDir, rel);
                string relNorm = rel.Replace('\\', '/');
                bool existedOnDisk = File.Exists(dest);

                // 备份策略：以「最初官方目录是否存在该文件」为准，绝不把上一版解压进去的补丁文件当成官方原件备份
                bool wasAddedInPreviousInstall = sameDirManifest &&
                    oldManifest!.AddedFiles.Any(a => string.Equals(a.Replace('\\', '/'), relNorm, StringComparison.OrdinalIgnoreCase));

                if (wasAddedInPreviousInstall || !existedOnDisk)
                {
                    manifest.AddedFiles.Add(relNorm);
                }
                else if (sameDirManifest &&
                         oldManifest!.OverwrittenBackups.TryGetValue(relNorm, out string? prevBackup) &&
                         File.Exists(prevBackup))
                {
                    // 沿用最初的官方原件备份（复制进本次备份目录，避免旧目录清理影响）
                    string localBackup = Path.Combine(newBackupFilesDir, relNorm.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(localBackup)!);
                    File.Copy(prevBackup, localBackup, overwrite: true);
                    manifest.OverwrittenBackups[relNorm] = localBackup;
                }
                else
                {
                    // 首次覆盖官方已有文件：备份当前磁盘上的官方原件
                    string localBackup = Path.Combine(newBackupFilesDir, relNorm.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(localBackup)!);
                    if ((File.GetAttributes(dest) & FileAttributes.ReadOnly) != 0)
                        File.SetAttributes(dest, FileAttributes.Normal);
                    File.Copy(dest, localBackup, overwrite: true);
                    manifest.OverwrittenBackups[relNorm] = localBackup;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                string tmp = dest + ".bfltmp";
                using (var es = entry.Open())
                using (var os = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    es.CopyTo(os);
                }
                if (File.Exists(dest) && (File.GetAttributes(dest) & FileAttributes.ReadOnly) != 0)
                    File.SetAttributes(dest, FileAttributes.Normal);
                File.Move(tmp, dest, overwrite: true);
                index++;
            }
        }

        result.Steps.Add($"1. 解压覆盖完成（写入 {index} 个文件到游戏目录；未触碰 BF2042.exe 与 Data/Patch）");
        progress?.Report("正在写入 Config.txt 与 Win32Game.cfg…");

        // 账号合并优先级：表单新填非空值 > 磁盘原有非占位账号 > zip 默认配置
        var effectiveConfig = options.Config.Clone();
        effectiveConfig.EaEmail = PickAccountValue(options.Config.EaEmail, beforeDiskCfg?.EaEmail, "YOUR_EA_MAIL");
        effectiveConfig.EaPassword = PickAccountValue(options.Config.EaPassword, beforeDiskCfg?.EaPassword, "YOUR_EA_PASSWORD");
        effectiveConfig.PlayerName = PickAccountValue(options.Config.PlayerName, beforeDiskCfg?.PlayerName, "");
        WriteConfigFiles(gameDir, effectiveConfig);
        result.Steps.Add("2. 已写入 Config.txt 账号/玩家名（密码仅保存在游戏目录该文件内）");
        result.Steps.Add($"3. 已写入 Win32Game.cfg（刷新率 {Math.Clamp(effectiveConfig.ServerFrequency, 15, 60)}Hz / 关闭回合准备={(effectiveConfig.DisablePreRound ? "开" : "关")}）");

        if (options.ApplyRegistry)
        {
            progress?.Report("正在请求管理员权限导入防 EA App 注册表（请在 UAC 弹窗点“是”）…");
            bool ok = TryImportClientPathRegistry(out string regMsg);
            if (ok)
            {
                manifest.RegistryApplied = true;
                result.Steps.Add("4. 已导入防 EA App 注册表（ClientPath 已指向 sdiagnhost.exe）");
            }
            else
            {
                result.Warnings.Add($"4. 防 EA App 注册表未写入：{regMsg}（补丁文件已全部就位；若启动弹出 EA App，可点面板上的「修复防 EA App 注册表」重试）");
            }
        }

        // 保存最新可卸载清单（若覆盖了旧安装，清理旧空备份目录壳，但旧原始备份文件已在上方复制进新目录）
        File.WriteAllText(ActiveManifestPath, JsonSerializer.Serialize(manifest, JsonOptions), new UTF8Encoding(false));

        var finalCfg = ReadConfigFromGameDir(gameDir);
        result.PasswordLooksPlaceholder =
            string.Equals(finalCfg.EaEmail, "YOUR_EA_MAIL", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(finalCfg.EaEmail) ||
            string.Equals(finalCfg.EaPassword, "YOUR_EA_PASSWORD", StringComparison.OrdinalIgnoreCase);

        result.Success = result.Warnings.Count == 0;
        result.Message = result.PasswordLooksPlaceholder
            ? "补丁部署已完成。注意 Config.txt 中仍是默认 EA 账号占位，请先填好账号密码再启动（首次取 Denuvo token 需联网）。"
            : (result.Success ? "补丁部署完成（说明第 1~4 步已执行），可直接启动离线补丁版游戏（第 5 步）。" : "补丁文件已部署，但部分步骤未完成，请查看下方说明。");
        progress?.Report(result.Message);
        return result;
    }

    private static string PickAccountValue(string formValue, string? beforeValue, string placeholder)
    {
        if (!string.IsNullOrWhiteSpace(formValue)) return formValue.Trim();
        if (!string.IsNullOrWhiteSpace(beforeValue) &&
            !string.Equals(beforeValue.Trim(), placeholder, StringComparison.OrdinalIgnoreCase))
            return beforeValue.Trim();
        return ""; // 空值交给 WriteConfigFiles 保留当前文件原行
    }

    private static string GetSafeTargetPath(string gameDir, string relativePath)
    {
        string rel = relativePath.Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
        if (rel.Contains("..", StringComparison.Ordinal) || Path.IsPathRooted(rel))
            throw new InvalidOperationException($"压缩包内含非法路径：{relativePath}");
        string root = Path.GetFullPath(gameDir);
        string full = Path.GetFullPath(Path.Combine(root, rel));
        if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"压缩包内路径越界：{relativePath}");
        return full;
    }

    private static void EnsureGameNotRunning()
    {
        foreach (string name in new[] { "BF2042", "BF2042_NO_EA_DRM", "BF2042Trial" })
        {
            var ps = Process.GetProcessesByName(name);
            try
            {
                if (ps.Length > 0)
                    throw new InvalidOperationException($"检测到 {name}.exe 正在运行。请先退出游戏再执行此操作，避免文件占用或覆盖失败。");
            }
            finally
            {
                foreach (var p in ps) p.Dispose();
            }
        }
    }

    // ---------------- 注册表导入 / 恢复 ----------------

    private static bool TryImportClientPathRegistry(out string message)
    {
        string regContent =
            "Windows Registry Editor Version 5.00\r\n\r\n" +
            $"[{OriginRegKeyPathFull}]\r\n" +
            $"\"ClientPath\"=\"{EscapeRegString(BlockEaAppClientPath)}\"\r\n";
        return RunElevatedRegImport(regContent, out message);
    }

    public static async Task<Bf2042OperationResult> RepairRegistryAsync(IProgress<string>? progress = null)
    {
        var r = new Bf2042OperationResult();
        return await Task.Run(() =>
        {
            string before = ReadClientPathRegistry() ?? "";
            progress?.Report("正在请求管理员权限写入防 EA App 注册表…");
            if (TryImportClientPathRegistry(out string msg))
            {
                // 同步更新 manifest：若原值不是拦截值且之前未记录原值，记录下来以便卸载还原
                var m = LoadManifest();
                if (m is not null && !string.IsNullOrWhiteSpace(before) &&
                    !string.Equals(before.Trim(), BlockEaAppClientPath, StringComparison.OrdinalIgnoreCase))
                {
                    if (string.IsNullOrEmpty(m.OriginalClientPath)) m.OriginalClientPath = before;
                }
                if (m is not null)
                {
                    m.RegistryApplied = true;
                    File.WriteAllText(ActiveManifestPath, JsonSerializer.Serialize(m, JsonOptions), new UTF8Encoding(false));
                }
                r.Success = true;
                r.Message = "已重新导入防 EA App 注册表（ClientPath 已指向 sdiagnhost.exe）。";
            }
            else
            {
                r.Success = false;
                r.Message = $"注册表写入未完成：{msg}";
            }
            return r;
        }).ConfigureAwait(false);
    }

    private static string EscapeRegString(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"");

    private static bool RunElevatedRegImport(string content, out string message)
    {
        string tmp = Path.Combine(Path.GetTempPath(), $"bfl-2042-reg-{Guid.NewGuid():N}.reg");
        try
        {
            // 纯 ASCII 内容用 ASCII 编码写入，避免 reg.exe 对 UTF-8 无 BOM 的中文代码页误判
            File.WriteAllText(tmp, content, Encoding.ASCII);
            var psi = new ProcessStartInfo
            {
                FileName = "reg.exe",
                Arguments = $"import \"{tmp}\"",
                UseShellExecute = true,
                Verb = "runas",
            };
            using var p = Process.Start(psi);
            if (p is null)
            {
                message = "无法启动 reg.exe 导入进程。";
                return false;
            }
            if (!p.WaitForExit(120000))
            {
                try { p.Kill(); } catch { /* 忽略 */ }
                message = "导入注册表超时。";
                return false;
            }
            if (p.ExitCode != 0)
            {
                message = $"reg.exe 返回退出码 {p.ExitCode}。";
                return false;
            }
            message = "ok";
            return true;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            message = "你在 UAC 弹窗中选择了取消，未授予管理员权限。";
            return false;
        }
        catch (Exception ex)
        {
            message = ex.Message;
            return false;
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* 忽略临时文件清理失败 */ }
        }
    }

    // ---------------- 卸载（回到官方正版） ----------------

    public static async Task<Bf2042OperationResult> UninstallAsync(
        string gameDir, bool forceWithoutManifest = false, bool restoreRegistry = true,
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        return await Task.Run(() => UninstallCore(gameDir, forceWithoutManifest, restoreRegistry, progress, ct), ct)
            .ConfigureAwait(false);
    }

    private static Bf2042OperationResult UninstallCore(
        string gameDirRaw, bool forceWithoutManifest, bool restoreRegistry,
        IProgress<string>? progress, CancellationToken ct)
    {
        string gameDir = Path.GetFullPath(gameDirRaw);
        if (!Directory.Exists(gameDir)) throw new InvalidOperationException($"游戏目录不存在：{gameDir}");
        EnsureGameNotRunning();

        var result = new Bf2042OperationResult();
        var manifest = LoadManifest();
        bool manifestMatches = manifest is not null &&
            string.Equals(Path.GetFullPath(manifest.GameDir), gameDir, StringComparison.OrdinalIgnoreCase);

        if (!manifestMatches && !forceWithoutManifest)
            throw new InvalidOperationException("当前目录没有匹配的 BFL 安装记录（可能是手动安装的补丁）。");

        int removed = 0, restored = 0;
        var failedFiles = new List<string>();

        if (manifestMatches)
        {
            // 1) 恢复被覆盖的原文件
            progress?.Report("正在恢复被覆盖的原始文件…");
            foreach (var (relNorm, backupPath) in manifest!.OverwrittenBackups)
            {
                ct.ThrowIfCancellationRequested();
                string dest = GetSafeTargetPath(gameDir, relNorm);
                try
                {
                    if (File.Exists(backupPath))
                    {
                        if (File.Exists(dest) && (File.GetAttributes(dest) & FileAttributes.ReadOnly) != 0)
                            File.SetAttributes(dest, FileAttributes.Normal);
                        File.Copy(backupPath, dest, overwrite: true);
                        restored++;
                    }
                    else
                    {
                        result.Warnings.Add($"原件备份缺失，未能恢复：{relNorm}");
                    }
                }
                catch (Exception ex)
                {
                    failedFiles.Add(relNorm);
                    result.Warnings.Add($"恢复失败 {relNorm}：{ex.Message}");
                }
            }

            // 2) 删除本次新增的文件（严格只删 manifest.AddedFiles 记录的文件，绝不碰其它文件）
            progress?.Report("正在删除新增的补丁文件…");
            foreach (string relNorm in manifest.AddedFiles)
            {
                ct.ThrowIfCancellationRequested();
                string dest = GetSafeTargetPath(gameDir, relNorm);
                try
                {
                    if (File.Exists(dest))
                    {
                        File.Delete(dest);
                        removed++;
                    }
                }
                catch (Exception ex)
                {
                    failedFiles.Add(relNorm);
                    result.Warnings.Add($"删除失败 {relNorm}：{ex.Message}");
                }
            }

            // 归档 manifest，避免重复卸载误删已恢复的文件
            string archiveDir = Path.Combine(BackupRootDir, "archived-manifests");
            Directory.CreateDirectory(archiveDir);
            string archivePath = Path.Combine(archiveDir, $"manifest-{manifest.Id}-{DateTime.Now:yyyyMMddHHmmss}.json");
            File.Move(ActiveManifestPath, archivePath, overwrite: true);

            // 只清理已清空的备份空目录壳；历史备份原件仍留在 PatchBackups 里供用户保险查验
            TryDeleteEmptyDirsOnly(manifest.BackupDir);
            result.Steps.Add($"已恢复 {restored} 个原文件、清除 {removed} 个新增补丁文件");
        }
        else
        {
            progress?.Report("无 BFL 备份记录，按补丁标准文件清单删除…");
            foreach (string name in FallbackPatchFiles)
            {
                string dest = Path.Combine(gameDir, name);
                try
                {
                    if (File.Exists(dest)) { File.Delete(dest); removed++; }
                }
                catch (Exception ex)
                {
                    result.Warnings.Add($"删除失败 {name}：{ex.Message}");
                }
            }
            result.Steps.Add($"已删除 {removed} 个补丁文件（无 BFL 备份模式）");
        }

        if (restoreRegistry)
        {
            string? current = ReadClientPathRegistry();
            bool stillOurValue = string.Equals(current?.Trim(), BlockEaAppClientPath, StringComparison.OrdinalIgnoreCase);
            if (stillOurValue && (manifestMatches && manifest!.RegistryApplied || !manifestMatches && forceWithoutManifest))
            {
                progress?.Report("正在恢复注册表…");
                string regContent;
                if (manifestMatches && !string.IsNullOrWhiteSpace(manifest!.OriginalClientPath))
                {
                    regContent =
                        "Windows Registry Editor Version 5.00\r\n\r\n" +
                        $"[{OriginRegKeyPathFull}]\r\n" +
                        $"\"ClientPath\"=\"{EscapeRegString(manifest.OriginalClientPath!)}\"\r\n";
                }
                else
                {
                    // 原本没有该值 → 删除 ClientPath 值
                    regContent =
                        "Windows Registry Editor Version 5.00\r\n\r\n" +
                        $"[{OriginRegKeyPathFull}]\r\n" +
                        "\"ClientPath\"=-\r\n";
                }

                if (RunElevatedRegImport(regContent, out string regMsg))
                    result.Steps.Add("已还原防 EA App 注册表项（回到安装前状态）");
                else
                    result.Warnings.Add($"补丁文件已清理，但注册表还原未完成：{regMsg}");
            }
            else if (stillOurValue && manifestMatches && !manifest!.RegistryApplied)
            {
                result.Steps.Add("注册表当前并非由本次安装写入，保持现状未改动");
            }
            else
            {
                result.Steps.Add("注册表当前值非防 EA App 拦截值（可能已被 EA App 改回），保持现状未改动");
            }
        }

        result.Success = result.Warnings.Count == 0;
        result.Message = result.Success
            ? "已卸载离线补丁并恢复官方正版文件。原版 BF2042.exe 与 Data/Patch 全程未被动过，可直接正常启动。"
            : "卸载已基本完成，但有少量文件或注册表项需要留意（详见下方）。";
        progress?.Report(result.Message);
        return result;
    }

    private static void TryDeleteEmptyDirsOnly(string root)
    {
        try
        {
            if (!Directory.Exists(root)) return;
            foreach (string sub in Directory.GetDirectories(root)) TryDeleteEmptyDirsOnly(sub);
            if (!Directory.EnumerateFileSystemEntries(root).Any()) Directory.Delete(root);
        }
        catch { /* 非空或占用则保留 */ }
    }

    // ---------------- 启动（说明第 5、6 步） ----------------

    public static void LaunchPatchGame(string gameDir)
    {
        string exe = Path.Combine(gameDir, PatchExeName);
        if (!File.Exists(exe)) throw new FileNotFoundException($"未找到 {PatchExeName}，请先部署补丁。", exe);
        EnsureGameNotRunning();
        Process.Start(new ProcessStartInfo
        {
            FileName = exe,
            WorkingDirectory = gameDir,
            UseShellExecute = true,
        });
    }

    public static void LaunchOfficialController(string gameDir)
    {
        string exe = Path.Combine(gameDir, "BF2042Controller.exe");
        if (!File.Exists(exe)) throw new FileNotFoundException("未找到官方控制器 BF2042Controller.exe（补丁包未包含或未部署）。", exe);
        Process.Start(new ProcessStartInfo
        {
            FileName = exe,
            WorkingDirectory = gameDir,
            UseShellExecute = true,
        });
    }
}
