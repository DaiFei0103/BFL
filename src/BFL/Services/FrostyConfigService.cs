using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace BFL.Services;

/// <summary>
/// 让 Frosty Mod Manager 能无人值守启动所需的最小配置改写（%LOCALAPPDATA%\Frosty\manager_config.json）：
/// 只设置当前游戏项的 Options.SelectedPack 与 GlobalOptions.UseDefaultProfile / DefaultProfile；
/// 其余字段原样保留，首次改写前保留一份 *.bfl.bak 备份。
/// 依据 FrostyToolsuite 源码：`-launch &lt;组合&gt;` 只有存在默认 profile 时才自动选中组合并触发 Launch。
/// </summary>
public static class FrostyConfigService
{
    public static string ConfigPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Frosty", "manager_config.json");

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>
    /// 确保 Frosty 配置指向当前游戏目录、选定组合，并开启默认 profile 自动启动。
    /// 仅在内容需要变化时写盘；失败时不改动原文件。
    /// </summary>
    public static bool EnsureAutoLaunch(string? gameDirectory, string? preferredPack, out string packName, out string message)
    {
        packName = string.Empty;
        if (string.IsNullOrWhiteSpace(gameDirectory) || !Directory.Exists(gameDirectory))
        {
            message = "游戏目录无效，无法准备 Frosty 配置";
            return false;
        }
        if (!File.Exists(ConfigPath))
        {
            message = $"未找到 Frosty 配置：{ConfigPath}（请先运行一次 Frosty 并添加 Battlefield V）";
            return false;
        }

        try
        {
            var original = File.ReadAllText(ConfigPath);
            if (JsonNode.Parse(original) is not JsonObject root)
            {
                message = "Frosty 配置不是有效的 JSON 对象";
                return false;
            }
            if (root["Games"] is not JsonObject games || games.Count == 0)
            {
                message = "Frosty 配置中没有 Games 记录，请先在 Frosty 中添加 Battlefield V";
                return false;
            }

            var gameKey = FindGameKey(games, gameDirectory);
            if (gameKey is null || games[gameKey] is not JsonObject game)
            {
                message = "Frosty 配置中没有与当前游戏目录匹配的项";
                return false;
            }

            var packs = game["Packs"] as JsonObject;
            if (game["Options"] is not JsonObject options)
            {
                options = new JsonObject();
                game["Options"] = options;
            }

            var chosen = PickPack(packs, preferredPack, AsString(options["SelectedPack"]));
            if (string.IsNullOrWhiteSpace(chosen))
            {
                message = "Frosty 配置中没有任何模组组合（Packs），请先在 Frosty 中创建或导入组合";
                return false;
            }

            var changed = false;
            if (!string.Equals(AsString(options["SelectedPack"]), chosen, StringComparison.Ordinal))
            {
                options["SelectedPack"] = chosen;
                changed = true;
            }

            if (root["GlobalOptions"] is not JsonObject globalOptions)
            {
                globalOptions = new JsonObject();
                root["GlobalOptions"] = globalOptions;
            }
            if (AsBool(globalOptions["UseDefaultProfile"]) != true)
            {
                globalOptions["UseDefaultProfile"] = true;
                changed = true;
            }
            if (!string.Equals(AsString(globalOptions["DefaultProfile"]), gameKey, StringComparison.Ordinal))
            {
                globalOptions["DefaultProfile"] = gameKey;
                changed = true;
            }

            packName = chosen;
            if (!changed)
            {
                message = $"Frosty 配置已就绪（组合 {chosen}，默认配置 {gameKey}）";
                return true;
            }

            BackupOnce();
            WriteAtomic(root.ToJsonString(WriteOptions));
            message = $"已写入 Frosty 配置（组合 {chosen}，默认配置 {gameKey}）";
            return true;
        }
        catch (Exception ex)
        {
            message = $"写入 Frosty 配置失败：{ex.Message}";
            return false;
        }
    }

    private static string? FindGameKey(JsonObject games, string gameDirectory)
    {
        var target = NormalizeDir(gameDirectory);
        foreach (var (key, value) in games)
        {
            if (value is JsonObject game &&
                string.Equals(NormalizeDir(AsString(game["GamePath"])), target, StringComparison.OrdinalIgnoreCase))
            {
                return key;
            }
        }
        if (games.ContainsKey("bfv"))
        {
            return "bfv";
        }
        foreach (var (key, value) in games)
        {
            if (value is JsonObject game &&
                NormalizeDir(AsString(game["GamePath"])).EndsWith("Battlefield V", StringComparison.OrdinalIgnoreCase))
            {
                return key;
            }
        }
        return null;
    }

    private static string PickPack(JsonObject? packs, string? preferred, string? current)
    {
        if (packs is null || packs.Count == 0)
        {
            return string.Empty;
        }
        var keys = packs.Select(pair => pair.Key).ToList();
        string? Match(string? name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return null;
            }
            var trimmed = name.Trim();
            return keys.FirstOrDefault(key => string.Equals(key, trimmed, StringComparison.OrdinalIgnoreCase));
        }

        var matched = Match(preferred) ?? Match(current);
        if (matched is not null)
        {
            return matched;
        }
        foreach (var (key, value) in packs)
        {
            if (!string.IsNullOrWhiteSpace(AsString(value)))
            {
                return key;
            }
        }
        return keys.FirstOrDefault() ?? string.Empty;
    }

    private static void BackupOnce()
    {
        var backup = ConfigPath + ".bfl.bak";
        if (!File.Exists(backup))
        {
            File.Copy(ConfigPath, backup, overwrite: false);
        }
    }

    private static void WriteAtomic(string text)
    {
        var temp = ConfigPath + ".bfl.tmp";
        File.WriteAllText(temp, text, new UTF8Encoding(false));
        File.Move(temp, ConfigPath, overwrite: true);
    }

    private static string? AsString(JsonNode? node)
    {
        try
        {
            return node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
        }
        catch
        {
            return null;
        }
    }

    private static bool? AsBool(JsonNode? node)
    {
        try
        {
            return node is JsonValue value && value.TryGetValue<bool>(out var flag) ? flag : null;
        }
        catch
        {
            return null;
        }
    }

    private static string NormalizeDir(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }
        try
        {
            return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch
        {
            return path.Trim().TrimEnd('\\', '/');
        }
    }
}
