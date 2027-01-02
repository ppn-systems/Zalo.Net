// Copyright (c) 2026 PPN Corporation. All rights reserved.
// Licensed under the Apache License, Version 2.0.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Zalo.Net.Contracts;
using Zalo.Net.Contracts.Exceptions;
using Zalo.Net.Cryptography;

namespace Zalo.Net.Auth;

/// <summary>
/// Statemachine helpers for Zalo QR code authentication flow.
/// </summary>
public static class LoginQrApis
{
    /// <summary>
    /// Ticket returned by <c>GET /api/login/reqqr</c>.
    /// </summary>
    public sealed record QrTicket(
        string Code,
        string ImageBase64,
        string WaitScanUrl,
        string WaitConfirmUrl,
        int TimeoutSeconds,
        int MaxRetries);
    private static readonly Dictionary<string, string> s_chromeHeaders = new()
    {
        ["sec-ch-ua"] = "\"Chromium\";v=\"130\", \"Google Chrome\";v=\"130\", \"Not?A_Brand\";v=\"99\"",
        ["sec-ch-ua-mobile"] = "?0",
        ["sec-ch-ua-platform"] = "\"Windows\"",
        ["sec-fetch-dest"] = "empty",
        ["sec-fetch-mode"] = "cors",
        ["sec-fetch-site"] = "same-origin",
        ["priority"] = "u=1, i",
    };

    /// <summary>Loads Zalo login page and extracts version.</summary>
    public static async Task<string> LoadLoginPageAsync(ZaloHttpClient http, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);

        const string url = "https://id.zalo.me/account?continue=https%3A%2F%2Fchat.zalo.me%2F";
        Dictionary<string, string> headers = new()
        {
            ["accept"] = "text/html,application/xhtml+xml,application/xml;q=0.9,image/avif,image/webp,image/apng,*/*;q=0.8",
            ["accept-language"] = "vi-VN,vi;q=0.9,fr-FR;q=0.8,fr;q=0.7,en-US;q=0.6,en;q=0.5",
            ["cache-control"] = "max-age=0",
            ["sec-ch-ua"] = s_chromeHeaders["sec-ch-ua"],
            ["sec-ch-ua-mobile"] = s_chromeHeaders["sec-ch-ua-mobile"],
            ["sec-ch-ua-platform"] = s_chromeHeaders["sec-ch-ua-platform"],
            ["sec-fetch-dest"] = "document",
            ["sec-fetch-mode"] = "navigate",
            ["sec-fetch-site"] = "same-site",
            ["upgrade-insecure-requests"] = "1",
        };

        HttpResponseMessage resp = await http.RequestAsync(url, HttpMethod.Get, extraHeaders: headers, origin: "https://chat.zalo.me", ct: ct).ConfigureAwait(false);
        string html = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        const string pattern = "https://stc-zlogin.zdn.vn/main-";
        int idx = html.IndexOf(pattern, StringComparison.Ordinal);
        if (idx < 0)
        {
            throw new ZaloApiException("Cannot extract login JS version from page");
        }

        int start = idx + pattern.Length;
        int end = html.IndexOf(".js", start, StringComparison.Ordinal);
        return end < 0 ? throw new ZaloApiException("Cannot extract login JS version from page") : html[start..end];
    }

    /// <summary>Fetches login info.</summary>
    public static async Task GetLoginInfoAsync(ZaloHttpClient http, string version, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);

        using FormUrlEncodedContent form = new([
            new KeyValuePair<string, string>("continue", "https://chat.zalo.me/"),
            new KeyValuePair<string, string>("v", version),
        ]);
        _ = await http.RequestAsync("https://id.zalo.me/account/logininfo", HttpMethod.Post,
            body: form, extraHeaders: WithChromeHeaders("https://id.zalo.me/account?continue=https%3A%2F%2Fchat.zalo.me%2F"),
            origin: "https://id.zalo.me", ct: ct).ConfigureAwait(false);
    }

    /// <summary>Verifies client session.</summary>
    public static async Task VerifyClientAsync(ZaloHttpClient http, string version, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);

        using FormUrlEncodedContent form = new([
            new KeyValuePair<string, string>("type", "device"),
            new KeyValuePair<string, string>("continue", "https://chat.zalo.me/"),
            new KeyValuePair<string, string>("v", version),
        ]);
        _ = await http.RequestAsync("https://id.zalo.me/account/verify-client", HttpMethod.Post,
            body: form, extraHeaders: WithChromeHeaders("https://id.zalo.me/account?continue=https%3A%2F%2Fchat.zalo.me%2F"),
            origin: "https://id.zalo.me", ct: ct).ConfigureAwait(false);
    }

    /// <summary>Generates QR code token.</summary>
    public static async Task<JsonNode> GenerateQrAsync(ZaloHttpClient http, string version, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);

        using FormUrlEncodedContent form = new([
            new KeyValuePair<string, string>("cliGenQR", "0"),
            new KeyValuePair<string, string>("continue", "https://chat.zalo.me/"),
            new KeyValuePair<string, string>("v", version),
        ]);
        HttpResponseMessage resp = await http.RequestAsync("https://id.zalo.me/account/authen/qr/generate",
            HttpMethod.Post, body: form,
            extraHeaders: WithChromeHeaders("https://id.zalo.me/account?continue=https%3A%2F%2Fchat.zalo.me%2F"),
            origin: "https://id.zalo.me", ct: ct).ConfigureAwait(false);

        JsonNode? json = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        int errorCode = TryGetInt(json?["error_code"]) ?? -1;
        return errorCode != 0 || json?["data"] is null
            ? throw new ZaloApiException($"QR generate failed: {TryGetString(json?["error_message"]) ?? errorCode.ToString(CultureInfo.InvariantCulture)}", errorCode)
            : json["data"]!;
    }

    /// <summary>Performs a single long-poll against Zalo Web's <c>waiting-scan</c> endpoint.</summary>
    public static async Task<JsonNode?> WaitingScanOnceAsync(
        ZaloHttpClient http, string version, string code, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentException.ThrowIfNullOrWhiteSpace(code);

        using FormUrlEncodedContent form = new([
            new KeyValuePair<string, string>("code",     code),
            new KeyValuePair<string, string>("continue", "https://chat.zalo.me/"),
            new KeyValuePair<string, string>("v",        version),
        ]);

        using HttpResponseMessage resp = await http.RequestAsync(
            "https://id.zalo.me/account/authen/qr/waiting-scan",
            HttpMethod.Post,
            body: form,
            extraHeaders: WithChromeHeaders("https://id.zalo.me/account?continue=https%3A%2F%2Fchat.zalo.me%2F"),
            origin: "https://id.zalo.me",
            ct: ct).ConfigureAwait(false);

        if (resp.StatusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.BadGateway or HttpStatusCode.GatewayTimeout)
        {
            return new JsonObject { ["error_code"] = 8 };
        }

        return await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
    }

    /// <summary>Performs a single long-poll against Zalo Web's <c>waiting-confirm</c> endpoint.</summary>
    public static async Task<JsonNode?> WaitingConfirmOnceAsync(
        ZaloHttpClient http, string version, string code, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentException.ThrowIfNullOrWhiteSpace(code);

        using FormUrlEncodedContent form = new([
            new KeyValuePair<string, string>("code",     code),
            new KeyValuePair<string, string>("continue", "https://chat.zalo.me/"),
            new KeyValuePair<string, string>("v",        version),
        ]);

        using HttpResponseMessage resp = await http.RequestAsync(
            "https://id.zalo.me/account/authen/qr/waiting-confirm",
            HttpMethod.Post,
            body: form,
            extraHeaders: WithChromeHeaders("https://id.zalo.me/account?continue=https%3A%2F%2Fchat.zalo.me%2F"),
            origin: "https://id.zalo.me",
            ct: ct).ConfigureAwait(false);

        if (resp.StatusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.BadGateway or HttpStatusCode.GatewayTimeout)
        {
            return new JsonObject { ["error_code"] = 8 };
        }

        JsonNode? json = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        if (ExtractZpwSek(json) is { } sek)
        {
            http.Cookies.SeedZpwSek(sek);
        }

        return json;
    }

    /// <summary>Polls waiting scan state.</summary>
    public static async Task<JsonNode?> WaitingScanAsync(
        ZaloHttpClient http, string version, string code, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);

        while (!ct.IsCancellationRequested)
        {
            using FormUrlEncodedContent form = new([
                new KeyValuePair<string, string>("code",     code),
                new KeyValuePair<string, string>("continue", "https://chat.zalo.me/"),
                new KeyValuePair<string, string>("v",        version),
            ]);
            try
            {
                HttpResponseMessage resp = await http.RequestAsync("https://id.zalo.me/account/authen/qr/waiting-scan",
                    HttpMethod.Post, body: form,
                    extraHeaders: WithChromeHeaders("https://id.zalo.me/account?continue=https%3A%2F%2Fchat.zalo.me%2F"),
                    origin: "https://id.zalo.me", ct: ct).ConfigureAwait(false);

                JsonNode? json = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
                int errorCode = json?["error_code"]?.GetValue<int>() ?? -1;
                if (errorCode == 8)
                {
                    continue;
                }
                return json;
            }
            catch (OperationCanceledException) { return null; }
        }
        return null;
    }

    /// <summary>Polls waiting confirm state.</summary>
    public static async Task<JsonNode?> WaitingConfirmAsync(
        ZaloHttpClient http, string version, string code, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);

        while (!ct.IsCancellationRequested)
        {
            using FormUrlEncodedContent form = new([
                new KeyValuePair<string, string>("code",      code),
                new KeyValuePair<string, string>("gToken",    ""),
                new KeyValuePair<string, string>("gAction",   "CONFIRM_QR"),
                new KeyValuePair<string, string>("continue",  "https://chat.zalo.me/"),
                new KeyValuePair<string, string>("v",         version),
            ]);
            try
            {
                HttpResponseMessage resp = await http.RequestAsync("https://id.zalo.me/account/authen/qr/waiting-confirm",
                    HttpMethod.Post, body: form,
                    extraHeaders: WithChromeHeaders("https://id.zalo.me/account?continue=https%3A%2F%2Fchat.zalo.me%2F"),
                    origin: "https://id.zalo.me", ct: ct).ConfigureAwait(false);

                JsonNode? json = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
                int errorCode = json?["error_code"]?.GetValue<int>() ?? -1;
                if (errorCode == 8)
                {
                    continue;
                }
                return json;
            }
            catch (OperationCanceledException) { return null; }
        }
        return null;
    }

    /// <summary>Checks session after confirm.</summary>
    public static Task CheckSessionAsync(ZaloHttpClient http, CancellationToken ct)
        => CheckSessionAsync(http, null, ct);

    /// <summary>Checks session after confirm using the dynamic <paramref name="confirmUrl"/> when provided.</summary>
    public static async Task CheckSessionAsync(ZaloHttpClient http, string? confirmUrl, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);

        string targetUrl = string.IsNullOrWhiteSpace(confirmUrl)
            ? "https://id.zalo.me/account/checksession?continue=https%3A%2F%2Fchat.zalo.me%2Findex.html"
            : confirmUrl.Trim();

        using HttpResponseMessage resp = await http.RequestAsync(
            targetUrl,
            HttpMethod.Get,
            extraHeaders: new Dictionary<string, string>
            {
                ["accept"] = "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8",
                ["Referer"] = "https://id.zalo.me/account?continue=https%3A%2F%2Fchat.zalo.me%2F",
                ["sec-fetch-dest"] = "document",
                ["sec-fetch-mode"] = "navigate",
                ["sec-fetch-site"] = "same-origin",
                ["upgrade-insecure-requests"] = "1",
            },
            origin: "https://id.zalo.me", ct: ct).ConfigureAwait(false);

        if (!resp.IsSuccessStatusCode && resp.StatusCode != HttpStatusCode.Found)
        {
            throw new ZaloApiException(string.Format(CultureInfo.InvariantCulture, "HTTP {0} {1}", (int)resp.StatusCode, resp.ReasonPhrase))
            {
                HttpStatus = (int)resp.StatusCode
            };
        }

        if (http.Cookies.GetEffectiveZpwSek() is { } sek)
        {
            http.Cookies.SeedZpwSek(sek);
        }
    }

    /// <summary>Gets authenticated user profile info.</summary>
    public static async Task<JsonNode?> GetUserInfoAsync(ZaloHttpClient http, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);

        HttpResponseMessage resp = await http.RequestAsync("https://jr.chat.zalo.me/jr/userinfo", HttpMethod.Get,
            extraHeaders: new Dictionary<string, string>
            {
                ["accept"] = "*/*",
                ["accept-language"] = "vi-VN,vi;q=0.9",
                ["sec-fetch-dest"] = "empty",
                ["sec-fetch-mode"] = "cors",
                ["sec-fetch-site"] = "same-site",
            },
            origin: "https://chat.zalo.me", ct: ct).ConfigureAwait(false);

        return await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Extracts a valid <c>zpw_sek</c> (or equivalent session key) from a QR confirmation or login JSON payload.
    /// </summary>
    public static string? ExtractZpwSek(JsonNode? node)
    {
        if (node is null)
        {
            return null;
        }

        string[] keys = ["zpw_sek", "zpw_kt", "zpw_wpsk", "token", "session_key"];
        JsonNode?[] scopes = [node, node["data"], node["data"]?["account"], node["account"]];

        foreach (string key in keys)
        {
            foreach (JsonNode? scope in scopes)
            {
                if (scope?[key] is JsonValue val && val.TryGetValue(out string? s) && CookieStore.IsValidZpwSek(s))
                {
                    return s.Trim();
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Requests a QR ticket via Zalo PC's <c>GET /api/login/reqqr</c> endpoint.
    /// </summary>
    public static async Task<QrTicket> RequestQrAsync(
        ZaloHttpClient http,
        string imei,
        string language = "vi",
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentException.ThrowIfNullOrWhiteSpace(imei);

        string effectiveLang = string.IsNullOrWhiteSpace(language) ? "vi" : language.Trim();
        string clientTime = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);

        Dictionary<string, string> queryParams = new(StringComparer.Ordinal)
        {
            ["client_time"] = clientTime,
            ["client_version"] = ZaloConstants.Protocol.ApiVersion.ToString(CultureInfo.InvariantCulture),
            ["computer_name"] = "Web",
            ["imei"] = imei,
            ["language"] = effectiveLang,
            ["logged_uids"] = "[]",
            ["qr_form"] = "0",
            ["self_g"] = "0",
            ["type"] = ZaloConstants.Protocol.ApiType.ToString(CultureInfo.InvariantCulture),
        };

        queryParams["signkey"] = Hashing.GetSignKey(
            "reqqr",
            queryParams.ToDictionary(static k => k.Key, static v => (object?)v.Value));

        StringBuilder qs = new();
        foreach (string key in queryParams.Keys.OrderBy(static k => k, StringComparer.Ordinal))
        {
            if (qs.Length > 0)
            {
                _ = qs.Append('&');
            }
            _ = qs.Append(Uri.EscapeDataString(key)).Append('=').Append(Uri.EscapeDataString(queryParams[key]));
        }

        string[] candidates = ZaloConstants.Hosts.GetCandidates("login");
        Exception? lastError = null;

        for (int i = 0; i < candidates.Length; i++)
        {
            string url = $"{candidates[i].TrimEnd('/')}/api/login/reqqr?{qs}";
            bool hasNext = i < candidates.Length - 1;

            try
            {
                using HttpResponseMessage resp = await http.RequestAsync(
                    url, HttpMethod.Get, origin: ZaloConstants.Hosts.Origin, ct: ct).ConfigureAwait(false);

                if ((int)resp.StatusCode >= 500 && hasNext)
                {
                    lastError = new ZaloApiException($"HTTP {(int)resp.StatusCode} {resp.ReasonPhrase}")
                    {
                        HttpStatus = (int)resp.StatusCode
                    };
                    continue;
                }

                JsonNode? json = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
                int errorCode = TryGetInt(json?["error_code"]) ?? -1;
                if (errorCode != 0)
                {
                    string msg = TryGetString(json?["error_message"]) ?? $"reqqr failed with code {errorCode}";
                    throw new ZaloApiException(msg, errorCode);
                }

                JsonNode data = json?["data"] ?? throw new ZaloApiException("QR response missing 'data'");
                string imageBase64 = (TryGetString(data["base64_qr"]) ?? TryGetString(data["image"]) ?? string.Empty)
                    .Replace("data:image/png;base64,", "", StringComparison.Ordinal)
                    .Trim();
                string waitScanUrl = TryGetString(data["chk_wait_scan"]) ?? string.Empty;
                string waitConfirmUrl = TryGetString(data["chk_wait_cfirm"]) ?? string.Empty;
                string code = TryGetString(data["token_id"]) ?? TryGetString(data["code"]) ?? "qr";
                int timeoutSeconds = Math.Clamp(TryGetInt(data["qr_timeout"]) ?? 180, 30, 600);
                int maxRetries = Math.Max(1, TryGetInt(data["qr_retry"]) ?? 3);

                if (string.IsNullOrWhiteSpace(imageBase64) ||
                    string.IsNullOrWhiteSpace(waitScanUrl) ||
                    string.IsNullOrWhiteSpace(waitConfirmUrl))
                {
                    throw new ZaloApiException("QR response missing required fields");
                }

                return new QrTicket(code, imageBase64, waitScanUrl, waitConfirmUrl, timeoutSeconds, maxRetries);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (hasNext && ex is not ZaloApiException { Code: not null })
            {
                lastError = ex;
            }
        }

        throw lastError ?? new ZaloApiException("reqqr failed on all candidate hosts");
    }

    /// <summary>
    /// Performs a single long-poll against <c>chk_wait_scan</c>. HTTP 408 maps to <c>error_code = 8</c> (waiting).
    /// </summary>
    public static async Task<JsonNode?> PollWaitingScanOnceAsync(
        ZaloHttpClient http,
        string waitScanUrl,
        string language = "vi",
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentException.ThrowIfNullOrWhiteSpace(waitScanUrl);

        string effectiveLang = string.IsNullOrWhiteSpace(language) ? "vi" : Uri.EscapeDataString(language.Trim());
        string url = waitScanUrl.Contains("lang=", StringComparison.OrdinalIgnoreCase)
            ? waitScanUrl
            : $"{waitScanUrl}{(waitScanUrl.Contains('?', StringComparison.Ordinal) ? "&" : "?")}lang={effectiveLang}";

        using HttpResponseMessage resp = await http.RequestAsync(
            url, HttpMethod.Get, origin: ZaloConstants.Hosts.Origin, ct: ct).ConfigureAwait(false);

        if (resp.StatusCode == HttpStatusCode.RequestTimeout)
        {
            return new JsonObject { ["error_code"] = 8 };
        }

        return await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Performs a single long-poll against <c>chk_wait_cfirm</c>. HTTP 408 maps to <c>error_code = 18012</c> (waiting).
    /// </summary>
    public static async Task<JsonNode?> PollWaitingConfirmOnceAsync(
        ZaloHttpClient http,
        string waitConfirmUrl,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentException.ThrowIfNullOrWhiteSpace(waitConfirmUrl);

        using HttpResponseMessage resp = await http.RequestAsync(
            waitConfirmUrl, HttpMethod.Get, origin: ZaloConstants.Hosts.Origin, ct: ct).ConfigureAwait(false);

        if (resp.StatusCode == HttpStatusCode.RequestTimeout)
        {
            return new JsonObject { ["error_code"] = 18012 };
        }

        JsonNode? json = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        if (ExtractZpwSek(json) is { } sek)
        {
            http.Cookies.SeedZpwSek(sek);
        }

        return json;
    }

    private static int? TryGetInt(JsonNode? node)
    {
        if (node is not JsonValue val)
        {
            return null;
        }
        if (val.TryGetValue(out int i))
        {
            return i;
        }
        if (val.TryGetValue(out long l) && l is >= int.MinValue and <= int.MaxValue)
        {
            return (int)l;
        }
        if (val.TryGetValue(out string? s) && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
        {
            return parsed;
        }
        return null;
    }

    private static string? TryGetString(JsonNode? node)
    {
        if (node is not JsonValue val)
        {
            return null;
        }
        if (val.TryGetValue(out string? s))
        {
            return s;
        }
        if (val.GetValueKind() is JsonValueKind.Number)
        {
            return val.ToString();
        }
        return null;
    }

    private static Dictionary<string, string> WithChromeHeaders(string referer)
    {
        Dictionary<string, string> d = new(s_chromeHeaders)
        {
            ["Referer"] = referer,
            ["Referrer-Policy"] = "strict-origin-when-cross-origin",
            ["accept-language"] = "vi-VN,vi;q=0.9,fr-FR;q=0.8,fr;q=0.7,en-US;q=0.6,en;q=0.5",
        };
        return d;
    }
}
