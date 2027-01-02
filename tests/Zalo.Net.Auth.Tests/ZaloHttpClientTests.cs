// Copyright (c) 2026 PPN Corporation. All rights reserved.
// Licensed under the Apache License, Version 2.0.

using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Xunit;
using Zalo.Net.Contracts;

namespace Zalo.Net.Auth.Tests;

public class ZaloHttpClientTests
{
    [Fact]
    public void Constructor_CustomUserAgent_ExposesCookiesAndHandler()
    {
        string ua = "TestAgent/1.0";
        using ZaloHttpClient client = new(ua);

        Assert.NotNull(client.Cookies);
    }

    [Fact]
    public async Task RequestAsync_WhenPrivacyGuardBlocksTypingSeenDelivered_ReturnsSyntheticSuccessWithoutNetworkCall()
    {
        using ZaloHttpClient client = new("TestAgent/1.0")
        {
            PrivacyOptions = new ZaloPrivacyOptions(BlockTyping: true, BlockDelivered: true, BlockSeen: true)
        };

        Assert.True(client.IsBlockedByPrivacyGuard("https://tt-chat3-wpa.chat.zalo.me/api/message/typing?zpw_ver=694"));
        Assert.True(client.IsBlockedByPrivacyGuard("https://tt-group-wpa.chat.zalo.me/api/group/seenv2?zpw_ver=694"));
        Assert.True(client.IsBlockedByPrivacyGuard("https://tt-chat3-wpa.chat.zalo.me/api/message/deliveredv2?zpw_ver=694"));
        Assert.False(client.IsBlockedByPrivacyGuard("https://tt-chat3-wpa.chat.zalo.me/api/message/sms?zpw_ver=694"));

        using HttpResponseMessage resp = await client.RequestAsync(
            "https://tt-chat3-wpa.chat.zalo.me/api/message/typing?zpw_ver=694",
            HttpMethod.Post);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        string body = await resp.Content.ReadAsStringAsync();
        Assert.Contains("\"error_code\":0", body, System.StringComparison.Ordinal);
    }

    [Fact]
    public async Task RequestAsync_AttachesZpwSekHeaderOnlyToZaloDomains()
    {
        RecordingHandler handler = new();
        using ZaloHttpClient client = ZaloHttpClient.CreateWithHandler("TestAgent/1.0", handler);
        client.Cookies.SeedZpwSek("sek-abc-999");

        _ = await client.RequestAsync("https://wpa.zaloapp.com/api/login/getLoginInfo", HttpMethod.Get);
        _ = await client.RequestAsync("https://example.com/public", HttpMethod.Get);

        Assert.Equal(2, handler.Requests.Count);
        Assert.True(handler.Requests[0].Headers.TryGetValues("zpw_sek", out System.Collections.Generic.IEnumerable<string>? sekValues));
        Assert.Contains("sek-abc-999", sekValues!);
        Assert.False(handler.Requests[1].Headers.Contains("zpw_sek"));
    }

    [Fact]
    public async Task RequestAsync_ReplacesRefererWithExtraHeaders_AndResetsRefererOnRedirect()
    {
        RedirectHandler handler = new();
        using ZaloHttpClient client = ZaloHttpClient.CreateWithHandler("TestAgent/1.0", handler);

        _ = await client.RequestAsync(
            "https://id.zalo.me/account/checksession?ticket=1",
            HttpMethod.Get,
            extraHeaders: new System.Collections.Generic.Dictionary<string, string>
            {
                ["Referer"] = "https://id.zalo.me/account?continue=https%3A%2F%2Fchat.zalo.me%2F",
                ["Accept"] = "text/html",
            },
            origin: "https://id.zalo.me");

        Assert.Equal(2, handler.Referers.Count);
        Assert.Equal(["https://id.zalo.me/account?continue=https%3A%2F%2Fchat.zalo.me%2F"], handler.Referers[0]);
        Assert.Equal(["https://id.zalo.me/"], handler.Referers[1]);
        Assert.Equal(["text/html"], handler.Accepts[0]);
    }

    private sealed class RedirectHandler : HttpMessageHandler
    {
        public System.Collections.Generic.List<string[]> Referers { get; } = [];
        public System.Collections.Generic.List<string[]> Accepts { get; } = [];

        protected override System.Threading.Tasks.Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, System.Threading.CancellationToken cancellationToken)
        {
            this.Referers.Add(request.Headers.TryGetValues("Referer", out System.Collections.Generic.IEnumerable<string>? r) ? [.. r] : []);
            this.Accepts.Add(request.Headers.TryGetValues("Accept", out System.Collections.Generic.IEnumerable<string>? a) ? [.. a] : []);

            if (this.Referers.Count == 1)
            {
                HttpResponseMessage redirect = new(HttpStatusCode.Found);
                redirect.Headers.Location = new System.Uri("https://chat.zalo.me/index.html");
                return System.Threading.Tasks.Task.FromResult(redirect);
            }

            return System.Threading.Tasks.Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public System.Collections.Generic.List<HttpRequestMessage> Requests { get; } = [];

        protected override System.Threading.Tasks.Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, System.Threading.CancellationToken cancellationToken)
        {
            this.Requests.Add(request);
            return System.Threading.Tasks.Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"error_code\":0}")
            });
        }
    }
}
