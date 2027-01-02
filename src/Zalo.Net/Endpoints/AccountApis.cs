// Copyright (c) 2026 PPN Corporation. All rights reserved.
// Licensed under the Apache License, Version 2.0.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Zalo.Net.Auth;
using Zalo.Net.Contracts;
using Zalo.Net.Contracts.Exceptions;
using Zalo.Net.Cryptography;

namespace Zalo.Net.Endpoints;

/// <summary>
/// Endpoint helpers for authenticated account profile, avatars, bio, linked devices, keep-alive, and logout.
/// </summary>
internal static partial class AccountApis
{
    [GeneratedRegex("""listSetSidUrls\s*:\s*(\[[^\]]*\])""", RegexOptions.CultureInvariant)]
    private static partial Regex SetSidUrlsRegex();

    public static async Task<ZaloAccountInfo> FetchAccountInfoAsync(
        ZaloHttpClient http, ZaloSession session, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);

        string primaryHost = EndpointSupport.GetHost(session, "profile", ZaloConstants.Hosts.Profile);
        string path = EndpointSupport.MakePathAndQuery("/api/social/profile/me-v2");

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync("profile", primaryHost, path, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? answer = await FriendApis.ReadAnswerAsync(resp, session, "fetchAccountInfo", ct).ConfigureAwait(false);
        JsonNode? profile = answer?["profile"] ?? answer?["data"]?["profile"] ?? answer;
        if (profile is not JsonObject obj)
        {
            throw FriendApis.Unreadable("fetchAccountInfo");
        }

        string uid = FriendApis.ReadIdOrStr(obj["userId"]) ?? FriendApis.ReadIdOrStr(obj["uid"]) ?? session.Uid;
        string displayName = FriendApis.ReadIdOrStr(obj["displayName"]) ?? FriendApis.ReadIdOrStr(obj["zaloName"]) ?? "";
        string zaloName = FriendApis.ReadIdOrStr(obj["zaloName"]) ?? displayName;
        string? avatar = FriendApis.ReadIdOrStr(obj["avatar"]);
        string phone = FriendApis.ReadIdOrStr(obj["phoneNumber"]) ?? "";
        int gender = int.TryParse(FriendApis.ReadIdOrStr(obj["gender"]), NumberStyles.Integer, CultureInfo.InvariantCulture, out int g) ? g : 0;
        long dob = long.TryParse(FriendApis.ReadIdOrStr(obj["dob"]), NumberStyles.Integer, CultureInfo.InvariantCulture, out long d) ? d : 0;
        string status = FriendApis.ReadIdOrStr(obj["status"]) ?? "";
        string globalId = FriendApis.ReadIdOrStr(obj["globalId"]) ?? "";
        bool isBiz = obj["bizPkg"]?["label"] is not null || (int.TryParse(FriendApis.ReadIdOrStr(obj["bizPkg"]?["pkgId"]), NumberStyles.Integer, CultureInfo.InvariantCulture, out int pkg) && pkg > 0);

        return new ZaloAccountInfo(uid, displayName, zaloName, avatar, phone, gender, dob, status, globalId, isBiz);
    }

    public static async Task DeleteAvatarAsync(
        ZaloHttpClient http, ZaloSession session, IReadOnlyList<string> photoIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(photoIds);

        JsonArray delArr = new();
        foreach (string id in photoIds)
        {
            if (!string.IsNullOrWhiteSpace(id))
            {
                delArr.Add((JsonNode?)new JsonObject { ["photoId"] = id.Trim() });
            }
        }
        if (delArr.Count == 0)
        {
            return;
        }

        string primaryHost = EndpointSupport.GetHost(session, "profile", ZaloConstants.Hosts.Profile);
        JsonObject payload = new()
        {
            ["delPhotos"] = delArr.ToJsonString(),
            ["imei"] = session.Material.Imei,
        };
        string path = EndpointSupport.MakeEncryptedGetPath("/api/social/del-avatars", session.Material.SecretKey, payload.ToJsonString());

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync("profile", primaryHost, path, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        _ = await FriendApis.ReadAnswerAsync(resp, session, "deleteAvatar", ct).ConfigureAwait(false);
    }

    public static async Task ReuseAvatarAsync(
        ZaloHttpClient http, ZaloSession session, string photoId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(photoId);

        string primaryHost = EndpointSupport.GetHost(session, "profile", ZaloConstants.Hosts.Profile);
        JsonObject payload = new()
        {
            ["photoId"] = photoId.Trim(),
            ["isPostSocial"] = 0,
            ["imei"] = session.Material.Imei,
        };
        string path = EndpointSupport.MakeEncryptedGetPath("/api/social/reuse-avatar", session.Material.SecretKey, payload.ToJsonString());

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync("profile", primaryHost, path, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        _ = await FriendApis.ReadAnswerAsync(resp, session, "reuseAvatar", ct).ConfigureAwait(false);
    }

    public static async Task UpdateProfileBioAsync(
        ZaloHttpClient http, ZaloSession session, string bioText, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);

        string primaryHost = EndpointSupport.GetHost(session, "profile", ZaloConstants.Hosts.Profile);
        JsonObject payload = new() { ["status"] = bioText ?? "" };
        string enc = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
        string path = $"{EndpointSupport.MakePathAndQuery("/api/social/profile/status")}&params={Uri.EscapeDataString(enc)}";

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync(
            "profile",
            primaryHost,
            path,
            HttpMethod.Post,
            () => EndpointSupport.CreateParamsForm(enc),
            ct: ct).ConfigureAwait(false);

        _ = await FriendApis.ReadAnswerAsync(resp, session, "updateProfileBio", ct).ConfigureAwait(false);
    }

    public static async Task<ZaloLinkedDevicesSnapshot> GetListDeviceAsync(
        ZaloHttpClient http, ZaloSession session, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);

        string primaryHost = EndpointSupport.GetHost(session, "aext", ZaloConstants.Hosts.Aext);
        JsonObject payload = new() { ["imei"] = session.Material.Imei };
        string path = EndpointSupport.MakeEncryptedGetPath("/api/devices/linked", session.Material.SecretKey, payload.ToJsonString());

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync("aext", primaryHost, path, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? answer = await FriendApis.ReadAnswerAsync(resp, session, "getListDevice", ct).ConfigureAwait(false);
        JsonNode? devices = answer?["devices"] ?? answer?["data"]?["devices"] ?? answer;
        string masterId = FriendApis.ReadIdOrStr(devices?["masterId"]) ?? "";
        long lastTs = long.TryParse(FriendApis.ReadIdOrStr(devices?["lastUpdateTs"]), NumberStyles.Integer, CultureInfo.InvariantCulture, out long ts) ? ts : 0;
        int companions = devices?["companions"] is JsonArray compArr ? compArr.Count : 0;
        return new ZaloLinkedDevicesSnapshot(masterId, lastTs, companions, devices?.ToJsonString() ?? "");
    }

    public static async Task<long> KeepAliveAsync(
        ZaloHttpClient http, ZaloSession session, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);

        string primaryHost = EndpointSupport.GetHost(session, "chat", ZaloConstants.Hosts.Chat);
        JsonObject payload = new() { ["imei"] = session.Material.Imei };
        string path = EndpointSupport.MakeEncryptedGetPath("/keepalive", session.Material.SecretKey, payload.ToJsonString());

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync("chat", primaryHost, path, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? json = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? root = EndpointSupport.UnwrapDecrypt(json, session.Material.SecretKey);
        EndpointSupport.EnsureSuccess(root, json, "KeepAlive");

        JsonNode? data = root?["data"] ?? root ?? json?["data"] ?? json;
        string? rawVer = FriendApis.ReadIdOrStr(data?["config_vesion"] ?? data?["config_version"]);
        return long.TryParse(rawVer, NumberStyles.Integer, CultureInfo.InvariantCulture, out long ver) ? ver : 0;
    }

    public static async Task<bool> LogoutAsync(
        ZaloHttpClient http, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);

        using FormUrlEncodedContent tokenForm = new([new KeyValuePair<string, string>("continue", "https://chat.zalo.me/")]);
        using HttpResponseMessage tokenResp = await http.RequestAsync(
            "https://id.zalo.me/jr/logout-token",
            HttpMethod.Post,
            body: tokenForm,
            origin: "https://id.zalo.me",
            ct: ct).ConfigureAwait(false);

        JsonNode? tokenJson = await ZaloHttpClient.ReadJsonAsync(tokenResp, ct).ConfigureAwait(false);
        int tokenErr = tokenJson?["error_code"]?.GetValue<int>() ?? -1;
        string? token = FriendApis.ReadIdOrStr(tokenJson?["data"]?["token"]);
        if (tokenErr != 0 || string.IsNullOrEmpty(token))
        {
            throw new ZaloApiException(FriendApis.ReadIdOrStr(tokenJson?["error_message"]) ?? "Failed to get logout token", tokenErr);
        }

        using FormUrlEncodedContent logoutForm = new([new KeyValuePair<string, string>("token", token)]);
        using HttpResponseMessage logoutResp = await http.RequestAsync(
            "https://id.zalo.me/account/logout",
            HttpMethod.Post,
            body: logoutForm,
            origin: "https://id.zalo.me",
            ct: ct).ConfigureAwait(false);

        if (!logoutResp.IsSuccessStatusCode)
        {
            throw new ZaloApiException($"Logout failed: HTTP {(int)logoutResp.StatusCode}") { HttpStatus = (int)logoutResp.StatusCode };
        }

        string html = await logoutResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        Match m = SetSidUrlsRegex().Match(html);
        if (m.Success)
        {
            try
            {
                if (JsonNode.Parse(m.Groups[1].Value) is JsonArray urls)
                {
                    Dictionary<string, string> refHdr = new() { ["Referer"] = "https://id.zalo.me/" };
                    foreach (JsonNode? u in urls)
                    {
                        if (FriendApis.ReadIdOrStr(u) is { Length: > 0 } sidUrl)
                        {
                            try
                            {
                                using HttpResponseMessage sidResp = await http.RequestAsync(
                                    sidUrl, HttpMethod.Get, extraHeaders: refHdr, origin: "https://id.zalo.me", ct: ct).ConfigureAwait(false);
                            }
                            catch (OperationCanceledException) when (ct.IsCancellationRequested)
                            {
                                throw;
                            }
                            catch
                            {
                                // best-effort cookie clear per domain
                            }
                        }
                    }
                }
            }
            catch (JsonException)
            {
                // ignore malformed listSetSidUrls
            }
        }

        return true;
    }
}
