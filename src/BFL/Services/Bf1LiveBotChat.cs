using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Globalization;
using System.Runtime.InteropServices;
using BFL.Models;
using BFL.Services.Bf1Ai;

namespace BFL.Services;

/// <summary>
/// BF1 对局中实时改人数：把 BFL 计算好的人机数作为游戏内聊天指令 !setbot N 一键发到 BF1 聊天栏。
/// 与「版本设置 → AI 人机调校 / 保存为开局人数」（只写 config.txt，下次进图才生效）不同，
/// 本通道走游戏前台窗口输入，和手动在聊天板粘贴 !setbot 等价，但对局中立即生效、无需手动粘贴。
/// </summary>
public static class Bf1LiveBotChat
{
    private const uint InputKeyboard = 1;
    private const uint KeyEventFKeyUp = 0x0002;
    private const uint KeyEventFUnicode = 0x0004;
    private const uint KeyEventFScanCode = 0x0008;
    private const uint MapVkToVsc = 0;
    private const int SwRestore = 9;

    private const ushort VkJ = 0x74;
    private const ushort VkReturn = 0x0D;
    private const ushort VkShift = 0x10;
    private const ushort VkControl = 0x11;
    private const ushort VkMenu = 0x12;

    private static readonly int InputSize = Marshal.SizeOf<INPUT>();

    /// <summary>生成实际发送给游戏的聊天指令（N 为人机数量，0～254）。</summary>
    public static string FormatCommand(int bots) => "!setbot " + bots.ToString(CultureInfo.InvariantCulture);

    /// <summary>找到正在运行的 BF1 主窗口（bf1_no_drm.exe / bf1.exe / 底座宿主）。</summary>
    public static IntPtr FindGameWindow(GameProfile profile)
    {
        var gameDir = Bf1HomeService.ResolveGameDir(profile);
        var compat = Bf1AiCompat.Inspect(gameDir);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "bf1_no_drm", "bf1" };
        if (!string.IsNullOrWhiteSpace(compat.HostFile))
        {
            names.Add(Path.GetFileNameWithoutExtension(compat.HostFile));
        }

        var pids = new HashSet<int>();
        foreach (var name in names)
        {
            try
            {
                foreach (var p in Process.GetProcessesByName(name)) pids.Add(p.Id);
            }
            catch { /* 忽略个别进程查询失败 */ }
        }
        if (pids.Count == 0) return IntPtr.Zero;

        IntPtr best = IntPtr.Zero;
        long bestArea = 0;
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h)) return true;
            GetWindowThreadProcessId(h, out var pid);
            if (!pids.Contains((int)pid)) return true;
            if (!GetWindowRect(h, out var rect)) return true;
            var w = Math.Max(0, rect.Right - rect.Left);
            var hgt = Math.Max(0, rect.Bottom - rect.Top);
            var area = (long)w * hgt;
            if (area > bestArea)
            {
                bestArea = area;
                best = h;
            }
            return true;
        }, IntPtr.Zero);
        return best;
    }

    /// <summary>
    /// 切回游戏窗口并发送 !setbot N：按 J 打开公屏聊天 → 逐字符键入 ASCII 指令 → 回车提交。
    /// 每步核对前台窗口仍是游戏且没有按住修饰键；任一步失焦立即中止，避免把指令打到别的窗口。
    /// </summary>
    public static async Task<(bool Ok, string Message)> SendSetBotsAsync(GameProfile profile, int bots)
    {
        if (bots is < 0 or > 254)
        {
            return (false, "人机人数须在 0～254 之间（!setbot 上限 254）。");
        }

        var hwnd = FindGameWindow(profile);
        if (hwnd == IntPtr.Zero)
        {
            return (false, "未检测到正在运行的 BF1 游戏窗口。请先进入对局（部署界面或已部署），再点「对局中立即执行」。");
        }

        var command = FormatCommand(bots);
        var focused = await TryFocusAsync(hwnd);
        if (!focused.Ok) return focused;

        try
        {
            await PressScanKeyAsync(VkJ, 75, hwnd);
            await Task.Delay(120);
            foreach (var ch in command)
            {
                if (!IsGameFocused(hwnd)) return Aborted(command);
                TypeUnicode(ch, hwnd);
                await Task.Delay(24);
            }
            await Task.Delay(80);
            await PressScanKeyAsync(VkReturn, 75, hwnd);
        }
        catch (Exception ex)
        {
            return (false, $"聊天发送异常：{ex.Message}。可点「复制指令」后在游戏聊天栏手动粘贴 {command}。");
        }

        return (true, $"已切回游戏发送 {command}（{bots} 人机），对局中即时生效；如游戏处于暂停菜单，请先返回战场再重试。");
    }

    private static (bool Ok, string Message) Aborted(string command) =>
        (false, $"发送中游戏失去前台或按住了修饰键，已中止，避免误发到别的窗口。可点「复制指令」后手动发送 {command}。");

    private static async Task<(bool Ok, string Message)> TryFocusAsync(IntPtr hwnd)
    {
        if (GetForegroundWindow() != hwnd)
        {
            var fg = GetForegroundWindow();
            var fgTid = fg != IntPtr.Zero ? GetWindowThreadProcessId(fg, out _) : 0;
            var targetTid = GetWindowThreadProcessId(hwnd, out _);
            var myTid = GetCurrentThreadId();
            if (fgTid != 0) AttachThreadInput(myTid, fgTid, true);
            if (targetTid != 0) AttachThreadInput(myTid, targetTid, true);
            try
            {
                ShowWindow(hwnd, SwRestore);
                BringWindowToTop(hwnd);
                SetForegroundWindow(hwnd);
            }
            finally
            {
                if (targetTid != 0) AttachThreadInput(myTid, targetTid, false);
                if (fgTid != 0) AttachThreadInput(myTid, fgTid, false);
            }
            await Task.Delay(220);
        }
        if (GetForegroundWindow() != hwnd)
        {
            return (false, "无法把 BF1 窗口切到前台（可能被其他全屏窗口挡住或权限不足）。请手动点一下游戏窗口后重试，或复制指令手动发送。");
        }
        return (true, "");
    }

    private static bool IsGameFocused(IntPtr hwnd)
    {
        if (GetForegroundWindow() != hwnd) return false;
        if (ModifierHeld()) return false;
        return true;
    }

    private static bool ModifierHeld() =>
        (GetAsyncKeyState(VkShift) & 0x8000) != 0 ||
        (GetAsyncKeyState(VkControl) & 0x8000) != 0 ||
        (GetAsyncKeyState(VkMenu) & 0x8000) != 0;

    private static async Task PressScanKeyAsync(ushort vk, int holdMs, IntPtr hwnd)
    {
        if (!IsGameFocused(hwnd)) throw new InvalidOperationException("游戏失去前台");
        var scan = (ushort)MapVirtualKeyW(vk, MapVkToVsc);
        SendKey(scan, KeyEventFScanCode);
        await Task.Delay(holdMs);
        SendKey(scan, KeyEventFScanCode | KeyEventFKeyUp);
    }

    private static void TypeUnicode(char ch, IntPtr hwnd)
    {
        // 同步发送单个字符，保持调用方逐字符校验前台的语义
        _ = hwnd;
        SendKey((ushort)ch, KeyEventFUnicode);
        SendKey((ushort)ch, KeyEventFUnicode | KeyEventFKeyUp);
    }

    private static void SendKey(ushort wScan, uint flags)
    {
        var input = new INPUT
        {
            type = InputKeyboard,
            u = new INPUTUNION
            {
                ki = new KEYBDINPUT
                {
                    wVk = 0,
                    wScan = wScan,
                    dwFlags = flags,
                    time = 0,
                    dwExtraInfo = IntPtr.Zero,
                },
            },
        };
        var sent = SendInput(1, [input], InputSize);
        if (sent != 1)
        {
            var err = Marshal.GetLastWin32Error();
            throw new Win32Exception(err, err == 5
                ? "系统权限不足（UIPI 拦截），请以管理员身份运行 BFL"
                : $"SendInput 失败（错误码 {err}）");
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public INPUTUNION u;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct INPUTUNION
    {
        [FieldOffset(0)] public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKeyW(uint uCode, uint uMapType);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool BringWindowToTop(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
}
