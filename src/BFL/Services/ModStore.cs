using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using BFL.Models;

namespace BFL.Services;

public sealed class ModState
{
    public List<ModPackage> Packages { get; set; } = [];
}

/// <summary>模组方案持久化：%LOCALAPPDATA%\BFL\mods.json（原子替换）。</summary>
public static class ModStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string ModsPath => Path.Combine(ProfileStore.ConfigDir, "mods.json");

    public static ModState Load()
    {
        try
        {
            if (File.Exists(ModsPath))
            {
                var state = JsonSerializer.Deserialize<ModState>(File.ReadAllText(ModsPath), JsonOptions);
                if (state is not null)
                {
                    state.Packages ??= [];
                    return state;
                }
            }
        }
        catch
        {
            // 配置损坏时退回空列表
        }
        return new ModState();
    }

    public static void Save(ModState state)
    {
        try
        {
            Directory.CreateDirectory(ProfileStore.ConfigDir);
            var temp = ModsPath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(state, JsonOptions));
            File.Move(temp, ModsPath, overwrite: true);
        }
        catch
        {
            // 无法写入时保持内存状态
        }
    }
}
