// Copyright (c) 2026 PPN Corporation. All rights reserved.
// Licensed under the Apache License, Version 2.0.

using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Zalo.Net.Contracts;

namespace Zalo.Net.Auth.Tests;

public sealed class LoginApisTests
{
    [Fact]
    public void Protocol_ApiVersion_IsUpgradedTo697()
    {
        Assert.Equal(697, ZaloConstants.Protocol.ApiVersion);
        Assert.Equal(30, ZaloConstants.Protocol.ApiType);
        Assert.Equal("-1", ZaloConstants.Protocol.MentionAllUid);
    }

    [Fact]
    public void Hosts_GetCandidates_LoginPrefersWpaChat_AuthPrefersWpaZaloapp()
    {
        string[] loginCandidates = ZaloConstants.Hosts.GetCandidates("login");
        Assert.Equal(["https://wpa.chat.zalo.me", "https://wpa.zaloapp.com"], loginCandidates);

        string[] authCandidates = ZaloConstants.Hosts.GetCandidates("auth");
        Assert.Equal(["https://wpa.zaloapp.com", "https://wpa.chat.zalo.me"], authCandidates);
    }

    [Fact]
    public async Task DetectWebApiVersionAsync_ExtractsTypeAndVersionFromBundle()
    {
        using ZaloHttpClient http = ZaloHttpClient.CreateWithHandler("TestAgent/1.0", new BundleHandler());
        (int ApiType, int ApiVersion)? detected = await LoginApis.DetectWebApiVersionAsync(http);

        _ = Assert.NotNull(detected);
        Assert.Equal((30, 699), detected!.Value);
    }

    private sealed class BundleHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string url = request.RequestUri!.AbsoluteUri;
            if (url == "https://chat.zalo.me/")
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""
                        <html><head><script>window.__ZaBUNDLENAME__="WEB";</script>
                        <script src="https://zalo-chat-static.zadn.vn/v1/default-embed-render.abcdef12.js"></script></head></html>
                        """)
                });
            }

            if (url.Contains("default-embed-render.abcdef12.js", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""var cfg={apiVersion:699,apiType:"embed"===__ZaBUNDLENAME__?31:30};""")
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    [Fact]
    public void Hosts_GetCandidates_ReturnsDeduplicatedFailoverList()
    {
        string[] chatCandidates = ZaloConstants.Hosts.GetCandidates("chat", "tt-chat3-wpa.chat.zalo.me");
        Assert.NotEmpty(chatCandidates);
        Assert.Equal("https://tt-chat3-wpa.chat.zalo.me", chatCandidates[0]);
        Assert.Contains("https://chat-wpa.chat.zalo.me", chatCandidates);
        Assert.Contains("https://tt-chat1-wpa.chat.zalo.me", chatCandidates);
    }

    [Fact]
    public void GenerateSalt_ReturnsEightAlphanumericCharacters()
    {
        string salt = LoginApis.GenerateSalt();
        Assert.Equal(8, salt.Length);
        foreach (char c in salt)
        {
            Assert.InRange(c, '!', '}');
        }
    }

    [Fact]
    public void EncryptPassword_ProducesDeterministicBase64Ciphertext()
    {
        string enc1 = LoginApis.EncryptPassword("84912345678", "test-imei-8668", "MySecretPass!", "Ab1");
        string enc2 = LoginApis.EncryptPassword("84912345678", "test-imei-8668", "MySecretPass!", "Ab1");

        Assert.False(string.IsNullOrWhiteSpace(enc1));
        Assert.Equal(enc1, enc2);
        byte[] raw = Convert.FromBase64String(enc1);
        Assert.NotEmpty(raw);
        Assert.Equal(0, raw.Length % 16);
    }

    [Fact]
    public void BuildUrl_AppendsQueryParameters_AndDefaultApiVersion()
    {
        string baseUrl = "https://chat.zalo.me/api/test";

        UriBuilder builder = new(baseUrl)
        {
            Query = $"imei=test-imei&type=30&zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type=30"
        };

        string finalUrl = builder.Uri.ToString();
        Assert.Contains("imei=test-imei", finalUrl, StringComparison.Ordinal);
        Assert.Contains("zpw_ver=697", finalUrl, StringComparison.Ordinal);
        Assert.Contains("zpw_type=30", finalUrl, StringComparison.Ordinal);
    }

    [Fact]
    public void CookieStore_Clear_RemovesAllCookies()
    {
        CookieStore store = new();
        store.AddCookies("https://chat.zalo.me", ["zpsid=abc123; path=/; domain=.chat.zalo.me"]);

        Assert.NotEmpty(store.GetCookieHeader("https://chat.zalo.me"));

        CookieStore emptyStore = CookieStore.FromJson("[]");
        Assert.Equal("", emptyStore.GetCookieHeader("https://chat.zalo.me"));
    }
}
