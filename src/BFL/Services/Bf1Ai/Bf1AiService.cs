using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace BFL.Services.Bf1Ai;

public sealed class Bf1AiDeployResult
{
    public bool Ok { get; init; }
    public string Message { get; init; } = "";
    public string BackupId { get; init; } = "";
    public List<string> Written { get; init; } = [];
}

public sealed class Bf1AiBackupInfo
{
    public required string Id { get; init; }
    public List<string> Files { get; init; } = [];
    public List<string> Absent { get; init; } = [];
    public bool ConfigBak { get; init; }
    public string Upstream { get; init; } = "";
    public bool HasContent => Files.Count > 0 || Absent.Count > 0;

    public string Summary
    {
        get
        {
            if (!HasContent) return $"{Id} · 无文件改动";
            var parts = Files.Concat(Absent.Select(name => name + "（回退后删除）"));
            return $"{Id} · 备份了 " + string.Join("、", parts);
        }
    }
}

/// <summary>
/// BF1 AI 人机调校的持久化、预设、部署/备份/回退与启动（全部用 BFL 自身 C# 实现，
/// 不依赖 Python、PowerShell 或 AI-Patch 运行时；备份目录与格式与 AI-Patch v0.8.1 兼容）。
/// </summary>
public static class Bf1AiService
{
    public const string ModFile = "config.txt";
    public const string MapFile = "MapList.txt";
    public const string NameFile = "bf1bot_names.txt";
    private static readonly Regex BackupIdPattern = new(@"^\d{8}_\d{6}(_\d{3})?$", RegexOptions.Compiled);

    private static readonly object RootMigrationLock = new();
    private static bool _rootMigrated;

    private static string LocalAppData => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    public static string RootDir
    {
        get { EnsureRootMigrated(); return Path.Combine(BflDataPaths.GameRoot(Models.GameFamily.BF1), "AI"); }
    }

    /// <summary>首次访问把旧 %LOCALAPPDATA%\BFL\Bf1Ai（state.json、names.json、presets 等）迁移到 BFL\BF1\AI。</summary>
    private static void EnsureRootMigrated()
    {
        lock (RootMigrationLock)
        {
            if (_rootMigrated) return;
            try
            {
                string newRoot = Path.Combine(BflDataPaths.GameRoot(Models.GameFamily.BF1), "AI");
                string oldRoot = Path.Combine(LocalAppData, "BFL", "Bf1Ai");
                if (Directory.Exists(oldRoot) &&
                    !string.Equals(Path.GetFullPath(oldRoot), Path.GetFullPath(newRoot), StringComparison.OrdinalIgnoreCase))
                {
                    BflDataPaths.MoveDirectoryContents(oldRoot, newRoot);
                    BflDataPaths.DeleteIfEmptyTree(oldRoot);
                }
                _rootMigrated = true;
            }
            catch
            {
                // 尽力而为：下次访问继续尝试
            }
        }
    }
    public static string StatePath => Path.Combine(RootDir, "state.json");
    public static string UserPresetDir => Path.Combine(RootDir, "Presets");
    public static string AiPatchUserPresetDir => Path.Combine(LocalAppData, "BF1BOT-AI-Patch", "gui", "presets", "user");
    public static string AiPatchPresetFallbackDir => Path.Combine(LocalAppData, "BF1BOT-AI-Patch", "presets", "user");

    // ---------------------------------------------------------------- 状态读写

    public static JsonObject LoadStateConfig(out string? presetId)
    {
        presetId = null;
        try
        {
            if (File.Exists(StatePath))
            {
                var node = JsonNode.Parse(File.ReadAllText(StatePath, Encoding.UTF8));
                if (node is JsonObject obj)
                {
                    presetId = Bf1AiData.Text(obj["presetId"]);
                    if (obj["config"] is JsonObject config)
                    {
                        return Bf1AiData.NormalizeConfig(config);
                    }
                }
            }
        }
        catch
        {
            // 状态文件损坏时退回默认配置。
        }
        return Bf1AiData.NormalizeConfig(null);
    }

    public static void SaveStateConfig(JsonObject config, string? presetId)
    {
        try
        {
            Directory.CreateDirectory(RootDir);
            var obj = new JsonObject
            {
                ["version"] = 1,
                ["presetId"] = presetId,
                ["config"] = config.DeepClone(),
            };
            var temp = StatePath + ".tmp";
            File.WriteAllText(temp, obj.ToJsonString(new JsonSerializerOptions { WriteIndented = true }),
                new UTF8Encoding(false));
            File.Move(temp, StatePath, true);
        }
        catch
        {
            // 保存失败不应打断界面操作。
        }
    }

    // ---------------------------------------------------------------- 预设

    public static List<Bf1AiPreset> BuiltinPresets()
    {
        var list = new List<Bf1AiPreset>();
        try
        {
            using var stream = System.Reflection.Assembly.GetExecutingAssembly()
                .GetManifestResourceStream("BFL.Bf1Ai.presets.json");
            if (stream is null) return list;
            if (JsonNode.Parse(stream) is not JsonArray array) return list;
            foreach (var item in array)
            {
                if (item is not JsonObject obj) continue;
                var id = Bf1AiData.Text(obj["id"]) ?? "";
                if (id.Length == 0) continue;
                list.Add(new Bf1AiPreset
                {
                    Id = id,
                    Name = Bf1AiData.Text(obj["name"]) ?? id,
                    Description = Bf1AiData.Text(obj["description"]) ?? "",
                    Builtin = true,
                    Config = Bf1AiData.NormalizeConfig(obj["config"] as JsonObject),
                });
            }
        }
        catch
        {
            // 内置预设读取失败时仅展示用户预设。
        }
        return list;
    }

    private static List<Bf1AiPreset> ReadPresetFolder(string dir, bool fromAiPatch)
    {
        var list = new List<Bf1AiPreset>();
        try
        {
            if (!Directory.Exists(dir)) return list;
            foreach (var file in Directory.GetFiles(dir, "*.json").OrderBy(Path.GetFileName, StringComparer.Ordinal))
            {
                try
                {
                    if (JsonNode.Parse(File.ReadAllText(file, Encoding.UTF8)) is not JsonObject obj) continue;
                    var config = obj["config"] as JsonObject;
                    if (config is null) continue;
                    list.Add(new Bf1AiPreset
                    {
                        Id = Path.GetFileNameWithoutExtension(file),
                        Name = Bf1AiData.Text(obj["name"]) ?? Path.GetFileNameWithoutExtension(file),
                        Description = Bf1AiData.Text(obj["description"]) ?? "",
                        Builtin = false,
                        FromAiPatch = fromAiPatch,
                        Config = Bf1AiData.NormalizeConfig(config),
                    });
                }
                catch
                {
                    // 跳过损坏的预设文件。
                }
            }
        }
        catch
        {
            // 目录不可读时返回已读到的。
        }
        return list;
    }

    private static readonly object PresetStoreLock = new();
    private static bool _presetStoreMigrated;

    /// <summary>
    /// 预设存储一次性整理：全部统一为 BFL\BF1\AI\Presets\&lt;预设名&gt;.json（文件名即预设名）。
    /// 1) 旧版 user-名称-哈希.json 按名称去重（同名保留最新一份）迁移为标准文件名，并更新 state.json 的 presetId；
    /// 2) 首次把外部 AI-Patch 用户预设复制导入一份到 BFL（同名已在 BFL 存在则跳过），此后不再读取外部目录，保证删除不会再冒出来。
    /// </summary>
    private static void EnsurePresetStoreMigrated()
    {
        lock (PresetStoreLock)
        {
            if (_presetStoreMigrated) return;
            try
            {
                Directory.CreateDirectory(UserPresetDir);
                var legacyFiles = new List<string>(Directory.GetFiles(UserPresetDir, "user-*.json"));

                var bestByName = new Dictionary<string, (string File, string Name, DateTime Mtime)>(StringComparer.OrdinalIgnoreCase);
                foreach (var file in legacyFiles)
                {
                    try
                    {
                        if (JsonNode.Parse(File.ReadAllText(file, Encoding.UTF8)) is not JsonObject obj || obj["config"] is not JsonObject)
                        {
                            continue;
                        }
                        var name = (Bf1AiData.Text(obj["name"]) ?? "").Trim();
                        if (name.Length == 0) continue;
                        var mtime = File.GetLastWriteTimeUtc(file);
                        if (!bestByName.TryGetValue(name, out var cur) || mtime > cur.Mtime)
                        {
                            bestByName[name] = (file, name, mtime);
                        }
                    }
                    catch { /* 跳过损坏文件 */ }
                }

                int migratedOkCount = 0;
                foreach (var item in bestByName.Values)
                {
                    var id = AllocatePresetFileId(item.Name, null);
                    var target = Path.Combine(UserPresetDir, id + ".json");
                    try
                    {
                        CopyPresetFile(item.File, target, item.Name);
                        migratedOkCount++;
                    }
                    catch { /* 写失败的不删原文件 */ }
                }

                if (bestByName.Count > 0 && migratedOkCount == bestByName.Count)
                {
                    // 全部目标标准文件写入成功后，才清理已迁移的旧哈希文件
                    foreach (var file in legacyFiles)
                    {
                        try { File.Delete(file); } catch { }
                    }

                    try
                    {
                        if (File.Exists(StatePath) && JsonNode.Parse(File.ReadAllText(StatePath, Encoding.UTF8)) is JsonObject st)
                        {
                            var pid = Bf1AiData.Text(st["presetId"]);
                            if (pid is not null && pid.StartsWith("user-", StringComparison.Ordinal))
                            {
                                var legacyName = FindLegacyPresetName(bestByName, pid);
                                var match = legacyName is null ? null : ReadPresetFolder(UserPresetDir, fromAiPatch: false)
                                    .FirstOrDefault(p => string.Equals(p.Name, legacyName, StringComparison.OrdinalIgnoreCase));
                                if (match is not null)
                                {
                                    st["presetId"] = match.Id;
                                    File.WriteAllText(StatePath, st.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
                                }
                            }
                        }
                    }
                    catch { }
                }

                // 2) 首次导入外部 AI-Patch 用户预设到 BFL（只复制，不改动原目录；导入一次后不再关联）
                var marker = Path.Combine(UserPresetDir, ".imported-ai-patch-presets");
                if (!File.Exists(marker))
                {
                    var existingNames = new HashSet<string>(
                        ReadPresetFolder(UserPresetDir, fromAiPatch: false).Select(p => p.Name),
                        StringComparer.OrdinalIgnoreCase);
                    var candidates = new Dictionary<string, (string File, string Name, DateTime Mtime)>(StringComparer.OrdinalIgnoreCase);
                    foreach (var dir in new[] { AiPatchUserPresetDir, AiPatchPresetFallbackDir })
                    {
                        if (!Directory.Exists(dir)) continue;
                        foreach (var file in Directory.GetFiles(dir, "*.json"))
                        {
                            try
                            {
                                if (JsonNode.Parse(File.ReadAllText(file, Encoding.UTF8)) is not JsonObject obj || obj["config"] is not JsonObject)
                                    continue;
                                var name = (Bf1AiData.Text(obj["name"]) ?? "").Trim();
                                if (name.Length == 0 || existingNames.Contains(name)) continue;
                                var mtime = File.GetLastWriteTimeUtc(file);
                                if (!candidates.TryGetValue(name, out var cur) || mtime > cur.Mtime)
                                {
                                    candidates[name] = (file, name, mtime);
                                }
                            }
                            catch { }
                        }
                    }
                    foreach (var item in candidates.Values)
                    {
                        try
                        {
                            var id = AllocatePresetFileId(item.Name, null);
                            CopyPresetFile(item.File, Path.Combine(UserPresetDir, id + ".json"), item.Name);
                        }
                        catch { }
                    }
                    File.WriteAllText(marker, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), new UTF8Encoding(false));
                }

                _presetStoreMigrated = true;
            }
            catch
            {
                // 下次访问重试
            }
        }
    }

    private static string? FindLegacyPresetName(Dictionary<string, (string File, string Name, DateTime Mtime)> bestByName, string oldId)
    {
        foreach (var kv in bestByName)
        {
            if (string.Equals(Path.GetFileNameWithoutExtension(kv.Value.File), oldId, StringComparison.Ordinal))
                return kv.Key;
        }
        return null;
    }

    private static void CopyPresetFile(string sourceFile, string targetFile, string name)
    {
        if (JsonNode.Parse(File.ReadAllText(sourceFile, Encoding.UTF8)) is not JsonObject obj || obj["config"] is not JsonObject cfg)
            throw new InvalidDataException("预设文件格式无效。");
        var outObj = new JsonObject
        {
            ["name"] = name,
            ["updatedAt"] = File.GetLastWriteTime(sourceFile).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            ["config"] = Bf1AiData.NormalizeConfig(cfg).DeepClone(),
        };
        WritePresetAtomic(targetFile, outObj);
    }

    private static void WritePresetAtomic(string path, JsonObject obj)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, obj.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
        File.Move(tmp, path, true);
    }

    private static string SafePresetFileBase(string name)
    {
        var chars = name.Trim().ToCharArray();
        for (int i = 0; i < chars.Length; i++)
        {
            if (Path.GetInvalidFileNameChars().Contains(chars[i]) || chars[i] is '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|')
                chars[i] = '_';
        }
        var safe = new string(chars).Trim().TrimEnd('.');
        if (safe.Length > 50) safe = safe[..50];
        return safe.Length == 0 ? "预设" : safe;
    }

    private static string AllocatePresetFileId(string name, string? reuseId)
    {
        if (!string.IsNullOrWhiteSpace(reuseId) && Path.GetFileName(reuseId) == reuseId)
            return reuseId;
        var baseSafe = SafePresetFileBase(name);
        var candidate = baseSafe;
        int n = 2;
        while (File.Exists(Path.Combine(UserPresetDir, candidate + ".json")))
        {
            // 若同名文件就是本预设则复用，否则加序号避开（调用方已先按名称匹配复用）
            var existing = ReadPresetFolder(UserPresetDir, false).FirstOrDefault(p => p.Id == candidate);
            if (existing is not null && string.Equals(existing.Name, name, StringComparison.OrdinalIgnoreCase))
                return candidate;
            candidate = baseSafe + "-" + n.ToString(CultureInfo.InvariantCulture);
            n++;
        }
        return candidate;
    }

    public static List<Bf1AiPreset> UserPresets()
    {
        EnsurePresetStoreMigrated();
        return ReadPresetFolder(UserPresetDir, fromAiPatch: false)
            .OrderBy(p => p.Name, StringComparer.CurrentCulture)
            .ToList();
    }

    public static List<Bf1AiPreset> AllPresets()
    {
        var list = UserPresets();
        list.AddRange(BuiltinPresets());
        return list;
    }

    public static Bf1AiPreset? FindUserPresetByName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var trimmed = name.Trim();
        return UserPresets().FirstOrDefault(p => string.Equals(p.Name, trimmed, StringComparison.OrdinalIgnoreCase));
    }

    public static Bf1AiPreset SaveUserPreset(string name, JsonObject config, out string message)
    {
        var trimmed = (name ?? "").Trim();
        if (trimmed.Length is < 1 or > 60)
        {
            message = "预设名称须为 1–60 个字符。";
            return null!;
        }
        lock (PresetStoreLock)
        {
            EnsurePresetStoreMigrated();
            var existing = UserPresets().FirstOrDefault(p => string.Equals(p.Name, trimmed, StringComparison.OrdinalIgnoreCase));
            var id = AllocatePresetFileId(trimmed, existing?.Id);
            try
            {
                Directory.CreateDirectory(UserPresetDir);
                var path = Path.Combine(UserPresetDir, id + ".json");
                var normalized = Bf1AiData.NormalizeConfig(config);
                var obj = new JsonObject
                {
                    ["name"] = trimmed,
                    ["updatedAt"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                    ["config"] = normalized.DeepClone(),
                };
                WritePresetAtomic(path, obj);
                message = existing is not null ? $"已覆盖同名预设「{trimmed}」" : $"已保存预设「{trimmed}」";
                return new Bf1AiPreset
                {
                    Id = id,
                    Name = trimmed,
                    Description = "",
                    Builtin = false,
                    Config = normalized,
                };
            }
            catch (Exception ex)
            {
                message = "保存预设失败：" + ex.Message;
                return null!;
            }
        }
    }

    public static bool DeleteUserPreset(string id, out string message)
    {
        message = "";
        if (string.IsNullOrWhiteSpace(id) || Path.GetFileName(id) != id || id is "." or "..")
        {
            message = "预设编号无效，只能删除 BFL 预设目录里的预设。";
            return false;
        }
        var path = Path.Combine(UserPresetDir, id + ".json");
        if (!File.Exists(path))
        {
            message = "未找到该预设文件（可能已删除）。";
            return false;
        }
        try
        {
            File.Delete(path);
            message = "已删除预设。";
            return true;
        }
        catch (Exception ex)
        {
            message = "删除预设失败：" + ex.Message;
            return false;
        }
    }

    // ---------------------------------------------------------------- 读取游戏当前配置

    /// <summary>把游戏目录（Alpha 单人）里的 config.txt / MapList.txt 读回编辑配置。</summary>
    public static List<string> LoadFromGame(JsonObject editing, Bf1AiCompatInfo compat, out string message)
    {
        var notes = new List<string>();
        if (!compat.SoloReady)
        {
            message = compat.SoloReason.Length > 0 ? compat.SoloReason : "Alpha 单人目录未就绪。";
            return notes;
        }
        try
        {
            var doc = Bf1AiGameConfig.Decode(File.ReadAllBytes(compat.SoloConfigPath));
            var text = doc.Text;
            if (Bf1AiData.IsAlpha5Series(compat.Upstream))
            {
                text = Bf1AiGameConfig.StripAlpha5Obsolete(text);
            }
            editing["mod_config"] = Bf1AiGameConfig.ParseModConfig(text, notes);
            editing["operations"] = Bf1AiGameConfig.ParseOperations(text);
            var mapPath = Path.Combine(compat.SoloDir, MapFile);
            string? mode = null;
            if (File.Exists(mapPath))
            {
                var mapDoc = Bf1AiGameConfig.Decode(File.ReadAllBytes(mapPath));
                mode = Bf1AiGameConfig.ParseMapListMode(mapDoc.Text);
            }
            editing["map_list"] = new JsonObject { ["mode"] = mode };
            editing["bot_names"] = LoadNames(namePath: Path.Combine(compat.SoloDir, NameFile), notes);
            message = "已从 BF1BOT_Alpha_Solo\\config.txt 读取当前配置"
                      + (notes.Count > 0 ? $"（{notes.Count} 条提示，见下方）" : "");
            return notes;
        }
        catch (Exception ex)
        {
            message = "读取游戏配置失败：" + ex.Message;
            return notes;
        }
    }

    private static JsonNode? LoadNames(string namePath, List<string> notes)
    {
        if (!File.Exists(namePath)) return null;
        try
        {
            var raw = File.ReadAllBytes(namePath);
            var text = DecodeNames(raw);
            if (!Bf1AiGameConfig.TryNormalizeNames(text, out var names, out var error))
            {
                notes.Add("bf1bot_names.txt：" + error);
                return null;
            }
            if (names.Count == 0) return null;
            return new JsonArray(names.Select(n => (JsonNode?)JsonValue.Create(n)).ToArray());
        }
        catch (Exception ex)
        {
            notes.Add("读取 bf1bot_names.txt 失败：" + ex.Message);
            return null;
        }
    }

    /// <summary>按 UTF-8（含 BOM）解码；非法 UTF-8 时退回 GBK（与 AI-Patch 名单导入一致）。</summary>
    public static string DecodeNames(byte[] raw)
    {
        var offset = raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF ? 3 : 0;
        try
        {
            return new UTF8Encoding(false, true).GetString(raw, offset, raw.Length - offset);
        }
        catch (DecoderFallbackException)
        {
            // 与 AI-Patch read_names 一致：非 UTF-8 时按 GBK 解读。
            try
            {
                return Encoding.GetEncoding(936).GetString(raw);
            }
            catch
            {
                return new UTF8Encoding(false, false).GetString(raw, offset, raw.Length - offset);
            }
        }
    }

    // ---------------------------------------------------------------- 部署（写 config.txt / MapList.txt）

    public static Bf1AiDeployResult Apply(JsonObject config, Bf1AiCompatInfo compat,
        Bf1AiNameSettings? names = null, bool reshuffle = false)
    {
        if (!compat.IsAlphaNative)
        {
            var why = compat.Reason.Length > 0 ? compat.Reason
                : compat.IsLegacyV03 ? "当前是旧版 v0.3 补丁模式，BFL 本页只支持 Alpha 原生单人（config.txt）。"
                : "当前游戏目录不支持 Alpha 原生单人配置。";
            return new Bf1AiDeployResult { Ok = false, Message = why };
        }
        if (!compat.SoloReady)
        {
            return new Bf1AiDeployResult { Ok = false, Message = compat.SoloReason };
        }
        try
        {
            return ApplyCore(config, compat, names, reshuffle);
        }
        catch (Bf1AiConfigException ex)
        {
            return new Bf1AiDeployResult { Ok = false, Message = ex.Message };
        }
        catch (Exception ex)
        {
            return new Bf1AiDeployResult { Ok = false, Message = "写入失败：" + ex.Message };
        }
    }

    private static Bf1AiDeployResult ApplyCore(JsonObject config, Bf1AiCompatInfo compat,
        Bf1AiNameSettings? names, bool reshuffle)
    {
        var soloDir = compat.SoloDir;
        var configPath = compat.SoloConfigPath;
        var mapPath = Path.Combine(soloDir, MapFile);
        var normalized = Bf1AiData.NormalizeConfig(config);
        var mod = normalized["mod_config"] as JsonObject ?? new JsonObject();
        var alpha5 = Bf1AiData.IsAlpha5Series(compat.Upstream);

        // 只把当前上游真正可用的键交给写入器（与 v0.8.1 部署前的字段裁剪一致）。
        foreach (var name in Bf1AiGameConfig.OfflineFieldNames)
        {
            if (!Bf1AiSchema.IsAvailable("mod_config." + name, compat.Upstream, out _))
            {
                mod[name] = null;
            }
        }
        normalized["mod_config"] = mod;
        if (names is not null)
        {
            // 呼号模式决定 [OfflineAI] RandomBotNames：原版 = 关闭（不改名），随机/自定义 = 开启。
            mod["RandomBotNames"] = Bf1AiNames.NormalizeMode(names.Mode) != Bf1AiNames.ModeOriginal;
        }

        var configDoc = Bf1AiGameConfig.Decode(File.ReadAllBytes(configPath));
        if (!configDoc.RoundTrips)
        {
            throw new Bf1AiConfigException("BF1BOT_Alpha_Solo\\config.txt 不是有效的 UTF-8 / UTF-16 文本，为免损坏未写入。");
        }
        var originalConfigText = configDoc.Text;
        var text = originalConfigText;
        if (alpha5)
        {
            text = Bf1AiGameConfig.StripAlpha5Obsolete(text);
        }
        text = Bf1AiGameConfig.UpdateGameConfig(text, normalized, Bf1AiGameConfig.Test5KeysVersion);
        if (alpha5)
        {
            var enforce = new JsonObject { ["UseDedicatedServer"] = false };
            text = Bf1AiGameConfig.UpdateModConfig(Bf1AiGameConfig.StripAlpha5Obsolete(text), enforce, compat.Upstream ?? "v0.5.1-alpha");
        }

        var namePath = Path.Combine(soloDir, NameFile);
        byte[]? newNameBytes = null;
        var namesNote = "";
        if (names is not null)
        {
            var mode = Bf1AiNames.NormalizeMode(names.Mode);
            if (mode == Bf1AiNames.ModeOriginal)
            {
                namesNote = "原版呼号（不改名）";
            }
            else
            {
                var pool = mode == Bf1AiNames.ModeRandom ? Bf1AiNames.RandomPool : names.Custom;
                if (pool.Count == 0)
                {
                    throw new Bf1AiConfigException(mode == Bf1AiNames.ModeRandom
                        ? "人机呼号：内置随机英文名池为空，未写入。"
                        : "人机呼号：自定义名单为空，请先点「导入名单 TXT…」导入呼号。");
                }
                var bots = EffectiveBots(mod, text);
                var take = Bf1AiNames.TakeCount(bots, pool.Count);
                var reuse = false;
                if (!reshuffle && names.LastMode == mode && names.LastPick.Count == take &&
                    names.LastCount == take && names.LastBots == bots)
                {
                    var lastBytes = Bf1AiNames.Encode(names.LastPick);
                    reuse = File.Exists(namePath) && File.ReadAllBytes(namePath).AsSpan().SequenceEqual(lastBytes);
                }
                if (reuse)
                {
                    namesNote = $"{Bf1AiNames.ModeLabel(mode)}沿用上次 {names.LastPick.Count} 个（池 {pool.Count} 个）";
                }
                else
                {
                    names.LastPick = Bf1AiNames.Draw(pool, take);
                    names.LastMode = mode;
                    names.LastCount = names.LastPick.Count;
                    names.LastBots = bots;
                    names.LastAppliedAt = DateTimeOffset.Now;
                    Bf1AiNames.Save(names);
                    namesNote = $"{Bf1AiNames.ModeLabel(mode)}抽取 {names.LastPick.Count} 个（池 {pool.Count} 个）";
                }
                var wanted = Bf1AiNames.Encode(names.LastPick);
                if (!File.Exists(namePath) || !File.ReadAllBytes(namePath).AsSpan().SequenceEqual(wanted))
                {
                    newNameBytes = wanted;
                }
            }
        }
        var nameChanged = newNameBytes is not null;

        string? newMapText = null;
        var mapMode = Bf1AiData.Text((normalized["map_list"] as JsonObject)?["mode"]);
        Bf1AiTextDocument? mapDoc = null;
        if (!string.IsNullOrEmpty(mapMode))
        {
            if (!File.Exists(mapPath))
            {
                throw new Bf1AiConfigException("未找到可编辑的 MapList.txt 地图轮换（BF1BOT_Alpha_Solo 中不存在），未写入。");
            }
            mapDoc = Bf1AiGameConfig.Decode(File.ReadAllBytes(mapPath));
            var currentMode = Bf1AiGameConfig.ParseMapListMode(mapDoc.Text);
            if (currentMode is null)
            {
                throw new Bf1AiConfigException("无法识别 BF1BOT_Alpha_Solo\\MapList.txt 的地图轮换格式，未写入。");
            }
            if (currentMode != mapMode)
            {
                newMapText = Bf1AiGameConfig.UpdateMapList(mapDoc.Text, mapMode);
            }
        }

        var newConfigBytes = Bf1AiGameConfig.Encode(text, configDoc);
        var configChanged = !newConfigBytes.AsSpan().SequenceEqual(File.ReadAllBytes(configPath));
        byte[]? newMapBytes = newMapText is not null && mapDoc is not null
            ? Bf1AiGameConfig.Encode(newMapText, mapDoc)
            : null;
        var mapChanged = newMapBytes is not null &&
                         !newMapBytes.AsSpan().SequenceEqual(File.ReadAllBytes(mapPath));
        if (!configChanged && !mapChanged && !nameChanged)
        {
            return new Bf1AiDeployResult { Ok = true, Message = "配置与游戏目录当前内容一致，没有需要写入的改动。" };
        }

        // ---- 备份（与 AI-Patch 相同的 .bf1bot_gui_backups/<stamp>/ + config.txt.<stamp>.bak 结构）
        var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
        var backupRoot = Path.Combine(soloDir, Bf1AiData.Text(Bf1AiData.Identity["backup_root"]) ?? ".bf1bot_gui_backups");
        Directory.CreateDirectory(backupRoot);
        var backupId = stamp;
        var suffix = 0;
        while (Directory.Exists(Path.Combine(backupRoot, backupId)))
        {
            suffix++;
            backupId = $"{stamp}_{suffix:000}";
        }
        var backupDir = Path.Combine(backupRoot, backupId);
        Directory.CreateDirectory(backupDir);

        var backupFiles = new List<string>();
        var absent = new List<string>();
        var sha = new JsonObject();
        if (configChanged)
        {
            var before = File.ReadAllBytes(configPath);
            File.WriteAllBytes(Path.Combine(soloDir, $"{ModFile}.{backupId}.bak"), before);
            backupFiles.Add(ModFile);
            sha[ModFile] = Convert.ToHexString(SHA256.HashData(before)).ToLowerInvariant();
        }
        if (mapChanged)
        {
            var beforeMap = File.ReadAllBytes(mapPath);
            File.WriteAllBytes(Path.Combine(backupDir, MapFile), beforeMap);
            backupFiles.Add(MapFile);
            sha[MapFile] = Convert.ToHexString(SHA256.HashData(beforeMap)).ToLowerInvariant();
        }
        if (nameChanged)
        {
            var beforeName = File.ReadAllBytes(namePath);
            File.WriteAllBytes(Path.Combine(backupDir, NameFile), beforeName);
            backupFiles.Add(NameFile);
            sha[NameFile] = Convert.ToHexString(SHA256.HashData(beforeName)).ToLowerInvariant();
        }
        var manifest = new JsonObject
        {
            ["files"] = new JsonArray(backupFiles.Select(f => (JsonNode?)JsonValue.Create(f)).ToArray()),
            ["absent"] = new JsonArray(absent.Select(f => (JsonNode?)JsonValue.Create(f)).ToArray()),
            ["config_bak"] = backupFiles.Contains(ModFile),
            ["upstream"] = compat.Upstream,
            ["identities"] = new JsonArray(
                new JsonObject
                {
                    ["filename"] = "dinput8.dll",
                    ["kind"] = compat.Dinput8Kind,
                    ["sha256"] = HashOrNull(Path.Combine(compat.GameDir, "dinput8.dll")),
                },
                new JsonObject
                {
                    ["filename"] = "bf1bot.dll",
                    ["kind"] = compat.Bf1BotKind,
                    ["sha256"] = HashOrNull(Path.Combine(compat.GameDir, "bf1bot.dll")),
                }),
            ["sha256"] = sha,
        };
        File.WriteAllText(Path.Combine(backupDir, "manifest.json"),
            manifest.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));

        // ---- 原子写入并复核
        var written = new List<string>();
        try
        {
            if (configChanged)
            {
                WriteAtomic(configPath, newConfigBytes);
                written.Add(ModFile);
            }
            if (mapChanged && newMapBytes is not null)
            {
                WriteAtomic(mapPath, newMapBytes);
                written.Add(MapFile);
            }
            if (nameChanged && newNameBytes is not null)
            {
                WriteAtomic(namePath, newNameBytes);
                written.Add(NameFile);
            }
            if (configChanged && !File.ReadAllBytes(configPath).AsSpan().SequenceEqual(newConfigBytes))
            {
                throw new IOException("写入后复核 config.txt 不一致。");
            }
            if (mapChanged && newMapBytes is not null && !File.ReadAllBytes(mapPath).AsSpan().SequenceEqual(newMapBytes))
            {
                throw new IOException("写入后复核 MapList.txt 不一致。");
            }
            if (nameChanged && newNameBytes is not null && !File.ReadAllBytes(namePath).AsSpan().SequenceEqual(newNameBytes))
            {
                throw new IOException("写入后复核 bf1bot_names.txt 不一致。");
            }
        }
        catch (Exception ex)
        {
            return new Bf1AiDeployResult
            {
                Ok = false,
                BackupId = backupId,
                Message = $"写入失败：{ex.Message}（备份保留在 .bf1bot_gui_backups\\{backupId}，可回退）",
            };
        }

        var done = $"已写入 {string.Join("、", written)}";
        if (namesNote.Length > 0)
        {
            done += "；呼号：" + namesNote;
        }
        return new Bf1AiDeployResult
        {
            Ok = true,
            BackupId = backupId,
            Written = written,
            Message = done,
        };
    }

    /// <summary>当前生效的人机数量：优先 mod_config.bots，其次写入后的 config.txt [Bots] Count，缺省 63。</summary>
    private static int EffectiveBots(JsonObject mod, string configText)
    {
        if (Bf1AiData.TryNumber(mod["bots"], out var value) && value > 0)
        {
            return (int)Math.Round(value);
        }
        var parsed = Bf1AiGameConfig.ParseModConfig(configText);
        if (Bf1AiData.TryNumber(parsed["bots"], out var existing) && existing > 0)
        {
            return (int)Math.Round(existing);
        }
        return 63;
    }

    private static string? HashOrNull(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var stream = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        }
        catch
        {
            return null;
        }
    }

    private static void WriteAtomic(string path, byte[] content)
    {
        var temp = Path.Combine(Path.GetDirectoryName(path) ?? ".", "." + Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllBytes(temp, content);
            File.Move(temp, path, true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                try { File.Delete(temp); } catch { /* 忽略清理失败 */ }
            }
        }
    }

    // ---------------------------------------------------------------- 备份列表与回退

    public static List<Bf1AiBackupInfo> ListBackups(Bf1AiCompatInfo compat)
    {
        var list = new List<Bf1AiBackupInfo>();
        if (!compat.SoloReady) return list;
        try
        {
            var root = Path.Combine(compat.SoloDir, Bf1AiData.Text(Bf1AiData.Identity["backup_root"]) ?? ".bf1bot_gui_backups");
            if (!Directory.Exists(root)) return list;
            foreach (var dir in Directory.GetDirectories(root).OrderByDescending(Path.GetFileName, StringComparer.Ordinal))
            {
                var id = Path.GetFileName(dir);
                if (!BackupIdPattern.IsMatch(id)) continue;
                var manifestPath = Path.Combine(dir, "manifest.json");
                if (!File.Exists(manifestPath)) continue;
                try
                {
                    if (JsonNode.Parse(File.ReadAllText(manifestPath, Encoding.UTF8)) is not JsonObject obj) continue;
                    var files = (obj["files"] as JsonArray)?.Select(Bf1AiData.Text).Where(s => s is not null).Select(s => s!).ToList() ?? [];
                    var absent = (obj["absent"] as JsonArray)?.Select(Bf1AiData.Text).Where(s => s is not null).Select(s => s!).ToList() ?? [];
                    list.Add(new Bf1AiBackupInfo
                    {
                        Id = id,
                        Files = files,
                        Absent = absent,
                        ConfigBak = Bf1AiData.Bool(obj["config_bak"]) == true,
                        Upstream = Bf1AiData.Text(obj["upstream"]) ?? "",
                    });
                }
                catch
                {
                    // 跳过损坏的备份。
                }
            }
        }
        catch
        {
            // 备份目录不可读时返回空表。
        }
        return list;
    }

    private static string SourceFile(string soloDir, string backupDir, string backupId, string name, bool configBak)
    {
        if (name == ModFile)
        {
            return configBak
                ? Path.Combine(soloDir, $"{ModFile}.{backupId}.bak")
                : Path.Combine(backupDir, ModFile);
        }
        return Path.Combine(backupDir, name);
    }

    public static bool Rollback(Bf1AiCompatInfo compat, string backupId, out string message)
    {
        message = "";
        if (!compat.SoloReady)
        {
            message = compat.SoloReason;
            return false;
        }
        if (!BackupIdPattern.IsMatch(backupId))
        {
            message = "备份编号无效。";
            return false;
        }
        var root = Path.Combine(compat.SoloDir, Bf1AiData.Text(Bf1AiData.Identity["backup_root"]) ?? ".bf1bot_gui_backups");
        var backupDir = Path.Combine(root, backupId);
        var manifestPath = Path.Combine(backupDir, "manifest.json");
        if (!Directory.Exists(backupDir) || !File.Exists(manifestPath))
        {
            message = "未找到该备份。";
            return false;
        }
        try
        {
            if (JsonNode.Parse(File.ReadAllText(manifestPath, Encoding.UTF8)) is not JsonObject manifest)
            {
                message = "备份清单格式无效。";
                return false;
            }
            var files = (manifest["files"] as JsonArray)?.Select(Bf1AiData.Text).Where(s => s is not null).Select(s => s!).ToList() ?? [];
            var absent = (manifest["absent"] as JsonArray)?.Select(Bf1AiData.Text).Where(s => s is not null).Select(s => s!).ToList() ?? [];
            var configBak = Bf1AiData.Bool(manifest["config_bak"]) == true;
            var hashes = manifest["sha256"] as JsonObject;
            var restored = new List<string>();
            foreach (var name in files)
            {
                if (name is not (ModFile or MapFile or NameFile))
                {
                    message = "备份包含本页不支持的条目：" + name;
                    return false;
                }
                var source = SourceFile(compat.SoloDir, backupDir, backupId, name, configBak);
                if (!File.Exists(source))
                {
                    message = "备份文件不完整：" + name;
                    return false;
                }
                var expected = Bf1AiData.Text(hashes?[name]);
                if (!string.IsNullOrEmpty(expected))
                {
                    var actual = HashOrNull(source);
                    if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                    {
                        message = $"备份中 {name} 的 SHA-256 与清单不符，已停止回退。";
                        return false;
                    }
                }
            }
            foreach (var name in files)
            {
                var source = SourceFile(compat.SoloDir, backupDir, backupId, name, configBak);
                var target = Path.Combine(compat.SoloDir, name);
                WriteAtomic(target, File.ReadAllBytes(source));
                restored.Add(name);
            }
            foreach (var name in absent)
            {
                if (name is not (ModFile or MapFile or NameFile))
                {
                    continue;
                }
                var target = Path.Combine(compat.SoloDir, name);
                if (File.Exists(target)) File.Delete(target);
            }
            message = restored.Count == 0 && absent.Count == 0
                ? "该备份没有记录文件改动，无需回退。"
                : $"已回退：{string.Join("、", restored)}" + (absent.Count > 0 ? $"；删除 {string.Join("、", absent)}" : "");
            return true;
        }
        catch (Exception ex)
        {
            message = "回退失败：" + ex.Message;
            return false;
        }
    }

    // ---------------------------------------------------------------- 启动单人

    public static string? RespawnArguments(JsonObject mod)
    {
        if (Bf1AiData.Bool(mod["RespawnEnabled"]) != true)
        {
            return null;
        }
        var seconds = Bf1AiData.TryNumber(mod["RespawnSeconds"], out var s) ? s : 15.0;
        // SoldierRespawnTimeScale=0 会被引擎视为无效/忽略，最低按 1 秒处理。
        if (seconds < 1) seconds = 1;
        var scale = seconds / 15.0;
        var down = Math.Min(1.0, seconds / 29.0);
        return $"-Server.SoldierRespawnTimeScale {scale.ToString("G12", CultureInfo.InvariantCulture)} " +
               $"-SyncedGame.ManDownTimeModifier {down.ToString("G12", CultureInfo.InvariantCulture)}";
    }

    /// <summary>
    /// 按上游 v0.8.1 _launch_arguments 规则，从 BF1BOT_Alpha_Solo\config.txt 读取重生参数与线程数，
    /// 生成必须随进程命令行传入的参数（只写 config.txt 不会让重生秒数生效）。
    /// </summary>
    public static string SoloLaunchArgumentsFromConfig(string soloDir)
    {
        if (string.IsNullOrWhiteSpace(soloDir)) return "";
        try
        {
            var cfgPath = Path.Combine(soloDir, ModFile);
            if (!File.Exists(cfgPath)) return "";
            var doc = Bf1AiGameConfig.Decode(File.ReadAllBytes(cfgPath));
            var mod = Bf1AiGameConfig.ParseModConfig(doc.Text);
            var parts = new List<string>();
            if (Bf1AiData.TryNumber(mod["EngineProcessors"], out var cores) && cores > 0)
            {
                var count = (int)cores;
                parts.Add($"-Thread.ProcessorCount {count} -Thread.MaxProcessorCount {count} -Thread.MinFreeProcessorCount 0");
            }
            var respawn = RespawnArguments(mod);
            if (!string.IsNullOrWhiteSpace(respawn)) parts.Add(respawn);
            return string.Join(" ", parts);
        }
        catch
        {
            return "";
        }
    }

    public static (bool Ok, string Message) LaunchSolo(Bf1AiCompatInfo compat, JsonObject config)
    {
        if (!compat.SoloReady)
        {
            return (false, compat.SoloReason);
        }
        try
        {
            var exe = Path.Combine(compat.SoloDir, compat.HostFile);
            if (!File.Exists(exe))
            {
                return (false, $"单人目录缺少主程序 {compat.HostFile}。");
            }
            var args = SoloLaunchArgumentsFromConfig(compat.SoloDir);
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = args,
                WorkingDirectory = compat.SoloDir,
                UseShellExecute = false,
            };
            foreach (var key in psi.Environment.Keys.Where(k => k.StartsWith("BF1BOT_ALPHA_", StringComparison.OrdinalIgnoreCase)).ToList())
            {
                psi.Environment.Remove(key);
            }
            psi.Environment["BF1BOT_ALPHA_SOLO"] = "1";
            Process.Start(psi);
            return (true, "已启动 BF1BOT Alpha 单人实例。");
        }
        catch (Exception ex)
        {
            return (false, "启动单人失败：" + ex.Message);
        }
    }
}
