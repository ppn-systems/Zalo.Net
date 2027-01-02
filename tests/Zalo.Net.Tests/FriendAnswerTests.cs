// Copyright (c) 2026 PPN Corporation. All rights reserved.
// Licensed under the Apache License, Version 2.0.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Zalo.Net.Contracts;
using Zalo.Net.Contracts.Exceptions;
using Zalo.Net.Cryptography;

namespace Zalo.Net.Tests;

/// <summary>
/// What the friend calls make of Zalo's answers. A local proxy stands in for every gateway, so nothing reaches Zalo. All ids
/// are invented.
/// </summary>
public sealed class FriendAnswerTests
{
    private const string Send = "send";
    private const string Accept = "accept";
    private const string Reject = "reject";
    private const string Undo = "undo";
    private const string Remove = "remove";
    private const string UserId = "9007199254740995";
    private const string PlainKey = "MDEyMzQ1Njc4OWFiY2RlZg==";

    public static TheoryData<string> Calls => [Send, Accept, Reject, Undo, Remove];

    public static TheoryData<string, string> SuccessAnswers => Combine(
        """{"error_code":0,"data":""}""",
        """{"error_code":0,"data":null}""",
        """{"error_code":0,"data":{}}""",
        """{"error_code":0}""",
        Encrypted("""{"error_code":0,"data":""}"""),
        Encrypted("""{"error_code":0,"data":null}"""),
        Encrypted("""{"error_code":0,"data":{"done":1}}"""),
        Encrypted("""{"error_code":0}"""),
        Encrypted("""{"data":""}"""),
        Encrypted("\"\""));

    public static TheoryData<string, string> RefusedAnswers => Combine(
        """{"error_code":999,"error_message":"refused"}""",
        """{"error_code":999,"error_message":"refused","data":""}""",
        """{"error_code":999,"error_message":"refused","data":null}""",
        Encrypted("""{"error_code":999,"error_message":"refused"}"""),
        Encrypted("""{"error_code":999,"error_message":"refused","data":null}"""),
        Encrypted("""{"error_code":999,"error_message":"refused","data":""}"""),
        Encrypted("""{"error_code":999,"error_message":"refused","data":{"done":0}}"""));

    public static TheoryData<string, string> UnreadableAnswers => Combine(
        "",
        "<html></html>",
        "null",
        "[]",
        "{}",
        """{"error_code":"none"}""",
        """{"error_code":"\ud83d"}""",
        """{"error_code":0,"data":"not encrypted"}""",
        """{"error_code":0,"data":"\ud83d"}""",
        Encrypted("not json"),
        Encrypted("""{"error_code":"none"}"""));

    [Theory]
    [MemberData(nameof(SuccessAnswers))]
    public async Task CodeZero_IsSuccess_WhateverTheData(string call, string answer)
    {
        using Gateway gateway = new(200, answer);

        await InvokeAsync(call, gateway);

        _ = Assert.Single(gateway.Requests);
    }

    [Theory]
    [MemberData(nameof(RefusedAnswers))]
    public async Task ErrorCode_OutsideOrInside_IsARefusalWithItsCode(string call, string answer)
    {
        using Gateway gateway = new(200, answer);

        ZaloApiException ex = await Assert.ThrowsAsync<ZaloApiException>(() => InvokeAsync(call, gateway));

        Assert.Equal(999, ex.Code);
        Assert.Equal("refused", ex.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RefusalWhoseMessageIsCutInsideAnEmoji_KeepsItsCode(bool inside)
    {
        const string refusal = """{"error_code":999,"error_message":"refused \ud83d"}""";
        using Gateway gateway = new(200, inside ? Encrypted(refusal) : refusal);

        ZaloApiException ex = await Assert.ThrowsAsync<ZaloApiException>(() => InvokeAsync(Accept, gateway));

        Assert.Equal(999, ex.Code);
        Assert.Contains("999", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(UnreadableAnswers))]
    public async Task AnswerThatCannotBeRead_IsNoRefusal(string call, string answer)
    {
        using Gateway gateway = new(200, answer);

        ZaloApiException ex = await Assert.ThrowsAsync<ZaloApiException>(() => InvokeAsync(call, gateway));

        Assert.Null(ex.Code);
        Assert.Null(ex.HttpStatus);
        _ = Assert.Single(gateway.Requests);
    }

    [Theory]
    [MemberData(nameof(Calls))]
    public async Task HttpError_IsReportedWithoutACode_AndTheCallIsNotSentAgain(string call)
    {
        using Gateway gateway = new(503, "");

        ZaloApiException ex = await Assert.ThrowsAsync<ZaloApiException>(() => InvokeAsync(call, gateway));

        Assert.Null(ex.Code);
        Assert.Equal(503, ex.HttpStatus);
        string request = Assert.Single(gateway.Requests);
        Assert.StartsWith("POST http://friend.test/api/friend/", request, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Calls))]
    public async Task AnswerThatNeverArrives_IsNotAskedForAgain(string call)
    {
        using Gateway gateway = new(0, "");

        _ = await Assert.ThrowsAsync<HttpRequestException>(() => InvokeAsync(call, gateway));

        _ = Assert.Single(gateway.Requests);
    }

    [Theory]
    [InlineData("""{"is_friend":1}""", ZaloFriendshipStatus.Friend)]
    [InlineData("""{"is_requesting":1}""", ZaloFriendshipStatus.IncomingPending)]
    [InlineData("""{"is_requested":1}""", ZaloFriendshipStatus.OutgoingPending)]
    [InlineData("""{"is_friend":0,"is_requesting":0,"is_requested":0}""", ZaloFriendshipStatus.Stranger)]
    [InlineData("null", ZaloFriendshipStatus.Unknown)]
    [InlineData("\"\"", ZaloFriendshipStatus.Unknown)]
    public async Task Status_IsReadFromTheData(string data, ZaloFriendshipStatus expected)
    {
        using Gateway gateway = new(200, Encrypted($$"""{"error_code":0,"data":{{data}}}"""));
        using ZaloWebClient client = new();

        Assert.Equal(expected, await client.GetFriendRequestStatusAsync(MakeSession(gateway), UserId));
    }

    [Theory]
    [InlineData("""{"error_code":0}""")]
    [InlineData("""{"error_code":0,"data":{}}""")]
    [InlineData("""{"error_code":0,"data":{"addFriendPrivacy":0}}""")]
    public async Task Status_WithoutAnyFlag_IsUnknown(string answer)
    {
        using Gateway gateway = new(200, Encrypted(answer));
        using ZaloWebClient client = new();

        Assert.Equal(ZaloFriendshipStatus.Unknown, await client.GetFriendRequestStatusAsync(MakeSession(gateway), UserId));
    }

    [Fact]
    public async Task Recommendations_AreReadFromTheData()
    {
        const string item = $$$$"""{"dataInfo":{"userId":"{{{{UserId}}}}","displayName":"An","recommType":2,"recommInfo":{"message":"Hi"}}}""";
        using Gateway gateway = new(200, Encrypted($$$"""{"error_code":0,"data":{"recommItems":[{{{item}}}]}}"""));
        using ZaloWebClient client = new();

        ZaloFriendRequestItem read = Assert.Single(await client.GetFriendRecommendationsAsync(MakeSession(gateway)));

        Assert.Equal(new ZaloFriendRequestItem(UserId, "An", Message: "Hi", IsIncoming: true), read);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("\"\"")]
    [InlineData("""{"recommItems":[]}""")]
    public async Task Recommendations_WithNothingInTheData_AreEmpty(string data)
    {
        using Gateway gateway = new(200, Encrypted($$"""{"error_code":0,"data":{{data}}}"""));
        using ZaloWebClient client = new();

        Assert.Empty(await client.GetFriendRecommendationsAsync(MakeSession(gateway)));
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(false, 999)]
    [InlineData(true, null)]
    [InlineData(true, 999)]
    public async Task StatusAndRecommendations_ThrowInsteadOfAnsweringNothing(bool inside, int? code)
    {
        string text = code is null ? "{\"error_code\":\"none\"}" : "{\"error_code\":999,\"data\":null}";
        using Gateway gateway = new(200, inside ? Encrypted(text) : text);
        using ZaloWebClient client = new();
        ZaloSession session = MakeSession(gateway);

        ZaloApiException status = await Assert.ThrowsAsync<ZaloApiException>(() => client.GetFriendRequestStatusAsync(session, UserId));
        ZaloApiException list = await Assert.ThrowsAsync<ZaloApiException>(() => client.GetFriendRecommendationsAsync(session));

        Assert.Equal(code, status.Code);
        Assert.Equal(code, list.Code);
    }

    [Fact]
    public async Task SentFriendRequests_Code112IsEmpty_OtherCodesThrowWithCode_UnreadableHasNoCode()
    {
        using ZaloWebClient client = new();

        using (Gateway empty112 = new(200, """{"error_code":112,"data":null}"""))
        {
            Assert.Empty(await client.GetSentFriendRequestsAsync(MakeSession(empty112)));
        }

        using (Gateway refused = new(200, Encrypted("""{"error_code":999,"error_message":"refused"}""")))
        {
            ZaloApiException ex = await Assert.ThrowsAsync<ZaloApiException>(() => client.GetSentFriendRequestsAsync(MakeSession(refused)));
            Assert.Equal(999, ex.Code);
        }

        using (Gateway unreadable = new(200, "<html></html>"))
        {
            ZaloApiException ex = await Assert.ThrowsAsync<ZaloApiException>(() => client.GetSentFriendRequestsAsync(MakeSession(unreadable)));
            Assert.Null(ex.Code);
        }
    }

    private static async Task InvokeAsync(string call, Gateway gateway)
    {
        ZaloSession session = MakeSession(gateway);
        using ZaloWebClient client = new();
        await (call switch
        {
            Send => ZaloWebClient.SendFriendRequestAsync(session, UserId, "Hi"),
            Accept => ZaloWebClient.AcceptFriendRequestAsync(session, UserId),
            Reject => client.RejectFriendRequestAsync(session, UserId),
            Undo => client.UndoFriendRequestAsync(session, UserId),
            Remove => client.RemoveFriendAsync(session, UserId),
            _ => throw new ArgumentOutOfRangeException(nameof(call)),
        });
    }

    private static ZaloSession MakeSession(Gateway gateway) => new(
        new ZaloSessionMaterial("[]", PlainKey, "imei", "9007199254740993", "ua"),
        "9007199254740993",
        [],
        new Dictionary<string, string[]> { ["friend"] = ["http://friend.test"] },
        20_000,
        gateway);

    private static string Encrypted(string inner)
        => $$"""{"error_code":0,"data":{{JsonSerializer.Serialize(ZaloCipher.EncodeAes(PlainKey, inner), ZaloJsonContext.Default.String)}}}""";

    private static TheoryData<string, string> Combine(params string[] answers)
    {
        TheoryData<string, string> data = [];
        foreach (string call in new[] { Send, Accept, Reject, Undo, Remove })
        {
            foreach (string answer in answers)
            {
                data.Add(call, answer);
            }
        }
        return data;
    }

    /// <summary>
    /// Gives every request the same answer, or closes the connection when the status is 0. Any other host would be seen as a
    /// CONNECT, which is recorded and refused.
    /// </summary>
    private sealed class Gateway : IWebProxy, IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly ConcurrentQueue<string> _requests = new();
        private readonly int _status;
        private readonly string _body;

        public Gateway(int status, string body)
        {
            _status = status;
            _body = body;
            _listener.Start();
            _ = this.AcceptAsync();
        }

        public ICredentials? Credentials { get; set; }

        public string[] Requests => [.. _requests];

        public Uri? GetProxy(Uri destination) => new($"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}");

        public bool IsBypassed(Uri host) => false;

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
            while (!IsComplete(text.ToString()))
            {
                int read = await stream.ReadAsync(buffer);
                if (read == 0)
                {
                    break;
                }
                _ = text.Append(Encoding.ASCII.GetString(buffer, 0, read));
            }

            string request = text.ToString();
            _requests.Enqueue(request.Split("\r\n").First());
            bool isConnect = request.StartsWith("CONNECT ", StringComparison.Ordinal);
            if (isConnect || _status != 0)
            {
                byte[] body = Encoding.UTF8.GetBytes(isConnect ? "" : _body);
                string head = string.Create(
                    CultureInfo.InvariantCulture,
                    $"HTTP/1.1 {(isConnect ? 502 : _status)} Answer\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(Encoding.ASCII.GetBytes(head));
                await stream.WriteAsync(body);
            }
        }

        private static bool IsComplete(string request)
        {
            int end = request.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            if (end < 0)
            {
                return false;
            }
            string? length = request[..end].Split("\r\n")
                .FirstOrDefault(line => line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase));
            return length is null || request.Length - end - 4 >= int.Parse(length.Split(':')[1], CultureInfo.InvariantCulture);
        }
    }
}
