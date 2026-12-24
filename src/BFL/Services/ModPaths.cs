using System.IO;
using BFL.Models;

namespace BFL.Services;

/// <summary>模组默认目录与备份根目录的只读计算。</summary>
public static class ModPaths
{
    public static string BackupRoot => Path.Combine(ProfileStore.ConfigDir, "ModBackups");

    public static string DefaultModDirectory(GameProfile profile)
    {
        var gameDir = Path.GetDirectoryName(profile.GameExecutable);
        if (string.IsNullOrWhiteSpace(gameDir))
        {
            return string.Empty;
        }
        return profile.Family switch
        {
            GameFamily.BF1 => Path.Combine(gameDir, "ModData", "FieldKit"),
            GameFamily.BF5 => Path.Combine(gameDir, "Mods"),
            _ => Path.Combine(gameDir, "Mods"),
        };
    }
}
