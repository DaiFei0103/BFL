using System.IO;
using System.Reflection;

namespace BFL.Services;

/// <summary>
/// 随 BFL 内嵌的配装读写静态对照表（资产路径 ↔ GUID / 旧版编号、武器与载具外观目录）。
/// 这些是官方 EBX 的路径与实例 GUID 元数据（不含游戏代码、模型、贴图或第三方组件），以明文形式存放在
/// src/BFL/Resources/OfflineCompany/LoadoutTables/ 便于审查，并作为 EmbeddedResource 打进程序集。
/// 新克隆仓库或新机器首次运行时，OfflineCompany/ 下若缺这些表，会自动从内置资源释放；
/// 已存在的本地同名文件绝不覆盖（保护玩家本机可能更新过的资料）。
/// </summary>
public static class LoadoutTableResources
{
    private static readonly object Sync = new();
    private static bool _done;
    private static string? _doneRootDir;

    private static readonly (string Resource, string FileName)[] Tables =
    [
        ("BFL.OfflineCompany.Tables.loadout_guid_index.txt", "loadout_guid_index.txt"),
        ("BFL.OfflineCompany.Tables.loadout_map_final.json", "loadout_map_final.json"),
        ("BFL.OfflineCompany.Tables.loadout_sight_values.json", "loadout_sight_values.json"),
        ("BFL.OfflineCompany.Tables.loadout_weapon_catalog.json", "loadout_weapon_catalog.json"),
        ("BFL.OfflineCompany.Tables.vehicle_appearance_catalog.json", "vehicle_appearance_catalog.json"),
        ("BFL.OfflineCompany.Tables.weapon_sight_catalog.json", "weapon_sight_catalog.json"),
    ];

    /// <summary>确保目标目录（默认 OfflineCompanyPaths.RootDir）下 6 张对照表齐备；缺失时从内置资源原子释放。</summary>
    public static void EnsureAvailable(string? rootDir = null)
    {
        var dir = string.IsNullOrWhiteSpace(rootDir) ? OfflineCompanyPaths.RootDir : rootDir;
        lock (Sync)
        {
            if (_done && string.Equals(_doneRootDir, dir, StringComparison.OrdinalIgnoreCase)) return;
            Directory.CreateDirectory(dir);
            var asm = Assembly.GetExecutingAssembly();
            foreach (var (resource, fileName) in Tables)
            {
                var target = Path.Combine(dir, fileName);
                if (File.Exists(target)) continue;
                using var stream = asm.GetManifestResourceStream(resource);
                if (stream is null) continue;
                using var ms = new MemoryStream();
                stream.CopyTo(ms);
                var tmp = target + ".bflseed.tmp";
                File.WriteAllBytes(tmp, ms.ToArray());
                File.Move(tmp, target, overwrite: true);
            }
            _done = true;
            _doneRootDir = dir;
        }
    }
}
