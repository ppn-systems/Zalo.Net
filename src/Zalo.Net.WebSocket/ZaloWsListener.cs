// Copyright (c) 2026 PPN Corporation. All rights reserved.
// Licensed under the Apache License, Version 2.0.

using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Zalo.Net.Auth;
using Zalo.Net.Contracts;
using Zalo.Net.Contracts.Exceptions;
using Zalo.Net.Cryptography;

namespace Zalo.Net.WebSocket;

/// <summary>
/// Maintains a WebSocket connection to a Zalo WS endpoint and dispatches inbound events.
/// </summary>
public sealed partial class ZaloWsListener
{
    private readonly ZaloSession _session;
    private readonly Action<ZaloMessageEvent> _onMessage;
    private readonly Action<ZaloSessionStatusChanged> _onStatus;

    /// <summary>Gets or sets the send throttle function.</summary>
    public Func<CancellationToken, Task>? SendThrottle { get; set; }

    /// <summary>
    /// Gets or sets how often the listener asks the server for recent messages
    /// (<c>cmd 510/511</c>). Zalo only pushes events while the socket is up, so periodic sync
    /// is what recovers messages sent during a reconnection gap. <see cref="TimeSpan.Zero"/>
    /// disables it.
    /// </summary>
    public TimeSpan HistorySyncInterval { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Gets or sets how long the server may send nothing before the connection counts as lost, even though no error was
    /// reported (a path that died without closing). The limit applies only after the server has answered three periodic
    /// syncs on this connection, so a server that does not answer them is never cut off, and it is never shorter than the
    /// time four syncs take. <see cref="TimeSpan.Zero"/> disables it.
    /// </summary>
    public TimeSpan SilenceTimeout { get; set; } = TimeSpan.FromMinutes(3);

    /// <summary>
    /// Gets or sets the callback for changes of friend requests and friendships (controls with <c>act_type "fr"</c>).
    /// <c>null</c>, the default, ignores them.
    /// </summary>
    public Action<ZaloFriendEvent>? OnFriendEvent { get; set; }

    /// <summary>
    /// Gets or sets the callback for group membership and metadata control events (controls with <c>act_type "group"</c>).
    /// <c>null</c>, the default, ignores them.
    /// </summary>
    public Action<ZaloGroupEvent>? OnGroupEvent { get; set; }

    /// <summary>Gets or sets the callback for recalled/undone messages.</summary>
    public Action<ZaloUndoEvent>? OnMessageUndone { get; set; }

    /// <summary>Gets or sets the callback for incoming emoji reactions (<c>cmd 610/611/612</c>).</summary>
    public Action<ZaloReactionEvent>? OnReactionEvent { get; set; }

    /// <summary>Gets or sets the callback for typing indicators (<c>cmd 602</c>).</summary>
    public Action<ZaloTypingEvent>? OnTypingEvent { get; set; }

    /// <summary>Gets or sets the callback for delivery and seen receipts (<c>cmd 502/522</c>).</summary>
    public Action<ZaloReceiptEvent>? OnReceiptEvent { get; set; }

    /// <summary>Gets or sets the callback for cross-device conversation sync controls (<c>mute</c>, <c>archived_chat</c>, 1-1 pins).</summary>
    public Action<ZaloConversationSyncEvent>? OnConversationSyncEvent { get; set; }

    /// <summary>Gets or sets the callback for mobile-to-Web/PC message sync controls (<c>transfer_sync2</c>, <c>transfer_msg</c>, <c>syncmsgmb</c>).</summary>
    public Action<ZaloSyncControlEvent>? OnSyncEvent { get; set; }

    /// <summary>Gets or sets the callback for inbound VoIP signaling controls (<c>act_type "voip"</c>).</summary>
    public Action<ZaloVoipEvent>? OnVoipEvent { get; set; }

    private readonly ConcurrentDictionary<string, (ushort Cmd, TaskCompletionSource<JsonNode?> Tcs)> _pendingWsRequests = new(StringComparer.Ordinal);
    private ClientWebSocket? _activeSocket;
    private int _outboundReqSeq;

    private const int AnsweredSyncsBeforeLimit = 3;

    private const int InitialBufferSize = 4 * 1024;

    /// <summary>
    /// Initializes a new instance of the <see cref="ZaloWsListener"/> class.
    /// </summary>
    public ZaloWsListener(
        ZaloSession session,
        Action<ZaloMessageEvent> onMessage,
        Action<ZaloSessionStatusChanged> onStatus)
    {
        _session = session;
        _onMessage = onMessage;
        _onStatus = onStatus;
    }

    /// <summary>Disconnect reason enum.</summary>
    public enum DisconnectReason
    {
        /// <summary>Clean disconnection.</summary>
        Clean,
        /// <summary>Transient network disconnection.</summary>
        Transient,
        /// <summary>Duplicate connection login elsewhere.</summary>
        Duplicate,
        /// <summary>Session expired.</summary>
        SessionExpired
    }

    /// <summary>Runs the WebSocket receive loop.</summary>
    public async Task<DisconnectReason> RunAsync(string wsUrl, CancellationToken ct)
    {
        if (Environment.GetEnvironmentVariable("ZALO_WS_DEBUG") == "1")
        {
            await Console.Error.WriteLineAsync($"[ws-debug] kết nối {wsUrl}").ConfigureAwait(false);
        }

        using ClientWebSocket ws = new();
        this.ConfigureWs(ws);

        try
        {
            await ws.ConnectAsync(new Uri(wsUrl), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return DisconnectReason.Clean;
        }
        catch (Exception ex)
        {
            _onStatus(new ZaloSessionStatusChanged(_session.Uid, ZaloConnectionStatus.Disconnected, ex.Message));
            return DisconnectReason.Transient;
        }

        _onStatus(new ZaloSessionStatusChanged(_session.Uid, ZaloConnectionStatus.Connected));
        if (ZaloDiagnosticsEvents.Source.IsEnabled(ZaloDiagnosticsEvents.WebSocket.Connected))
        {
            ZaloDiagnosticsEvents.Write(ZaloDiagnosticsEvents.WebSocket.Connected, new { SessionUid = _session.Uid });
        }

        using CancellationTokenSource pingCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        SyncAnswers answers = new();
        _activeSocket = ws;
        Task pingTask = this.PingLoopAsync(ws, _session.PingIntervalMs, answers, pingCts.Token);
        using CancellationTokenSource silence = new();
        using CancellationTokenSource receive = CancellationTokenSource.CreateLinkedTokenSource(ct, silence.Token);

        DisconnectReason reason;
        try
        {
            reason = await this.ReceiveLoopAsync(ws, answers, silence, receive.Token, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (silence.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            // The cancelled receive has aborted the socket.
            reason = DisconnectReason.Transient;
            _onStatus(new ZaloSessionStatusChanged(_session.Uid, ZaloConnectionStatus.Disconnected, "The server sent nothing within the silence limit."));
        }
        catch (OperationCanceledException)
        {
            reason = DisconnectReason.Clean;
        }
        catch (WebSocketException ex)
        {
            reason = DisconnectReason.Transient;
            _onStatus(new ZaloSessionStatusChanged(_session.Uid, ZaloConnectionStatus.Disconnected, ex.Message));
        }
        finally
        {
            _activeSocket = null;
            this.FailPendingRequests();
            await pingCts.CancelAsync().ConfigureAwait(false);
            try { await pingTask.ConfigureAwait(false); } catch { /* ignore */ }

            if (ws.State == WebSocketState.Open)
            {
                try { await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None).ConfigureAwait(false); }
                catch { /* ignore */ }
            }
        }

        ZaloConnectionStatus finalStatus = reason switch
        {
            DisconnectReason.Clean => ZaloConnectionStatus.Disconnected,
            DisconnectReason.Transient => ZaloConnectionStatus.Disconnected,
            DisconnectReason.Duplicate => ZaloConnectionStatus.DuplicateConnection,
            DisconnectReason.SessionExpired => ZaloConnectionStatus.SessionExpired,
            _ => ZaloConnectionStatus.Disconnected,
        };
        _onStatus(new ZaloSessionStatusChanged(_session.Uid, finalStatus));
        return reason;
    }

    private void ConfigureWs(ClientWebSocket ws)
    {
        string ua = string.IsNullOrEmpty(_session.Material.UserAgent) ? ZaloConstants.Protocol.DefaultUserAgent : _session.Material.UserAgent;

        ws.Options.SetRequestHeader("User-Agent", ua);
        CookieStore? store = this.GetCookieStore();
        string cookieHeader = store?.GetAllCookiesHeader() is { Length: > 0 } all
            ? all
            : store?.GetCookieHeader("https://chat.zalo.me") ?? "";
        ws.Options.SetRequestHeader("Cookie", cookieHeader);
        if (store?.GetEffectiveZpwSek() is { } sek)
        {
            ws.Options.SetRequestHeader("zpw_sek", sek);
        }
        ws.Options.SetRequestHeader("Origin", "https://chat.zalo.me");
        ws.Options.SetRequestHeader("Accept-Language", "vi-VN,vi;q=0.9");

        if (_session.Proxy != null)
        {
            ws.Options.Proxy = _session.Proxy;
        }
    }

    private CookieStore? GetCookieStore()
    {
        if (string.IsNullOrEmpty(_session.Material.CookiesJson))
        {
            return null;
        }
        try
        {
            return CookieStore.ForMaterial(_session.Material);
        }
        catch
        {
            return null;
        }
    }

    internal sealed class CipherState
    {
        public string? Key;
        public byte[]? KeyBytes;
        public int ReqSeq;
        public readonly Dictionary<(int Cmd, byte SubCmd), (string? Cursor, int Pages)> QueueCursors = [];
    }

    internal readonly struct RentedArray : IDisposable
    {
        public readonly byte[]? Array;
        public readonly int Length;

        public RentedArray(byte[] array, int length)
        {
            this.Array = array;
            this.Length = length;
        }

        public static RentedArray Empty => default;

        public void Dispose()
        {
            if (this.Array != null)
            {
                ArrayPool<byte>.Shared.Return(this.Array);
            }
        }
    }

    /// <summary>
    /// Counts the periodic syncs of one connection that the server answered, at most one answer per sync. The ping loop
    /// reports what it sent and the receive loop what arrived.
    /// </summary>
    private sealed class SyncAnswers
    {
        private int _asked;
        private int _answered;

        public void Asked() => Volatile.Write(ref _asked, 1);

        public void Received(int cmd)
        {
            if (cmd is 510 or 511 && Interlocked.Exchange(ref _asked, 0) == 1)
            {
                _answered++;
            }
        }

        public bool Proven => _answered >= AnsweredSyncsBeforeLimit;
    }

    private TimeSpan EffectiveSilenceLimit(SyncAnswers answers)
    {
        if (this.SilenceTimeout <= TimeSpan.Zero || this.HistorySyncInterval <= TimeSpan.Zero || !answers.Proven)
        {
            return Timeout.InfiniteTimeSpan;
        }

        // A sync goes out with a ping, so the real distance between two syncs is a whole number of ping intervals.
        double ping = Math.Max(1, _session.PingIntervalMs);
        double sync = Math.Ceiling(this.HistorySyncInterval.TotalMilliseconds / ping) * ping;
        double limit = Math.Max(this.SilenceTimeout.TotalMilliseconds, 4 * sync);

        // A timer takes at most uint.MaxValue - 1 milliseconds; anything longer means never.
        return limit < uint.MaxValue - 1 ? TimeSpan.FromMilliseconds(limit) : Timeout.InfiniteTimeSpan;
    }

    // receiveToken is ct plus the silence limit. The limit runs only while a receive waits, so a slow consumer of the
    // events does not count as a silent server.
    private async Task<DisconnectReason> ReceiveLoopAsync(
        ClientWebSocket ws, SyncAnswers answers, CancellationTokenSource silence, CancellationToken receiveToken, CancellationToken ct)
    {
        CipherState state = new();
        byte[] buffer = ArrayPool<byte>.Shared.Rent(InitialBufferSize);
        try
        {
            while (!ct.IsCancellationRequested && ws.State == WebSocketState.Open)
            {
                (RentedArray frame, WebSocketMessageType msgType) = await ReceiveFullFrameAsync(
                    ws, buffer, silence, this.EffectiveSilenceLimit(answers), receiveToken).ConfigureAwait(false);
                using (frame)
                {
                    if (msgType == WebSocketMessageType.Close)
                    {
                        return InterpretCloseCode(ws);
                    }

                    if (msgType != WebSocketMessageType.Binary || frame.Length < 4)
                    {
                        continue;
                    }

                    (_, int cmd, _) = WsFrameCodec.ParseHeader(frame.Array.AsSpan(0, frame.Length));
                    answers.Received(cmd);
                    if (await this.DispatchFrameInternalAsync(ws, frame.Array!, frame.Length, state, ct).ConfigureAwait(false) is { } earlyExit)
                    {
                        return earlyExit;
                    }
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
        return ct.IsCancellationRequested ? DisconnectReason.Clean : DisconnectReason.Transient;
    }

    private static DisconnectReason InterpretCloseCode(ClientWebSocket ws)
    {
        int? code = (int?)ws.CloseStatus;
        return code switch
        {
            (int)WebSocketCloseStatus.NormalClosure => DisconnectReason.Clean,
            ZaloConstants.WebSocket.CloseCodeDuplicate => DisconnectReason.Duplicate,
            ZaloConstants.WebSocket.CloseCodeKicked => DisconnectReason.SessionExpired,
            _ => DisconnectReason.Transient,
        };
    }

    private static async Task<(RentedArray Frame, WebSocketMessageType Type)> ReceiveFullFrameAsync(
        ClientWebSocket ws, byte[] buf, CancellationTokenSource silence, TimeSpan limit, CancellationToken ct)
    {
        WebSocketReceiveResult result = await ReceiveAsync(ws, buf, silence, limit, ct).ConfigureAwait(false);
        if (result.MessageType == WebSocketMessageType.Close)
        {
            return (RentedArray.Empty, WebSocketMessageType.Close);
        }

        if (result.EndOfMessage)
        {
            byte[] frame = ArrayPool<byte>.Shared.Rent(result.Count);
            Buffer.BlockCopy(buf, 0, frame, 0, result.Count);
            return (new RentedArray(frame, result.Count), result.MessageType);
        }

        int total = result.Count;
        byte[] accumulated = ArrayPool<byte>.Shared.Rent(Math.Max(InitialBufferSize * 2, total * 2));
        Buffer.BlockCopy(buf, 0, accumulated, 0, total);

        while (true)
        {
            result = await ReceiveAsync(ws, buf, silence, limit, ct).ConfigureAwait(false);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                ArrayPool<byte>.Shared.Return(accumulated);
                return (RentedArray.Empty, WebSocketMessageType.Close);
            }

            if (total + result.Count > accumulated.Length)
            {
                byte[] larger = ArrayPool<byte>.Shared.Rent(Math.Max(accumulated.Length * 2, total + result.Count));
                Buffer.BlockCopy(accumulated, 0, larger, 0, total);
                ArrayPool<byte>.Shared.Return(accumulated);
                accumulated = larger;
            }

            Buffer.BlockCopy(buf, 0, accumulated, total, result.Count);
            total += result.Count;

            if (result.EndOfMessage)
            {
                return (new RentedArray(accumulated, total), result.MessageType);
            }
        }
    }

    private static async Task<WebSocketReceiveResult> ReceiveAsync(
        ClientWebSocket ws, byte[] buf, CancellationTokenSource silence, TimeSpan limit, CancellationToken ct)
    {
        silence.CancelAfter(limit);
        WebSocketReceiveResult result = await ws.ReceiveAsync(new ArraySegment<byte>(buf), ct).ConfigureAwait(false);
        silence.CancelAfter(Timeout.InfiniteTimeSpan);
        return result;
    }



    private static readonly byte[] s_sync510Frame = BuildFrame(510, 1, "{\"first\":true,\"lastId\":null,\"preIds\":[]}"u8);
    private static readonly byte[] s_sync511Frame = BuildFrame(511, 1, "{\"first\":true,\"lastId\":null,\"preIds\":[]}"u8);
    private static readonly byte[] s_pingPrefix = [
        0x01, 0x02, 0x00, 0x01,
        (byte)'{', (byte)'"', (byte)'e', (byte)'v', (byte)'e', (byte)'n', (byte)'t', (byte)'I', (byte)'d', (byte)'"', (byte)':'
    ];

    /// <summary>
    /// Sends a correlated request over the active WebSocket and awaits the matching response frame.
    /// </summary>
    public async Task<JsonNode?> SendRequestAsync(
        ushort cmd,
        byte subCmd,
        JsonNode data,
        TimeSpan? timeout = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(data);
        ClientWebSocket? ws = _activeSocket;
        if (ws is null || ws.State != WebSocketState.Open)
        {
            throw new ZaloApiException("WebSocket listener is not connected.");
        }

        string reqId = $"req_{Interlocked.Increment(ref _outboundReqSeq)}";
        TaskCompletionSource<JsonNode?> tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingWsRequests[reqId] = (cmd, tcs);

        JsonObject envelope = new()
        {
            ["data"] = data.DeepClone(),
            ["reqId"] = reqId,
        };
        byte[] frame = BuildFrame(cmd, subCmd, Encoding.UTF8.GetBytes(envelope.ToJsonString()));

        TimeSpan effectiveTimeout = timeout ?? TimeSpan.FromSeconds(10);
        using CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(effectiveTimeout);

        try
        {
            await ws.SendAsync(frame, WebSocketMessageType.Binary, endOfMessage: true, timeoutCts.Token).ConfigureAwait(false);
            return await tcs.Task.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new ZaloApiException($"WebSocket request timed out (cmd {cmd})");
        }
        finally
        {
            _ = _pendingWsRequests.TryRemove(reqId, out _);
        }
    }

    private async Task TryResolvePendingRequestAsync(ushort cmd, ReadOnlyMemory<byte> body, CipherState state, CancellationToken ct)
    {
        bool hasCandidate = false;
        string? fallbackReqId = null;
        foreach (KeyValuePair<string, (ushort Cmd, TaskCompletionSource<JsonNode?> Tcs)> kvp in _pendingWsRequests)
        {
            if (kvp.Value.Cmd == cmd)
            {
                hasCandidate = true;
                fallbackReqId ??= kvp.Key;
            }
        }
        if (!hasCandidate)
        {
            return;
        }

        JsonNode? decoded;
        try
        {
            string raw = Encoding.UTF8.GetString(body.Span);
            JsonNode? outer = JsonNode.Parse(raw);
            if (outer?["data"] is JsonValue dv && dv.GetValueKind() == System.Text.Json.JsonValueKind.String && outer["encrypt"] is not null)
            {
                decoded = await WsFrameCodec.DecodeFrameBodyAsync(body, state.KeyBytes ?? (state.Key is not null ? Convert.FromBase64String(state.Key) : null), ct).ConfigureAwait(false);
            }
            else
            {
                decoded = outer;
            }
        }
        catch
        {
            return;
        }

        JsonNode? inner = decoded?["data"] ?? decoded;
        string? reqId = GetStringOrValue(inner?["reqId"]) ?? GetStringOrValue(decoded?["reqId"]) ?? fallbackReqId;
        if (reqId is not null && _pendingWsRequests.TryRemove(reqId, out (ushort Cmd, TaskCompletionSource<JsonNode?> Tcs) entry))
        {
            _ = entry.Tcs.TrySetResult(decoded);
        }
    }

    private void FailPendingRequests()
    {
        foreach (string key in _pendingWsRequests.Keys)
        {
            if (_pendingWsRequests.TryRemove(key, out (ushort Cmd, TaskCompletionSource<JsonNode?> Tcs) entry))
            {
                _ = entry.Tcs.TrySetException(new ZaloApiException($"Connection closed before response arrived (cmd {entry.Cmd})"));
            }
        }
    }

    private static byte[] BuildFrame(ushort cmd, byte subCmd, ReadOnlySpan<byte> utf8Body)
    {
        byte[] frame = new byte[4 + utf8Body.Length];
        frame[0] = 0x01;
        frame[1] = (byte)(cmd & 0xFF);
        frame[2] = (byte)((cmd >> 8) & 0xFF);
        frame[3] = subCmd;
        utf8Body.CopyTo(frame.AsSpan(4));
        return frame;
    }

    private static string? GetStringOrValue(JsonNode? node)
    {
        if (node is null)
        {
            return null;
        }
        if (node is JsonValue val)
        {
            if (val.TryGetValue<string>(out string? str))
            {
                return str;
            }
            return val.ToString();
        }
        return node.ToString();
    }

    private static bool ParseIsSelf(JsonNode? isSelfNode, string uidFrom, string? sessionUid)
    {
        if (isSelfNode is JsonValue val)
        {
            if (val.TryGetValue<bool>(out bool b) && b)
            {
                return true;
            }
            if (val.TryGetValue<int>(out int i) && i == 1)
            {
                return true;
            }
            if (val.TryGetValue<string>(out string? s) && (s == "1" || string.Equals(s, "true", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }
        return uidFrom == "0" || (!string.IsNullOrEmpty(sessionUid) && uidFrom == sessionUid);
    }



    private async Task PingLoopAsync(ClientWebSocket ws, int intervalMs, SyncAnswers answers, CancellationToken ct)
    {
        long? lastSync = null; // on the monotonic clock: a wall clock set back must not stop the syncs
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(intervalMs, ct).ConfigureAwait(false);
                if (ws.State != WebSocketState.Open)
                {
                    break;
                }
                if (this.SendThrottle is not null)
                {
                    await this.SendThrottle(ct).ConfigureAwait(false);
                }

                // Zero-GC Ping frame: version=1, cmd=2, subCmd=1, body {"eventId": <ms>}
                await SendPingFrameAsync(ws, ct).ConfigureAwait(false);

                // Máy chủ Zalo chỉ đẩy sự kiện khi socket còn sống; muốn không mất tin trong
                // lúc ngắt thì phải chủ động xin lại danh sách tin gần đây (cmd 510 người /
                // 511 nhóm) rồi để DispatchMessages xử lý như tin đến bình thường.
                if (this.HistorySyncInterval > TimeSpan.Zero
                    && (lastSync is not { } last || Environment.TickCount64 - last >= this.HistorySyncInterval.TotalMilliseconds))
                {
                    lastSync = Environment.TickCount64;
                    answers.Asked();
                    await ws.SendAsync(s_sync510Frame, WebSocketMessageType.Binary, endOfMessage: true, ct).ConfigureAwait(false);
                    await ws.SendAsync(s_sync511Frame, WebSocketMessageType.Binary, endOfMessage: true, ct).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) { /* expected */ }
    }

    private static async Task SendPingFrameAsync(ClientWebSocket ws, CancellationToken ct)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(48);
        try
        {
            s_pingPrefix.CopyTo(buffer.AsSpan());
            long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            _ = System.Buffers.Text.Utf8Formatter.TryFormat(nowMs, buffer.AsSpan(s_pingPrefix.Length), out int bytesWritten);
            int totalLen = s_pingPrefix.Length + bytesWritten;
            buffer[totalLen++] = (byte)'}';
            await ws.SendAsync(new ReadOnlyMemory<byte>(buffer, 0, totalLen), WebSocketMessageType.Binary, endOfMessage: true, ct).ConfigureAwait(false);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}
