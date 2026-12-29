// Copyright (c) 2026 PPN Corporation. All rights reserved.
// Licensed under the Apache License, Version 2.0.

using System;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Zalo.Net.Auth.Tests;

/// <summary>Which connection a request travels on: one account's are its own.</summary>
public sealed class AccountConnectionTests : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private int _connections;

    public AccountConnectionTests()
    {
        _listener.Start();
        _ = this.AcceptAsync();
    }

    [Fact]
    public async Task OneAccount_KeepsItsConnection()
    {
        CookieStore cookies = new();
        await this.GetAsync(new ZaloHttpClient("ua", cookies));
        await this.GetAsync(new ZaloHttpClient("ua", cookies));

        Assert.Equal(1, _connections);
    }

    [Fact]
    public async Task TwoAccounts_ShareNoConnection()
    {
        CookieStore first = new(), second = new();
        await this.GetAsync(new ZaloHttpClient("ua", first));
        await this.GetAsync(new ZaloHttpClient("ua", second));

        Assert.Equal(2, _connections);
        GC.KeepAlive(first);
        GC.KeepAlive(second);
    }

    [Fact]
    public async Task EveryLogin_StartsWithConnectionsOfItsOwn()
    {
        await this.GetAsync(new ZaloHttpClient("ua"));
        await this.GetAsync(new ZaloHttpClient("ua"));

        Assert.Equal(2, _connections);
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Dispose();
        _stop.Dispose();
    }

    private async Task GetAsync(ZaloHttpClient http)
    {
        using (http)
        {
            using HttpResponseMessage answer = await http.RequestAsync($"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/", HttpMethod.Get);
            Assert.Equal("ok", await answer.Content.ReadAsStringAsync());
        }
    }

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            Socket socket = await _listener.AcceptSocketAsync(_stop.Token);
            _ = Interlocked.Increment(ref _connections);
            _ = AnswerAsync(socket);
        }
    }

    private static async Task AnswerAsync(Socket socket)
    {
        using (socket)
        {
            byte[] buffer = new byte[4096];
            while (await socket.ReceiveAsync(buffer) > 0)
            {
                _ = await socket.SendAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 2\r\n\r\nok"));
            }
        }
    }
}
