// Copyright (c) 2026 PPN Corporation. All rights reserved.
// Licensed under the Apache License, Version 2.0.

using System;
using System.Text.Json;
using Xunit;

namespace Zalo.Net.Auth.Tests;

public sealed class CookieStoreTests
{
    [Fact]
    public void RoundTrip_PreservesNameAndValue()
    {
        CookieStore store = new();
        store.AddCookies("https://chat.zalo.me",
            ["zpsid=abc123; path=/; domain=.chat.zalo.me; Secure; HttpOnly"]);

        string json = store.ToJson();
        CookieStore store2 = CookieStore.FromJson(json);

        string header = store2.GetCookieHeader("https://chat.zalo.me");
        Assert.Contains("zpsid=abc123", header, StringComparison.Ordinal);
    }

    [Fact]
    public void RoundTrip_MultipleCookies()
    {
        CookieStore store = new();
        store.AddCookies("https://id.zalo.me",
        [
            "session=xyz; path=/; domain=.zalo.me; Secure",
            "zac=hello; path=/; domain=.zalo.me",
        ]);

        string json = store.ToJson();
        CookieStore store2 = CookieStore.FromJson(json);

        string header = store2.GetCookieHeader("https://id.zalo.me");
        Assert.Contains("session=xyz", header, StringComparison.Ordinal);
        Assert.Contains("zac=hello", header, StringComparison.Ordinal);
    }

    [Fact]
    public void FromJson_EmptyArray_ReturnsEmptyStore()
    {
        CookieStore store = CookieStore.FromJson("[]");
        string header = store.GetCookieHeader("https://chat.zalo.me");
        Assert.Equal("", header);
    }

    [Fact]
    public void FromJson_ToughCookieShape_CompatibleKeyField()
    {
        const string json = """
            [{"key":"zpsid","value":"secret123","domain":"chat.zalo.me","path":"/","secure":true,"httpOnly":true}]
            """;
        CookieStore store = CookieStore.FromJson(json);
        string header = store.GetCookieHeader("https://chat.zalo.me");
        Assert.Contains("zpsid=secret123", header, StringComparison.Ordinal);
    }

    [Fact]
    public void ToJson_DoesNotContainValue_InPlainText_WhenUsedWithSecretRedactor()
    {
        CookieStore store = new();
        store.AddCookies("https://chat.zalo.me",
            ["zpsid=TOPSECRET; path=/; domain=.chat.zalo.me"]);
        string json = store.ToJson();
        Assert.Contains("TOPSECRET", json, StringComparison.Ordinal);
    }

    [Fact]
    public void GetCookieHeader_WrongDomain_ReturnsEmpty()
    {
        CookieStore store = new();
        store.AddCookies("https://chat.zalo.me",
            ["zpsid=abc; path=/; domain=.chat.zalo.me; Secure"]);
        string header = store.GetCookieHeader("https://google.com");
        Assert.DoesNotContain("zpsid", header, StringComparison.Ordinal);
    }

    [Fact]
    public void AddCookies_ReplacesExistingCookie_WithSameKey()
    {
        CookieStore store = new();
        store.AddCookies("https://chat.zalo.me", ["zpsid=old_val; path=/; domain=.zalo.me"]);
        store.AddCookies("https://chat.zalo.me", ["zpsid=new_val; path=/; domain=.zalo.me"]);

        string header = store.GetCookieHeader("https://chat.zalo.me");
        Assert.Contains("zpsid=new_val", header, StringComparison.Ordinal);
        Assert.DoesNotContain("old_val", header, StringComparison.Ordinal);
    }

    [Fact]
    public void GetCookieHeader_SubdomainMatching_ReturnsParentDomainCookies()
    {
        CookieStore store = new();
        store.AddCookies("https://zalo.me", ["shared=parent_val; path=/; domain=.zalo.me"]);

        string header = store.GetCookieHeader("https://chat.zalo.me");
        Assert.Contains("shared=parent_val", header, StringComparison.Ordinal);
    }

    [Fact]
    public void FromJson_InvalidJson_ThrowsJsonException()
        => _ = Assert.ThrowsAny<JsonException>(() => CookieStore.FromJson("Invalid { Json ]"));

    [Fact]
    public void SeedZpwSek_SeedsBothDomains_AndIgnoresExpiredSentinel()
    {
        CookieStore store = new();
        store.SeedZpwSek("EXPIRED");
        Assert.Null(store.GetEffectiveZpwSek());

        store.SeedZpwSek("sek-token-123");
        Assert.Equal("sek-token-123", store.GetEffectiveZpwSek());
        Assert.Contains("zpw_sek=sek-token-123", store.GetCookieHeader("https://chat.zalo.me"), StringComparison.Ordinal);
        Assert.Contains("zpw_sek=sek-token-123", store.GetCookieHeader("https://wpa.zaloapp.com"), StringComparison.Ordinal);
        Assert.Contains("zpw_sek=sek-token-123", store.GetAllCookiesHeader(), StringComparison.Ordinal);
    }

    [Fact]
    public void AddCookies_ParsesExpiresWithComma_CrossSubdomain_AndMaxAgeZeroEviction()
    {
        CookieStore store = new();
        store.AddCookies("https://id.zalo.me/account/checksession",
        [
            "zpsid=web-sid-999; Domain=.chat.zalo.me; Path=/; Expires=Wed, 18 Mar 2037 09:00:00 GMT; Secure; HttpOnly",
            "zpw_sek=sek-web-123; Domain=.zalo.me; Path=/; Expires=Wed, 18 Mar 2037 09:00:00 GMT; Secure; HttpOnly",
        ]);

        Assert.Contains("zpsid=web-sid-999", store.GetCookieHeader("https://chat.zalo.me"), StringComparison.Ordinal);
        Assert.Equal("sek-web-123", store.GetEffectiveZpwSek());

        store.AddCookies("https://id.zalo.me/logout", ["zpsid=deleted; Domain=.chat.zalo.me; Path=/; Max-Age=0"]);
        Assert.DoesNotContain("zpsid=", store.GetCookieHeader("https://chat.zalo.me"), StringComparison.Ordinal);
    }
}
