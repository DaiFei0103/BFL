using System.IO;
using System.Text.Json;
using BFL.Models;

namespace BFL.Services;

/// <summary>
/// 专长 GUID 换算（已实机验证）：
/// - 步兵武器：talents[*].talent = 节点 UnlockGuid 的 bytes_le 小写 hex，slot = Tier（0..3）；
/// - 载具：talents[*].talent = 官方树节点 UnlockAsset（U_VEH_* 或 MU_VEH_*）根资产实例 GUID 的 bytes_le 小写 hex，
///   slot = Tier（0..5）。车辆节点 token 到该 hex 的对照表来自官方 SpecializationTree，内嵌随 BFL 分发。
/// </summary>
public static class TalentGuidService
{
    private static readonly object Sync = new();
    private static Dictionary<string, string>? _vehicleByToken;

    public static string? GuidToLeHex(string? guidText)
    {
        return Guid.TryParse(guidText, out var g) && g != Guid.Empty
            ? Convert.ToHexString(g.ToByteArray()).ToLowerInvariant()
            : null;
    }

    public static string? VehicleTalentHex(string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;
        EnsureLoaded();
        return _vehicleByToken is not null && _vehicleByToken.TryGetValue(token.Trim(), out var hex) ? hex : null;
    }

    private static void EnsureLoaded()
    {
        if (_vehicleByToken is not null) return;
        lock (Sync)
        {
            if (_vehicleByToken is not null) return;
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using var stream = typeof(TalentGuidService).Assembly
                    .GetManifestResourceStream("BFL.OfflineCompany.vehicle_talent_guids.json");
                if (stream is not null)
                    ReadMap(stream, map);
            }
            catch
            {
                // 内嵌读取失败时回退磁盘资料目录
            }

            if (map.Count == 0)
            {
                try
                {
                    var path = Path.Combine(OfflineCompanyPaths.RootDir, "vehicle_talent_guids.json");
                    if (File.Exists(path))
                        using (var fs = File.OpenRead(path))
                            ReadMap(fs, map);
                }
                catch
                {
                    // 读取失败保持空表，写回时按未匹配项跳过并提示
                }
            }
            _vehicleByToken = map;
        }
    }

    private static void ReadMap(Stream stream, Dictionary<string, string> target)
    {
        using var doc = JsonDocument.Parse(stream);
        if (!doc.RootElement.TryGetProperty("byToken", out var bt) || bt.ValueKind != JsonValueKind.Object) return;
        foreach (var p in bt.EnumerateObject())
        {
            if (p.Value.ValueKind == JsonValueKind.String && p.Value.GetString() is { Length: 32 } hex)
                target[p.Name] = hex.ToLowerInvariant();
        }
    }
}
