using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using BFL.Models;

namespace BFL.Services;

/// <summary>clientstate 推送解析结果。State=12 且 Level 为 FrontEnd 表示主菜单；12 且非 FrontEnd 表示已进入对局。</summary>
public sealed record Bf5ClientState(
    string State,
    string Level,
    string LevelName,
    string Mode,
    string ModeName,
    int RoundTime,
    string ServerIp)
{
    public bool InMainMenu =>
        State == "12" &&
        (string.IsNullOrEmpty(Level) || Level.StartsWith("Levels/FrontEnd", StringComparison.OrdinalIgnoreCase));

    public bool InMatch =>
        State == "12" && !string.IsNullOrEmpty(Level) &&
        !Level.StartsWith("Levels/FrontEnd", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Tonga.dll 注入 bfv.exe 后在 127.0.0.1:11790 开的 TCP 控制通道客户端。
/// 帧格式：4 字节小端长度 + UTF-8 JSON 文本（以 \0 结尾）。
/// 本地回环连接无需认证；必须保持单条长连接并每 4 秒发 keepalive（实测短连接断开会导致游戏崩溃）。
/// </summary>
public sealed class DispatchRconClient : IDisposable
{
    public const int DefaultPort = 11790;
    private const int MaxFrame = 2 * 1024 * 1024;
    private const int KeepAliveIntervalMs = 4000;

    private readonly TcpClient _tcp;
    private readonly NetworkStream _stream;
    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly SemaphoreSlim _queryLock = new(1, 1);
    private TaskCompletionSource<string>? _pendingSettings;
    private readonly byte[] _rx = new byte[16384];
    private int _rxLen;
    private int _closed;

    public Bf5ClientState? LastState { get; private set; }
    public bool IsClosed => Volatile.Read(ref _closed) == 1;

    /// <summary>收到 clientstate 推送。</summary>
    public event Action<Bf5ClientState>? StateChanged;
    /// <summary>从通道读到非协议错误文本（error 消息）。</summary>
    public event Action<string>? MessageReceived;
    /// <summary>服务器广播玩家换队（参数：m_Name 玩家名、m_TeamId 新队伍编号）。</summary>
    public event Action<string, int>? PlayerTeamSwitched;
    /// <summary>连接断开（含主动 Dispose），参数为原因。</summary>
    public event Action<string>? Closed;

    private DispatchRconClient(TcpClient tcp)
    {
        _tcp = tcp;
        _stream = tcp.GetStream();
    }

    public static async Task<DispatchRconClient> ConnectAsync(int port = DefaultPort, int timeoutMs = 3000, CancellationToken ct = default)
    {
        var tcp = new TcpClient();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(timeoutMs);
        try
        {
            await tcp.ConnectAsync(IPAddress.Loopback, port, linked.Token).ConfigureAwait(false);
        }
        catch
        {
            tcp.Dispose();
            throw;
        }
        tcp.NoDelay = true;
        var client = new DispatchRconClient(tcp);
        client.Start();
        return client;
    }

    private void Start()
    {
        _ = Task.Run(() => ReadLoopAsync(_cts.Token));
        _ = Task.Run(() => KeepAliveLoopAsync(_cts.Token));
    }

    // ---------- 发送 ----------

    public Task SendKeepAliveAsync() => SendRawAsync("{\"command\":\"keepalive\"}");

    public Task SendServerSettingsAsync(string value) =>
        SendRawAsync(JsonSerializer.Serialize(new { command = "serversettings", m_Value = value ?? string.Empty }));

    public Task RestartRoundAsync() => SendRawAsync("{\"command\":\"restartround\"}");

    /// <summary>下发 server 消息：主菜单时=开局，对局中=热换图/改服务器参数。</summary>
    public Task SendServerAsync(Bf5ServerConfig config)
    {
        var payload = new Dictionary<string, string>
        {
            ["command"] = "server",
            ["m_DisablePreRound"] = config.DisablePreRound ? "1" : "0",
            ["m_IsSpectator"] = config.Spectator ? "1" : "0",
            ["m_Level"] = config.Level,
            // >64 人高容量模式下固定下发 64（Tonga 写 nset40 = 64+6 = 70），避免 EA 认证 nonceSize=0 失败；
            // 实际 128 槽位由 Bf5HighCapService 在内存中扩容 net+0x46d0 实现。
            ["m_MaxClientCount"] = Bf5HighCapService.ShouldUseEaSafeWireCount(config.MaxPlayers)
                ? Bf5HighCapService.EaSafeMaxClientCount.ToString(CultureInfo.InvariantCulture)
                : config.MaxPlayers.ToString(CultureInfo.InvariantCulture),
            ["m_Mode"] = config.Mode,
            ["m_Password"] = config.Password ?? string.Empty,
            ["m_RoundTimeLimit"] = config.RoundTimeLimit.ToString(CultureInfo.InvariantCulture),
            ["m_ServerName"] = config.ServerName ?? string.Empty,
            ["m_TicketCountScale"] = config.TicketCountScale.ToString(CultureInfo.InvariantCulture),
            ["m_Tickrate"] = config.Tickrate.ToString(CultureInfo.InvariantCulture),
            ["m_UseProxy"] = config.UseProxy ? "1" : "0",
        };
        return SendRawAsync(JsonSerializer.Serialize(payload));
    }

    /// <summary>查询全部服务器规则，返回 settings 对象 JSON（kits/misc/scales/vehicles/weapons）。</summary>
    public async Task<string> QuerySettingsAsync(int timeoutMs = 3000)
    {
        await _queryLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (IsClosed)
            {
                throw new IOException("控制通道已断开");
            }
            var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            Interlocked.Exchange(ref _pendingSettings, tcs);
            try
            {
                await SendServerSettingsAsync(string.Empty).ConfigureAwait(false);
                using var timeout = new CancellationTokenSource(timeoutMs);
                using var reg = timeout.Token.Register(() => tcs.TrySetException(new TimeoutException("查询服务器规则超时")));
                return await tcs.Task.ConfigureAwait(false);
            }
            finally
            {
                Interlocked.CompareExchange(ref _pendingSettings, null, tcs);
            }
        }
        finally
        {
            _queryLock.Release();
        }
    }

    private async Task SendRawAsync(string json)
    {
        if (IsClosed)
        {
            throw new IOException("控制通道已断开");
        }
        var payload = Encoding.UTF8.GetBytes(json + "\0");
        var frame = new byte[4 + payload.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(frame, (uint)payload.Length);
        Array.Copy(payload, 0, frame, 4, payload.Length);
        await _writeLock.WaitAsync(_cts.Token).ConfigureAwait(false);
        try
        {
            await _stream.WriteAsync(frame, _cts.Token).ConfigureAwait(false);
            await _stream.FlushAsync(_cts.Token).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    // ---------- 接收 ----------

    private async Task KeepAliveLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(KeepAliveIntervalMs, ct).ConfigureAwait(false);
                await SendKeepAliveAsync().ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                Close($"Keepalive 发送失败：{ex.Message}");
                return;
            }
        }
    }

    private async Task ReadLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var n = await _stream.ReadAsync(_rx.AsMemory(_rxLen), ct).ConfigureAwait(false);
                if (n <= 0)
                {
                    Close("服务端关闭了控制通道");
                    return;
                }
                _rxLen += n;
                while (TryTakeFrame(out var text))
                {
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        Handle(text);
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // 正常关闭
        }
        catch (Exception ex)
        {
            Close($"控制通道中断：{ex.Message}");
        }
    }

    private bool TryTakeFrame(out string text)
    {
        text = string.Empty;
        if (_rxLen < 4)
        {
            return false;
        }
        var length = BinaryPrimitives.ReadUInt32LittleEndian(_rx.AsSpan(0, 4));
        if (length > MaxFrame)
        {
            Close("收到异常长度的协议帧");
            return false;
        }
        var total = 4 + (int)length;
        if (_rxLen < total)
        {
            return false;
        }
        if (length > 0)
        {
            text = Encoding.UTF8.GetString(_rx, 4, (int)length).TrimEnd('\0');
        }
        var remaining = _rxLen - total;
        if (remaining > 0)
        {
            Buffer.BlockCopy(_rx, total, _rx, 0, remaining);
        }
        _rxLen = remaining;
        return true;
    }

    private void Handle(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return;
            }
            switch (GetString(root, "command"))
            {
                case "clientstate":
                    var state = new Bf5ClientState(
                        GetString(root, "m_ClientState"),
                        GetString(root, "m_Level"),
                        GetString(root, "m_LevelName"),
                        GetString(root, "m_Mode"),
                        GetString(root, "m_ModeName"),
                        ParseInt(GetString(root, "m_RoundTime")),
                        GetString(root, "m_ServerIp"));
                    LastState = state;
                    Raise(StateChanged, state);
                    break;
                case "mainsettings":
                    if (root.TryGetProperty("settings", out var settings) && settings.ValueKind == JsonValueKind.Object)
                    {
                        Interlocked.Exchange(ref _pendingSettings, null)?.TrySetResult(settings.GetRawText());
                    }
                    break;
                case "switchteam":
                    {
                        var name = GetString(root, "m_Name");
                        var teamId = ParseInt(GetString(root, "m_TeamId"));
                        if (!string.IsNullOrWhiteSpace(name) && (teamId == 1 || teamId == 2))
                        {
                            var handler = PlayerTeamSwitched;
                            if (handler is not null)
                            {
                                handler(name, teamId);
                            }
                        }
                        break;
                    }
                case "error":
                    Raise(MessageReceived, text);
                    break;
            }
        }
        catch (JsonException)
        {
            // 非 JSON 文本忽略
        }
    }

    private static string GetString(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var value))
        {
            return string.Empty;
        }
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() ?? string.Empty,
            JsonValueKind.Number => value.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => string.Empty,
        };
    }

    private static int ParseInt(string text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? (int)Math.Round(value)
            : 0;

    private static void Raise<T>(Action<T>? handler, T arg)
    {
        if (handler is null)
        {
            return;
        }
        foreach (var single in handler.GetInvocationList())
        {
            try
            {
                ((Action<T>)single)(arg);
            }
            catch
            {
                // 订阅方异常不影响读循环
            }
        }
    }

    private void Close(string reason)
    {
        if (Interlocked.Exchange(ref _closed, 1) == 1)
        {
            return;
        }
        try
        {
            _cts.Cancel();
        }
        catch
        {
            // 忽略取消异常
        }
        Interlocked.Exchange(ref _pendingSettings, null)?.TrySetException(new IOException(reason));
        try
        {
            _stream.Dispose();
        }
        catch
        {
            // 忽略
        }
        try
        {
            _tcp.Dispose();
        }
        catch
        {
            // 忽略
        }
        Raise(Closed, reason);
    }

    public void Dispose() => Close("客户端已断开（BFL 关闭）");
}
