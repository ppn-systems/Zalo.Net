// Copyright (c) 2026 PPN Corporation. All rights reserved.
// Licensed under the Apache License, Version 2.0.

using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Zalo.Net.Auth;
using Zalo.Net.Contracts;
using Zalo.Net.Contracts.Exceptions;
using Zalo.Net.Cryptography;

namespace Zalo.Net.Endpoints;

internal static partial class FriendApis
{
    public static async Task<IReadOnlyList<ZaloFriendRequestItem>> GetSentFriendRequestsAsync(
        ZaloHttpClient http, ZaloSession session, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);

        string primaryHost = GetHost(session, "friend", DefaultFriendHost);
        JsonObject payload = new()
        {
            ["imei"] = session.Material.Imei
        };

        string enc = Uri.EscapeDataString(ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString()));
        string path = $"/api/friend/requested/list?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}&params={enc}";

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync("friend", primaryHost, path, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? answer = await ReadAnswerAsync(resp, session, "getSentFriendRequests", ct, emptyCode: 112).ConfigureAwait(false);
        if ((answer?["data"] ?? answer) is not JsonObject obj)
        {
            return [];
        }

        List<ZaloFriendRequestItem> results = [];
        foreach (KeyValuePair<string, JsonNode?> kvp in obj)
        {
            if (kvp.Value is not JsonObject item)
            {
                continue;
            }

            string uid = item["userId"]?.GetValue<string>() ?? kvp.Key;
            string displayName = item["displayName"]?.GetValue<string>() ?? string.Empty;
            string zaloName = item["zaloName"]?.GetValue<string>() ?? string.Empty;
            string avatar = item["avatar"]?.GetValue<string>() ?? string.Empty;
            string msg = item["fReqInfo"]?["message"]?.GetValue<string>() ?? string.Empty;
            long time = item["fReqInfo"]?["time"]?.GetValue<long>() ?? 0;

            results.Add(new ZaloFriendRequestItem(uid, displayName, zaloName, avatar, msg, time, IsIncoming: false));
        }

        return results;
    }

    public static async Task<IReadOnlyList<ZaloFriendRequestItem>> GetFriendRecommendationsAsync(
        ZaloHttpClient http, ZaloSession session, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);

        string primaryHost = GetHost(session, "friend", DefaultFriendHost);
        JsonObject payload = new()
        {
            ["imei"] = session.Material.Imei
        };

        string enc = Uri.EscapeDataString(ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString()));
        string path = $"/api/friend/recommendsv2/list?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}&params={enc}";

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync("friend", primaryHost, path, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonObject? data = await ReadAnswerAsync(resp, session, "getFriendRecommendations", ct).ConfigureAwait(false) as JsonObject;
        JsonObject? target = data?["data"] as JsonObject ?? data;

        List<ZaloFriendRequestItem> results = [];
        if (target?["recommItems"] is JsonArray arr)
        {
            foreach (JsonNode? entry in arr)
            {
                JsonNode? info = entry?["dataInfo"] ?? entry;
                if (info is null)
                {
                    continue;
                }

                string uid = info["userId"]?.GetValue<string>() ?? string.Empty;
                if (string.IsNullOrEmpty(uid))
                {
                    continue;
                }

                string displayName = info["displayName"]?.GetValue<string>() ?? string.Empty;
                string zaloName = info["zaloName"]?.GetValue<string>() ?? string.Empty;
                string avatar = info["avatar"]?.GetValue<string>() ?? string.Empty;
                string msg = info["recommInfo"]?["message"]?.GetValue<string>() ?? string.Empty;
                long time = info["recommTime"]?.GetValue<long>() ?? 0;
                int recommType = info["recommType"]?.GetValue<int>() ?? 1;

                results.Add(new ZaloFriendRequestItem(uid, displayName, zaloName, avatar, msg, time, IsIncoming: recommType == 2));
            }
        }

        return results;
    }

    public static async Task<IReadOnlyList<ZaloAliasEntry>> GetAliasListAsync(
        ZaloHttpClient http, ZaloSession session, int page, int count, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);

        string primaryHost = GetHost(session, "alias", ZaloConstants.Hosts.Alias);
        JsonObject payload = new()
        {
            ["page"] = page > 0 ? page : 1,
            ["count"] = count > 0 ? count : 100,
            ["imei"] = session.Material.Imei
        };

        string enc = Uri.EscapeDataString(ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString()));
        string path = $"/api/alias/list?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}&params={enc}";

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync("alias", primaryHost, path, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? node = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? data = DecryptDataNode(session, node);
        JsonNode? target = data?["data"] ?? data;

        List<ZaloAliasEntry> results = [];
        if (target?["items"] is JsonArray itemsArr)
        {
            foreach (JsonNode? item in itemsArr)
            {
                string? uid = item?["userId"]?.GetValue<string>();
                string? alias = item?["alias"]?.GetValue<string>();
                if (!string.IsNullOrEmpty(uid) && alias is not null)
                {
                    results.Add(new ZaloAliasEntry(uid, alias));
                }
            }
        }

        return results;
    }

    public static async Task RemoveFriendAliasAsync(
        ZaloHttpClient http, ZaloSession session, string friendId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(friendId);

        string primaryHost = GetHost(session, "alias", ZaloConstants.Hosts.Alias);
        JsonObject payload = new()
        {
            ["friendId"] = friendId.Trim()
        };

        string enc = Uri.EscapeDataString(ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString()));
        string path = $"/api/alias/remove?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}&params={enc}";

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync("alias", primaryHost, path, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? node = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? root = DecryptDataNode(session, node);
        int errorCode = root?["error_code"]?.GetValue<int>() ?? node?["error_code"]?.GetValue<int>() ?? 0;
        if (errorCode != 0)
        {
            throw new ZaloApiException(root?["error_message"]?.GetValue<string>() ?? $"RemoveFriendAlias failed ({errorCode})", errorCode);
        }
    }

    public static async Task BlockViewFeedAsync(
        ZaloHttpClient http, ZaloSession session, string userId, bool isBlocked, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);

        string primaryHost = GetHost(session, "friend", DefaultFriendHost);
        JsonObject payload = new()
        {
            ["fid"] = userId.Trim(),
            ["isBlockFeed"] = isBlocked ? 1 : 0,
            ["imei"] = session.Material.Imei
        };

        string encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
        string path = $"/api/friend/feed/block?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}";

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync(
            "friend",
            primaryHost,
            path,
            HttpMethod.Post,
            () => new FormUrlEncodedContent([new KeyValuePair<string, string>("params", encryptedParams)]),
            ct: ct).ConfigureAwait(false);

        JsonNode? node = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? root = DecryptDataNode(session, node);
        int errorCode = root?["error_code"]?.GetValue<int>() ?? node?["error_code"]?.GetValue<int>() ?? 0;
        if (errorCode != 0)
        {
            throw new ZaloApiException(root?["error_message"]?.GetValue<string>() ?? $"BlockViewFeed failed ({errorCode})", errorCode);
        }
    }

    internal static async Task<Dictionary<string, (string DisplayName, string ZaloName, string? AvatarUrl)>> GetGroupMemberProfilesMapAsync(
        ZaloHttpClient http, ZaloSession session, IReadOnlyList<string> userIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);

        Dictionary<string, (string DisplayName, string ZaloName, string? AvatarUrl)> result = new(StringComparer.Ordinal);
        if (userIds is null || userIds.Count == 0)
        {
            return result;
        }

        string primaryHost = GetHost(session, "profile", DefaultProfileHost);
        string path = $"/api/social/group/members?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}";

        for (int offset = 0; offset < userIds.Count; offset += 50)
        {
            int take = Math.Min(50, userIds.Count - offset);
            JsonArray versionedIds = [];
            for (int i = 0; i < take; i++)
            {
                string rawUid = userIds[offset + i];
                if (string.IsNullOrWhiteSpace(rawUid))
                {
                    continue;
                }
                string clean = rawUid.Trim();
                versionedIds.Add((JsonNode?)(clean.Contains('_', StringComparison.Ordinal) ? clean : $"{clean}_0"));
            }

            if (versionedIds.Count == 0)
            {
                continue;
            }

            JsonObject payload = new() { ["friend_pversion_map"] = versionedIds };
            string encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());

            using HttpResponseMessage resp = await http.RequestWithFailoverAsync(
                "profile",
                primaryHost,
                path,
                HttpMethod.Post,
                () => new FormUrlEncodedContent([new KeyValuePair<string, string>("params", encryptedParams)]),
                ct: ct).ConfigureAwait(false);

            JsonNode? node = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
            JsonNode? data = DecryptDataNode(session, node);
            if ((data?["profiles"] ?? data?["data"]?["profiles"] ?? data) is not JsonObject profilesObj)
            {
                continue;
            }

            foreach (KeyValuePair<string, JsonNode?> kvp in profilesObj)
            {
                if (kvp.Value is not JsonObject p)
                {
                    continue;
                }

                string uid = ReadIdOrStr(p["id"]) ?? ReadIdOrStr(p["uid"]) ?? kvp.Key;
                string zaloName = ReadIdOrStr(p["zaloName"]) ?? string.Empty;
                string displayName = ReadIdOrStr(p["displayName"])
                                  ?? (string.IsNullOrWhiteSpace(zaloName) ? null : zaloName)
                                  ?? ReadIdOrStr(p["name"])
                                  ?? ReadIdOrStr(p["display_name"])
                                  ?? uid;
                string? avatar = ReadIdOrStr(p["avatar"]) ?? ReadIdOrStr(p["avt"]);
                if (!string.IsNullOrEmpty(uid))
                {
                    result[uid] = (displayName, zaloName, avatar);
                }
            }
        }

        return result;
    }

    public static async Task<IReadOnlyList<ZaloUserProfile>> GetFriendProfilesV2Async(
        ZaloHttpClient http, ZaloSession session, IReadOnlyList<string> userIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);

        if (userIds is null || userIds.Count == 0)
        {
            return [];
        }

        string primaryHost = GetHost(session, "profile", DefaultProfileHost);
        string path = $"/api/social/friend/getprofiles/v2?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}";
        Dictionary<string, ZaloUserProfile> collected = new(StringComparer.Ordinal);

        for (int offset = 0; offset < userIds.Count; offset += 50)
        {
            int take = Math.Min(50, userIds.Count - offset);
            JsonArray versionedIds = [];
            for (int i = 0; i < take; i++)
            {
                string rawUid = userIds[offset + i];
                if (string.IsNullOrWhiteSpace(rawUid))
                {
                    continue;
                }
                string clean = rawUid.Trim();
                versionedIds.Add((JsonNode?)(clean.Contains('_', StringComparison.Ordinal) ? clean : $"{clean}_0"));
            }

            if (versionedIds.Count == 0)
            {
                continue;
            }

            JsonObject payload = new()
            {
                ["phonebook_version"] = 0,
                ["friend_pversion_map"] = versionedIds,
                ["avatar_size"] = 240,
                ["show_online_status"] = 1,
                ["language"] = session.Material.Language,
                ["imei"] = session.Material.Imei,
            };

            string encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
            using HttpResponseMessage resp = await http.RequestWithFailoverAsync(
                "profile",
                primaryHost,
                path,
                HttpMethod.Post,
                () => new FormUrlEncodedContent([new KeyValuePair<string, string>("params", encryptedParams)]),
                ct: ct).ConfigureAwait(false);

            JsonNode? node = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
            JsonNode? data = DecryptDataNode(session, node);
            JsonNode? target = data?["data"] ?? data;

            foreach (string mapKey in new[] { "changed_profiles", "profiles" })
            {
                if (target?[mapKey] is not JsonObject mapObj)
                {
                    continue;
                }

                foreach (KeyValuePair<string, JsonNode?> kvp in mapObj)
                {
                    if (kvp.Value is not JsonObject p)
                    {
                        continue;
                    }

                    string uid = ReadIdOrStr(p["uid"]) ?? ReadIdOrStr(p["userId"]) ?? ReadIdOrStr(p["id"]) ?? kvp.Key.Split('_')[0];
                    string name = ReadIdOrStr(p["displayName"])
                               ?? ReadIdOrStr(p["zaloName"])
                               ?? ReadIdOrStr(p["dpName"])
                               ?? ReadIdOrStr(p["name"])
                               ?? uid;
                    string? avatar = ReadIdOrStr(p["avatar"]) ?? ReadIdOrStr(p["avatarUrl"]);
                    if (!string.IsNullOrEmpty(uid))
                    {
                        collected[uid] = new ZaloUserProfile(uid, name, avatar);
                    }
                }
            }
        }

        return [.. collected.Values];
    }

    public static async Task<IReadOnlyList<string>> GetAvatarListAsync(
        ZaloHttpClient http, ZaloSession session, int page, int count, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);

        string primaryHost = GetHost(session, "profile", DefaultProfileHost);
        JsonObject payload = new()
        {
            ["page"] = page > 0 ? page : 1,
            ["count"] = count > 0 ? count : 50,
            ["avatar_size"] = 120,
            ["imei"] = session.Material.Imei,
        };

        string enc = Uri.EscapeDataString(ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString()));
        string path = $"/api/social/avatar-list?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}&params={enc}&os=8";

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync("profile", primaryHost, path, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? node = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? data = DecryptDataNode(session, node);
        JsonNode? target = data?["data"] ?? data;

        if ((target?["avatars"] ?? target?["items"] ?? target?["list"] ?? target) is not JsonArray arr)
        {
            return [];
        }

        List<string> urls = new(arr.Count);
        foreach (JsonNode? item in arr)
        {
            string? url = item is JsonValue
                ? ReadIdOrStr(item)
                : ReadIdOrStr(item?["avatar"] ?? item?["url"] ?? item?["avt"] ?? item?["fullAvt"]);
            if (!string.IsNullOrWhiteSpace(url) && !urls.Contains(url))
            {
                urls.Add(url);
            }
        }

        return urls;
    }

    public static async Task<IReadOnlyDictionary<string, string>> EncryptGlobalIdsAsync(
        ZaloHttpClient http, ZaloSession session, IReadOnlyList<string> localUids, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);

        Dictionary<string, string> combined = new(StringComparer.Ordinal);
        if (localUids is null || localUids.Count == 0)
        {
            return combined;
        }

        string primaryHost = GetHost(session, "profile", DefaultProfileHost);
        for (int offset = 0; offset < localUids.Count; offset += 100)
        {
            int take = Math.Min(100, localUids.Count - offset);
            JsonArray chunk = [];
            for (int i = 0; i < take; i++)
            {
                string id = localUids[offset + i];
                if (!string.IsNullOrWhiteSpace(id))
                {
                    chunk.Add((JsonNode?)id.Trim());
                }
            }

            if (chunk.Count == 0)
            {
                continue;
            }

            JsonObject payload = new() { ["noiseUids"] = chunk };
            string enc = Uri.EscapeDataString(ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString()));
            string path = $"/api/gid/encrypt?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}&params={enc}";

            using HttpResponseMessage resp = await http.RequestWithFailoverAsync("profile", primaryHost, path, HttpMethod.Get, ct: ct).ConfigureAwait(false);
            if (await ReadAnswerAsync(resp, session, "encryptGlobalIds", ct).ConfigureAwait(false) is JsonObject mapObj)
            {
                foreach (KeyValuePair<string, JsonNode?> kvp in mapObj)
                {
                    string? global = ReadIdOrStr(kvp.Value)?.Trim();
                    if (!string.IsNullOrWhiteSpace(kvp.Key) && !string.IsNullOrEmpty(global) && global != "0")
                    {
                        combined[kvp.Key.Trim()] = global;
                    }
                }
            }
        }

        return combined;
    }

    public static async Task<IReadOnlyDictionary<string, string>> DecryptGlobalIdsAsync(
        ZaloHttpClient http, ZaloSession session, IReadOnlyList<string> globalUids, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);

        Dictionary<string, string> combined = new(StringComparer.Ordinal);
        if (globalUids is null || globalUids.Count == 0)
        {
            return combined;
        }

        string primaryHost = GetHost(session, "profile", DefaultProfileHost);
        for (int offset = 0; offset < globalUids.Count; offset += 100)
        {
            int take = Math.Min(100, globalUids.Count - offset);
            JsonArray chunk = [];
            for (int i = 0; i < take; i++)
            {
                string id = globalUids[offset + i];
                if (!string.IsNullOrWhiteSpace(id))
                {
                    chunk.Add((JsonNode?)id.Trim());
                }
            }

            if (chunk.Count == 0)
            {
                continue;
            }

            JsonObject payload = new() { ["globalUids"] = chunk.ToJsonString() };
            string enc = Uri.EscapeDataString(ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString()));
            string path = $"/api/gid/decrypt?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}&params={enc}";

            using HttpResponseMessage resp = await http.RequestWithFailoverAsync("profile", primaryHost, path, HttpMethod.Get, ct: ct).ConfigureAwait(false);
            if (await ReadAnswerAsync(resp, session, "decryptGlobalIds", ct).ConfigureAwait(false) is JsonObject mapObj)
            {
                foreach (KeyValuePair<string, JsonNode?> kvp in mapObj)
                {
                    string? local = ReadIdOrStr(kvp.Value)?.Trim();
                    if (!string.IsNullOrWhiteSpace(kvp.Key) && !string.IsNullOrEmpty(local) && local != "0")
                    {
                        combined[kvp.Key.Trim()] = local;
                    }
                }
            }
        }

        return combined;
    }

    public static async Task<ZaloNoiseIdMap> ResolveZNoiseIdsAsync(
        ZaloHttpClient http,
        ZaloSession session,
        IReadOnlyList<string>? friendIds,
        IReadOnlyList<string>? groupIds,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);

        Dictionary<string, string> localToGlobal = new(StringComparer.Ordinal);
        Dictionary<string, string> globalToLocal = new(StringComparer.Ordinal);

        int fCount = friendIds?.Count ?? 0;
        int gCount = groupIds?.Count ?? 0;
        if (fCount == 0 && gCount == 0)
        {
            return new ZaloNoiseIdMap(localToGlobal, globalToLocal);
        }

        string primaryHost = session.GetServiceUrl("zwid") ?? ZaloConstants.Hosts.Zwid;
        int totalChunks = Math.Max((fCount + 99) / 100, (gCount + 99) / 100);

        for (int c = 0; c < totalChunks; c++)
        {
            JsonArray fArr = [];
            List<string> fSlice = [];
            if (friendIds is not null)
            {
                for (int i = c * 100; i < Math.Min(fCount, (c + 1) * 100); i++)
                {
                    string f = friendIds[i].Trim();
                    if (!string.IsNullOrEmpty(f))
                    {
                        fArr.Add((JsonNode?)f);
                        fSlice.Add(f);
                    }
                }
            }

            JsonArray gArr = [];
            List<string> gSlice = [];
            if (groupIds is not null)
            {
                for (int i = c * 100; i < Math.Min(gCount, (c + 1) * 100); i++)
                {
                    string g = groupIds[i].Trim();
                    if (!string.IsNullOrEmpty(g))
                    {
                        gArr.Add((JsonNode?)g);
                        gSlice.Add(g);
                    }
                }
            }

            JsonObject payload = new()
            {
                ["fids"] = fArr,
                ["gids"] = gArr,
            };

            string enc = Uri.EscapeDataString(ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString()));
            string path = $"/api/znoise?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}&params={enc}";

            using HttpResponseMessage resp = await http.RequestWithFailoverAsync("zwid", primaryHost, path, HttpMethod.Get, ct: ct).ConfigureAwait(false);
            if (await ReadAnswerAsync(resp, session, "resolveZNoiseIds", ct).ConfigureAwait(false) is JsonObject dataObj)
            {
                ParseZNoiseBucket(dataObj["fids"], fSlice, localToGlobal, globalToLocal);
                ParseZNoiseBucket(dataObj["gids"], gSlice, localToGlobal, globalToLocal);
            }
        }

        return new ZaloNoiseIdMap(localToGlobal, globalToLocal);
    }

    private static void ParseZNoiseBucket(
        JsonNode? bucket,
        List<string> inputs,
        Dictionary<string, string> localToGlobal,
        Dictionary<string, string> globalToLocal)
    {
        if (bucket is JsonObject obj)
        {
            foreach (KeyValuePair<string, JsonNode?> kvp in obj)
            {
                string? global = ReadIdOrStr(kvp.Value)?.Trim();
                if (!string.IsNullOrWhiteSpace(kvp.Key) && !string.IsNullOrEmpty(global) && global != "0")
                {
                    string local = kvp.Key.Trim();
                    localToGlobal[local] = global;
                    globalToLocal[global] = local;
                }
            }
        }
        else if (bucket is JsonArray arr)
        {
            int n = Math.Min(inputs.Count, arr.Count);
            for (int i = 0; i < n; i++)
            {
                string? mapped = ReadIdOrStr(arr[i])?.Trim();
                if (string.IsNullOrEmpty(mapped) || mapped == "0")
                {
                    continue;
                }
                string input = inputs[i];
                localToGlobal[input] = mapped;
                globalToLocal[mapped] = input;
            }
        }
    }

    public static async Task<ZaloUserProfile> FindUserByUsernameAsync(
        ZaloHttpClient http, ZaloSession session, string username, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(username);

        string clean = username.Trim().TrimStart('@');
        string primaryHost = GetHost(session, "friend", DefaultFriendHost);
        JsonObject payload = new()
        {
            ["user_name"] = clean,
            ["avatar_size"] = 240,
        };

        string enc = Uri.EscapeDataString(ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString()));
        string path = $"/api/friend/search/by-user-name?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}&params={enc}";

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync("friend", primaryHost, path, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? answer = await ReadAnswerAsync(resp, session, "findUserByUsername", ct).ConfigureAwait(false);
        JsonNode? d = answer?["data"] ?? answer;
        string uid = ReadIdOrStr(d?["userId"]) ?? ReadIdOrStr(d?["uid"]) ?? ReadIdOrStr(d?["id"]) ?? "";
        string name = ReadIdOrStr(d?["displayName"]) ?? ReadIdOrStr(d?["zaloName"]) ?? clean;
        string? avatar = ReadIdOrStr(d?["avatar"]);
        return new ZaloUserProfile(uid, name, avatar);
    }

    public static async Task<IReadOnlyDictionary<string, string>> GetUserQrUrlsAsync(
        ZaloHttpClient http, ZaloSession session, IReadOnlyList<string> userIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);

        Dictionary<string, string> result = new(StringComparer.Ordinal);
        if (userIds is null || userIds.Count == 0)
        {
            return result;
        }

        JsonArray fids = new();
        foreach (string id in userIds)
        {
            if (!string.IsNullOrWhiteSpace(id))
            {
                fids.Add((JsonNode?)id.Trim());
            }
        }
        if (fids.Count == 0)
        {
            return result;
        }

        string primaryHost = GetHost(session, "friend", DefaultFriendHost);
        JsonObject payload = new() { ["fids"] = fids };
        string encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
        string path = $"/api/friend/mget-qr?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}";

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync(
            "friend",
            primaryHost,
            path,
            HttpMethod.Post,
            () => new FormUrlEncodedContent([new KeyValuePair<string, string>("params", encryptedParams)]),
            ct: ct).ConfigureAwait(false);

        JsonNode? answer = await ReadAnswerAsync(resp, session, "getUserQrUrls", ct).ConfigureAwait(false);
        if ((answer?["data"] ?? answer) is JsonObject obj)
        {
            foreach (KeyValuePair<string, JsonNode?> kvp in obj)
            {
                if (ReadIdOrStr(kvp.Value) is { Length: > 0 } url)
                {
                    result[kvp.Key] = url;
                }
            }
        }

        return result;
    }

    public static async Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> GetRelatedFriendGroupsAsync(
        ZaloHttpClient http, ZaloSession session, IReadOnlyList<string> friendIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);

        Dictionary<string, IReadOnlyList<string>> result = new(StringComparer.Ordinal);
        if (friendIds is null || friendIds.Count == 0)
        {
            return result;
        }

        JsonArray ids = new();
        foreach (string id in friendIds)
        {
            if (!string.IsNullOrWhiteSpace(id))
            {
                ids.Add((JsonNode?)id.Trim());
            }
        }
        if (ids.Count == 0)
        {
            return result;
        }

        string primaryHost = GetHost(session, "friend", DefaultFriendHost);
        JsonObject payload = new()
        {
            ["friend_ids"] = ids.ToJsonString(),
            ["imei"] = session.Material.Imei,
        };
        string encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
        string path = $"/api/friend/group/related?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}";

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync(
            "friend",
            primaryHost,
            path,
            HttpMethod.Post,
            () => new FormUrlEncodedContent([new KeyValuePair<string, string>("params", encryptedParams)]),
            ct: ct).ConfigureAwait(false);

        JsonNode? answer = await ReadAnswerAsync(resp, session, "getRelatedFriendGroups", ct).ConfigureAwait(false);
        if ((answer?["groupRelateds"] ?? answer?["data"]?["groupRelateds"]) is JsonObject mapObj)
        {
            foreach (KeyValuePair<string, JsonNode?> kvp in mapObj)
            {
                List<string> groups = [];
                if (kvp.Value is JsonArray arr)
                {
                    foreach (JsonNode? g in arr)
                    {
                        if (ReadIdOrStr(g) is { Length: > 0 } gid)
                        {
                            groups.Add(gid);
                        }
                    }
                }
                result[kvp.Key] = groups;
            }
        }

        return result;
    }

    public static async Task<IReadOnlyList<ZaloFriendOnlineEntry>> GetFriendOnlinesAsync(
        ZaloHttpClient http, ZaloSession session, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);

        string primaryHost = GetHost(session, "profile", DefaultProfileHost);
        JsonObject payload = new() { ["imei"] = session.Material.Imei };
        string enc = Uri.EscapeDataString(ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString()));
        string path = $"/api/social/friend/onlines?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}&params={enc}";

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync("profile", primaryHost, path, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? answer = await ReadAnswerAsync(resp, session, "getFriendOnlines", ct).ConfigureAwait(false);

        List<ZaloFriendOnlineEntry> entries = [];
        if ((answer?["onlines"] ?? answer?["data"]?["onlines"]) is JsonArray arr)
        {
            foreach (JsonNode? item in arr)
            {
                if (item is not JsonObject obj)
                {
                    continue;
                }
                string uid = ReadIdOrStr(obj["userId"]) ?? "";
                if (string.IsNullOrEmpty(uid))
                {
                    continue;
                }
                string status = ReadIdOrStr(obj["status"]) ?? "";
                if (status.StartsWith('{'))
                {
                    try
                    {
                        JsonNode? parsed = JsonNode.Parse(status);
                        if (ReadIdOrStr(parsed?["status"]) is { } innerStatus)
                        {
                            status = innerStatus;
                        }
                    }
                    catch { /* keep raw status */ }
                }
                entries.Add(new ZaloFriendOnlineEntry(uid, status));
            }
        }

        return entries;
    }

    public static async Task<IReadOnlyList<ZaloUserProfile>> GetCloseFriendsAsync(
        ZaloHttpClient http, ZaloSession session, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);

        string primaryHost = GetHost(session, "profile", DefaultProfileHost);
        string enc = Uri.EscapeDataString(ZaloCipher.EncodeAes(session.Material.SecretKey, "{}"));
        string path = $"/api/social/friend/getclosedfriends?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}&params={enc}";

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync("profile", primaryHost, path, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? answer = await ReadAnswerAsync(resp, session, "getCloseFriends", ct).ConfigureAwait(false);

        List<ZaloUserProfile> results = [];
        JsonNode? arrNode = (answer as JsonArray) ?? (answer?["data"] as JsonArray);
        if (arrNode is JsonArray arr)
        {
            foreach (JsonNode? item in arr)
            {
                if (item is not JsonObject obj)
                {
                    continue;
                }
                string uid = ReadIdOrStr(obj["userId"]) ?? ReadIdOrStr(obj["uid"]) ?? "";
                if (string.IsNullOrEmpty(uid))
                {
                    continue;
                }
                string name = ReadIdOrStr(obj["displayName"]) ?? ReadIdOrStr(obj["zaloName"]) ?? uid;
                string? avatar = ReadIdOrStr(obj["avatar"]);
                results.Add(new ZaloUserProfile(uid, name, avatar));
            }
        }

        return results;
    }
}
