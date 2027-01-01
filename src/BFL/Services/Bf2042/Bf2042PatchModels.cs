using System.Text.Json.Serialization;

namespace BFL.Services.Bf2042;

/// <summary>从压缩包内识别出的 2042 离线补丁信息（不落地解压即可识别）。</summary>
public sealed record Bf2042PackageInfo(
    string ZipPath,
    string ZipFileName,
    long ZipSizeBytes,
    string Prefix,
    int FileCount,
    IReadOnlyList<string> RelativeFiles,
    bool HasExe,
    bool HasDinput8,
    bool HasLsx,
    bool HasController,
    bool HasConfig,
    bool HasWin32Cfg,
    bool HasReg,
    string CompatVersionFromReadme)
{
    [JsonIgnore]
    public bool IsValidPatch => HasExe && (HasDinput8 || HasLsx);
}

/// <summary>面板表单：第 2 步 Config.txt 与第 3 步 Win32Game.cfg 的参数。</summary>
public sealed class Bf2042ConfigValues
{
    public string EaEmail { get; set; } = "";
    public string EaPassword { get; set; } = "";
    public string PlayerName { get; set; } = "";
    public int ServerFrequency { get; set; } = 45;
    public bool DisablePreRound { get; set; } = true;
    public string NoInteractivityTimeout { get; set; } = "0";

    public Bf2042ConfigValues Clone() => (Bf2042ConfigValues)MemberwiseClone();
}

public sealed class Bf2042InstallOptions
{
    public string GameDir { get; set; } = "";
    public string ZipPath { get; set; } = "";
    public Bf2042ConfigValues Config { get; set; } = new();
    /// <summary>是否执行第 4 步：导入防 EA App 注册表（自验时传 false，避免触碰真实注册表）。</summary>
    public bool ApplyRegistry { get; set; } = true;
}

public sealed class Bf2042OperationResult
{
    public bool Success { get; set; }
    public string Message { get; set; } = "";
    public List<string> Steps { get; } = new();
    public List<string> Warnings { get; } = new();
    public bool PasswordLooksPlaceholder { get; set; }
}

/// <summary>一次 BFL 安装的可卸载清单，存于 BF2042\patch-install.json。</summary>
public sealed class Bf2042InstallManifest
{
    public string Id { get; set; } = "";
    public DateTimeOffset InstalledAt { get; set; }
    public string GameDir { get; set; } = "";
    public string SourceZip { get; set; } = "";
    public string BackupDir { get; set; } = "";
    /// <summary>本次新装前游戏目录里原本不存在的文件（相对路径）。卸载时直接删除。</summary>
    public List<string> AddedFiles { get; set; } = new();
    /// <summary>本次覆盖掉的原有文件（相对路径 -> 原件备份绝对路径）。卸载时原样恢复。</summary>
    public Dictionary<string, string> OverwrittenBackups { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>首次安装前 HKLM\SOFTWARE\WOW6432Node\Origin 的 ClientPath 原值；null 表示原本不存在该值。</summary>
    public string? OriginalClientPath { get; set; }
    /// <summary>BFL 是否已成功把 ClientPath 写入为 sdiagnhost.exe（只有为 true 卸载时才回滚该值）。</summary>
    public bool RegistryApplied { get; set; }
}

public sealed class Bf2042PatchStatus
{
    public string GameDir { get; set; } = "";
    public string GameExePath { get; set; } = "";
    public string GameVersion { get; set; } = "-";
    public string PatchExePath { get; set; } = "";
    public string PatchExeVersion { get; set; } = "-";
    public bool PatchExePresent { get; set; }
    public bool ControllerPresent { get; set; }
    public bool HasBflManifest { get; set; }
    public string ManifestGameDir { get; set; } = "";
    public string InstalledStateText { get; set; } = "";
    public string InstalledDetailText { get; set; } = "";
    public string? CurrentClientPath { get; set; }
    public bool RegistryBlockActive { get; set; }
    public string RegistryText { get; set; } = "";
    public bool ApiOnline { get; set; }
    public int ApiPort { get; set; } = 20721;
}
