// BFL.ModBuilder · BFL 自有 BF1 模组构建器入口（仅构建到隔离的新暂存目录，不启动游戏、不写钩子、不改动游戏本体）。
// 构建核心改编自 FrostyToolsuite / FieldKit BF1 build-only 适配（GPL-3.0），BFL 集成部分 GPL-3.0-or-later。
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Reflection;
using System.Threading;
using System.Runtime.InteropServices;
using System.Collections.Generic;
using Frosty.Core;
using Frosty.ModSupport;
using FrostySdk;
using FrostySdk.IO;
using FrostySdk.Interfaces;
using Microsoft.Win32.SafeHandles;

internal sealed class BFLModBuilder : ILogger
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLink(string dst, string source, IntPtr reserved);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security, uint create, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle file, uint code, byte[] data, int size, IntPtr output, int len, out int written, IntPtr overlap);

    private static void Junction(string dest, string src)
    {
        if (!Directory.Exists(src) || Directory.Exists(dest)) throw new IOException("资源目录异常：" + src);
        var target = Encoding.Unicode.GetBytes(@"\??\" + Path.GetFullPath(src));
        var display = Encoding.Unicode.GetBytes(Path.GetFullPath(src));
        Directory.CreateDirectory(dest);
        using (var h = CreateFile(dest, 0x40000000, 0, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero))
        using (var buf = new MemoryStream())
        using (var w = new BinaryWriter(buf))
        {
            w.Write(0xA0000003u);
            w.Write((ushort)(12 + target.Length + display.Length));
            w.Write((ushort)0);
            w.Write((ushort)0);
            w.Write((ushort)target.Length);
            w.Write((ushort)(target.Length + 2));
            w.Write((ushort)display.Length);
            w.Write(target);
            w.Write((ushort)0);
            w.Write(display);
            w.Write((ushort)0);
            if (h.IsInvalid || !DeviceIoControl(h, 0x900A4, buf.ToArray(), (int)buf.Length, IntPtr.Zero, 0, out _, IntPtr.Zero))
                throw new IOException("无法连接基础资源，请确认本地 NTFS 目录可写。错误 " + Marshal.GetLastWin32Error());
        }
    }

    private static string stage = "";

    public static string Output(string path)
    {
        string full = Path.GetFullPath(path);
        if (!string.Equals(full.TrimEnd('\\'), stage, StringComparison.OrdinalIgnoreCase)) Below(stage, full);
        return full;
    }

    private static string Below(string root, string path)
    {
        string full = Path.GetFullPath(path), prefix = Path.GetFullPath(root).TrimEnd('\\') + "\\";
        if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) throw new IOException("资源路径越界：" + full);
        return full.Substring(prefix.Length);
    }

    public static string PatchDirectory(string output, string src, string folder) =>
        Path.Combine(output, "patch", Below(Path.Combine(src, "patch"), folder));

    public static void ReferenceFiles(string src, string output, IEnumerable<Tuple<string, string>> files)
    {
        foreach (var pair in files)
        {
            var dest = Path.GetFullPath(pair.Item2);
            var original = Path.GetFullPath(pair.Item1);
            var relative = Below(Path.Combine(output, "patch"), dest);
            var input = Below(src, original);
            if (!input.Equals("Patch\\" + relative, StringComparison.OrdinalIgnoreCase) &&
                !input.Equals("Data\\" + relative, StringComparison.OrdinalIgnoreCase))
                throw new IOException("非预期的资源路径 " + relative);
            switch (Path.GetExtension(dest).ToLowerInvariant())
            {
                case ".cas":
                    if (!CreateHardLink(dest, original, IntPtr.Zero))
                        throw new IOException("无法建立只读用途的 CAS 引用，请使用同一 NTFS 磁盘。错误 " + Marshal.GetLastWin32Error());
                    break;
                case ".toc":
                case ".sb":
                    File.Copy(original, dest, false);
                    break;
                default:
                    throw new IOException("不支持的资源扩展名。");
            }
        }
    }

    public void Log(string s, params object[] args)
    {
        if (!s.StartsWith("progress:")) Console.WriteLine(s);
    }

    public void LogError(string s, params object[] args) => Console.Error.WriteLine(s);
    public void LogWarning(string s, params object[] args) => Log(s, args);

    [STAThread]
    private static int Main()
    {
        try
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            var p = File.ReadAllLines("request.txt", Encoding.UTF8);
            if (p.Length < 4) throw new InvalidDataException("构建请求不完整");
            string game = Path.GetFullPath(p[0]), root = Path.GetFullPath(p[1]), dest = Path.GetFullPath(p[2]);
            stage = dest;
            var files = p.Skip(3).ToArray();
            if (!System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(dest), @"^\.bflmod-[0-9a-f]{32}$")
                || Directory.Exists(dest) || files.Length == 0)
                throw new InvalidDataException("构建参数无效");
            foreach (var name in files)
                if (Path.GetFileName(name) != name || name.Contains(":") || !name.EndsWith(".fbmod", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("模组路径无效");

            AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
                e.Name.Split(',')[0] == "EbxClasses" ? Assembly.LoadFrom(Path.GetFullPath("Profiles/BF1SDK.dll")) : null;

            var log = new BFLModBuilder();
            App.Logger = log;
            TypeLibrary.Initialize(false);
            ProfilesLibrary.Initialize(new Profile[0]);
            if (!ProfilesLibrary.Initialize("bf1")) throw new InvalidDataException("缺少 BF1 支持。");
            TypeLibrary.Initialize();

            var fs = new FileSystem(game);
            foreach (var s in ProfilesLibrary.Sources) fs.AddSource(s.Path, s.SubDirs);
            fs.Initialize();

            int result = new FrostyModExecutor().Run(fs, CancellationToken.None, log, root, dest, "", files);
            if (result != 0) throw new IOException("资源生成失败");

            foreach (string leaf in new[] { "Data", "Update" })
            {
                string from = Path.Combine(game, leaf);
                if (leaf == "Data" || Directory.Exists(from)) Junction(Path.Combine(dest, leaf), from);
            }
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(e);
            return 1;
        }
    }
}
