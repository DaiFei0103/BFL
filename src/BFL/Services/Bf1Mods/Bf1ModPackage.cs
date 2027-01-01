using System.Collections.Concurrent;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace BFL.Services.Bf1Mods;

/// <summary>
/// BFL 自有 .fbmod 解析与模组库管理：按游戏标记（bf1 / bfv）接受 Frosty v5 包，解析包头元数据与资源表哈希。
/// 二进制索引格式参考 FrostyToolsuite v5 / FieldKit Library.cs（GPL-3.0），在此由 BFL 独立实现与持久化。
/// </summary>
public static class Bf1ModPackage
{
    private static readonly ConcurrentDictionary<string, (long Size, long WriteTicks, string Profile, Bf1ModInfo Info)> Cache = new();

    public static void CheckRegularPath(string path)
    {
        string full = Path.GetFullPath(path);
        if (full.StartsWith(@"\\", StringComparison.Ordinal))
            throw new IOException("只支持本机磁盘路径。");
        for (string? p = full; !string.IsNullOrEmpty(p); p = Path.GetDirectoryName(p))
        {
            if ((File.Exists(p) || Directory.Exists(p)) &&
                (File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("为保护游戏原文件，不处理链接目录中的模组路径。");
        }
    }

    public static Bf1ModInfo Read(string file, string expectedProfile = "bf1")
    {
        var fi = new FileInfo(file);
        if (!fi.Exists) return Template(file, "文件不存在");
        long writeTicks = fi.LastWriteTimeUtc.Ticks;
        string key = expectedProfile + "|" + fi.FullName;
        if (Cache.TryGetValue(key, out var hit) && hit.Size == fi.Length && hit.WriteTicks == writeTicks &&
            string.Equals(hit.Profile, expectedProfile, StringComparison.OrdinalIgnoreCase))
            return Clone(hit.Info);

        var info = Parse(fi.FullName, expectedProfile);
        if (!info.HasIssue) Cache[key] = (fi.Length, writeTicks, expectedProfile, info);
        return Clone(info);
    }

    private static Bf1ModInfo Template(string file, string issue) => new()
    {
        File = Path.GetFileName(file),
        Name = Path.GetFileNameWithoutExtension(file),
        Issue = issue,
    };

    private static Bf1ModInfo Clone(Bf1ModInfo src) => new()
    {
        File = src.File,
        Name = src.Name,
        Title = src.Title,
        Author = src.Author,
        Version = src.Version,
        Category = src.Category,
        Description = src.Description,
        Build = src.Build,
        Size = src.Size,
        Digest = src.Digest,
        Issue = src.Issue,
        Assets = src.Assets, // 解析完成后只读
        Overlaps = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase),
    };

    private static Bf1ModInfo Parse(string fullPath, string expectedProfile)
    {
        var m = Template(fullPath, "");
        try
        {
            CheckRegularPath(fullPath);
            using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var r = new BinaryReader(fs);
            m.Size = fs.Length;
            if (fs.Length < 64) throw new InvalidDataException("文件太小，不是完整的模组包");
            if (Encoding.ASCII.GetString(r.ReadBytes(8)) != "FROSTY\0\u0001" || r.ReadInt32() != 5)
                throw new InvalidDataException("仅支持 Frosty v5 包头");

            long offset = r.ReadInt64();
            if (offset < 25 || offset > fs.Length || offset > 512L * 1024 * 1024)
                throw new InvalidDataException("资源索引范围异常");
            int blobs = Count(r, 250000);
            if (offset + 16L * blobs > fs.Length) throw new InvalidDataException("资源数据索引不完整");

            int profileLen = r.ReadByte();
            if (!string.Equals(Encoding.ASCII.GetString(r.ReadBytes(profileLen)), expectedProfile, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(expectedProfile == "bfv" ? "仅支持战地 5 模组" : "仅支持战地 1 模组");

            m.Build = r.ReadInt32();
            m.Title = Str(r);
            m.Author = Str(r);
            m.Category = Str(r);
            m.Version = Str(r);
            m.Description = Str(r);
            Str(r); // link

            int total = Count(r, 250000);
            for (int i = 0; i < total; i++)
            {
                int kind = r.ReadByte(), index = r.ReadInt32();
                if (kind > 4 || index < -1 || index >= blobs) throw new InvalidDataException("不支持的资源索引");
                string name = Str(r), hash = "";
                if (index != -1)
                {
                    hash = BitConverter.ToString(r.ReadBytes(20));
                    fs.Position += 13;
                    Str(r);
                }
                int n = Count(r, 1000000);
                fs.Position += 4L * n;
                if (kind == 2)
                {
                    fs.Position += 12;
                    int n2 = Count(r, 16777216);
                    fs.Position += n2;
                }
                if (kind == 3) fs.Position += 24;
                if (kind == 4)
                {
                    Str(r);
                    fs.Position += 4;
                }
                if (kind != 0 && hash.Length > 0 && name.Length > 0) m.Assets[name] = hash;
                if (fs.Position > offset) throw new InvalidDataException("资源表越界");
            }
            if (fs.Position != offset) throw new InvalidDataException("资源表长度与索引偏移不一致");

            long payload = fs.Length - offset - 16L * blobs;
            for (int i = 0; i < blobs; i++)
            {
                long start = r.ReadInt64(), size = r.ReadInt64();
                if (start < 0 || size < 0 || start > payload || size > payload - start)
                    throw new InvalidDataException("模组数据被截断");
            }

            fs.Position = 0;
            m.Digest = Sha256(fs);
            return m;
        }
        catch (Exception ex)
        {
            m.Issue = ex.Message;
            m.Assets.Clear();
            return m;
        }
    }

    private static string Sha256(Stream stream)
    {
        using var sha = SHA256.Create();
        return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "", StringComparison.Ordinal);
    }

    public static string Sha256File(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Sha256(fs);
    }

    private static int Count(BinaryReader r, int limit)
    {
        int n = r.ReadInt32();
        if (n < 0 || n > limit) throw new InvalidDataException("模组表数量超出范围");
        return n;
    }

    private static string Str(BinaryReader r)
    {
        var bytes = new List<byte>();
        byte v;
        while ((v = r.ReadByte()) != 0)
        {
            if (bytes.Count > 262144) throw new InvalidDataException("字符串长度异常");
            bytes.Add(v);
        }
        try
        {
            return new UTF8Encoding(false, true).GetString(bytes.ToArray());
        }
        catch (DecoderFallbackException)
        {
            return Encoding.GetEncoding(54936).GetString(bytes.ToArray());
        }
    }

    public static List<Bf1ModInfo> LoadLibrary(string libraryDir, string expectedProfile = "bf1")
    {
        var result = new List<Bf1ModInfo>();
        if (string.IsNullOrWhiteSpace(libraryDir) || !Directory.Exists(libraryDir)) return result;
        foreach (var file in Directory.EnumerateFiles(libraryDir, "*.fbmod")
                     .Where(x => string.Equals(Path.GetExtension(x), ".fbmod", StringComparison.OrdinalIgnoreCase))
                     .OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            result.Add(Read(file, expectedProfile));
        }
        return result;
    }

    /// <summary>把外部 .fbmod 复制进 BFL 自有模组库（带 SHA-256 校验与临时文件原子落盘），不修改原文件。</summary>
    public static (int Added, List<string> AddedFiles, List<string> Skipped) Import(
        IEnumerable<string> sourcePaths, string libraryDir, string expectedProfile = "bf1")
    {
        Directory.CreateDirectory(libraryDir);
        var existing = Directory.EnumerateFiles(libraryDir, "*.fbmod")
            .ToDictionary(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase);
        var digestBySize = existing.Values
            .Select(f => new FileInfo(f))
            .GroupBy(fi => fi.Length)
            .ToDictionary(g => g.Key, g => g.Select(fi => Sha256File(fi.FullName)).ToHashSet(StringComparer.OrdinalIgnoreCase));

        var addedFiles = new List<string>();
        var skipped = new List<string>();
        foreach (var raw in sourcePaths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var full = Path.GetFullPath(raw);
            if (!string.Equals(Path.GetExtension(full), ".fbmod", StringComparison.OrdinalIgnoreCase))
            {
                skipped.Add($"{Path.GetFileName(raw)}：不是 .fbmod 文件");
                continue;
            }
            if (!File.Exists(full))
            {
                skipped.Add($"{Path.GetFileName(raw)}：文件不存在");
                continue;
            }
            string name = Path.GetFileName(full);
            string dest = Path.Combine(libraryDir, name);
            if (File.Exists(dest))
            {
                skipped.Add($"{name}：模组库已有同名文件，未覆盖");
                continue;
            }

            var info = Read(full, expectedProfile);
            if (info.HasIssue)
            {
                skipped.Add($"{name}：{info.Issue}");
                continue;
            }

            long size = info.Size;
            if (digestBySize.TryGetValue(size, out var digests) && digests.Contains(info.Digest))
            {
                skipped.Add($"{name}：相同内容的模组已在库中，跳过重复导入");
                continue;
            }

            string tmp = Path.Combine(libraryDir, $".bfl-{Guid.NewGuid():N}.tmp");
            try
            {
                File.Copy(full, tmp, overwrite: false);
                if (!string.Equals(Sha256File(tmp), info.Digest, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("复制后哈希校验不一致");
                File.Move(tmp, dest, overwrite: false);
            }
            catch (Exception ex)
            {
                skipped.Add($"{name}：导入失败（{ex.Message}）");
                continue;
            }
            finally
            {
                if (File.Exists(tmp)) File.Delete(tmp);
            }

            addedFiles.Add(name);
            existing[name] = dest;
            if (!digestBySize.TryGetValue(size, out var set)) digestBySize[size] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            set.Add(info.Digest);
        }
        return (addedFiles.Count, addedFiles, skipped);
    }

    /// <summary>按资源名 + SHA-1 内容哈希比对启用模组：同名资源但内容不同才算冲突。</summary>
    public static int CompareConflicts(IEnumerable<Bf1ModInfo> mods)
    {
        var assets = new Dictionary<string, List<Bf1ModInfo>>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in mods) m.Overlaps.Clear();
        foreach (var m in mods.Where(m => m.On))
        {
            foreach (var key in m.Assets.Keys)
            {
                if (!assets.TryGetValue(key, out var list))
                {
                    list = new List<Bf1ModInfo>();
                    assets[key] = list;
                }
                foreach (var old in list)
                {
                    if (string.Equals(m.Assets[key], old.Assets[key], StringComparison.OrdinalIgnoreCase)) continue;
                    AddOverlap(old, m, key);
                    AddOverlap(m, old, key);
                }
                list.Add(m);
            }
        }
        return mods.Where(m => m.On).Sum(m => m.Overlaps.Count) / 2;
    }

    private static void AddOverlap(Bf1ModInfo owner, Bf1ModInfo other, string assetKey)
    {
        if (!owner.Overlaps.TryGetValue(other.File, out var list))
        {
            list = [];
            owner.Overlaps[other.File] = list;
        }
        if (!list.Contains(assetKey, StringComparer.OrdinalIgnoreCase)) list.Add(assetKey);
    }

    public static string FormatSize(long bytes) =>
        bytes < 1048576 ? $"{bytes / 1024.0:F1} KB" : $"{bytes / 1048576.0:F2} MB";
}
