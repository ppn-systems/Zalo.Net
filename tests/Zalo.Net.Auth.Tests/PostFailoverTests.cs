// Copyright (c) 2026 PPN Corporation. All rights reserved.
// Licensed under the Apache License, Version 2.0.

using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Zalo.Net.Auth.Tests;

/// <summary>
/// A write must reach Zalo at most once. A local proxy stands in for every gateway: it reads the complete request to the
/// primary host, then fails it, and records every later attempt on another host (seen as a CONNECT).
/// </summary>
public sealed class PostFailoverTests
{
    private const string PrimaryHost = "http://primary.test";

    [Theory]
    [InlineData("")]
    [InlineData("HTTP/1.1 500 Internal Server Error")]
    [InlineData("HTTP/1.1 502 Bad Gateway")]
    [InlineData("HTTP/1.1 503 Service Unavailable")]
    [InlineData("HTTP/1.1 504 Gateway Timeout")]
    [InlineData("HTTP/1.1 429 Too Many Requests")]
    public async Task Post_ThatReachedTheHost_IsNotSentToAnotherHost(string statusLine)
    {
        using GatewayProxy gateway = new(statusLine);
        using ZaloHttpClient client = new("test", proxy: gateway);

        // The outcome (error or failed response) goes back to the caller, who alone decides what to do with it.
        try
        {
            using HttpResponseMessage response = await PostAsync(client, PrimaryHost);
            Assert.False(response.IsSuccessStatusCode);
            Assert.NotEmpty(statusLine);
        }
        catch (HttpRequestException)
        {
            Assert.Empty(statusLine);
        }

        string request = Assert.Single(gateway.Requests);
        Assert.StartsWith("POST http://primary.test/api/message/sms", request, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Post_WhenTheHostCannotBeReached_TriesTheNextHost()
    {
        using GatewayProxy gateway = new(string.Empty);
        using ZaloHttpClient client = new("test", proxy: gateway);

        _ = await Assert.ThrowsAnyAsync<HttpRequestException>(() => PostAsync(client, gateway.ClosedHost));

        Assert.NotEmpty(gateway.Requests);
        Assert.All(gateway.Requests, r => Assert.StartsWith("CONNECT ", r, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("")]
    [InlineData("HTTP/1.1 503 Service Unavailable")]
    public async Task Get_ThatFailed_StillTriesTheNextHost(string statusLine)
    {
        using GatewayProxy gateway = new(statusLine);
        using ZaloHttpClient client = new("test", proxy: gateway);

        _ = await Assert.ThrowsAnyAsync<HttpRequestException>(
            () => client.RequestWithFailoverAsync("chat", PrimaryHost, "/api/read", HttpMethod.Get));

        Assert.Contains(gateway.Requests, r => r.StartsWith("GET http://primary.test/api/read", StringComparison.Ordinal));
        Assert.Contains(gateway.Requests, r => r.StartsWith("CONNECT ", StringComparison.Ordinal));
    }

    private static Task<HttpResponseMessage> PostAsync(ZaloHttpClient client, string host)
        => client.RequestWithFailoverAsync("chat", host, "/api/message/sms", HttpMethod.Post, () => new StringContent("params=hello"));

    private sealed class GatewayProxy : IWebProxy, IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly ConcurrentQueue<string> _requests = new();
        private readonly string _statusLine;
        private readonly int _closedPort;

        public GatewayProxy(string statusLine)
        {
            _statusLine = statusLine;
            using (TcpListener closed = new(IPAddress.Loopback, 0))
            {
                closed.Start();
                _closedPort = ((IPEndPoint)closed.LocalEndpoint).Port;
            }

            _listener.Start();
            _ = this.AcceptAsync();
        }

        public ICredentials? Credentials { get; set; }

        public string ClosedHost => $"http://127.0.0.1:{_closedPort}";

        public string[] Requests => [.. _requests];

        public Uri? GetProxy(Uri destination) => new($"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}");

        // The closed host is contacted directly, so the connection itself is refused.
        public bool IsBypassed(Uri host) => host.Port == _closedPort;

        public void Dispose()
        {
            _stop.Cancel();
            _listener.Dispose();
            _stop.Dispose();
        }

        private async Task AcceptAsync()
        {
            try
            {
                while (true)
                {
                    using TcpClient connection = await _listener.AcceptTcpClientAsync(_stop.Token);
                    await this.AnswerAsync(connection.GetStream());
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
            {
                // The test ended.
            }
        }

        private async Task AnswerAsync(NetworkStream stream)
        {
            byte[] buffer = new byte[8192];
            StringBuilder text = new();
            string received = string.Empty;
            while (!received.Contains("\r\n\r\n", StringComparison.Ordinal)
                || (received.StartsWith("POST ", StringComparison.Ordinal) && !received.EndsWith("params=hello", StringComparison.Ordinal)))
            {
                int read = await stream.ReadAsync(buffer);
                if (read == 0)
                {
                    break;
                }

                received = text.Append(Encoding.ASCII.GetString(buffer, 0, read)).ToString();
            }

            _requests.Enqueue(received.Split("\r\n").First());
            bool isConnect = received.StartsWith("CONNECT ", StringComparison.Ordinal);
            if (isConnect || _statusLine.Length > 0)
            {
                string answer = (isConnect ? "HTTP/1.1 502 Bad Gateway" : _statusLine) + "\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(answer));
            }
        }
    }
}
