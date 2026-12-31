// Copyright (c) 2026 PPN Corporation. All rights reserved.
// Licensed under the Apache License, Version 2.0.

using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Zalo.Net.Contracts;

namespace Zalo.Net.Tests;

public sealed class ClientFriendEventTests
{
    [Fact]
    public async Task FriendControl_FromTheSocket_RaisesFriendEventReceived()
    {
        using HttpListener server = new();
        string address = $"127.0.0.1:{FreePort()}/";
        server.Prefixes.Add($"http://{address}");
        server.Start();
        using CancellationTokenSource stop = new(TimeSpan.FromSeconds(30));
        using ZaloWebClient client = new();
        TaskCompletionSource<(object? Sender, ZaloFriendEvent Event)> received = new(TaskCreationOptions.RunContinuationsAsynchronously);
        IZaloClient subscribed = client;
        subscribed.FriendEventReceived += (sender, e) => received.TrySetResult((sender, e));

        ZaloSession session = new(
            new ZaloSessionMaterial("[]", "", "imei", "111", "ua"), "111", [$"ws://{address}"], new Dictionary<string, string[]>(), 20_000);
        Task run = client.StartListenerAsync(session, stop.Token);
        HttpListenerContext request = await server.GetContextAsync().WaitAsync(stop.Token);
        using System.Net.WebSockets.WebSocket socket = (await request.AcceptWebSocketAsync(null)).WebSocket;
        await socket.SendAsync(
            Frame("""{"data":{"controls":[{"content":{"act_type":"fr","act":"add","data":"222"}}]}}"""),
            WebSocketMessageType.Binary,
            endOfMessage: true,
            stop.Token);

        (object? sender, ZaloFriendEvent friendEvent) = await received.Task.WaitAsync(stop.Token);

        Assert.Same(client, sender);
        Assert.Equal(new ZaloFriendEvent(ZaloFriendEventKind.Added, "222"), friendEvent);

        await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, stop.Token);
        await run.WaitAsync(stop.Token);
    }

    private static byte[] Frame(string payload)
        => [1, 601 & 0xFF, 601 >> 8, 0, .. Encoding.UTF8.GetBytes(
            $$"""{"data":{{JsonSerializer.Serialize(payload, ZaloJsonContext.Default.String)}},"encrypt":0}""")];

    private static int FreePort()
    {
        using TcpListener probe = new(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }
}
