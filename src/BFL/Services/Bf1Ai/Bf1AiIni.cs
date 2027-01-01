using System.Text.RegularExpressions;

namespace BFL.Services.Bf1Ai;

/// <summary>INI 一行的解析结果（键名小写、值为原文，保留前缀/后缀与空白）。</summary>
public sealed class Bf1AiIniEntry
{
    public string Section = "";
    public bool Header;
    public bool Assign;
    public string Key = "";
    /// <summary>键名与等号及其两侧空白（原样）。</summary>
    public string Prefix = "";
    /// <summary>值原文（不含后缀空白与注释）。</summary>
    public string Value = "";
    /// <summary>值后的空白/注释（原样）。</summary>
    public string Suffix = "";
    public int Index;
}

/// <summary>一条待写入的赋值：Name 是写进文件时的键名（保留大小写），Value 是文本值；查找时忽略大小写。</summary>
public readonly record struct Bf1AiIniAssign(string Name, string Value, string? Key = null)
{
    public string Lookup => (Key ?? Name).ToLowerInvariant();
}

/// <summary>
/// INI 读写（等价移植自 BF1BOT-AI-Patch v0.8.1 <c>_ini_lines</c> / <c>_update_ini_section</c>）：
/// 只改写目标段中的已知键，保留 BOM、换行风格、注释、缩进与未知键，新键插到该段末尾或文件末尾。
/// </summary>
public static class Bf1AiIni
{
    private static readonly Regex SectionPattern =
        new(@"^[ \t]*\[([^\]\r\n]+)\][ \t]*(?:[;#].*)?$", RegexOptions.Compiled);

    private static readonly Regex AssignPattern =
        new(@"^([ \t]*([A-Za-z_][A-Za-z0-9_]*)[ \t]*=[ \t]*)([^;#]*)(.*)", RegexOptions.Compiled);

    public static string Unquote(string? value)
    {
        var text = (value ?? "").Trim();
        if (text.Length >= 2 && text[0] == text[^1] && (text[0] == '\'' || text[0] == '"'))
        {
            return text[1..^1];
        }
        return text;
    }

    public static string NewLine(string text)
    {
        var match = Regex.Match(text, "\r\n|\n|\r");
        return match.Success ? match.Value : "\n";
    }

    /// <summary>按 Python <c>splitlines(keepends=True)</c> 的方式保留每行结尾。</summary>
    public static List<string> SplitLinesKeepEnds(string text)
    {
        var lines = new List<string>();
        var start = 0;
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (c == '\r' || c == '\n')
            {
                var end = i + 1;
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                {
                    end = i + 2;
                }
                lines.Add(text[start..end]);
                start = end;
                i = end;
            }
            else
            {
                i++;
            }
        }
        if (start < text.Length)
        {
            lines.Add(text[start..]);
        }
        return lines;
    }

    private static (string Body, string Ending) SplitEnding(string line)
    {
        var end = line.Length;
        while (end > 0 && (line[end - 1] == '\n' || line[end - 1] == '\r'))
        {
            end--;
        }
        return (line[..end], line[end..]);
    }

    /// <summary>解析所有可识别的行；allowed 非空时只识别白名单段与键（与 v0.8.1 语义一致）。</summary>
    public static List<Bf1AiIniEntry> Parse(string text, IReadOnlyDictionary<string, HashSet<string>>? allowed = null)
    {
        var entries = new List<Bf1AiIniEntry>();
        var lines = SplitLinesKeepEnds(text);
        var section = "";
        for (var index = 0; index < lines.Count; index++)
        {
            var body = SplitEnding(lines[index]).Body;
            if (index == 0 && body.StartsWith('\uFEFF'))
            {
                body = body[1..];
            }
            var header = SectionPattern.Match(body);
            if (header.Success)
            {
                section = header.Groups[1].Value.Trim().ToLowerInvariant();
                entries.Add(new Bf1AiIniEntry { Section = section, Header = true, Index = index });
                continue;
            }
            if (body.Contains('='))
            {
                var assign = AssignPattern.Match(body);
                if (assign.Success)
                {
                    var key = assign.Groups[2].Value.Trim().ToLowerInvariant();
                    if (allowed is null || (allowed.TryGetValue(section, out var keys) && keys.Contains(key)))
                    {
                        entries.Add(new Bf1AiIniEntry
                        {
                            Section = section,
                            Assign = true,
                            Key = key,
                            Prefix = assign.Groups[1].Value,
                            Value = assign.Groups[3].Value,
                            Suffix = assign.Groups[4].Value,
                            Index = index,
                        });
                        continue;
                    }
                }
            }
            entries.Add(new Bf1AiIniEntry { Section = section, Index = index });
        }
        return entries;
    }

    /// <summary>
    /// 把 values 写入 text 的 targetSection 段：已有键就地替换（保留引号风格与行尾注释），
    /// 缺失的键追加到该段末尾（无此段时在文件末尾补 [Header]）。root 段（无段名）在单机 config.txt 场景不使用。
    /// </summary>
    public static string UpdateSection(string text, string targetSection, IReadOnlyList<Bf1AiIniAssign> values,
        string? header = null, IReadOnlyDictionary<string, HashSet<string>>? allowed = null)
    {
        var newline = NewLine(text);
        var bom = "";
        if (text.StartsWith('\uFEFF'))
        {
            bom = "\uFEFF";
            text = text[1..];
        }
        var lines = SplitLinesKeepEnds(text);
        var lookup = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var assign in values)
        {
            lookup[assign.Lookup] = assign.Value;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var firstSection = lines.Count;
        var botsEnd = -1;
        var inBots = false;
        var section = "";
        for (var index = 0; index < lines.Count; index++)
        {
            var (body, ending) = SplitEnding(lines[index]);
            var headerMatch = SectionPattern.Match(body);
            if (headerMatch.Success)
            {
                section = headerMatch.Groups[1].Value.Trim().ToLowerInvariant();
                if (index < firstSection)
                {
                    firstSection = index;
                }
                if (inBots && botsEnd < 0)
                {
                    botsEnd = index;
                }
                inBots = section == targetSection;
                continue;
            }
            var assign = AssignPattern.Match(body);
            if (!assign.Success)
            {
                continue;
            }
            var key = assign.Groups[2].Value.Trim().ToLowerInvariant();
            if (allowed is not null && !(allowed.TryGetValue(section, out var keys) && keys.Contains(key)))
            {
                continue;
            }
            if (section != targetSection || !lookup.TryGetValue(key, out var wanted))
            {
                continue;
            }
            var originalValue = assign.Groups[3].Value.TrimEnd(' ', '\t');
            var replacement = wanted;
            if (Unquote(originalValue) != replacement)
            {
                if (originalValue.Length >= 2 && originalValue[0] == originalValue[^1] &&
                    (originalValue[0] == '\'' || originalValue[0] == '"'))
                {
                    replacement = originalValue[0] + replacement + originalValue[^1];
                }
                var trailing = assign.Groups[3].Value[originalValue.Length..];
                lines[index] = assign.Groups[1].Value + replacement + trailing + assign.Groups[4].Value + ending;
            }
            seen.Add(key);
        }

        var newLines = new List<string>();
        foreach (var assign in values)
        {
            if (seen.Add(assign.Lookup))
            {
                newLines.Add(assign.Name + "=" + assign.Value);
            }
        }
        if (newLines.Count > 0)
        {
            if (botsEnd < 0 && !inBots)
            {
                newLines.Insert(0, "[" + (header ?? (targetSection == "bots" ? "Bots" : targetSection)) + "]");
            }
            if (allowed is not null && botsEnd >= 0)
            {
                // 保持下一段开头的注释（# 或 ;）与空行跟随它自己的段头：
                // 上游在“视图”里注释与空行都会被替换成 # 开头的占位行，因此都会被跳过。
                while (botsEnd > 0)
                {
                    var prev = SplitEnding(lines[botsEnd - 1]).Body.TrimStart();
                    if (prev.Length == 0 || prev.StartsWith('#') || prev.StartsWith(';'))
                    {
                        botsEnd--;
                    }
                    else
                    {
                        break;
                    }
                }
            }
            InsertLines(lines, botsEnd >= 0 ? botsEnd : lines.Count, newLines, newline);
        }
        _ = firstSection; // 与上游保持一致：无段名的 root 写入在单机场景不使用。
        return bom + string.Concat(lines);
    }

    private static void InsertLines(List<string> lines, int index, List<string> newLines, string newline)
    {
        if (newLines.Count == 0)
        {
            return;
        }
        if (index > 0 && !lines[index - 1].EndsWith('\n') && !lines[index - 1].EndsWith('\r'))
        {
            lines[index - 1] += newline;
        }
        var toInsert = newLines.Select(line => line + newline);
        lines.InsertRange(index, toInsert);
    }
}
