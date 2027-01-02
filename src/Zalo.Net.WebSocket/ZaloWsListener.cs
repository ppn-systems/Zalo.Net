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
public sealed class ZaloWsListener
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

    internal Task DispatchFrameAsync(byte[] frameBytes, CipherState state, CancellationToken ct) =>
        this.DispatchFrameInternalAsync(null, frameBytes, frameBytes.Length, state, ct);

    private async Task<DisconnectReason?> DispatchFrameInternalAsync(
        ClientWebSocket? ws, byte[] frameBytes, int length, CipherState state, CancellationToken ct)
    {
        (_, int cmd, byte subCmd) = WsFrameCodec.ParseHeader(frameBytes.AsSpan(0, length));
        ReadOnlyMemory<byte> body = new(frameBytes, 4, length - 4);

        if (Environment.GetEnvironmentVariable("ZALO_WS_DEBUG") == "1")
        {
            await Console.Error.WriteLineAsync($"[ws-debug] khung vào cmd={cmd} sub={subCmd} dài={body.Length}").ConfigureAwait(false);
        }

        if (!_pendingWsRequests.IsEmpty)
        {
            await this.TryResolvePendingRequestAsync((ushort)cmd, body, state, ct).ConfigureAwait(false);
        }

        switch (cmd)
        {
            case 1:
                {
                    state.Key = await ExtractCipherKeyAsync(body).ConfigureAwait(false);
                    state.KeyBytes = state.Key is not null ? Convert.FromBase64String(state.Key) : null;

                    JsonNode? authEnvelope = null;
                    try
                    {
                        if (body.Length > 0)
                        {
                            authEnvelope = JsonNode.Parse(Encoding.UTF8.GetString(body.Span));
                        }
                    }
                    catch { /* non-json key frame */ }

                    JsonNode? authPayload = authEnvelope;
                    if (authEnvelope?["data"] is not null)
                    {
                        try
                        {
                            authPayload = await WsFrameCodec.DecodeFrameBodyAsync(body, state.KeyBytes, ct).ConfigureAwait(false);
                        }
                        catch { /* keep outer envelope */ }
                    }

                    int? authErr = TryGetInt(authPayload?["error_code"]) ?? TryGetInt(authEnvelope?["error_code"]);
                    if (authErr is 102 or -102 or 600 or 2 or 4 or -101)
                    {
                        return DisconnectReason.SessionExpired;
                    }
                    if (authErr == 3000)
                    {
                        return DisconnectReason.Duplicate;
                    }

                    if ((authErr is null or 0) && ws is { State: WebSocketState.Open })
                    {
                        await this.PullAuthQueuesAsync(ws, authPayload, state, ct).ConfigureAwait(false);
                    }
                    break;
                }

            case 533:
                {
                    try
                    {
                        if (state.KeyBytes == null && state.Key != null)
                        {
                            state.KeyBytes = Convert.FromBase64String(state.Key);
                        }

                        JsonNode? payload = await WsFrameCodec.DecodeFrameBodyAsync(body, state.KeyBytes, ct).ConfigureAwait(false);
                        JsonNode? data = payload?["data"] ?? payload;
                        if (ws is { State: WebSocketState.Open } && data?["queueId"] is { } qid && data?["ids"] is { } ids)
                        {
                            int reqId = Interlocked.Increment(ref state.ReqSeq);
                            string reqJson = $"{{\"queueId\":{qid.ToJsonString()},\"reqId\":\"req_{reqId}\",\"ids\":{ids.ToJsonString()}}}";
                            byte[] reqFrame = BuildFrame(570, 1, Encoding.UTF8.GetBytes(reqJson));
                            await ws.SendAsync(reqFrame, WebSocketMessageType.Binary, endOfMessage: true, ct).ConfigureAwait(false);
                        }
                    }
                    catch (Exception ex)
                    {
                        if (ZaloDiagnosticsEvents.Source.IsEnabled(ZaloDiagnosticsEvents.WebSocket.FrameError))
                        {
                            ZaloDiagnosticsEvents.Write(ZaloDiagnosticsEvents.WebSocket.FrameError, new { Cmd = cmd, SubCmd = subCmd, Error = ex.Message });
                        }
                    }
                    break;
                }

            case 501:
            case 510:
            case 513:
            case 514:
            case 515:
            case 534:
            case 551:
            case 570:
                try
                {
                    if (state.KeyBytes == null && state.Key != null)
                    {
                        state.KeyBytes = Convert.FromBase64String(state.Key);
                    }

                    JsonNode? payload = await WsFrameCodec.DecodeFrameBodyAsync(body, state.KeyBytes, ct).ConfigureAwait(false);
                    if (Environment.GetEnvironmentVariable("ZALO_WS_DEBUG") == "1")
                    {
                        string dump = payload?.ToJsonString() ?? "(null)";
                        await Console.Error.WriteLineAsync($"[ws-debug] cmd={cmd} payload={dump[..Math.Min(600, dump.Length)]}").ConfigureAwait(false);
                    }
                    if (ZaloDiagnosticsEvents.Source.IsEnabled(ZaloDiagnosticsEvents.WebSocket.FrameDecoded))
                    {
                        ZaloDiagnosticsEvents.Write(ZaloDiagnosticsEvents.WebSocket.FrameDecoded, new { Cmd = cmd, SubCmd = subCmd, FrameLength = body.Length });
                    }
                    this.DispatchMessages(payload, ZaloThreadType.User);
                    if (ws is { State: WebSocketState.Open } && cmd == 510)
                    {
                        await this.PullNextQueuePageIfNeededAsync(ws, (ushort)cmd, subCmd, payload, state, ct).ConfigureAwait(false);
                    }
                }
                catch (Exception ex)
                {
                    if (Environment.GetEnvironmentVariable("ZALO_WS_DEBUG") == "1")
                    {
                        await Console.Error.WriteLineAsync($"[ws-debug] LỖI giải mã cmd={cmd} sub={subCmd}: {ex.GetType().Name}: {ex.Message}").ConfigureAwait(false);
                    }
                    if (ZaloDiagnosticsEvents.Source.IsEnabled(ZaloDiagnosticsEvents.WebSocket.FrameError))
                    {
                        ZaloDiagnosticsEvents.Write(ZaloDiagnosticsEvents.WebSocket.FrameError, new { Cmd = cmd, SubCmd = subCmd, Error = ex.Message });
                    }
                }
                break;

            case 521:
            case 511:
            case 517:
            case 518:
                try
                {
                    JsonNode? payload = await WsFrameCodec.DecodeFrameBodyAsync(body, state.Key, ct).ConfigureAwait(false);
                    if (Environment.GetEnvironmentVariable("ZALO_WS_DEBUG") == "1")
                    {
                        string dump = payload?.ToJsonString() ?? "(null)";
                        await Console.Error.WriteLineAsync($"[ws-debug] cmd={cmd} payload={dump[..Math.Min(600, dump.Length)]}").ConfigureAwait(false);
                    }
                    if (ZaloDiagnosticsEvents.Source.IsEnabled(ZaloDiagnosticsEvents.WebSocket.FrameDecoded))
                    {
                        ZaloDiagnosticsEvents.Write(ZaloDiagnosticsEvents.WebSocket.FrameDecoded, new { Cmd = cmd, SubCmd = subCmd, FrameLength = body.Length });
                    }
                    this.DispatchMessages(payload, ZaloThreadType.Group);
                    if (ws is { State: WebSocketState.Open } && cmd == 511)
                    {
                        await this.PullNextQueuePageIfNeededAsync(ws, (ushort)cmd, subCmd, payload, state, ct).ConfigureAwait(false);
                    }
                }
                catch (Exception ex)
                {
                    if (Environment.GetEnvironmentVariable("ZALO_WS_DEBUG") == "1")
                    {
                        await Console.Error.WriteLineAsync($"[ws-debug] LỖI giải mã cmd={cmd} sub={subCmd}: {ex.GetType().Name}: {ex.Message}").ConfigureAwait(false);
                    }
                    if (ZaloDiagnosticsEvents.Source.IsEnabled(ZaloDiagnosticsEvents.WebSocket.FrameError))
                    {
                        ZaloDiagnosticsEvents.Write(ZaloDiagnosticsEvents.WebSocket.FrameError, new { Cmd = cmd, SubCmd = subCmd, Error = ex.Message });
                    }
                }
                break;

            case 601:
            case 602:
            case 603:
            case 604:
                try
                {
                    JsonNode? payload = await WsFrameCodec.DecodeFrameBodyAsync(body, state.Key, ct).ConfigureAwait(false);
                    this.DispatchControls(payload, cmd, subCmd);
                    if (ws is { State: WebSocketState.Open } && cmd == 603)
                    {
                        await this.PullNextQueuePageIfNeededAsync(ws, (ushort)cmd, subCmd, payload, state, ct).ConfigureAwait(false);
                    }
                }
                catch (Exception ex)
                {
                    if (ZaloDiagnosticsEvents.Source.IsEnabled(ZaloDiagnosticsEvents.WebSocket.FrameError))
                    {
                        ZaloDiagnosticsEvents.Write(ZaloDiagnosticsEvents.WebSocket.FrameError, new { Cmd = cmd, SubCmd = subCmd, Error = ex.Message });
                    }
                }
                break;

            case 610:
            case 611:
            case 612:
                try
                {
                    JsonNode? payload = await WsFrameCodec.DecodeFrameBodyAsync(body, state.Key, ct).ConfigureAwait(false);
                    if (this.OnReactionEvent is { } onReaction)
                    {
                        foreach (ZaloReactionEvent reaction in RealtimeEventParser.ParseReactions(payload, cmd == 611, _session.Uid))
                        {
                            try
                            {
                                onReaction(reaction);
                            }
                            catch (Exception ex)
                            {
                                WriteControlError(cmd, subCmd, ex.GetType().Name);
                            }
                        }
                    }
                    if (ws is { State: WebSocketState.Open } && cmd is 610 or 611)
                    {
                        await this.PullNextQueuePageIfNeededAsync(ws, (ushort)cmd, subCmd, payload, state, ct).ConfigureAwait(false);
                    }
                }
                catch (Exception ex)
                {
                    WriteControlError(cmd, subCmd, ex.GetType().Name);
                }
                break;

            case 502:
            case 522:
                try
                {
                    JsonNode? payload = await WsFrameCodec.DecodeFrameBodyAsync(body, state.Key, ct).ConfigureAwait(false);
                    if (this.OnReceiptEvent is { } onReceipt)
                    {
                        foreach (ZaloReceiptEvent receipt in RealtimeEventParser.ParseReceipts(payload, cmd == 522, _session.Uid))
                        {
                            try
                            {
                                onReceipt(receipt);
                            }
                            catch (Exception ex)
                            {
                                WriteControlError(cmd, subCmd, ex.GetType().Name);
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    WriteControlError(cmd, subCmd, ex.GetType().Name);
                }
                break;

            default:
                break;
        }

        return null;
    }

    private async Task PullAuthQueuesAsync(ClientWebSocket ws, JsonNode? authPayload, CipherState state, CancellationToken ct)
    {
        JsonNode? data = authPayload?["data"] ?? authPayload;
        if (data is null)
        {
            return;
        }

        HashSet<(ushort Cmd, byte Sub)> queues = [];
        static void Collect(JsonArray? arr, HashSet<(ushort Cmd, byte Sub)> target)
        {
            if (arr is null)
            {
                return;
            }
            foreach (JsonNode? item in arr)
            {
                string? raw = GetStringOrValue(item);
                if (string.IsNullOrWhiteSpace(raw))
                {
                    continue;
                }
                int sep = raw.IndexOf('_', StringComparison.Ordinal);
                if (sep <= 0 || sep >= raw.Length - 1)
                {
                    continue;
                }
                if (ushort.TryParse(raw.AsSpan(0, sep), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out ushort qCmd)
                    && byte.TryParse(raw.AsSpan(sep + 1), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out byte qSub))
                {
                    _ = target.Add((qCmd, qSub));
                }
            }
        }

        Collect(data["ctrl_qCmds"] as JsonArray, queues);
        Collect(data["qCmds"] as JsonArray, queues);

        foreach ((ushort qCmd, byte qSub) in queues)
        {
            if (ws.State != WebSocketState.Open)
            {
                break;
            }
            int reqId = Interlocked.Increment(ref state.ReqSeq);
            string lastIdJson = qCmd == 603 ? "1" : "null";
            string bodyJson = $"{{\"first\":true,\"reqId\":\"req_{reqId}\",\"lastId\":{lastIdJson},\"preIds\":[]}}";
            byte[] frame = BuildFrame(qCmd, qSub, Encoding.UTF8.GetBytes(bodyJson));
            await ws.SendAsync(frame, WebSocketMessageType.Binary, endOfMessage: true, ct).ConfigureAwait(false);
        }
    }

    private async Task PullNextQueuePageIfNeededAsync(
        ClientWebSocket ws, ushort cmd, byte subCmd, JsonNode? payload, CipherState state, CancellationToken ct)
    {
        JsonNode? data = payload?["data"] ?? payload;
        if (data is null)
        {
            return;
        }

        int more = TryGetInt(data["more"]) ?? 0;
        if (more != 1)
        {
            _ = state.QueueCursors.Remove((cmd, subCmd));
            return;
        }

        JsonNode? cursorNode = data["maxId"] ?? data["lastId"];
        string? cursor = cursorNode?.ToJsonString();
        if (string.IsNullOrWhiteSpace(cursor) || cursor == "null")
        {
            return;
        }

        (string? prevCursor, int pages) = state.QueueCursors.GetValueOrDefault((cmd, subCmd));
        if (string.Equals(prevCursor, cursor, StringComparison.Ordinal) || pages >= 10)
        {
            return;
        }

        state.QueueCursors[(cmd, subCmd)] = (cursor, pages + 1);
        int reqId = Interlocked.Increment(ref state.ReqSeq);
        string bodyJson = $"{{\"first\":false,\"reqId\":\"req_{reqId}\",\"lastId\":{cursor},\"preIds\":[]}}";
        byte[] frame = BuildFrame(cmd, subCmd, Encoding.UTF8.GetBytes(bodyJson));
        await ws.SendAsync(frame, WebSocketMessageType.Binary, endOfMessage: true, ct).ConfigureAwait(false);
    }

    private static int? TryGetInt(JsonNode? node)
    {
        if (node is not JsonValue val)
        {
            return null;
        }
        if (val.TryGetValue(out int i))
        {
            return i;
        }
        if (val.TryGetValue(out long l) && l is >= int.MinValue and <= int.MaxValue)
        {
            return (int)l;
        }
        if (val.TryGetValue(out string? s) && int.TryParse(s, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int parsed))
        {
            return parsed;
        }
        return null;
    }

    private static string? GetStringSafe(JsonNode? node)
    {
        if (node is null)
        {
            return null;
        }
        if (node is JsonValue val)
        {
            return val.ToString();
        }
        return node.GetValue<string>();
    }

    private void DispatchControls(JsonNode? payload, int cmd, byte subCmd)
    {
        if (payload is null)
        {
            return;
        }
        JsonNode? data = payload["data"];
        void DispatchArray(JsonArray? arr)
        {
            if (arr is null)
            {
                return;
            }
            foreach (JsonNode? control in arr)
            {
                try
                {
                    this.DispatchControl(control, cmd, subCmd);
                }
                catch (Exception ex)
                {
                    // Only the type: the message of a subscriber's exception could name a person.
                    WriteControlError(cmd, subCmd, ex.GetType().Name);
                }
            }
        }

        DispatchArray(data?["controls"] as JsonArray);
        DispatchArray(data?["actions"] as JsonArray);
    }

    private void DispatchControl(JsonNode? control, int cmd, byte subCmd)
    {
        JsonNode? content = control?["content"] ?? control;
        string? actType = GetStringSafe(content?["act_type"]);
        string? act = GetStringSafe(content?["act"]);

        switch (actType)
        {
            case "file_done":
            case "voice_aac_success":
                RegisterFileDone(content);
                break;

            case "fr" when act is "pin_create" or "pin_unpin":
                if (this.OnConversationSyncEvent is { } onPinSync
                    && RealtimeEventParser.TryParseConversationSync(content, _session.Uid) is { } pinSync)
                {
                    onPinSync(pinSync);
                }
                break;

            case "fr" when this.OnFriendEvent is { } onFriendEvent
                && FriendControlParser.KindOf(act) is { } kind:
                if (FriendControlParser.Parse(control!, kind, _session.Uid) is { } friendEvent)
                {
                    onFriendEvent(friendEvent);
                }
                else
                {
                    WriteControlError(cmd, subCmd, "The friend event names no other person.");
                }
                break;

            case "group" when this.OnGroupEvent is { } onGroupEvent:
                if (GroupControlParser.Parse(control!) is { } groupEvent)
                {
                    onGroupEvent(groupEvent);
                }
                break;

            case "typing":
            case "gtyping":
                if (this.OnTypingEvent is { } onTyping
                    && RealtimeEventParser.TryParseTyping(content) is { } typingEvent)
                {
                    onTyping(typingEvent);
                }
                break;

            case "mute":
            case "archived_chat":
                if (this.OnConversationSyncEvent is { } onSync
                    && RealtimeEventParser.TryParseConversationSync(content, _session.Uid) is { } syncEvent)
                {
                    onSync(syncEvent);
                }
                break;

            case "transfer_sync2":
            case "transfer_msg":
            case "syncmsgmb":
                if (this.OnSyncEvent is { } onSyncCtrl
                    && RealtimeEventParser.TryParseSyncControl(content) is { } syncCtrl)
                {
                    onSyncCtrl(syncCtrl);
                }
                break;

            case "voip":
                if (this.OnVoipEvent is { } onVoip)
                {
                    string? sekUid32 = RealtimeEventParser.ExtractUid32FromSek(CookieStore.ForMaterial(_session.Material).GetEffectiveZpwSek());
                    if (RealtimeEventParser.TryParseVoipControl(content, _session.Uid, sekUid32) is { } voipEvt)
                    {
                        onVoip(voipEvt);
                    }
                }
                break;

            default:
                if (act is "typing" or "gtyping"
                    && this.OnTypingEvent is { } onActionTyping
                    && RealtimeEventParser.TryParseTyping(content) is { } actionTypingEvent)
                {
                    onActionTyping(actionTypingEvent);
                }
                break;
        }
    }

    private static void WriteControlError(int cmd, byte subCmd, string error)
    {
        if (ZaloDiagnosticsEvents.Source.IsEnabled(ZaloDiagnosticsEvents.WebSocket.FrameError))
        {
            ZaloDiagnosticsEvents.Write(ZaloDiagnosticsEvents.WebSocket.FrameError, new { Cmd = cmd, SubCmd = subCmd, Error = error });
        }
    }

    private static void RegisterFileDone(JsonNode? content)
    {
        string? fileId = GetStringSafe(content?["fileId"])
                      ?? GetStringSafe(content?["file_id"])
                      ?? GetStringSafe(content?["data"]?["fileId"]);

        JsonNode? data = content?["data"];
        string? fileUrl = GetStringSafe(data?["6"])
                       ?? GetStringSafe(data?["aac"])
                       ?? GetStringSafe(data?["m4a"])
                       ?? GetStringSafe(data?["m4aUrl"])
                       ?? GetStringSafe(data?["5"])
                       ?? GetStringSafe(data?["amr"])
                       ?? GetStringSafe(data?["voiceUrl"])
                       ?? GetStringSafe(data?["url"])
                       ?? GetStringSafe(content?["fileUrl"])
                       ?? GetStringSafe(content?["url"]);

        if (!string.IsNullOrEmpty(fileId) && !string.IsNullOrEmpty(fileUrl))
        {
            if (ZaloDiagnosticsEvents.Source.IsEnabled(ZaloDiagnosticsEvents.Internal.Information))
            {
                ZaloDiagnosticsEvents.Write(ZaloDiagnosticsEvents.Internal.Information, new { FileId = fileId, FileUrl = fileUrl });
            }
            ZaloFileDoneRegistry.Set(fileId, fileUrl);
        }
    }

    private static Task<string?> ExtractCipherKeyAsync(ReadOnlyMemory<byte> body)
    {
        if (body.Length == 0)
        {
            return Task.FromResult<string?>(null);
        }
        string text = Encoding.UTF8.GetString(body.Span);
        try
        {
            JsonNode? node = JsonNode.Parse(text);
            string? key = node?["key"]?.GetValue<string>()
                ?? node?["cipherKey"]?.GetValue<string>();
            return Task.FromResult(key);
        }
        catch { return Task.FromResult<string?>(text.Trim()); }
    }

    private void DispatchMessages(JsonNode? payload, ZaloThreadType threadType)
    {
        if (payload is null)
        {
            return;
        }

        JsonNode? data = payload["data"] ?? payload;
        bool dispatchedAny = false;

        if (data?["msgs"] is JsonArray userMsgs)
        {
            dispatchedAny = true;
            foreach (JsonNode? msg in userMsgs)
            {
                if (msg is null)
                {
                    continue;
                }
                ZaloMessageEvent? evt = this.ParseMessageEvent(msg, ZaloThreadType.User);
                if (evt is not null)
                {
                    _onMessage(evt);
                }
                this.TryDispatchUndo(msg, ZaloThreadType.User);
            }
        }

        if (data?["groupMsgs"] is JsonArray groupMsgs)
        {
            dispatchedAny = true;
            foreach (JsonNode? msg in groupMsgs)
            {
                if (msg is null)
                {
                    continue;
                }
                ZaloMessageEvent? evt = this.ParseMessageEvent(msg, ZaloThreadType.Group);
                if (evt is not null)
                {
                    _onMessage(evt);
                }
                this.TryDispatchUndo(msg, ZaloThreadType.Group);
            }
        }

        if (!dispatchedAny && data is JsonObject)
        {
            ZaloMessageEvent? single = this.ParseMessageEvent(data, threadType);
            if (single is not null)
            {
                _onMessage(single);
            }
            this.TryDispatchUndo(data, threadType);
        }
    }

    private void TryDispatchUndo(JsonNode msg, ZaloThreadType threadType)
    {
        if (this.OnMessageUndone is { } onUndone
            && RealtimeEventParser.TryParseUndo(msg, threadType, _session.Uid) is { } undoEvt)
        {
            try
            {
                onUndone(undoEvt);
            }
            catch (Exception ex)
            {
                WriteControlError(0, 0, ex.GetType().Name);
            }
        }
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

    private ZaloMessageEvent? ParseMessageEvent(JsonNode msg, ZaloThreadType threadType)
    {
        string? msgId = GetStringOrValue(msg["msgId"]);
        string? cliMsgId = GetStringOrValue(msg["cliMsgId"]);
        if (string.IsNullOrEmpty(msgId))
        {
            return null;
        }

        string uidFrom = msg["uidFrom"]?.GetValue<string>() ?? "";
        string idTo = msg["idTo"]?.GetValue<string>() ?? msg["toUid"]?.GetValue<string>() ?? "";

        string threadId = threadType == ZaloThreadType.Group
            ? (msg["threadId"]?.GetValue<string>() ?? idTo)
            : (string.IsNullOrEmpty(uidFrom) || uidFrom == "0" || uidFrom == _session.Uid ? idTo : uidFrom);

        bool isSelf = ParseIsSelf(msg["isSelf"], uidFrom, _session.Uid);

        string msgType = msg["msgType"]?.GetValue<string>() ?? "";
        JsonNode? content = msg["content"];
        List<ZaloAttachment>? attachments = null;

        if (content is JsonObject contentObj &&
            (msgType == "chat.photo" || msgType == "chat.gif" || msgType == "chat.video.msg" || msgType == "share.file" || msgType == "chat.voice"))
        {
            string? url = contentObj["href"]?.GetValue<string>() ?? contentObj["url"]?.GetValue<string>() ?? contentObj["thumb"]?.GetValue<string>();
            if (!string.IsNullOrEmpty(url))
            {
                string fileName = contentObj["title"]?.GetValue<string>() ?? contentObj["description"]?.GetValue<string>() ?? "attachment";
                attachments = [new ZaloAttachment(url, fileName, msgType)];
            }
        }

        List<string>? mentionedUids = null;
        bool isMentionAll = false;
        JsonNode? mentionsNode = msg["mentions"] ?? msg["meta"]?["mentionsList"];
        if (mentionsNode is JsonArray mentionsArr && mentionsArr.Count > 0)
        {
            mentionedUids = new List<string>(mentionsArr.Count);
            foreach (JsonNode? m in mentionsArr)
            {
                string? mUid = GetStringOrValue(m?["uid"]);
                if (!string.IsNullOrWhiteSpace(mUid))
                {
                    if (mUid == ZaloConstants.Protocol.MentionAllUid)
                    {
                        isMentionAll = true;
                    }
                    if (!mentionedUids.Contains(mUid))
                    {
                        mentionedUids.Add(mUid);
                    }
                }
            }
        }

        return new ZaloMessageEvent(
            MsgId: msgId,
            CliMsgId: cliMsgId ?? "",
            MsgType: msgType,
            UidFrom: uidFrom,
            IdTo: idTo,
            DisplayName: msg["dName"]?.GetValue<string>() ?? "",
            ThreadId: threadId,
            ThreadType: threadType,
            TimestampMs: GetStringOrValue(msg["ts"]) ?? "",
            Content: content,
            Attachments: attachments,
            IsSelf: isSelf,
            RawJson: msg.ToJsonString(),
            MentionedUids: mentionedUids,
            IsMentionAll: isMentionAll);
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
