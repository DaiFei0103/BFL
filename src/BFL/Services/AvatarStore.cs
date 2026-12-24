using System.IO;
using System.Text.Json;
using BFL.Models;

namespace BFL.Services;

/// <summary>
/// 按「版本 + 活体 ID」分别保存头像与备注，存储于 %LOCALAPPDATA%\BFL\avatar.json。
/// 切换版本或存档 ID 变化时互不串扰；原子写避免配置损坏。
/// </summary>
public static class AvatarStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    public sealed class State
    {
        public Dictionary<string, AvatarConfig> Entries { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    public static string Path => System.IO.Path.Combine(ProfileStore.ConfigDir, "avatar.json");

    public static string Key(GameFamily family, string? playerName) =>
        $"{(int)family}:{playerName ?? "(unknown)"}";

    public static State Load()
    {
        try
        {
            if (File.Exists(Path))
            {
                var state = JsonSerializer.Deserialize<State>(File.ReadAllText(Path), JsonOptions);
                if (state is not null)
                {
                    state.Entries ??= new Dictionary<string, AvatarConfig>(StringComparer.OrdinalIgnoreCase);
                    return state;
                }
            }
        }
        catch
        {
            // 配置损坏时使用默认头像
        }
        return new State();
    }

    public static AvatarConfig Get(State state, GameFamily family, string? playerName)
    {
        var key = Key(family, playerName);
        return state.Entries.TryGetValue(key, out var cfg) ? cfg : new AvatarConfig();
    }

    public static void Set(State state, GameFamily family, string? playerName, AvatarConfig config)
    {
        state.Entries[Key(family, playerName)] = config;
        Save(state);
    }

    public static void Save(State state)
    {
        try
        {
            Directory.CreateDirectory(ProfileStore.ConfigDir);
            var temp = Path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(state, JsonOptions));
            File.Move(temp, Path, overwrite: true);
        }
        catch
        {
            // 无法写入时保持内存状态
        }
    }
}
