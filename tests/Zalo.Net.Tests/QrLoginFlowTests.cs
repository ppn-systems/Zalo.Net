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

/// <summary>The QR login from the first page to its last state, over scripted Zalo Web SSO answers.</summary>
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

    [Fact]
    public async Task WebSsoFlow_UsesChatZaloMeContinue_FollowsCheckSessionUrl_AndHandlesSecondScan()
    {
        ScriptedZalo zalo = new();
        Func<int, HttpResponseMessage> scan = zalo.Scan, confirm = zalo.Confirm;
        zalo.Scan = call => call switch
        {
            1 => new HttpResponseMessage(HttpStatusCode.GatewayTimeout),
            2 => Json("""{"error_code":0,"data":{"status":4,"code":"code-2","token":"tok-2","image":"data:image/png;base64,aW1nMg=="}}"""),
            _ => scan(call),
        };
        zalo.Confirm = call => call == 1
            ? new HttpResponseMessage(HttpStatusCode.RequestTimeout)
            : confirm(call);

        using ZaloWebClient client = ZaloWebClient.CreateWithHandler(zalo);
        (ZaloLoginState state, Guid session) = await RunAsync(client);

        Assert.Equal(ZaloLoginStatus.Connected, state.Status);
        ZaloSessionMaterial? material = client.ConsumePendingMaterial(session);
        Assert.NotNull(material);
        Assert.Equal("https://chat.zalo.me/", zalo.LoginInfoContinue);
        Assert.Equal("https://chat.zalo.me/", zalo.GenerateContinue);
        Assert.Equal("0", zalo.GenerateCliGenQr);
        Assert.Equal("code-2", zalo.LastScannedCode);
        Assert.Equal("code-2", zalo.LastConfirmedCode);
        Assert.Equal("/account/checksession", zalo.CheckSessionPath);
        Assert.Equal("ticket-from-confirm", zalo.CheckSessionTicket);
        Assert.Equal("sek-web-ok", zalo.LoginInfoSekHeader);
        Assert.Equal(1, zalo.LoginInfoTypeParamCount);
        Assert.Equal(1, zalo.LoginInfoClientVersionParamCount);
        Assert.False(zalo.CalledPcReqQr);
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

        public bool CalledPcReqQr { get; private set; }
        public string? LoginInfoContinue { get; private set; }
        public string? GenerateContinue { get; private set; }
        public string? GenerateCliGenQr { get; private set; }
        public string? LastScannedCode { get; private set; }
        public string? LastConfirmedCode { get; private set; }
        public string? CheckSessionPath { get; private set; }
        public string? CheckSessionTicket { get; private set; }
        public string? LoginInfoSekHeader { get; private set; }
        public int LoginInfoTypeParamCount { get; private set; }
        public int LoginInfoClientVersionParamCount { get; private set; }

        public Func<int, HttpResponseMessage> Scan { get; set; } = _ => Json("""{"error_code":0,"data":{"display_name":"Scanned name"}}""");

        public Func<int, HttpResponseMessage> Confirm { get; set; } = _ => Json("""{"error_code":0,"data":{"url":"https://id.zalo.me/account/checksession?ticket=ticket-from-confirm&continue=https%3A%2F%2Fchat.zalo.me%2Findex.html"}}""");

        public Func<int, HttpResponseMessage> UserInfo { get; set; } = _ => Json("""{"error_code":0,"data":{"uid":"u-1"}}""");

        public Func<int, HttpResponseMessage>? LoginInfo { get; set; }

        public Func<int, HttpResponseMessage> ServerInfo { get; set; } = _ => Json("""{"data":{}}""");

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string path = request.RequestUri!.AbsolutePath;
            int call;
            lock (_calls)
            {
                call = _calls[path] = _calls.GetValueOrDefault(path) + 1;
            }

            if (path.EndsWith("/reqqr", StringComparison.OrdinalIgnoreCase))
            {
                this.CalledPcReqQr = true;
                return new HttpResponseMessage(HttpStatusCode.BadRequest);
            }

            if (path == "/account")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""<html><script src="https://stc-zlogin.zdn.vn/main-5.4.1.js"></script></html>""")
                };
            }

            if (path == "/account/logininfo")
            {
                string form = request.Content is not null ? await request.Content.ReadAsStringAsync(cancellationToken) : "";
                this.LoginInfoContinue = System.Web.HttpUtility.ParseQueryString(form)["continue"];
                return Json("""{"error_code":0,"data":{}}""");
            }

            if (path == "/account/authen/qr/generate")
            {
                string form = request.Content is not null ? await request.Content.ReadAsStringAsync(cancellationToken) : "";
                System.Collections.Specialized.NameValueCollection q = System.Web.HttpUtility.ParseQueryString(form);
                this.GenerateContinue = q["continue"];
                this.GenerateCliGenQr = q["cliGenQR"];
                return Json("""{"error_code":0,"data":{"code":"code-1","token":"tok-1","image":"data:image/png;base64,aW1n"}}""");
            }

            if (path == "/account/authen/qr/waiting-scan")
            {
                string form = request.Content is not null ? await request.Content.ReadAsStringAsync(cancellationToken) : "";
                this.LastScannedCode = System.Web.HttpUtility.ParseQueryString(form)["code"];
                return this.Scan(call);
            }

            if (path == "/account/authen/qr/waiting-confirm")
            {
                string form = request.Content is not null ? await request.Content.ReadAsStringAsync(cancellationToken) : "";
                this.LastConfirmedCode = System.Web.HttpUtility.ParseQueryString(form)["code"];
                return this.Confirm(call);
            }

            if (path == "/account/checksession")
            {
                this.CheckSessionPath = path;
                this.CheckSessionTicket = System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query)["ticket"];
                HttpResponseMessage resp = new(HttpStatusCode.OK);
                _ = resp.Headers.TryAddWithoutValidation("Set-Cookie", "zpw_sek=sek-web-ok; Domain=.chat.zalo.me; Path=/; Expires=Wed, 18 Mar 2037 09:00:00 GMT; Secure; HttpOnly");
                return resp;
            }

            if (path == "/jr/userinfo")
            {
                return Json("""{"error_code":0,"data":{"logged":true,"info":{"name":"","avatar":""}}}""");
            }

            if (path == "/")
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            if (path.EndsWith("/getLoginInfo", StringComparison.OrdinalIgnoreCase))
            {
                if (request.Headers.TryGetValues("zpw_sek", out IEnumerable<string>? sekVals))
                {
                    this.LoginInfoSekHeader = sekVals.FirstOrDefault();
                }
                System.Collections.Specialized.NameValueCollection q = System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query);
                this.LoginInfoTypeParamCount = q.GetValues("type")?.Length ?? 0;
                this.LoginInfoClientVersionParamCount = q.GetValues("client_version")?.Length ?? 0;
                return this.LoginInfo?.Invoke(call) ?? Answer(request.RequestUri);
            }

            return path switch
            {
                "/api/social/profile/me-v2" or "/api/social/friend/getprofiles/v2" => this.UserInfo(call),
                _ when path.EndsWith("/getServerInfo", StringComparison.OrdinalIgnoreCase) => this.ServerInfo(call),
                _ => new HttpResponseMessage(HttpStatusCode.OK),
            };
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
