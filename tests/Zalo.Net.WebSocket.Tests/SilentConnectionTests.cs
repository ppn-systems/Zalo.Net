// Copyright (c) 2026 PPN Corporation. All rights reserved.
// Licensed under the Apache License, Version 2.0.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Zalo.Net.Contracts;

namespace Zalo.Net.WebSocket.Tests;

/// <summary>
/// A connection whose path died without closing: the server stays connected and sends nothing more. The listener talks
/// to a real WebSocket on the loopback address.
/// </summary>
public sealed class SilentConnectionTests
{
    // As in the listener.
    private const int AnswersNeeded = 3;

    // A stalled receive loop can take two answers for one, so a server that has to prove itself gives many.
    private const int PlentyOfAnswers = 20;

    private static readonly TimeSpan s_guard = TimeSpan.FromSeconds(30);

    // Longer than the silence limit of the tests (four ping intervals of 50 ms at least, 400 ms configured).
    private static readonly TimeSpan s_wellPastTheLimit = TimeSpan.FromSeconds(2);

    [Fact]
    public async Task ServerThatStopsAnswering_EndsTheRunAsDisconnected()
    {
        await using Server server = new(answers: PlentyOfAnswers);
        ConcurrentQueue<ZaloConnectionStatus> statuses = new();
        ZaloWsListener listener = MakeListener(statuses);

        ZaloWsListener.DisconnectReason reason = await listener.RunAsync(server.Url, CancellationToken.None).WaitAsync(s_guard);

        Assert.Equal(ZaloWsListener.DisconnectReason.Transient, reason);
        Assert.Equal(
            [ZaloConnectionStatus.Connected, ZaloConnectionStatus.Disconnected, ZaloConnectionStatus.Disconnected],
            statuses);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(AnswersNeeded - 1)]
    public async Task ServerThatNeverProvedToAnswer_IsNotCutOff(int answers)
    {
        await using Server server = new(answers);
        using CancellationTokenSource stop = new();
        Task<ZaloWsListener.DisconnectReason> run = MakeListener(new()).RunAsync(server.Url, stop.Token);

        await StaysOpenAsync(run);

        await stop.CancelAsync();
        Assert.Equal(ZaloWsListener.DisconnectReason.Clean, await run.WaitAsync(s_guard));
    }

    [Fact]
    public async Task ServerThatKeepsAnswering_IsNotCutOff()
    {
        await using Server server = new(answers: int.MaxValue);
        using CancellationTokenSource stop = new();
        Task<ZaloWsListener.DisconnectReason> run = MakeListener(new()).RunAsync(server.Url, stop.Token);

        await StaysOpenAsync(run);

        await stop.CancelAsync();
        Assert.Equal(ZaloWsListener.DisconnectReason.Clean, await run.WaitAsync(s_guard));
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(long.MaxValue)]
    public async Task ZeroOrEndlessTimeout_DisablesTheLimit(long ticks)
    {
        await using Server server = new(answers: PlentyOfAnswers);
        using CancellationTokenSource stop = new();
        ZaloWsListener listener = MakeListener(new());
        listener.SilenceTimeout = TimeSpan.FromTicks(ticks);
        Task<ZaloWsListener.DisconnectReason> run = listener.RunAsync(server.Url, stop.Token);

        await StaysOpenAsync(run);

        await stop.CancelAsync();
        Assert.Equal(ZaloWsListener.DisconnectReason.Clean, await run.WaitAsync(s_guard));
    }

    [Fact]
    public async Task SlowConsumer_IsNotASilentServer()
    {
        await using Server server = new(answers: int.MaxValue, withMessage: true);
        using CancellationTokenSource stop = new();
        int received = 0;
        TaskCompletionSource wentOn = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ZaloWsListener listener = MakeListener(new(), ignored =>
        {
            // The first message after the limit applies holds the receive loop for longer than the limit.
            int count = Interlocked.Increment(ref received);
            if (count == AnswersNeeded + 1)
            {
                Thread.Sleep(s_wellPastTheLimit);
            }
            else if (count > AnswersNeeded + 3)
            {
                _ = wentOn.TrySetResult();
            }
        });
        Task<ZaloWsListener.DisconnectReason> run = listener.RunAsync(server.Url, stop.Token);

        await wentOn.Task.WaitAsync(s_guard);
        Assert.False(run.IsCompleted);

        await stop.CancelAsync();
        Assert.Equal(ZaloWsListener.DisconnectReason.Clean, await run.WaitAsync(s_guard));
    }

    private static async Task StaysOpenAsync(Task run)
        => _ = await Assert.ThrowsAsync<TimeoutException>(() => run.WaitAsync(s_wellPastTheLimit));

    private static ZaloWsListener MakeListener(ConcurrentQueue<ZaloConnectionStatus> statuses, Action<ZaloMessageEvent>? onMessage = null)
        => new(
            new ZaloSession(
                new ZaloSessionMaterial("[]", "", "imei", "uid", "ua"),
                "uid", ["ws://unused"], new Dictionary<string, string[]>(), PingIntervalMs: 50),
            onMessage ?? (static _ => { }),
            e => statuses.Enqueue(e.Status))
        {
            HistorySyncInterval = TimeSpan.FromMilliseconds(1),
            SilenceTimeout = TimeSpan.FromMilliseconds(400),
        };

    /// <summary>Answers the first <c>answers</c> syncs (cmd 510) and then only reads.</summary>
    private sealed class Server : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _run;

        public Server(int answers, bool withMessage = false)
        {
            _listener.Start();
            this.Url = $"ws://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/";
            _run = this.RunAsync(answers, withMessage);
        }

        public string Url { get; }

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            _listener.Dispose();
            try
            {
                await _run;
            }
            catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or IOException or SocketException)
            {
                // The client went away or the test ended.
            }

            _stop.Dispose();
        }

        private async Task RunAsync(int answers, bool withMessage)
        {
            using TcpClient client = await _listener.AcceptTcpClientAsync(_stop.Token);
            await using NetworkStream stream = client.GetStream();
            await HandshakeAsync(stream, _stop.Token);
            using System.Net.WebSockets.WebSocket socket = System.Net.WebSockets.WebSocket.CreateFromStream(stream, new WebSocketCreationOptions { IsServer = true });
            string body = withMessage
                ? "{\"data\":{\"msgs\":[{\"msgId\":\"1\",\"cliMsgId\":\"2\",\"uidFrom\":\"u\",\"idTo\":\"uid\",\"content\":\"x\"}]}}"
                : "{\"data\":{\"msgs\":[]}}";
            byte[] answer = [1, 510 & 0xFF, 510 >> 8, 1, .. Encoding.UTF8.GetBytes($"{{\"data\":{System.Text.Json.Nodes.JsonValue.Create(body).ToJsonString()},\"encrypt\":0}}")];
            byte[] buffer = new byte[1024];
            while (true)
            {
                WebSocketReceiveResult asked = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), _stop.Token);
                if (asked.MessageType == WebSocketMessageType.Close)
                {
                    return;
                }

                if ((buffer[1] | (buffer[2] << 8)) == 510 && answers > 0)
                {
                    answers--;
                    await socket.SendAsync(answer, WebSocketMessageType.Binary, endOfMessage: true, _stop.Token);
                }
            }
        }

        private static async Task HandshakeAsync(NetworkStream stream, CancellationToken ct)
        {
            StringBuilder request = new();
            byte[] one = new byte[1];
            while (!request.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
            {
                await stream.ReadExactlyAsync(one, ct);
                _ = request.Append((char)one[0]);
            }

            const string name = "Sec-WebSocket-Key:";
            string text = request.ToString();
            int start = text.IndexOf(name, StringComparison.OrdinalIgnoreCase) + name.Length;
            string key = text[start..text.IndexOf("\r\n", start, StringComparison.Ordinal)].Trim();
            string accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
            await stream.WriteAsync(
                Encoding.ASCII.GetBytes($"HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: {accept}\r\n\r\n"), ct);
        }
    }
}
