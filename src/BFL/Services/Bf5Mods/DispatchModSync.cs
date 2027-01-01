using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace BFL.Services.Bf5Mods;

public sealed record DispatchSyncOutcome(bool Ok, string Message, string? BackupPath = null);

/// <summary>
/// 把 BFL 的 BF5 模组方案同步到 DISPATCH 1.0.2 的 settings.json（products.tonga）。
/// 底座在游戏启动时据此构建 ModData\DISPATCH 并自动拼接 -dataPath；BFL 不修改游戏原文件。
/// 写入前强制检查游戏与 DISPATCH 进程，避免 DISPATCH 退出时用内存旧值覆盖。
/// </summary>
public static class DispatchModSync
{
    private const string LegacyModsEnabledKey = "legacy_mods_enabled";
    private const string LegacyModsKey = "legacy_mods";
    private const string ProductKey = "tonga";

    public static string SettingsPath
    {
        get
        {
            var data = DispatchLocator.ResolveDataDir();
            if (!string.IsNullOrWhiteSpace(data))
            {
                string candidate = Path.Combine(data, "settings.json");
                if (File.Exists(candidate)) return candidate;
            }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Dispatch", "settings.json");
        }
    }

    public static bool IsDispatchRunning() => Process.GetProcessesByName("Dispatch").Length > 0;

    public static bool IsGameRunning() => Bf5DirectLaunchService.GameProcessRunning();

    private static JsonObject? ReadRoot()
    {
        string path = SettingsPath;
        if (!File.Exists(path)) return null;
        return JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
    }

    private static JsonObject? GetTongaNode(JsonObject root)
    {
        if (root["products"] is not JsonObject products) return null;
        return products[ProductKey] as JsonObject;
    }

    private static List<string> ParseLines(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return [];
        return value.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
    }

    public static (bool Current, string Text) Inspect(bool enabled, IReadOnlyList<string> modPaths)
    {
        string path = SettingsPath;
        if (!File.Exists(path)) return (false, "未找到 DISPATCH 配置");
        var root = ReadRoot();
        var tonga = root is null ? null : GetTongaNode(root);
        if (tonga is null) return (false, "DISPATCH 配置中没有 tonga 产品节");

        bool on = tonga[LegacyModsEnabledKey] is JsonValue v && v.TryGetValue<bool>(out var b) && b;
        var current = ParseLines(tonga[LegacyModsKey]?.GetValue<string>());
        bool effective = enabled && modPaths.Count > 0;

        bool same = on == effective &&
                    current.Count == modPaths.Count &&
                    current.Zip(modPaths, (a, b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase)).All(x => x);
        if (same)
        {
            return (true, effective ? $"底座已同步 · {modPaths.Count} 个模组" : "底座已同步 · 原版加载");
        }
        if (on || current.Count > 0)
        {
            return (false, $"底座当前为 {current.Count} 个模组，点「保存并应用」更新");
        }
        return (false, "底座未同步，点「保存并应用」");
    }

    /// <summary>关闭常驻的 DISPATCH 进程，避免其退出时用内存旧值覆盖 settings.json。</summary>
    private static bool TryCloseDispatch(out string error)
    {
        error = string.Empty;
        if (!IsDispatchRunning()) return true;
        var procs = Process.GetProcessesByName("Dispatch");
        foreach (var p in procs)
        {
            try { p.CloseMainWindow(); } catch { /* 忽略 */ }
        }
        bool exited = false;
        for (int i = 0; i < 25; i++)
        {
            if (!IsDispatchRunning()) { exited = true; break; }
            Thread.Sleep(200);
        }
        foreach (var p in procs) p.Dispose();
        if (!exited)
        {
            error = "DISPATCH 正在后台运行且未能自动关闭，请手动关闭 DISPATCH 后再试。";
            return false;
        }
        return true;
    }

    /// <summary>
    /// 只把 DISPATCH 的 products.tonga.max_players 改成指定值（建服时的总人数上限），不动 legacy_mods。
    /// Tonga-Bots 的假玩家占客户端槽位，超过该上限加 bot 会崩服，因此与界面「最大玩家数」保持一致。
    /// </summary>
    public static DispatchSyncOutcome SyncMaxPlayers(int maxPlayers)
    {
        maxPlayers = Math.Clamp(maxPlayers, 1, 128);
        string path = SettingsPath;
        if (!File.Exists(path)) return new DispatchSyncOutcome(false, "未找到 DISPATCH 的 settings.json。");

        if (IsGameRunning())
        {
            // 游戏运行中 DISPATCH 承载着当前会话，不强杀；人数上限由 RCON m_MaxClientCount 热下发。
            return new DispatchSyncOutcome(true, "游戏正在运行，已跳过重写 DISPATCH 启动人数（由对局下发 m_MaxClientCount 生效）。");
        }

        if (!TryCloseDispatch(out string closeErr))
            return new DispatchSyncOutcome(false, closeErr);

        JsonObject? root;
        try
        {
            root = JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
        }
        catch (Exception ex)
        {
            return new DispatchSyncOutcome(false, "读取 DISPATCH 配置失败：" + ex.Message);
        }
        if (root is null) return new DispatchSyncOutcome(false, "DISPATCH 配置格式异常，未写入。");
        if (root["products"] is not JsonObject products)
        {
            products = new JsonObject();
            root["products"] = products;
        }
        if (products[ProductKey] is not JsonObject tonga)
        {
            tonga = new JsonObject();
            products[ProductKey] = tonga;
        }

        int current = tonga["max_players"] is JsonValue mv && mv.TryGetValue<int>(out var cv) ? cv : -1;
        if (current == maxPlayers)
        {
            return new DispatchSyncOutcome(true, $"DISPATCH 建服人数上限已是 {maxPlayers}");
        }
        tonga["max_players"] = maxPlayers;

        string? backup = null;
        try
        {
            Directory.CreateDirectory(Bf5ModStore.BackupDir);
            backup = Path.Combine(Bf5ModStore.BackupDir,
                $"dispatch-settings-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..5]}.json");
            File.Copy(path, backup, overwrite: false);
            var old = Directory.GetFiles(Bf5ModStore.BackupDir, "dispatch-settings-*.json")
                .OrderByDescending(f => f).Skip(20).ToList();
            foreach (var f in old)
            {
                try { File.Delete(f); } catch { /* 忽略清理失败 */ }
            }

            string tmp = path + ".bfl-" + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(tmp, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                File.Move(tmp, path, overwrite: true);
            }
            finally
            {
                if (File.Exists(tmp)) File.Delete(tmp);
            }
        }
        catch (Exception ex)
        {
            return new DispatchSyncOutcome(false, "写入 DISPATCH 人数上限失败：" + ex.Message, backup);
        }

        return new DispatchSyncOutcome(true, $"DISPATCH 建服人数上限已设为 {maxPlayers}（下次启动生效）", backup);
    }

    /// <summary>校验并写入底座配置；仅当游戏与 DISPATCH 均未运行时执行，写前自动备份 settings.json。</summary>
    public static DispatchSyncOutcome Sync(bool enabled, IReadOnlyList<string> modPaths)
    {
        string path = SettingsPath;
        if (!File.Exists(path)) return new DispatchSyncOutcome(false, "未找到 DISPATCH 的 settings.json，请先安装并至少启动一次 DISPATCH。");

        if (IsGameRunning())
            return new DispatchSyncOutcome(false, "战地 5 正在运行，请先退出游戏再保存模组方案。");

        // DISPATCH 在游戏退出后仍常驻后台；此时先礼貌关闭它，避免退出回写覆盖 BFL 写入的值。
        if (!TryCloseDispatch(out string closeErr))
            return new DispatchSyncOutcome(false, closeErr);

        var normalized = new List<string>();
        foreach (var raw in modPaths)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            string full = Path.GetFullPath(raw);
            if (!File.Exists(full))
                return new DispatchSyncOutcome(false, "启用模组中有文件缺失：" + Path.GetFileName(full));
            if (!string.Equals(Path.GetExtension(full), ".fbmod", StringComparison.OrdinalIgnoreCase))
                return new DispatchSyncOutcome(false, "仅支持 .fbmod 模组：" + Path.GetFileName(full));
            if (!normalized.Contains(full, StringComparer.OrdinalIgnoreCase)) normalized.Add(full);
        }

        JsonObject? root;
        try
        {
            root = JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
        }
        catch (Exception ex)
        {
            return new DispatchSyncOutcome(false, "读取 DISPATCH 配置失败：" + ex.Message);
        }
        if (root is null) return new DispatchSyncOutcome(false, "DISPATCH 配置格式异常，未写入。");

        if (root["products"] is not JsonObject products)
        {
            products = new JsonObject();
            root["products"] = products;
        }
        if (products[ProductKey] is not JsonObject tonga)
        {
            tonga = new JsonObject();
            products[ProductKey] = tonga;
        }

        bool effective = enabled && normalized.Count > 0;
        tonga[LegacyModsEnabledKey] = effective;
        tonga[LegacyModsKey] = string.Join("\n", normalized);

        string? backup = null;
        try
        {
            Directory.CreateDirectory(Bf5ModStore.BackupDir);
            backup = Path.Combine(Bf5ModStore.BackupDir,
                $"dispatch-settings-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..5]}.json");
            File.Copy(path, backup, overwrite: false);
            var old = Directory.GetFiles(Bf5ModStore.BackupDir, "dispatch-settings-*.json")
                .OrderByDescending(f => f).Skip(20).ToList();
            foreach (var f in old)
            {
                try { File.Delete(f); } catch { /* 忽略清理失败 */ }
            }

            string tmp = path + ".bfl-" + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(tmp, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                File.Move(tmp, path, overwrite: true);
            }
            finally
            {
                if (File.Exists(tmp)) File.Delete(tmp);
            }
        }
        catch (Exception ex)
        {
            return new DispatchSyncOutcome(false, "写入 DISPATCH 配置失败：" + ex.Message + "（原配置已保留）", backup);
        }

        return new DispatchSyncOutcome(true,
            effective ? $"已保存并应用到底座（{normalized.Count} 个模组，下次启动 DISPATCH 自动构建并加载）"
                      : "已保存并应用到底座（关闭模组，下次启动使用原版资源）",
            backup);
    }
}
