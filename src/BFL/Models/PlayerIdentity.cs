namespace BFL.Models;

/// <summary>
/// 某个游戏版本当前档案文件中的活体玩家身份。
/// 仅从本机真实存档只读解析，文件变化后重新读取即可反映新 ID。
/// </summary>
public sealed record PlayerIdentity(
    GameFamily Family,
    string Name,
    string SourcePath,
    DateTime? ModifiedAt)
{
    public string Initial => string.IsNullOrWhiteSpace(Name) ? "?" : Name.Trim()[..1].ToUpperInvariant();

    public string Signature => $"{(int)Family}|{Name}|{SourcePath}|{ModifiedAt:O}";
}
