// Copyright (c) 2026 PPN Corporation. All rights reserved.
// Licensed under the Apache License, Version 2.0.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Zalo.Net.Contracts;
using Zalo.Net.Contracts.Exceptions;
using Zalo.Net.Cryptography;

namespace Zalo.Net.Auth;

/// <summary>
/// Session login and server info endpoints.
/// </summary>
public static partial class LoginApis
{
    private const string LoginByPasswV2Url = "https://wpa.zaloapp.com/api/login/loginByPasswv2";
    private const string PasswordKey = "9fc5vEW3";
    private const string ZaloWebUrl = "https://chat.zalo.me/";
    private static readonly ConcurrentDictionary<string, (int ApiType, int ApiVersion)> s_bundleVersionCache = new(StringComparer.Ordinal);

    [GeneratedRegex("""__ZaBUNDLENAME__\s*=\s*['"](\w+)['"]""", RegexOptions.CultureInvariant)]
    private static partial Regex BundleNameRegex();

    [GeneratedRegex("""<script[^>]+src=["']([^"']+\.js)["']""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ScriptTagRegex();

    [GeneratedRegex("""\bapiVersion:(\d+)""", RegexOptions.CultureInvariant)]
    private static partial Regex ApiVersionRegex();

    [GeneratedRegex("""\bapiType:(?:"embed"===__ZaBUNDLENAME__\?(\d+):(\d+)|(\d+))""", RegexOptions.CultureInvariant)]
    private static partial Regex ApiTypeRegex();

    /// <summary>
    /// Detects the active Zalo Web <c>apiType</c> and <c>apiVersion</c> from <c>https://chat.zalo.me/</c> scripts.
    /// Never throws; returns <c>null</c> if detection fails.
    /// </summary>
    public static async Task<(int ApiType, int ApiVersion)?> DetectWebApiVersionAsync(
        ZaloHttpClient http,
        CancellationToken ct = default)
    {
        if (http is null)
        {
            return null;
        }

        try
        {
            Dictionary<string, string> pageHeaders = new()
            {
                ["accept"] = "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8",
                ["accept-language"] = "vi-VN,vi;q=0.9,en-US;q=0.6,en;q=0.5",
                ["cache-control"] = "max-age=0",
            };
            using HttpResponseMessage pageResp = await http.RequestAsync(
                ZaloWebUrl, HttpMethod.Get, extraHeaders: pageHeaders, origin: ZaloConstants.Hosts.Origin, ct: ct).ConfigureAwait(false);
            if (!pageResp.IsSuccessStatusCode)
            {
                return null;
            }

            string html = await pageResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            Match bundleMatch = BundleNameRegex().Match(html);
            string bundleName = bundleMatch.Success ? bundleMatch.Groups[1].Value : "WEB";

            Uri baseUri = new(ZaloWebUrl);
            List<string> prioritized = [];
            List<string> others = [];

            foreach (Match m in ScriptTagRegex().Matches(html))
            {
                if (Uri.TryCreate(baseUri, m.Groups[1].Value, out Uri? scriptUri)
                    && scriptUri.Host.StartsWith("zalo-chat-static.", StringComparison.OrdinalIgnoreCase))
                {
                    string href = scriptUri.AbsoluteUri;
                    if (href.Contains("/default-embed-render.", StringComparison.OrdinalIgnoreCase))
                    {
                        prioritized.Add(href);
                    }
                    else
                    {
                        others.Add(href);
                    }
                }
            }

            prioritized.AddRange(others);

            foreach (string scriptUrl in prioritized)
            {
                if (s_bundleVersionCache.TryGetValue(scriptUrl, out (int ApiType, int ApiVersion) cached))
                {
                    return cached;
                }

                Dictionary<string, string> scriptHeaders = new()
                {
                    ["accept"] = "*/*",
                };
                using HttpResponseMessage scriptResp = await http.RequestAsync(
                    scriptUrl, HttpMethod.Get, extraHeaders: scriptHeaders, origin: ZaloConstants.Hosts.Origin, ct: ct).ConfigureAwait(false);
                if (!scriptResp.IsSuccessStatusCode)
                {
                    continue;
                }

                string script = await scriptResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                if (TryParseBundleApiVersion(script, bundleName) is { } parsed)
                {
                    s_bundleVersionCache[scriptUrl] = parsed;
                    return parsed;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Detection is best-effort and must never fail login.
        }

        return null;
    }

    internal static (int ApiType, int ApiVersion)? TryParseBundleApiVersion(string script, string bundleName = "WEB")
    {
        if (string.IsNullOrEmpty(script))
        {
            return null;
        }

        Match verMatch = ApiVersionRegex().Match(script);
        Match typeMatch = ApiTypeRegex().Match(script);
        if (!verMatch.Success || !typeMatch.Success)
        {
            return null;
        }

        string rawType = typeMatch.Groups[3].Success
            ? typeMatch.Groups[3].Value
            : (string.Equals(bundleName, "embed", StringComparison.OrdinalIgnoreCase)
                ? typeMatch.Groups[1].Value
                : typeMatch.Groups[2].Value);

        if (int.TryParse(rawType, NumberStyles.Integer, CultureInfo.InvariantCulture, out int apiType)
            && int.TryParse(verMatch.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int apiVersion)
            && apiType > 0 && apiVersion > 0)
        {
            return (apiType, apiVersion);
        }

        return null;
    }

    /// <summary>
    /// Generates an 8-character random alphanumeric salt for password login encryption.
    /// </summary>
    public static string GenerateSalt()
    {
        const string Alpha = "abcdefghijklmnopqrstuvwxyz0123456789";
        Span<byte> randomBytes = stackalloc byte[8];
        RandomNumberGenerator.Fill(randomBytes);
        Span<char> chars = stackalloc char[8];
        for (int i = 0; i < 8; i++)
        {
            chars[i] = Alpha[randomBytes[i] % Alpha.Length];
        }
        return new string(chars);
    }

    /// <summary>
    /// Encrypts a plaintext Zalo password using PasswordCipher (SHA-256 even/odd key derivation + AES-CBC).
    /// </summary>
    public static string EncryptPassword(string phone, string imei, string password, string salt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(phone);
        ArgumentException.ThrowIfNullOrWhiteSpace(imei);
        ArgumentNullException.ThrowIfNull(password);
        ArgumentException.ThrowIfNullOrWhiteSpace(salt);

        byte[] inputBytes = Encoding.UTF8.GetBytes($"{PasswordKey}-{phone}-{imei}-{salt}");
        byte[] hashBytes = SHA256.HashData(inputBytes);
        string hex = Convert.ToHexString(hashBytes); // 64 uppercase hex chars

        Span<char> enkChars = stackalloc char[32];
        for (int i = 0; i < 16; i++)
        {
            enkChars[i] = hex[i * 2]; // first 16 even chars
        }
        for (int i = 0; i < 16; i++)
        {
            // odd chars reversed (hex has 32 odd chars at indices 1, 3, ..., 63)
            enkChars[16 + i] = hex[63 - (i * 2)];
        }

        string enk = new(enkChars);

        char[] pwdChars = password.ToCharArray();
        Array.Reverse(pwdChars);
        string plain = string.Concat(salt, new string(pwdChars));

        return ZaloCipher.EncodeAesUtf8Key(enk, plain);
    }

    /// <summary>
    /// Authenticates via <c>POST /api/login/loginByPasswv2</c> using ParamCipher v2 and PasswordCipher.
    /// </summary>
    public static async Task<JsonNode?> LoginByPasswordAsync(
        ZaloHttpClient http,
        string phone,
        string password,
        string imei,
        string isoCountryCode = "VN",
        string language = "en",
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentException.ThrowIfNullOrWhiteSpace(phone);
        ArgumentException.ThrowIfNullOrWhiteSpace(password);
        ArgumentException.ThrowIfNullOrWhiteSpace(imei);

        string salt = GenerateSalt();
        string encryptedPwd = EncryptPassword(phone, imei, password, salt);
        long clientTime = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        Dictionary<string, object?> payload = new()
        {
            ["phone_num"] = phone,
            ["iso_country_code"] = isoCountryCode,
            ["password"] = encryptedPwd,
            ["salt"] = salt,
            ["cptch_token"] = "",
            ["cptch_answer"] = "",
            ["make_answer"] = 0,
            ["language"] = language,
            ["logged_uids"] = null,
            ["computer_name"] = "Web",
            ["imei"] = imei,
        };

        ParamsEncryptor encryptor = new(ZaloConstants.Protocol.ApiType, imei, clientTime);
        string enk = encryptor.GetEncryptKey();
        string dataJson = JsonSerializer.Serialize(payload, AuthJsonContext.Default.DictionaryStringObject);
        string encrypted = encryptor.EncryptData(dataJson);
        (string zcid, string zcidExt, string encVer) = encryptor.GetParams();

        Dictionary<string, string> @params = new()
        {
            ["zcid"] = zcid,
            ["zcid_ext"] = zcidExt,
            ["enc_ver"] = encVer,
            ["params"] = encrypted,
            ["type"] = ZaloConstants.Protocol.ApiType.ToString(CultureInfo.InvariantCulture),
            ["client_version"] = ZaloConstants.Protocol.ApiVersion.ToString(CultureInfo.InvariantCulture),
        };

        @params["signkey"] = Hashing.GetSignKey("loginbypasswv2", @params.ToDictionary(k => k.Key, v => (object?)v.Value));

        string url = BuildUrl(LoginByPasswV2Url, @params, new Dictionary<string, string>
        {
            ["ref"] = ZaloConstants.Hosts.Origin,
        });

        using StringContent emptyForm = new(string.Empty, Encoding.UTF8, "application/x-www-form-urlencoded");
        HttpResponseMessage resp = await http.RequestAsync(url, HttpMethod.Post, body: emptyForm, ct: ct).ConfigureAwait(false);
        JsonNode? json = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);

        if (json?["data"] is JsonValue dataVal && dataVal.TryGetValue(out string? encResp) && !string.IsNullOrEmpty(encResp))
        {
            string? decrypted = ZaloCipher.DecodeAesUtf8Key(enk, encResp);
            if (!string.IsNullOrEmpty(decrypted))
            {
                json = JsonNode.Parse(decrypted);
            }
        }

        int errorCode = json?["error_code"]?.GetValue<int>() ?? 0;
        if (errorCode != 0)
        {
            throw new ZaloApiException(json?["error_message"]?.GetValue<string>() ?? $"loginByPasswv2 failed with code {errorCode}", errorCode);
        }

        if (LoginQrApis.ExtractZpwSek(json) is { } sek)
        {
            http.Cookies.SeedZpwSek(sek);
        }

        return json?["data"] ?? json;
    }

    /// <summary>Gets login info payload.</summary>
    public static Task<JsonNode?> GetLoginInfoAsync(
        ZaloHttpClient http, string imei, string language, string encryptKey,
        CancellationToken ct = default)
        => GetLoginInfoAsync(http, imei, language, encryptKey, null, null, ct);

    /// <summary>Gets login info payload using explicit <paramref name="apiType"/> and <paramref name="apiVersion"/> overrides.</summary>
    public static async Task<JsonNode?> GetLoginInfoAsync(
        ZaloHttpClient http, string imei, string language, string encryptKey,
        int? apiType, int? apiVersion, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);

        int effectiveType = apiType ?? ZaloConstants.Protocol.ApiType;
        int effectiveVer = apiVersion ?? ZaloConstants.Protocol.ApiVersion;
        (Dictionary<string, string> encParams, string enk) = await BuildEncryptedParams(
            imei, language, encryptKey, "getlogininfo", effectiveType, effectiveVer).ConfigureAwait(false);

        string[] candidateHosts = ZaloConstants.Hosts.GetCandidates("login");
        Exception? lastError = null;

        foreach (string host in candidateHosts)
        {
            try
            {
                string url = BuildUrl($"{host.TrimEnd('/')}/api/login/getLoginInfo", encParams, new()
                {
                    ["nretry"] = "0",
                });

                HttpResponseMessage resp = await http.RequestAsync(url, HttpMethod.Get, ct: ct).ConfigureAwait(false);
                JsonNode? json = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);

                int errorCode = json?["error_code"]?.GetValue<int>() ?? -1;
                if (errorCode != 0)
                {
                    throw new ZaloApiException(json?["error_message"]?.GetValue<string>() ?? "getLoginInfo failed", errorCode);
                }

                string encryptedData = json?["data"]?.GetValue<string>()
                                     ?? throw new ZaloApiException("getLoginInfo: missing data field");

                string decrypted = ZaloCipher.DecodeAesUtf8Key(enk, encryptedData)
                                ?? throw new ZaloApiException("getLoginInfo: failed to decrypt response");

                JsonNode? parsed = JsonNode.Parse(decrypted);
                int innerErr = parsed?["error_code"]?.GetValue<int>() ?? 0;
                if (innerErr != 0)
                {
                    throw new ZaloApiException(parsed?["error_message"]?.GetValue<string>() ?? $"getLoginInfo failed ({innerErr})", innerErr);
                }

                if (LoginQrApis.ExtractZpwSek(parsed) is { } sek)
                {
                    http.Cookies.SeedZpwSek(sek);
                }

                try
                {
                    if (parsed is JsonObject o)
                    {
                        if (o.ContainsKey("data") && o["data"] is not null)
                        {
                            return o["data"];
                        }
                        if (o.ContainsKey("zpw_enk"))
                        {
                            return o;
                        }
                    }
                }
                catch { /* fallback to parsed */ }

                return parsed;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                lastError = ex;
            }
        }

        throw lastError ?? new ZaloApiException("getLoginInfo failed on all candidate hosts");
    }

    /// <summary>Gets server info payload.</summary>
    public static Task<JsonNode?> GetServerInfoAsync(
        ZaloHttpClient http, string imei,
        CancellationToken ct = default)
        => GetServerInfoAsync(http, imei, -1, -1, null, null, null, null, ct);

    /// <summary>Gets server info payload with disaster-recovery and session parameters.</summary>
    public static async Task<JsonNode?> GetServerInfoAsync(
        ZaloHttpClient http, string imei,
        int spMtn, int bkt,
        string? floatMenuPos = null, string? viewerKey = null,
        int? apiType = null, int? apiVersion = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);

        string typeStr = (apiType ?? ZaloConstants.Protocol.ApiType).ToString(CultureInfo.InvariantCulture);
        string verStr = (apiVersion ?? ZaloConstants.Protocol.ApiVersion).ToString(CultureInfo.InvariantCulture);
        Dictionary<string, object?> signMap = new(StringComparer.Ordinal)
        {
            ["imei"] = imei,
            ["type"] = typeStr,
            ["client_version"] = verStr,
            ["computer_name"] = "Web",
            ["sp_mtn"] = spMtn.ToString(CultureInfo.InvariantCulture),
            ["bkt"] = bkt.ToString(CultureInfo.InvariantCulture),
        };
        if (floatMenuPos is not null)
        {
            signMap["floatMenuPos"] = floatMenuPos;
        }
        if (!string.IsNullOrEmpty(viewerKey))
        {
            signMap["viewerKey"] = viewerKey;
        }

        string signKey = Hashing.GetSignKey("getserverinfo", signMap);

        Dictionary<string, string> queryParams = new(StringComparer.Ordinal);
        foreach (KeyValuePair<string, object?> kvp in signMap)
        {
            if (kvp.Value is string s)
            {
                queryParams[kvp.Key] = s;
            }
        }
        queryParams["signkey"] = signKey;

        string[] candidateHosts = ZaloConstants.Hosts.GetCandidates("login");
        Exception? lastError = null;
        foreach (string host in candidateHosts)
        {
            try
            {
                string url = BuildUrl($"{host.TrimEnd('/')}/api/login/getServerInfo", queryParams, null);
                HttpResponseMessage resp = await http.RequestAsync(url, HttpMethod.Get, ct: ct).ConfigureAwait(false);
                JsonNode? json = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);

                return json?["data"] is null
                    ? throw new ZaloApiException(json?["error_message"]?.GetValue<string>() ?? "getServerInfo failed")
                    : json["data"];
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                lastError = ex;
            }
        }

        throw lastError ?? new ZaloApiException("getServerInfo failed on all candidate hosts");
    }

    private static Task<(Dictionary<string, string> Params, string Enk)> BuildEncryptedParams(
        string imei, string language, string? encryptKey, string signType,
        int apiType = ZaloConstants.Protocol.ApiType,
        int apiVersion = ZaloConstants.Protocol.ApiVersion)
    {
        _ = encryptKey;
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        Dictionary<string, object?> data = new()
        {
            ["computer_name"] = "Web",
            ["imei"] = imei,
            ["language"] = language,
            ["ts"] = nowMs,
        };

        ParamsEncryptor encryptor = new(apiType, imei, nowMs);
        string enk = encryptor.GetEncryptKey();
        string dataJson = JsonSerializer.Serialize(data, AuthJsonContext.Default.DictionaryStringObject);
        string encrypted = encryptor.EncryptData(dataJson);
        (string zcid, string zcidExt, string encVer) = encryptor.GetParams();

        Dictionary<string, string> @params = new()
        {
            ["params"] = encrypted,
            ["zcid"] = zcid,
            ["zcid_ext"] = zcidExt,
            ["enc_ver"] = encVer,
            ["type"] = apiType.ToString(CultureInfo.InvariantCulture),
            ["client_version"] = apiVersion.ToString(CultureInfo.InvariantCulture),
        };

        @params["signkey"] = Hashing.GetSignKey(signType, @params.ToDictionary(k => k.Key, v => (object?)v.Value));

        return Task.FromResult((@params, enk));
    }

    private static string BuildUrl(string baseUrl, Dictionary<string, string> @params,
        Dictionary<string, string>? extra)
    {
        StringBuilder sb = new StringBuilder(baseUrl).Append('?');
        foreach (KeyValuePair<string, string> kvp in @params)
        {
            _ = sb.Append(Uri.EscapeDataString(kvp.Key)).Append('=').Append(Uri.EscapeDataString(kvp.Value)).Append('&');
        }
        if (extra != null)
        {
            foreach (KeyValuePair<string, string> kvp in extra)
            {
                _ = sb.Append(Uri.EscapeDataString(kvp.Key)).Append('=').Append(Uri.EscapeDataString(kvp.Value)).Append('&');
            }
        }
        return sb.ToString().TrimEnd('&');
    }
}
