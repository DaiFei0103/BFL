using BFL.Models;

namespace BFL.Services;

/// <summary>
/// BFL 与 BF5 离线服务器（DISPATCH 拉起的 bfv.exe + Tonga.dll，127.0.0.1:11790）之间的会话层。
/// 维护唯一长连接、广播状态变化、下发服务器参数/规则，并在回合重载同一张图时按轮换列表切图。
/// </summary>
public static class Bf5Session
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly object ConfigLock = new();
    private static DispatchRconClient? _client;
    private static Bf5ServerConfig? _activeConfig;
    private static string _lastMatchKey = string.Empty;
    private static bool _sawLoading;
    private static long _manualUntil;
    private static long _rotationGuardUntil;

    /// <summary>连接状态、对局状态或配置发生变化（可能来自后台线程，界面需自行切回 UI 线程）。</summary>
    public static event Action? Changed;
    public static event Action<string>? Log;
    /// <summary>服务器广播玩家换队（参数：玩家名、新队伍编号）。</summary>
    public static event Action<string, int>? PlayerTeamSwitched;

    public static bool IsConnected => _client is { IsClosed: false };
    public static Bf5ClientState? State => _client?.LastState;
    public static DispatchRconClient? Client => _client;

    public static Bf5ServerConfig? Config
    {
        get
        {
            lock (ConfigLock)
            {
                return _activeConfig?.Clone();
            }
        }
    }

    /// <summary>登记当前生效的服务器配置（轮换列表、当前地图等由这里提供）。</summary>
    public static void UpdateConfig(Bf5ServerConfig? config)
    {
        lock (ConfigLock)
        {
            _activeConfig = config?.Clone();
        }
        NotifyChanged();
    }

    public static async Task<DispatchRconClient> EnsureConnectedAsync(int timeoutMs = 6000)
    {
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_client is { IsClosed: false })
            {
                return _client;
            }
            var stale = _client;
            _client = null;
            stale?.Dispose();

            var client = await DispatchRconClient.ConnectAsync(timeoutMs: timeoutMs).ConfigureAwait(false);
            client.StateChanged += OnStateChanged;
            client.Closed += reason => OnClosed(client, reason);
            client.MessageReceived += message => WriteLog($"服务器消息：{message}");
            client.PlayerTeamSwitched += (name, teamId) => PlayerTeamSwitched?.Invoke(name, teamId);
            _client = client;
            _lastMatchKey = string.Empty;
            _sawLoading = false;
            WriteLog("已连接 Tonga 控制通道（127.0.0.1:11790）");
            NotifyChanged();
            return client;
        }
        finally
        {
            Gate.Release();
        }
    }

    public static void Disconnect()
    {
        var client = Interlocked.Exchange(ref _client, null);
        if (client is not null)
        {
            try
            {
                client.Dispose();
            }
            catch
            {
                // 忽略
            }
        }
        _lastMatchKey = string.Empty;
        _sawLoading = false;
        NotifyChanged();
    }

    /// <summary>下发 server 消息：主菜单时开局，对局中热换图/改参数。manual=true 会抑制轮换自动切图 45 秒。</summary>
    public static async Task SendServerAsync(Bf5ServerConfig config, bool manual = true)
    {
        if (manual)
        {
            Volatile.Write(ref _manualUntil, Environment.TickCount64 + 45000);
        }
        var client = await EnsureConnectedAsync().ConfigureAwait(false);
        UpdateConfig(config);
        await client.SendServerAsync(config).ConfigureAwait(false);
    }

    public static async Task RestartRoundAsync()
    {
        Volatile.Write(ref _manualUntil, Environment.TickCount64 + 60000);
        var client = await EnsureConnectedAsync().ConfigureAwait(false);
        await client.RestartRoundAsync().ConfigureAwait(false);
    }

    /// <summary>请求指定玩家换到另一方阵营（TONGA 原生 switchteam）。</summary>
    public static async Task SendSwitchTeamAsync(string playerName)
    {
        var client = await EnsureConnectedAsync().ConfigureAwait(false);
        await client.SendSwitchTeamAsync(playerName).ConfigureAwait(false);
    }

    /// <summary>把版本设置里的 BF5 规则（开关 + 倍率）逐条写入服务器，即时生效。</summary>
    public static async Task<(int Sent, int Failed)> ApplyRulesAsync(Bf5RulesState rules, Action<string>? progress = null)
    {
        var client = await EnsureConnectedAsync().ConfigureAwait(false);
        var sent = 0;
        var failed = 0;
        foreach (var rule in Bf5RulesCatalog.Rules)
        {
            var wire = rule.Kind == Bf5RuleKind.Toggle
                ? rule.ToWireValue(rules.GetToggle(rule))
                : rule.ToWireValue(rules.GetScale(rule));
            try
            {
                await client.SendServerSettingsAsync($"{rule.InternalName} {wire}").ConfigureAwait(false);
                sent++;
            }
            catch
            {
                failed++;
            }
            try
            {
                progress?.Invoke($"{rule.Label} → {wire}");
            }
            catch
            {
                // 进度回调异常（如跨线程更新界面）不影响继续下发
            }
            await Task.Delay(35).ConfigureAwait(false);
        }
        return (sent, failed);
    }

    public static async Task<string> QuerySettingsAsync(int timeoutMs = 3000)
    {
        var client = await EnsureConnectedAsync().ConfigureAwait(false);
        return await client.QuerySettingsAsync(timeoutMs).ConfigureAwait(false);
    }

    private static void OnStateChanged(Bf5ClientState state)
    {
        Bf5ServerConfig? config;
        lock (ConfigLock)
        {
            config = _activeConfig?.Clone();
        }
        var now = Environment.TickCount64;
        if (state.InMainMenu)
        {
            _sawLoading = false;
            _lastMatchKey = string.Empty;
        }
        else if (state.State == "12" && !string.IsNullOrEmpty(state.Level))
        {
            var key = state.Level + "|" + state.Mode;
            var manual = now < Volatile.Read(ref _manualUntil) || now < Volatile.Read(ref _rotationGuardUntil);
            if (_sawLoading && _lastMatchKey.Length > 0 && key == _lastMatchKey && !manual &&
                config is { RotationEnabled: true, Rotation.Count: > 0 })
            {
                var next = NextRotation(config, state.Level, state.Mode);
                if (next is not null &&
                    !(string.Equals(next.Level, state.Level, StringComparison.OrdinalIgnoreCase) &&
                      string.Equals(next.Mode, state.Mode, StringComparison.OrdinalIgnoreCase)))
                {
                    Volatile.Write(ref _rotationGuardUntil, now + 45000);
                    WriteLog($"回合结束，按轮换切换到：{Bf5CatalogService.MapDisplayName(next.Level)} · {Bf5CatalogService.ModeDisplayName(next.Mode)}");
                    var updated = config.Clone();
                    updated.Level = next.Level;
                    updated.Mode = next.Mode;
                    _ = SendServerAsync(updated, manual: false);
                }
            }
            _sawLoading = false;
            _lastMatchKey = key;
        }
        else
        {
            _sawLoading = true;
        }
        NotifyChanged();
    }

    private static Bf5RotationEntry? NextRotation(Bf5ServerConfig config, string level, string mode)
    {
        if (config.Rotation.Count == 0)
        {
            return null;
        }
        var index = config.Rotation.FindIndex(r =>
            string.Equals(r.Level, level, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(r.Mode, mode, StringComparison.OrdinalIgnoreCase));
        return index < 0 ? config.Rotation[0] : config.Rotation[(index + 1) % config.Rotation.Count];
    }

    private static void OnClosed(DispatchRconClient client, string reason)
    {
        if (!ReferenceEquals(_client, client))
        {
            return;
        }
        _client = null;
        _lastMatchKey = string.Empty;
        _sawLoading = false;
        WriteLog($"控制通道已断开：{reason}");
        NotifyChanged();
    }

    private static void NotifyChanged()
    {
        var handler = Changed;
        if (handler is null)
        {
            return;
        }
        foreach (var single in handler.GetInvocationList())
        {
            try
            {
                ((Action)single)();
            }
            catch
            {
                // 界面回调异常不影响会话
            }
        }
    }

    private static void WriteLog(string text)
    {
        var handler = Log;
        if (handler is null)
        {
            return;
        }
        foreach (var single in handler.GetInvocationList())
        {
            try
            {
                ((Action<string>)single)(text);
            }
            catch
            {
                // 忽略
            }
        }
    }
}
