using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using BFL.Models;

namespace BFL.Services;

/// <summary>版本配置与当前选中项的持久化状态。</summary>
public sealed class ProfileState
{
    public string? SelectedId { get; set; }

    /// <summary>上次在「版本选择」中选中的游戏族（战地 1 / 战地 5 / 战地 2042），用于重启后恢复。</summary>
    public GameFamily? SelectedFamily { get; set; }

    public List<GameProfile> Profiles { get; set; } = [];
}

/// <summary>
/// 本地版本配置存储：%LOCALAPPDATA%\BFL\profiles.json。
/// 采用临时文件 + 原子替换，避免异常中断导致配置损坏。
/// </summary>
public static class ProfileStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string ConfigDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BFL");

    public static string ProfilesPath => Path.Combine(ConfigDir, "profiles.json");

    public static ProfileState Load()
    {
        try
        {
            if (File.Exists(ProfilesPath))
            {
                var state = JsonSerializer.Deserialize<ProfileState>(File.ReadAllText(ProfilesPath), JsonOptions);
                if (state is not null)
                {
                    state.Profiles ??= [];
                    return state;
                }
            }
        }
        catch
        {
            // 配置损坏时退回空列表，不阻塞启动
        }
        return new ProfileState();
    }

    public static void Save(ProfileState state)
    {
        try
        {
            Directory.CreateDirectory(ConfigDir);
            var temp = ProfilesPath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(state, JsonOptions));
            File.Move(temp, ProfilesPath, overwrite: true);
        }
        catch
        {
            // 无法写入时保持内存状态
        }
    }
}
