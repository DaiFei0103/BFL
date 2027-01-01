using System.Diagnostics;
using System.Runtime.InteropServices;
using BFL.Models;

namespace BFL.Services;

/// <summary>
/// BF5 小队积分（增援点数 / Requisition Points）纯内存控制服务。
/// 只作用于真人所在的小队，不影响人机小队；只使用 RPM/WPM，不开远程线程、不改 .text、不依赖 Lua 插件。
///
/// 反汇编定位依据（Tonga.dll v1.0.78 实测）：
/// - SquadManager:GetRequisitionPoints(teamId, squadId)：
///   在 Tonga 维护的队伍对象指针列表（Tonga.dll+0x74a488 .. +0x74a490）中找 teamId 匹配项：
///   teamObj 的 +0x28 指向队伍信息结构，其 +0x20 为 teamId（u32）；
///   小队积分为 int32 [teamObj + 0x240 + (squadId-1)*4]，有效小队范围 1..64，数值上限 0xFFFFFF（引擎原函数钳制值）。
/// - 真人定位：服务端全局 u64(0x144769960) -> +0x60 为服务端 PlayerManager，
///   玩家指针向量 +0x2b0/+0x2b8（备选 +0x2d0/+0x2d8）；ServerPlayer 上：
///   onlineId = u64(p+0x38)（人机为 0，真人为 EA 大整数 ID）、teamId = i32(p+0x1c48)、
///   squadId = i32(p + u32(0x14422cb00) + 0x30)。
/// - 客户端小队栏积分显示会自动跟随该内存值刷新（已实机截图验证）。
/// </summary>
public static class Bf5SquadPointsService
{
    public const int MaxEnginePoints = 0xFFFFFF; // 引擎加减积分函数内部钳制上限（16,777,215）

    private const ulong RvaServerGlobal = 0x144769960UL;
    private const ulong RvaSqOffsetSlot = 0x14422cb00UL;
    private const int TongaVecBeginOffset = 0x74a488;
    private const int TongaVecEndOffset = 0x74a490;

    private const int SpOnlineIdOffset = 0x38;
    private const int SpTeamIdOffset = 0x1c48;
    private const int SpSquadInnerOffset = 0x30;

    private const uint PROCESS_ALL_ACCESS = 0x001F0FFF;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadProcessMemory(IntPtr hProcess, IntPtr lpBaseAddress, byte[] lpBuffer, UIntPtr dwSize, out UIntPtr lpNumberOfBytesRead);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool WriteProcessMemory(IntPtr hProcess, IntPtr lpBaseAddress, byte[] lpBuffer, UIntPtr dwSize, out UIntPtr lpNumberOfBytesWritten);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

    private sealed record Options(bool LockOn, int LockValue, bool NoDeduct, double Multiplier);

    private static readonly object ThreadLock = new();
    private static volatile Options _options = new(false, 100000, false, 1.0);
    private static long _optionsVersion;
    private static int _workerStarted;
    private static volatile string _statusText = "未启用小队积分功能";

    /// <summary>最近一次维护状态描述，供面板状态栏显示。</summary>
    public static string StatusText => _statusText;

    private static bool IsFeatureActive(Options o) => o.LockOn || o.NoDeduct || o.Multiplier > 1.0001;

    /// <summary>从服务器配置更新积分功能参数；任一功能开启时会自动启动后台维护线程。</summary>
    public static void ApplyConfig(Bf5ServerConfig? config)
    {
        int lockVal = Math.Clamp(config?.SquadPointsLockValue ?? 100000, 0, MaxEnginePoints);
        double mult = config?.SquadPointsGainMultiplier ?? 1.0;
        if (double.IsNaN(mult) || double.IsInfinity(mult)) mult = 1.0;
        mult = Math.Clamp(mult, 1.0, 100.0);
        bool lockOn = config?.SquadPointsLock ?? false;
        bool noDeduct = config?.SquadPointsNoDeduct ?? false;

        var next = new Options(lockOn, lockVal, noDeduct, mult);
        bool changed = _options != next;
        _options = next;
        if (changed) Interlocked.Increment(ref _optionsVersion);

        if (!IsFeatureActive(next))
        {
            _statusText = "小队积分功能未开启";
            return;
        }

        EnsureWorker();
        if (changed)
        {
            try
            {
                Bf5Session.ReportLog($"[小队积分] 参数更新：锁定={(lockOn ? lockVal.ToString() : "关")}，不扣积分={(noDeduct ? "开" : "关")}，获取倍率={mult:0.##}");
            }
            catch { }
        }
    }

    private static void EnsureWorker()
    {
        if (Volatile.Read(ref _workerStarted) == 1) return;
        lock (ThreadLock)
        {
            if (_workerStarted == 1) return;
            var t = new Thread(WorkerLoop)
            {
                IsBackground = true,
                Name = "BFL-BF5-SquadPoints",
            };
            t.Start();
            _workerStarted = 1;
        }
    }

    // ---------------- 内存读取辅助 ----------------

    private static byte[] ReadBytes(IntPtr h, ulong addr, int size)
    {
        byte[] buf = new byte[size];
        if (addr == 0 || !ReadProcessMemory(h, new IntPtr((long)addr), buf, (UIntPtr)size, out UIntPtr read) || read.ToUInt64() != (ulong)size)
            return Array.Empty<byte>();
        return buf;
    }

    private static ulong U64(IntPtr h, ulong addr)
    {
        byte[] b = ReadBytes(h, addr, 8);
        return b.Length == 8 ? BitConverter.ToUInt64(b, 0) : 0UL;
    }

    private static uint U32(IntPtr h, ulong addr)
    {
        byte[] b = ReadBytes(h, addr, 4);
        return b.Length == 4 ? BitConverter.ToUInt32(b, 0) : 0U;
    }

    private static int I32(IntPtr h, ulong addr)
    {
        byte[] b = ReadBytes(h, addr, 4);
        return b.Length == 4 ? BitConverter.ToInt32(b, 0) : -1;
    }

    private static bool WriteI32(IntPtr h, ulong addr, int value)
    {
        byte[] b = BitConverter.GetBytes(value);
        return WriteProcessMemory(h, new IntPtr((long)addr), b, (UIntPtr)4, out _);
    }

    // ---------------- 结构定位 ----------------

    private static bool TryGetSpm(IntPtr h, out ulong spm)
    {
        spm = 0;
        ulong sg = U64(h, RvaServerGlobal);
        if (sg == 0) return false;
        spm = U64(h, sg + 0x60);
        return spm != 0;
    }

    private static ulong FindHumanPlayer(IntPtr h, ulong spm)
    {
        ulong[] pairs = { 0x2b0UL, 0x2d0UL };
        foreach (ulong off in pairs)
        {
            ulong b = U64(h, spm + off);
            ulong e = U64(h, spm + (off + 8));
            if (b == 0 || e <= b || e - b > 0x2000) continue;
            for (ulong q = b; q < e; q += 8)
            {
                ulong p = U64(h, q);
                if (p == 0) continue;
                ulong oid = U64(h, p + SpOnlineIdOffset);
                if (oid == 0) continue; // onlineId == 0 为人机
                int team = I32(h, p + SpTeamIdOffset);
                if (team is 1 or 2) return p;
            }
        }
        return 0;
    }

    private static ulong FindTeamObj(IntPtr h, ulong tongaBase, int teamId)
    {
        ulong b = U64(h, tongaBase + TongaVecBeginOffset);
        ulong e = U64(h, tongaBase + TongaVecEndOffset);
        if (b == 0 || e <= b || e - b > 0x10000) return 0;
        for (ulong p = b; p < e; p += 8)
        {
            ulong teamObj = U64(h, p);
            if (teamObj == 0) continue;
            ulong info = U64(h, teamObj + 0x28);
            if (info != 0 && U32(h, info + 0x20) == (uint)teamId) return teamObj;
        }
        return 0;
    }

    private static ulong FindModuleBase(int pid, string moduleName)
    {
        try
        {
            using var pr = Process.GetProcessById(pid);
            foreach (ProcessModule m in pr.Modules)
            {
                if (m.ModuleName.Equals(moduleName, StringComparison.OrdinalIgnoreCase))
                    return (ulong)m.BaseAddress.ToInt64();
            }
        }
        catch { }
        return 0;
    }

    // ---------------- 主维护循环 ----------------

    private static void WorkerLoop()
    {
        int curPid = 0;
        IntPtr h = IntPtr.Zero;
        ulong tongaBase = 0;
        ulong humanPtr = 0;
        ulong teamObjCache = 0;
        int cachedTeamId = 0;
        uint sqOffsetDelta = 0;
        long nextSlowCheckTick = 0;

        // 积分差分跟踪状态
        ulong trackedAddr = 0;
        int prevValue = 0;
        long lastOptVersion = -1;

        try
        {
            while (true)
            {
                try
                {
                    Options opt = _options;
                    long ver = Interlocked.Read(ref _optionsVersion);
                    if (ver != lastOptVersion)
                    {
                        lastOptVersion = ver;
                        // 参数切换（含锁定/全关后重开）时以当前实际积分重新建立基准，避免把历史差额误当扣费补回
                        trackedAddr = 0;
                    }
                    if (!IsFeatureActive(opt))
                    {
                        Thread.Sleep(300);
                        continue;
                    }

                    long now = Environment.TickCount64;
                    if (h == IntPtr.Zero || now >= nextSlowCheckTick)
                    {
                        nextSlowCheckTick = now + 2000;
                        if (h != IntPtr.Zero)
                        {
                            bool exited = WaitForSingleObject(h, 0) == 0; // WAIT_OBJECT_0：进程已终止
                            if (exited)
                            {
                                CloseHandle(h);
                                h = IntPtr.Zero;
                                curPid = 0;
                                tongaBase = 0;
                                humanPtr = 0;
                                teamObjCache = 0;
                                trackedAddr = 0;
                            }
                        }

                        if (h == IntPtr.Zero)
                        {
                            int foundPid = 0;
                            foreach (var p in Process.GetProcessesByName("bfv"))
                            {
                                foundPid = p.Id;
                                p.Dispose();
                                break;
                            }
                            foreach (var p in Process.GetProcessesByName("bfv")) p.Dispose();

                            if (foundPid == 0)
                            {
                                _statusText = "小队积分：等待战地 5 启动（已开启）";
                                Thread.Sleep(500);
                                continue;
                            }

                            if (curPid != foundPid && h != IntPtr.Zero)
                            {
                                CloseHandle(h);
                                h = IntPtr.Zero;
                            }
                            curPid = foundPid;
                            h = OpenProcess(PROCESS_ALL_ACCESS, false, curPid);
                            if (h == IntPtr.Zero)
                            {
                                _statusText = "小队积分：无法打开游戏进程句柄";
                                Thread.Sleep(1000);
                                continue;
                            }
                            tongaBase = FindModuleBase(curPid, "Tonga.dll");
                            humanPtr = 0;
                            teamObjCache = 0;
                            trackedAddr = 0;
                            prevValue = 0;
                        }

                        if (tongaBase == 0)
                        {
                            tongaBase = FindModuleBase(curPid, "Tonga.dll");
                            if (tongaBase == 0)
                            {
                                _statusText = "小队积分：已挂载游戏，等待 Tonga.dll 加载";
                                Thread.Sleep(500);
                                continue;
                            }
                        }
                    }

                    if (h == IntPtr.Zero || tongaBase == 0) continue;
                    if (!TryGetSpm(h, out ulong spm))
                    {
                        _statusText = "小队积分：已就绪，等待进入对局";
                        trackedAddr = 0;
                        Thread.Sleep(300);
                        continue;
                    }

                    // 真人指针定期复核（onlineId 失效或超出合理内存值时重找）
                    if (humanPtr == 0 || U64(h, humanPtr + SpOnlineIdOffset) == 0)
                    {
                        humanPtr = FindHumanPlayer(h, spm);
                    }
                    if (humanPtr == 0)
                    {
                        _statusText = "小队积分：等待真人加入对局";
                        trackedAddr = 0;
                        Thread.Sleep(250);
                        continue;
                    }

                    if (sqOffsetDelta == 0) sqOffsetDelta = U32(h, RvaSqOffsetSlot);

                    int teamId = I32(h, humanPtr + SpTeamIdOffset);
                    int squadId = sqOffsetDelta != 0 ? I32(h, humanPtr + (ulong)sqOffsetDelta + SpSquadInnerOffset) : 0;
                    if (teamId is not (1 or 2) || squadId < 1 || squadId > 64)
                    {
                        _statusText = "小队积分：等待你进入小队（未分队）";
                        trackedAddr = 0;
                        Thread.Sleep(200);
                        continue;
                    }

                    if (teamObjCache == 0 || cachedTeamId != teamId || U32(h, U64(h, teamObjCache + 0x28) + 0x20) != (uint)teamId)
                    {
                        teamObjCache = FindTeamObj(h, tongaBase, teamId);
                        cachedTeamId = teamObjCache != 0 ? teamId : 0;
                    }
                    if (teamObjCache == 0)
                    {
                        _statusText = "小队积分：正在定位队伍数据";
                        trackedAddr = 0;
                        Thread.Sleep(200);
                        continue;
                    }

                    ulong addr = teamObjCache + 0x240 + (ulong)(squadId - 1) * 4;
                    byte[] raw = ReadBytes(h, addr, 4);
                    if (raw.Length != 4) { Thread.Sleep(100); continue; }
                    int cur = BitConverter.ToInt32(raw, 0);

                    if (trackedAddr != addr)
                    {
                        // 换小队 / 换图重开：重置基准，避免把旧小队的差额算入
                        trackedAddr = addr;
                        prevValue = cur;
                    }

                    int newVal = cur;
                    if (opt.LockOn)
                    {
                        newVal = opt.LockValue;
                    }
                    else
                    {
                        int delta = cur - prevValue;
                        long acc = cur;
                        if (opt.NoDeduct && delta < 0)
                        {
                            acc = prevValue; // 抵消外部扣费（召唤支援）
                        }
                        else if (opt.Multiplier > 1.0001 && delta > 0)
                        {
                            acc = (long)cur + (long)Math.Round(delta * (opt.Multiplier - 1.0));
                        }
                        newVal = (int)Math.Clamp(acc, 0L, (long)MaxEnginePoints);
                    }

                    if (newVal != cur)
                    {
                        if (WriteI32(h, addr, newVal)) prevValue = newVal;
                    }
                    else
                    {
                        prevValue = cur;
                    }

                    _statusText = $"小队积分：生效中（你的小队 {teamId}-{squadId}，当前积分 {newVal}）";
                    Thread.Sleep(40);
                }
                catch
                {
                    // 单次读取异常（如进程退出中）：下一轮重挂句柄
                    Thread.Sleep(500);
                }
            }
        }
        finally
        {
            if (h != IntPtr.Zero) CloseHandle(h);
        }
    }
}
