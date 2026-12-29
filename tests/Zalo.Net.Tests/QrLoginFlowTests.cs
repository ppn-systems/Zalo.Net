// Copyright (c) 2026 PPN Corporation. All rights reserved.
// Licensed under the Apache License, Version 2.0.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Zalo.Net.Contracts;
using Zalo.Net.Cryptography;

namespace Zalo.Net.Tests;

/// <summary>The QR login from the first page to its last state, over scripted answers.</summary>
public class QrLoginFlowTests
{
    private const string Secret = "SENTINEL-text-from-zalo";

    [Fact]
    public async Task RefusedConfirmation_NamesZalosCode()
    {
        ScriptedZalo zalo = new() { Confirm = _ => Json($$"""{"error_code":-1025,"error_message":"{{Secret}}"}""") };

        ZaloLoginState state = await RunAsync(zalo);

        Assert.Equal(ZaloLoginStatus.Failed, state.Status);
        Assert.Equal(new ZaloLoginFailure(ZaloLoginStep.Confirm, -1025), state.Failure);
    }

    [Fact]
    public async Task RefusedLoginInfo_NamesTheStepAndCode_AndNoTextOfZalo()
    {
        ScriptedZalo zalo = new() { LoginInfo = _ => Json($$"""{"error_code":600,"error_message":"{{Secret}}"}""") };

        ZaloLoginState state = await RunAsync(zalo);

        Assert.Equal(ZaloLoginStatus.Failed, state.Status);
        Assert.Equal(new ZaloLoginFailure(ZaloLoginStep.LoginInfo, 600, null, "ZaloApiException"), state.Failure);
        Assert.DoesNotContain(Secret, state.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RefusedPoll_NamesTheHttpStatus()
    {
        ScriptedZalo zalo = new() { Scan = _ => new HttpResponseMessage(HttpStatusCode.Forbidden) };

        ZaloLoginState state = await RunAsync(zalo);

        Assert.Equal(new ZaloLoginFailure(ZaloLoginStep.Scan, null, 403, "ZaloApiException"), state.Failure);
    }

    [Fact]
    public async Task LostPolls_AreAskedAgain()
    {
        ScriptedZalo zalo = new();
        Func<int, HttpResponseMessage> scan = zalo.Scan, confirm = zalo.Confirm;
        zalo.Scan = call => call == 1 ? throw new HttpRequestException(HttpRequestError.ResponseEnded) : scan(call);
        zalo.Confirm = call => call == 1 ? new HttpResponseMessage(HttpStatusCode.BadGateway) : confirm(call);

        ZaloLoginState state = await RunAsync(zalo);

        Assert.Equal(ZaloLoginStatus.Connected, state.Status);
        Assert.Null(state.Failure);
    }

    [Fact]
    public async Task RefusedProxy_EndsTheLogin()
    {
        ScriptedZalo zalo = new() { Scan = _ => throw new HttpRequestException(HttpRequestError.ProxyTunnelError, Secret) };

        ZaloLoginState state = await RunAsync(zalo);

        Assert.Equal(new ZaloLoginFailure(ZaloLoginStep.Scan, null, null, "HttpRequestException"), state.Failure);
        Assert.DoesNotContain(Secret, state.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task OptionalAnswers_DoNotEndTheLogin()
    {
        ScriptedZalo zalo = new()
        {
            UserInfo = _ => throw new IOException(),
            ServerInfo = _ => new HttpResponseMessage(HttpStatusCode.InternalServerError),
        };
        using ZaloWebClient client = ZaloWebClient.CreateWithHandler(zalo);

        (ZaloLoginState state, Guid session) = await RunAsync(client);

        Assert.Equal(ZaloLoginStatus.Connected, state.Status);
        Assert.Equal("Scanned name", state.DisplayName);
        Assert.Equal("u-1", client.ConsumePendingMaterial(session)?.Uid);
    }

    private static async Task<ZaloLoginState> RunAsync(ScriptedZalo zalo)
    {
        using ZaloWebClient client = ZaloWebClient.CreateWithHandler(zalo);
        return (await RunAsync(client)).State;
    }

    private static async Task<(ZaloLoginState State, Guid Session)> RunAsync(ZaloWebClient client)
    {
        using CancellationTokenSource limit = new(TimeSpan.FromSeconds(20));
        ZaloQrSession qr = await client.StartQrLoginAsync(limit.Token);
        while (true)
        {
            ZaloLoginState state = await client.PollQrStatusAsync(qr.SessionId, limit.Token);
            if (state.Status is not (ZaloLoginStatus.Pending or ZaloLoginStatus.Scanned))
            {
                return (state, qr.SessionId);
            }

            await Task.Delay(20, limit.Token);
        }
    }

    private static HttpResponseMessage Json(string text) => new(HttpStatusCode.OK) { Content = new StringContent(text) };

    private sealed class ScriptedZalo : HttpMessageHandler
    {
        private readonly Dictionary<string, int> _calls = [];

        public Func<int, HttpResponseMessage> Scan { get; set; } = _ => Json("""{"error_code":0,"data":{"displayName":"Scanned name"}}""");

        public Func<int, HttpResponseMessage> Confirm { get; set; } = _ => Json("""{"error_code":0,"data":{}}""");

        public Func<int, HttpResponseMessage> UserInfo { get; set; } = _ => Json("""{"data":{"uid":"u-1"}}""");

        public Func<int, HttpResponseMessage>? LoginInfo { get; set; }

        public Func<int, HttpResponseMessage> ServerInfo { get; set; } = _ => Json("""{"data":{}}""");

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string path = request.RequestUri!.AbsolutePath;
            int call;
            lock (_calls)
            {
                call = _calls[path] = _calls.GetValueOrDefault(path) + 1;
            }

            return Task.FromResult(path switch
            {
                "/account" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""<script src="https://stc-zlogin.zdn.vn/main-1.2.3.js">""") },
                "/account/authen/qr/generate" => Json("""{"error_code":0,"data":{"code":"c","image":"aW1n"}}"""),
                "/account/authen/qr/waiting-scan" => this.Scan(call),
                "/account/authen/qr/waiting-confirm" => this.Confirm(call),
                "/jr/userinfo" => this.UserInfo(call),
                _ when path.EndsWith("/getLoginInfo", StringComparison.OrdinalIgnoreCase) => this.LoginInfo?.Invoke(call) ?? Answer(request.RequestUri),
                _ when path.EndsWith("/getServerInfo", StringComparison.OrdinalIgnoreCase) => this.ServerInfo(call),
                _ => new HttpResponseMessage(HttpStatusCode.OK),
            });
        }

        // Zalo encrypts this answer with the key both sides derive from zcid and zcid_ext.
        private static HttpResponseMessage Answer(Uri uri)
        {
            System.Collections.Specialized.NameValueCollection query = System.Web.HttpUtility.ParseQueryString(uri.Query);
            string zcid = query["zcid"]!;
            string ext = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(query["zcid_ext"]!)));
            string key = string.Concat(
                string.Concat(ext.Where((_, i) => i % 2 == 0).Take(8)),
                string.Concat(zcid.Where((_, i) => i % 2 == 0).Take(12)),
                string.Concat(zcid.Where((_, i) => i % 2 == 1).Reverse().Take(12)));
            string data = ZaloCipher.EncodeAesUtf8Key(key, """{"error_code":0,"data":{"uid":"u-1","zpw_enk":"k"}}""");
            return Json($$"""{"error_code":0,"data":"{{data}}"}""");
        }
    }
}
