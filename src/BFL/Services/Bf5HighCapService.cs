using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using BFL.Models;

namespace BFL.Services;

/// <summary>
/// BF5 高容量（&gt;64，最高 128 人）纯内存扩容服务。与实机验证通过的 arr134_v8 脚本逻辑一致：
/// 1) 进程 PID 一出现即挂载：
///    - 前 12 秒零休眠紧循环直写 cfg+0x20（MaxPlayerCount，TARGET=人数+6，128 人对应 134），
///      让两端 PlayerManager 在原生构造时都拿到 134（网络序列化位宽都是 8/8，完全一致）；
///      12 秒后切回 15ms 温和维护写，避免持续抢占进程内存锁。
///    - 全程不碰启动期的 .text（启动自检发现代码改动会主动退出）。
/// 2) 到主菜单后才打三处补丁：
///    - A1（0x140e423dd）：位图池刷新汇总位循环上限改为 128；
///    - ServerOnlineModule 容量补丁（0x140a2feb7，代码洞跳板）：[r14+0x51c] 固定写 TARGET，
///      让 0x190 步长的事件字符串数组按 134 项原生分配（否则第 71 人起越界 strncmp 崩溃）；
///    - Tonga.dll 内嵌 Lua MaxPlayerCount（tonga_base+0x4d2741）："70" 改为 "134"。
/// 3) RCON 的 m_MaxClientCount 与 DISPATCH max_players 保持 64（Tonga 写 nset40 = 64+6 = 70），
///    保证 EA 登录认证 nonceSize=32 正常通过；EA 通过后（TLOG 见 nonceSize=32 / Server is online 或已进入对局）
///    再把 net+0x46d0（CreatePlayer 动态上限）写成 TARGET，解除加人 70 人封顶。
/// 只用 RPM/WPM/VirtualProtectEx/VirtualAllocEx/VirtualQueryEx，不创建任何远程线程。
/// </summary>
public static class Bf5HighCapService
{
    public const int EaSafeMaxClientCount = 64;
    public const int MaxSupportedPlayers = 128;

    private const int RvaCfgGroup = 0x43c4f50;     // 0x1443c4f50 - 0x140000000 = 0x43c4f50：Game 配置组指针（+0x20 为容量）
    private const int RvaServerGame = 0x4769960;   // 0x144769960 - 0x140000000：服务端全局对象（+0x60 PM，+0x68 net）
    private const int RvaClientGlobal = 0x474a2a8; // 0x14474a2a8 - 0x140000000：客户端全局对象（+0x60 客户端 PM）
    private const int RvaA1Patch = 0xe423dd;       // 0x140e423dd - 0x140000000
    private const int RvaArrCapSite = 0xa2feb7;    // 0x140a2feb7 - 0x140000000
    private const int RvaArrCapBack = 0xa2fec1;    // 0x140a2fec1 - 0x140000000
    private const int TongaLuaMaxPlayersRva = 0x4d2741;

    private static readonly IntPtr PreferredExeBase = new(0x140000000L);
    private static readonly byte[] A1Expected = Convert.FromHexString("413b8284000000729a");
    private static readonly byte[] A1Patched = Convert.FromHexString("3d80000000729c9090");
    private static readonly byte[] ArrCapExpected = Convert.FromHexString("8b40404189861c050000");

    private static readonly object Sync = new();
    private static IntPtr _hProc = IntPtr.Zero;
    private static int _pid;
    private static uint _target = 134;
    private static IntPtr _exeBase;
    private static IntPtr _cfgGroupSlot;
    private static long _tightUntilTick;
    private static long _tightWrites;
    private static long _tightFirstCfgTick = -1;
    private static volatile bool _tightSummaryLogged;
    private static CancellationTokenSource? _cts;

    private static volatile bool _cfgWriteEnabled = true;
    private static volatile bool _netUp;
    private static volatile bool _menuPatched;
    private static volatile bool _clientPmMismatch;
    private static string? _tlogPath;
    private static long _tlogPos = -1;

    public static bool IsHighCapRequested(int maxPlayers) => maxPlayers > EaSafeMaxClientCount;

    /// <summary>超过 64 人的配置在 RCON m_MaxClientCount 上固定下发 64，保证 EA 认证通过。</summary>
    public static bool ShouldUseEaSafeWireCount(int maxPlayers) => maxPlayers > EaSafeMaxClientCount;

    public static int ComputeTargetCapacity(int maxPlayers) =>
        Math.Clamp(maxPlayers, 65, MaxSupportedPlayers) + 6;

    public static int ComputeBotCount(int maxPlayers) =>
        Math.Max(1, Math.Clamp(maxPlayers, 1, MaxSupportedPlayers) - 1);

    /// <summary>
    /// 在点击 DISPATCH 启动按钮之前调用：预起后台高优先级监视线程，bfv.exe 新 PID 一出现（毫秒级）立即挂载紧循环写，
    /// 不依赖主流程 500ms 轮询或 Process.MainModule 模块枚举（后者非常慢会错过客户端 PM 构造窗口）。
    /// </summary>
    public static void PrewarmForNextLaunch(int maxPlayers, Action<string>? log = null)
    {
        var excluded = new HashSet<int>();
        foreach (int pid in GetBfvPidsFast()) excluded.Add(pid);
        uint target = (uint)ComputeTargetCapacity(maxPlayers);

        var thread = new Thread(() =>
        {
            long deadline = Environment.TickCount64 + 90_000;
            while (Environment.TickCount64 < deadline)
            {
                foreach (int pid in GetBfvPidsFast())
                {
                    if (excluded.Contains(pid)) continue;
                    if (StartEarly(pid, maxPlayers, Bf5Session.ReportLog))
                    {
                        log?.Invoke($"高容量预监视线程已在 PID {pid} 出现瞬间抢先挂载（目标容量 {target}）");
                        return;
                    }
                }
                Thread.Sleep(5);
            }
        })
        {
            IsBackground = true,
            Priority = ThreadPriority.AboveNormal,
            Name = "BFL-BF5-HighCap-Prewarm",
        };
        thread.Start();
    }

    private static List<int> GetBfvPidsFast()
    {
        var list = new List<int>(2);
        try
        {
            foreach (var p in Process.GetProcessesByName("bfv"))
            {
                list.Add(p.Id);
                p.Dispose();
            }
        }
        catch
        {
            // 忽略瞬时进程退出导致的枚举异常
        }
        return list;
    }

    /// <summary>
    /// 在 bfv.exe PID 刚出现时立即挂载（新拉起的游戏最关键，客户端 PM 约在进程创建后 ~2.1s 构造）。
    /// 重复对同一 PID 调用不会重置紧循环计时器。
    /// </summary>
    public static bool StartEarly(int gamePid, int maxPlayers, Action<string>? log = null)
    {
        if (gamePid <= 0) return false;
        uint target = (uint)ComputeTargetCapacity(maxPlayers);

        lock (Sync)
        {
            if (_pid == gamePid && _hProc != IntPtr.Zero && _target == target)
            {
                return true;
            }

            StopSessionLocked();

            IntPtr h = OpenProcess(ProcessAllAccess, false, gamePid);
            if (h == IntPtr.Zero)
            {
                log?.Invoke($"高容量内存服务：OpenProcess 失败（PID {gamePid}，错误码 {Marshal.GetLastWin32Error()}）");
                return false;
            }

            _hProc = h;
            _pid = gamePid;
            _target = target;
            _exeBase = FindModuleBase(gamePid, "bfv.exe");
            if (_exeBase == IntPtr.Zero) _exeBase = PreferredExeBase;
            _cfgGroupSlot = _exeBase + RvaCfgGroup;
            _tightUntilTick = Environment.TickCount64 + 12000;
            _tightWrites = 0;
            _tightFirstCfgTick = -1;
            _tightSummaryLogged = false;
            _cfgWriteEnabled = true;
            _netUp = false;
            _menuPatched = false;
            _clientPmMismatch = false;

            _tlogPath = FindLatestTlog();
            _tlogPos = GetFileLength(_tlogPath);

            var cts = new CancellationTokenSource();
            _cts = cts;
            var writer = new Thread(() => ConfigWriterLoop(cts.Token))
            {
                IsBackground = true,
                Priority = ThreadPriority.AboveNormal,
                Name = "BFL-BF5-HighCap-CfgWriter",
            };
            var netWatch = new Thread(() => NetWatchLoop(cts.Token))
            {
                IsBackground = true,
                Name = "BFL-BF5-HighCap-NetWatch",
            };
            writer.Start();
            netWatch.Start();

            log?.Invoke($"高容量内存服务已挂载 PID {gamePid}：目标容量 {target}（启动紧循环直写 12 秒，EA 认证前 RCON 保持 64）");
            return true;
        }
    }

    /// <summary>
    /// 到主菜单后执行三处补丁，并核对客户端 PlayerManager 是否原生建成目标容量（134）。
    /// 若客户端 PM 不是目标容量（例如游戏没从 BFL 启动、错过了启动窗口），自动恢复 cfg20 为客户端容量，
    /// 保证两端 PM 位宽一致、不掉线，只退回普通人数并提示从 BFL 重新启动。
    /// </summary>
    public static bool EnsureMenuPatches(int gamePid, Action<string>? log = null)
    {
        lock (Sync)
        {
            if (_pid != gamePid || _hProc == IntPtr.Zero)
            {
                StartEarly(gamePid, (int)_target - 6, log);
            }
        }

        if (!IsProcessAlive(gamePid))
        {
            log?.Invoke("高容量补丁：bfv.exe 已退出");
            return false;
        }

        bool a1Ok;
        bool arrOk;
        bool luaOk;
        lock (Sync)
        {
            if (!_menuPatched)
            {
                a1Ok = PatchInlineWait(GetExeBase() + RvaA1Patch, A1Expected, A1Patched, 30, 100);
                arrOk = ApplyArrCapPatch(GetExeBase() + RvaArrCapSite, GetExeBase() + RvaArrCapBack, _target, log);
                luaOk = ApplyLuaPatch(_target, log);
            }
            else
            {
                a1Ok = arrOk = luaOk = true;
            }
        }

        uint clientPmCap = ReadClientPmCapacity();
        if (clientPmCap == _target && a1Ok && arrOk && luaOk)
        {
            _menuPatched = true;
            _clientPmMismatch = false;
            _cfgWriteEnabled = true;
            log?.Invoke($"128 人内存补丁已就位：A1={a1Ok}、数组容量补丁={arrOk}、Lua MaxPlayerCount={luaOk}，两端 PM 容量={clientPmCap}");
            return true;
        }

        if (clientPmCap != _target && clientPmCap > 0 && clientPmCap < 512)
        {
            // 客户端 PM 已按其它容量建好：停止把 cfg20 写成 134，并把 cfg20 对齐回客户端容量，避免两端位宽不一致掉线。
            _clientPmMismatch = true;
            _netUp = false;
            uint pmCapCopy = clientPmCap;
            lock (Sync)
            {
                _cfgWriteEnabled = false;
            }
            IntPtr cfgp = ReadU64(GetExeBase() + RvaCfgGroup);
            if (cfgp != IntPtr.Zero)
            {
                WriteProtectedU32(cfgp + 0x20, pmCapCopy);
            }
            log?.Invoke($"提示：当前游戏客户端 PM 容量={clientPmCap}（非本次 BFL 启动时挂载，非 {_target}）。已自动对齐回普通容量防止掉线；如需 {MaxSupportedPlayers} 人，请完全退出 bfv.exe 后从 BFL「启动游戏」启动。");
        }
        else
        {
            log?.Invoke($"高容量菜单补丁未完全成功（A1={a1Ok}，数组={arrOk}，Lua={luaOk}，客户端PM容量={clientPmCap}）");
        }
        return false;
    }

    /// <summary>面板点击「开局 / 换图」前调用：确保内存服务已挂载且菜单补丁已打。</summary>
    public static void PrepareForServer(Bf5ServerConfig config)
    {
        if (config.MaxPlayers <= EaSafeMaxClientCount) return;

        int pid = FindBfvPid();
        if (pid <= 0) return;

        Action<string> log = Bf5Session.ReportLog;

        StartEarly(pid, config.MaxPlayers, log);

        var state = Bf5Session.State;
        bool menuLike = state is not null &&
                        (state.State == "12" || state.State == "13") &&
                        (state.InMainMenu || string.IsNullOrEmpty(state.Level) ||
                         state.Level.Contains("frontend", StringComparison.OrdinalIgnoreCase));
        if (menuLike && !_clientPmMismatch)
        {
            EnsureMenuPatches(pid, log);
        }
        else if (state?.InMatch == true)
        {
            // 已在局中且客户端 PM 容量正常时，放行 net46d0 维护
            if (ReadClientPmCapacity() == _target) _netUp = true;
        }
    }

    public static void NotifyGameExited(int gamePid)
    {
        lock (Sync)
        {
            if (_pid == gamePid)
            {
                StopSessionLocked();
            }
        }
    }

    private static void StopSessionLocked()
    {
        try { _cts?.Cancel(); } catch { }
        try { _cts?.Dispose(); } catch { }
        _cts = null;
        if (_hProc != IntPtr.Zero)
        {
            try { CloseHandle(_hProc); } catch { }
            _hProc = IntPtr.Zero;
        }
        _pid = 0;
        _exeBase = IntPtr.Zero;
        _menuPatched = false;
        _netUp = false;
        _cfgWriteEnabled = false;
    }

    private static IntPtr GetExeBase() =>
        _exeBase != IntPtr.Zero ? _exeBase : PreferredExeBase;

    private static void ConfigWriterLoop(CancellationToken ct)
    {
        // 全程禁止在此循环里调用 Process.GetProcessById / Process.Modules（单次数十毫秒会毁掉紧循环窗口）
        byte[] val4 = BitConverter.GetBytes(_target);
        byte[] readBuf = new byte[8];
        IntPtr cfgSlot = _cfgGroupSlot != IntPtr.Zero ? _cfgGroupSlot : GetExeBase() + RvaCfgGroup;
        DiagLog($"writer start: exeBase=0x{GetExeBase().ToInt64():X} cfgSlot=0x{cfgSlot.ToInt64():X} target={_target}");
        long lastAliveCheck = 0;
        long firstCfgMs = -1;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                long now = Environment.TickCount64;
                if (now - lastAliveCheck > 500)
                {
                    lastAliveCheck = now;
                    if (WaitForSingleObject(_hProc, 0) == WaitObject0)
                    {
                        return;
                    }
                }

                if (_cfgWriteEnabled && now < _tightUntilTick)
                {
                    if (ReadProcessMemory(_hProc, cfgSlot, readBuf, (UIntPtr)8, out UIntPtr nr) && nr.ToUInt64() == 8)
                    {
                        long raw = BitConverter.ToInt64(readBuf, 0);
                        // 启动早期全局槽会短暂存放 0x7FFA... 区间的非配置组数据，必须过滤：
                        // 真实 Game 配置组分配在普通进程堆（< 1TB，例如 0x3524b820）。
                        if (raw >= 0x100000L && raw < 0x100000000000L)
                        {
                            if (Interlocked.CompareExchange(ref _tightFirstCfgTick, now, -1) == -1)
                            {
                                firstCfgMs = now;
                                DiagLog($"heap cfgp accepted: 0x{raw:X} at tick={now} (tightUntil={_tightUntilTick})");
                            }
                            IntPtr dst = new IntPtr(raw) + 0x20;
                            for (int i = 0; i < 32; i++)
                            {
                                WriteProcessMemory(_hProc, dst, val4, (UIntPtr)4, out _);
                            }
                            Interlocked.Add(ref _tightWrites, 32);
                        }
                    }
                    continue;
                }

                if (!_tightSummaryLogged)
                {
                    _tightSummaryLogged = true;
                    DiagLog($"tight phase ended: writes={_tightWrites}, firstCfgAcceptedAt={firstCfgMs}");
                }

                if (_cfgWriteEnabled && ReadProcessMemory(_hProc, cfgSlot, readBuf, (UIntPtr)8, out UIntPtr nr2) && nr2.ToUInt64() == 8)
                {
                    long v = BitConverter.ToInt64(readBuf, 0);
                    if (v >= 0x100000L && v < 0x100000000000L)
                    {
                        WriteProcessMemory(_hProc, new IntPtr(v) + 0x20, val4, (UIntPtr)4, out _);
                    }
                }
                Thread.Sleep(15);
            }
            catch (Exception ex)
            {
                DiagLog("writer exception: " + ex.Message);
                Thread.Sleep(2);
            }
        }
    }

    private static readonly object DiagLock = new();
    private static string? _diagPath;

    private static void DiagLog(string msg)
    {
        try
        {
            lock (DiagLock)
            {
                if (_diagPath is null)
                {
                    string dir = Path.Combine(AppContext.BaseDirectory, "logs");
                    if (!Directory.Exists(dir))
                    {
                        dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BFL", "Logs");
                    }
                    Directory.CreateDirectory(dir);
                    _diagPath = Path.Combine(dir, "highcap-writer.log");
                }
                File.AppendAllText(_diagPath, $"[{DateTime.Now:HH:mm:ss.fff}] (pid={_pid}) {msg}" + Environment.NewLine);
            }
        }
        catch
        {
            // 诊断日志失败不影响功能
        }
    }

    private static void NetWatchLoop(CancellationToken ct)
    {
        long lastTlogScan = 0;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (WaitForSingleObject(_hProc, 0) == WaitObject0)
                {
                    return;
                }

                long now = Environment.TickCount64;
                if (!_netUp && now - lastTlogScan >= 250)
                {
                    lastTlogScan = now;
                    if (!_clientPmMismatch && (ScanTlogForAuthSuccess() || Bf5Session.State?.InMatch == true))
                    {
                        _netUp = true;
                    }
                }

                if (_netUp)
                {
                    IntPtr gs = ReadU64(GetExeBase() + RvaServerGame);
                    if (gs != IntPtr.Zero)
                    {
                        IntPtr net = ReadU64(gs + 0x68);
                        if (net != IntPtr.Zero)
                        {
                            WriteProcessMemory(_hProc, net + 0x46d0, BitConverter.GetBytes(_target), (UIntPtr)4, out _);
                        }
                    }
                    Thread.Sleep(10);
                }
                else
                {
                    Thread.Sleep(150);
                }
            }
            catch
            {
                Thread.Sleep(50);
            }
        }
    }

    private static bool ScanTlogForAuthSuccess()
    {
        try
        {
            string? path = FindLatestTlog();
            if (path is null) return false;
            if (!string.Equals(path, _tlogPath, StringComparison.OrdinalIgnoreCase))
            {
                _tlogPath = path;
                _tlogPos = 0;
            }
            long len = GetFileLength(path);
            if (len < _tlogPos) _tlogPos = 0;
            if (len <= _tlogPos) return false;

            // 重叠 64 字节防止关键词恰好跨块被切断
            long readStart = Math.Max(0, _tlogPos - 64);
            int count = (int)Math.Min(len - readStart, 4 * 1024 * 1024);
            if (count <= 0) return false;

            byte[] buf = new byte[count];
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                fs.Seek(readStart, SeekOrigin.Begin);
                int off = 0;
                while (off < count)
                {
                    int n = fs.Read(buf, off, count - off);
                    if (n <= 0) break;
                    off += n;
                }
                count = off;
                _tlogPos = readStart + off;
            }
            string text = Encoding.ASCII.GetString(buf, 0, count);
            return text.Contains("nonceSize=32", StringComparison.Ordinal) ||
                   text.Contains("Server is online", StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    private static string? FindLatestTlog()
    {
        try
        {
            string root = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Dispatch", "TONGA");
            string? best = null;
            DateTime bestTime = DateTime.MinValue;
            foreach (string sub in new[] { "logs", string.Empty })
            {
                string dir = string.IsNullOrEmpty(sub) ? root : Path.Combine(root, sub);
                if (!Directory.Exists(dir)) continue;
                foreach (string f in Directory.GetFiles(dir, "*-TONGA.log"))
                {
                    DateTime t = File.GetLastWriteTimeUtc(f);
                    if (t >= bestTime)
                    {
                        bestTime = t;
                        best = f;
                    }
                }
            }
            return best;
        }
        catch
        {
            return null;
        }
    }

    private static long GetFileLength(string? path)
    {
        try { return path is not null && File.Exists(path) ? new FileInfo(path).Length : 0; }
        catch { return 0; }
    }

    private static uint ReadClientPmCapacity()
    {
        IntPtr cg = ReadU64(GetExeBase() + RvaClientGlobal);
        if (cg == IntPtr.Zero) return 0;
        IntPtr pm = ReadU64(cg + 0x60);
        return pm == IntPtr.Zero ? 0 : ReadU32(pm + 0x10);
    }

    private static bool PatchInlineWait(IntPtr site, byte[] expected, byte[] patched, int attempts, int delayMs)
    {
        for (int i = 0; i < attempts; i++)
        {
            byte[]? cur = ReadBytes(site, expected.Length);
            if (cur is not null && cur.SequenceEqual(patched)) return true;
            if (cur is not null && cur.SequenceEqual(expected))
            {
                if (WriteProtectedBytes(site, patched))
                {
                    byte[]? back = ReadBytes(site, patched.Length);
                    return back is not null && back.SequenceEqual(patched);
                }
            }
            Thread.Sleep(delayMs);
        }
        return false;
    }

    private static bool ApplyArrCapPatch(IntPtr site, IntPtr back, uint target, Action<string>? log)
    {
        // 已打过（首字节 E9 且非原始字节）时直接视为成功
        byte[]? headNow = ReadBytes(site, 10);
        if (headNow is not null && headNow[0] == 0xe9 && !headNow.SequenceEqual(ArrCapExpected))
        {
            return true;
        }

        bool matched = false;
        for (int i = 0; i < 20; i++)
        {
            byte[]? cur = ReadBytes(site, 10);
            if (cur is not null && cur.SequenceEqual(ArrCapExpected)) { matched = true; break; }
            Thread.Sleep(100);
        }
        if (!matched)
        {
            log?.Invoke("ServerOnlineModule 容量补丁点原始字节不匹配，未写入");
            return false;
        }

        IntPtr stub = AllocNear(site);
        if (stub == IntPtr.Zero)
        {
            log?.Invoke("容量补丁跳板内存分配失败");
            return false;
        }

        // stub: mov eax, target (5) + mov [r14+0x51c], eax (7) + movabs r10, back (10) + jmp r10 (3) = 25 字节
        byte[] code = new byte[25];
        code[0] = 0xb8;
        BitConverter.GetBytes(target).CopyTo(code, 1);
        byte[] tail = Convert.FromHexString("4189861c050000");
        tail.CopyTo(code, 5);
        code[12] = 0x49;
        code[13] = 0xba;
        BitConverter.GetBytes(back.ToInt64()).CopyTo(code, 14);
        code[22] = 0x41;
        code[23] = 0xff;
        code[24] = 0xe2;

        if (!WriteProtectedBytes(stub, code))
        {
            log?.Invoke("容量补丁代码桩写入失败");
            return false;
        }

        long rel64 = stub.ToInt64() - (site.ToInt64() + 5);
        if (rel64 is <= int.MinValue or > int.MaxValue)
        {
            log?.Invoke("容量补丁跳板超出 rel32 范围");
            return false;
        }
        byte[] sitePatch = new byte[10];
        sitePatch[0] = 0xe9;
        BitConverter.GetBytes((int)rel64).CopyTo(sitePatch, 1);
        for (int i = 5; i < 10; i++) sitePatch[i] = 0x90;

        bool ok = WriteProtectedBytes(site, sitePatch);
        byte[]? verify = ReadBytes(site, 10);
        bool good = ok && verify is not null && verify.SequenceEqual(sitePatch);
        log?.Invoke($"ServerOnlineModule 容量补丁写入：stub=0x{stub.ToInt64():X}，ok={good}");
        return good;
    }

    private static bool ApplyLuaPatch(uint target, Action<string>? log)
    {
        IntPtr tongaBase = FindModuleBase(_pid, "tonga.dll");
        if (tongaBase == IntPtr.Zero)
        {
            log?.Invoke("未找到 tonga.dll 模块基址");
            return false;
        }

        IntPtr sva = tongaBase + TongaLuaMaxPlayersRva;
        string wantKey = "[\"MaxPlayerCount\"]=\"" + target.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\"";
        byte[]? raw = ReadBytes(sva, 560);
        if (raw is null) return false;
        int nul = Array.IndexOf(raw, (byte)0);
        string orig = Encoding.UTF8.GetString(raw, 0, nul >= 0 ? nul : raw.Length);
        if (orig.Contains(wantKey, StringComparison.Ordinal))
        {
            return true;
        }

        const string needle = "[\"MaxPlayerCount\"] = \"70\"";
        if (!orig.Contains(needle, StringComparison.Ordinal))
        {
            log?.Invoke("Tonga Lua 字符串未找到 MaxPlayerCount = \"70\" 片段");
            return false;
        }

        string ns = orig.Replace(needle, wantKey);
        byte[] bytes = Encoding.UTF8.GetBytes(ns + "\0");
        bool ok = WriteProtectedBytes(sva, bytes);
        byte[]? back = ReadBytes(sva, 560);
        int backNul = back is null ? -1 : Array.IndexOf(back, (byte)0);
        bool good = ok && back is not null &&
                    Encoding.UTF8.GetString(back, 0, backNul >= 0 ? backNul : back.Length).Contains(wantKey, StringComparison.Ordinal);
        log?.Invoke($"Tonga Lua MaxPlayerCount 改为 {target}：{good}");
        return good;
    }

    private static IntPtr AllocNear(IntPtr site)
    {
        long lo = Math.Max(0x10000L, site.ToInt64() - 0x60000000L);
        long hi = site.ToInt64() + 0x60000000L;
        long addr = lo;
        int guard = 0;

        while (addr < hi && guard++ < 4000)
        {
            if (VirtualQueryEx(_hProc, new IntPtr(addr), out var mbi, (UIntPtr)Marshal.SizeOf<MEMORY_BASIC_INFORMATION>()) == UIntPtr.Zero)
            {
                addr += 0x1000000L;
                continue;
            }

            long baseAddr = mbi.BaseAddress.ToInt64();
            long size = (long)mbi.RegionSize.ToUInt64();
            if (mbi.State == MemFree && size >= 0x10000)
            {
                IntPtr p = VirtualAllocEx(_hProc, new IntPtr(baseAddr), (UIntPtr)0x1000, MemCommitReserve, PageExecuteReadWrite);
                if (p != IntPtr.Zero)
                {
                    long rel = p.ToInt64() - (site.ToInt64() + 5);
                    if (rel > -0x7fff0000L && rel < 0x7fff0000L)
                    {
                        return p;
                    }
                    VirtualFreeEx(_hProc, p, UIntPtr.Zero, MemRelease);
                }
            }
            long next = baseAddr + Math.Max(size, 0x10000);
            addr = next > addr ? next : addr + 0x10000;
        }
        return IntPtr.Zero;
    }

    // ---------- 底层 RPM / WPM ----------

    private static bool IsProcessAlive(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return !p.HasExited;
        }
        catch
        {
            return false;
        }
    }

    private static int FindBfvPid()
    {
        try
        {
            var procs = Process.GetProcessesByName("bfv");
            int pid = procs.Length > 0 ? procs[0].Id : 0;
            foreach (var p in procs) p.Dispose();
            return pid;
        }
        catch
        {
            return 0;
        }
    }

    private static IntPtr FindModuleBase(int pid, string moduleName)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            foreach (ProcessModule m in p.Modules)
            {
                if (string.Equals(m.ModuleName, moduleName, StringComparison.OrdinalIgnoreCase))
                {
                    return m.BaseAddress;
                }
            }
        }
        catch
        {
            // 模块快照暂不可用时返回 Zero，调用方重试或回退
        }
        return IntPtr.Zero;
    }

    private static byte[]? ReadBytes(IntPtr addr, int size)
    {
        byte[] buf = new byte[size];
        if (ReadProcessMemory(_hProc, addr, buf, (UIntPtr)size, out UIntPtr n) && (ulong)n.ToUInt64() == (ulong)size)
        {
            return buf;
        }
        return null;
    }

    private static IntPtr ReadU64(IntPtr addr)
    {
        byte[]? b = ReadBytes(addr, 8);
        return b is null ? IntPtr.Zero : new IntPtr(BitConverter.ToInt64(b, 0));
    }

    private static IntPtr ReadU64Fast(IntPtr addr, byte[] buf)
    {
        if (ReadProcessMemory(_hProc, addr, buf, (UIntPtr)8, out UIntPtr n) && n.ToUInt64() == 8)
        {
            return new IntPtr(BitConverter.ToInt64(buf, 0));
        }
        return IntPtr.Zero;
    }

    private static uint ReadU32(IntPtr addr)
    {
        byte[]? b = ReadBytes(addr, 4);
        return b is null ? 0 : BitConverter.ToUInt32(b, 0);
    }

    private static bool WriteProtectedBytes(IntPtr addr, byte[] data)
    {
        if (!VirtualProtectEx(_hProc, addr, (UIntPtr)data.Length, PageExecuteReadWrite, out uint oldProtect))
        {
            return false;
        }
        bool ok = WriteProcessMemory(_hProc, addr, data, (UIntPtr)data.Length, out UIntPtr written) &&
                  written.ToUInt64() == (ulong)data.Length;
        VirtualProtectEx(_hProc, addr, (UIntPtr)data.Length, oldProtect, out _);
        FlushInstructionCache(_hProc, addr, (UIntPtr)data.Length);
        return ok;
    }

    private static bool WriteProtectedU32(IntPtr addr, uint value) =>
        WriteProtectedBytes(addr, BitConverter.GetBytes(value));

    // ---------- Win32 ----------

    private const uint ProcessAllAccess = 0x1F0FFF;
    private const uint PageExecuteReadWrite = 0x40;
    private const uint MemCommitReserve = 0x3000;
    private const uint MemRelease = 0x8000;
    private const uint MemFree = 0x10000;
    private const uint WaitObject0 = 0x00000000;

    [StructLayout(LayoutKind.Explicit, Size = 48)]
    private struct MEMORY_BASIC_INFORMATION
    {
        [FieldOffset(0)] public IntPtr BaseAddress;
        [FieldOffset(8)] public IntPtr AllocationBase;
        [FieldOffset(16)] public uint AllocationProtect;
        [FieldOffset(24)] public UIntPtr RegionSize;
        [FieldOffset(32)] public uint State;
        [FieldOffset(36)] public uint Protect;
        [FieldOffset(40)] public uint Type;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadProcessMemory(IntPtr hProcess, IntPtr lpBaseAddress, byte[] lpBuffer, UIntPtr nSize, out UIntPtr lpNumberOfBytesRead);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool WriteProcessMemory(IntPtr hProcess, IntPtr lpBaseAddress, byte[] lpBuffer, UIntPtr nSize, out UIntPtr lpNumberOfBytesWritten);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool VirtualProtectEx(IntPtr hProcess, IntPtr lpAddress, UIntPtr dwSize, uint flNewProtect, out uint lpflOldProtect);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr VirtualAllocEx(IntPtr hProcess, IntPtr lpAddress, UIntPtr dwSize, uint flAllocationType, uint flProtect);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool VirtualFreeEx(IntPtr hProcess, IntPtr lpAddress, UIntPtr dwSize, uint dwFreeType);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern UIntPtr VirtualQueryEx(IntPtr hProcess, IntPtr lpAddress, out MEMORY_BASIC_INFORMATION lpBuffer, UIntPtr dwLength);

    [DllImport("kernel32.dll")]
    private static extern bool FlushInstructionCache(IntPtr hProcess, IntPtr lpBaseAddress, UIntPtr dwSize);
}
