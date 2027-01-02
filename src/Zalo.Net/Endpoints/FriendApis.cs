// Copyright (c) 2026 PPN Corporation. All rights reserved.
// Licensed under the Apache License, Version 2.0.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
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
    private const string DefaultProfileHost = ZaloConstants.Hosts.Profile;
    private const string DefaultFriendHost = ZaloConstants.Hosts.Friend;

    private static string GetHost(ZaloSession session, string serviceKey, string defaultHost)
        => EndpointSupport.GetHost(session, serviceKey, defaultHost);

    private static JsonNode? DecryptDataNode(ZaloSession session, JsonNode? node)
        => EndpointSupport.DecryptDataNode(session, node);

    /// <summary>
    /// Reads the answer to a friend call and returns its data: <c>null</c> when Zalo sent none, and the whole decrypted
    /// object when that has no <c>data</c> of its own. Zalo can refuse in two places: in the answer itself and in the encrypted
    /// data it carries.
    /// </summary>
    /// <exception cref="ZaloApiException">
    /// With <see cref="ZaloApiException.Code"/>: Zalo refused. Without it: the answer cannot be read, so the outcome is unknown.
    /// </exception>
    internal static Task<JsonNode?> ReadAnswerAsync(
        HttpResponseMessage resp, ZaloSession session, string operation, CancellationToken ct)
        => ReadAnswerAsync(resp, session, operation, ct, emptyCode: null);

    private static async Task<JsonNode?> ReadAnswerAsync(
        HttpResponseMessage resp, ZaloSession session, string operation, CancellationToken ct, int? emptyCode)
    {
        JsonNode? answer;
        try
        {
            answer = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        }
        catch (JsonException ex)
        {
            throw Unreadable(operation, ex);
        }

        // An answer without a code is not one of Zalo's: it says neither yes nor no.
        if (answer is not JsonObject outer || outer["error_code"] is null)
        {
            throw Unreadable(operation);
        }
        if (CheckCodeOrThrow(outer, operation, emptyCode))
        {
            return null;
        }

        JsonNode? data = outer["data"];
        if (data?.GetValueKind() == JsonValueKind.String)
        {
            data = DecryptAnswer(session, ReadText(data) ?? throw Unreadable(operation), operation);
        }
        if (data is not JsonObject inner)
        {
            return data;
        }

        if (CheckCodeOrThrow(inner, operation, emptyCode))
        {
            return null;
        }
        return inner.TryGetPropertyValue("data", out JsonNode? innerData) ? innerData : inner;
    }

    private static JsonNode? DecryptAnswer(ZaloSession session, string encrypted, string operation)
    {
        if (string.IsNullOrWhiteSpace(encrypted))
        {
            return null;
        }

        string decrypted = ZaloCipher.DecodeAes(session.Material.SecretKey, encrypted)
                        ?? ZaloCipher.DecodeAesUtf8Key(session.Material.SecretKey, encrypted)
                        ?? throw Unreadable(operation);
        try
        {
            return JsonNode.Parse(decrypted);
        }
        catch (JsonException ex)
        {
            throw Unreadable(operation, ex);
        }
    }

    private static bool CheckCodeOrThrow(JsonObject answer, string operation, int? emptyCode)
    {
        if (answer["error_code"] is not { } codeNode)
        {
            return false;
        }
        if (!int.TryParse(ReadText(codeNode), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int code))
        {
            throw Unreadable(operation);
        }
        if (emptyCode.HasValue && code == emptyCode.Value)
        {
            return true;
        }
        if (code != 0)
        {
            string? message = answer["error_message"] is JsonValue value && value.GetValueKind() == JsonValueKind.String
                ? ReadText(value)
                : null;
            throw new ZaloApiException(string.IsNullOrEmpty(message) ? $"{operation} failed ({code})" : message, code);
        }
        return false;
    }

    // Valid JSON can hold half a surrogate pair, such as a text cut inside an emoji, which cannot become a string.
    private static string? ReadText(JsonNode node)
    {
        try
        {
            return node.ToString();
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    internal static ZaloApiException Unreadable(string operation, Exception? cause = null)
    {
        string message = $"The answer to {operation} could not be read; its outcome is unknown";
        return cause is null ? new ZaloApiException(message) : new ZaloApiException(message, cause);
    }

    internal static string? ReadIdOrStr(JsonNode? node)
    {
        if (node is not JsonValue val)
        {
            return null;
        }
        if (val.TryGetValue(out string? s))
        {
            return s;
        }
        return val.GetValueKind() == JsonValueKind.Number ? val.ToString() : null;
    }

    public static async Task<IReadOnlyList<ZaloFriendInfo>> GetAllFriendsAsync(
        ZaloHttpClient http, ZaloSession session, int count, int page, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);

        string host = GetHost(session, "friend", DefaultFriendHost);

        JsonObject payload = new()
        {
            ["incInvalid"] = 1,
            ["page"] = page,
            ["count"] = count > 0 ? count : 200,
            ["avatar_size"] = 120,
            ["actiontime"] = 0,
            ["imei"] = session.Material.Imei
        };

        string? encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
        if (string.IsNullOrEmpty(encryptedParams))
        {
            throw new ZaloApiException("Failed to encrypt getfriends payload");
        }

        string pathAndQuery = $"/api/social/friend/getfriends?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}&params={Uri.EscapeDataString(encryptedParams)}";
        using HttpResponseMessage resp = await http.RequestWithFailoverAsync("friend", host, pathAndQuery, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? node = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false)
                      ?? throw new ZaloApiException("Invalid JSON response from getfriends");

        int errorCode = node["error_code"]?.GetValue<int>() ?? -1;
        if (errorCode != 0)
        {
            string msg = node["error_message"]?.GetValue<string>() ?? $"Error {errorCode}";
            throw new ZaloApiException(msg, errorCode);
        }

        JsonNode? dataNode = DecryptDataNode(session, node);
        if (dataNode is not JsonArray arr)
        {
            return Array.Empty<ZaloFriendInfo>();
        }

        List<ZaloFriendInfo> friends = [];
        foreach (JsonNode? item in arr)
        {
            if (item is null)
            {
                continue;
            }
            string userId = ReadIdOrStr(item["userId"])
                         ?? ReadIdOrStr(item["uid"])
                         ?? ReadIdOrStr(item["fId"])
                         ?? "";
            string? rawDisplay = ReadIdOrStr(item["displayName"]);
            string? rawZaloName = ReadIdOrStr(item["zaloName"]);
            string displayName = rawDisplay
                               ?? rawZaloName
                               ?? ReadIdOrStr(item["dName"])
                               ?? "";
            string? avatar = ReadIdOrStr(item["avatar"]);
            string? phone = ReadIdOrStr(item["phoneNumber"]);
            string? alias = ReadIdOrStr(item["alias"]);
            if (string.IsNullOrEmpty(alias) &&
                !string.IsNullOrEmpty(rawZaloName) &&
                !string.Equals(displayName, rawZaloName, StringComparison.Ordinal))
            {
                alias = rawZaloName;
            }

            if (!string.IsNullOrEmpty(userId))
            {
                friends.Add(new ZaloFriendInfo(userId, displayName, avatar, phone, alias));
            }
        }

        return friends;
    }

    public static async Task<ZaloUserProfile> FindUserByPhoneAsync(
        ZaloHttpClient http, ZaloSession session, string phoneNumber, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(phoneNumber);

        string phone = string.Concat(phoneNumber.Where(char.IsAsciiDigit));
        if (string.IsNullOrEmpty(phone))
        {
            phone = phoneNumber.Trim();
        }
        if (phone.StartsWith('0') && session.Material.Language.Equals("vi", StringComparison.OrdinalIgnoreCase))
        {
            phone = $"84{phone[1..]}";
        }

        string host = GetHost(session, "friend", DefaultFriendHost);

        JsonObject payload = new()
        {
            ["phone"] = phone,
            ["avatar_size"] = 240,
            ["language"] = session.Material.Language,
            ["imei"] = session.Material.Imei,
            ["reqSrc"] = 40
        };

        string? encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
        if (string.IsNullOrEmpty(encryptedParams))
        {
            throw new ZaloApiException("Failed to encrypt findUser payload");
        }

        string pathAndQuery = $"/api/friend/profile/get?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}&params={Uri.EscapeDataString(encryptedParams)}";
        using HttpResponseMessage resp = await http.RequestWithFailoverAsync("friend", host, pathAndQuery, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? node = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false)
                      ?? throw new ZaloApiException("Invalid JSON response from findUser");

        int errorCode = node["error_code"]?.GetValue<int>() ?? -1;
        if (errorCode != 0 && errorCode != 216)
        {
            string msg = node["error_message"]?.GetValue<string>() ?? $"Error {errorCode}";
            throw new ZaloApiException(msg, errorCode);
        }

        JsonNode? data = DecryptDataNode(session, node);
        string uid = ReadIdOrStr(data?["uid"])
                  ?? ReadIdOrStr(data?["userId"])
                  ?? ReadIdOrStr(data?["id"])
                  ?? ReadIdOrStr(data?["globalId"])
                  ?? ReadIdOrStr(data?["fId"])
                  ?? "";
        string displayName = ReadIdOrStr(data?["zalo_name"])
                           ?? ReadIdOrStr(data?["display_name"])
                           ?? ReadIdOrStr(data?["displayName"])
                           ?? ReadIdOrStr(data?["zaloName"])
                           ?? ReadIdOrStr(data?["dpName"])
                           ?? ReadIdOrStr(data?["dName"])
                           ?? ReadIdOrStr(data?["name"])
                           ?? ReadIdOrStr(data?["username"])
                           ?? ReadIdOrStr(data?["user_name"])
                           ?? "";
        string? avatar = ReadIdOrStr(data?["avatar"]);

        return new ZaloUserProfile(uid, displayName, avatar);
    }

    public static async Task SendFriendRequestAsync(
        ZaloHttpClient http, ZaloSession session, string userId, string? message, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);

        string host = GetHost(session, "friend", DefaultFriendHost);
        string path = $"/api/friend/sendreq?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}";

        JsonObject payload = new()
        {
            ["toid"] = userId,
            ["msg"] = message ?? "Xin chào, mình kết bạn nhé!",
            ["reqsrc"] = 30,
            ["imei"] = session.Material.Imei,
            ["language"] = session.Material.Language
        };

        string? encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
        if (string.IsNullOrEmpty(encryptedParams))
        {
            throw new ZaloApiException("Failed to encrypt sendFriendRequest payload");
        }

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync(
            "friend",
            host,
            path,
            HttpMethod.Post,
            () => new FormUrlEncodedContent([new KeyValuePair<string, string>("params", encryptedParams)]),
            ct: ct).ConfigureAwait(false);
        _ = await ReadAnswerAsync(resp, session, "sendFriendRequest", ct).ConfigureAwait(false);
    }

    public static async Task AcceptFriendRequestAsync(
        ZaloHttpClient http, ZaloSession session, string userId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);

        string host = GetHost(session, "friend", DefaultFriendHost);
        string path = $"/api/friend/accept?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}";

        JsonObject payload = new()
        {
            ["fid"] = userId,
            ["imei"] = session.Material.Imei,
            ["language"] = session.Material.Language
        };

        string? encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
        if (string.IsNullOrEmpty(encryptedParams))
        {
            throw new ZaloApiException("Failed to encrypt acceptFriendRequest payload");
        }

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync(
            "friend",
            host,
            path,
            HttpMethod.Post,
            () => new FormUrlEncodedContent([new KeyValuePair<string, string>("params", encryptedParams)]),
            ct: ct).ConfigureAwait(false);
        _ = await ReadAnswerAsync(resp, session, "acceptFriendRequest", ct).ConfigureAwait(false);
    }

    public static async Task BlockUserAsync(
        ZaloHttpClient http, ZaloSession session, string userId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);

        string host = GetHost(session, "friend", DefaultFriendHost);
        string path = $"/api/friend/block?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}";

        JsonObject payload = new()
        {
            ["fid"] = userId,
            ["imei"] = session.Material.Imei,
            ["language"] = session.Material.Language
        };

        string? encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
        if (string.IsNullOrEmpty(encryptedParams))
        {
            throw new ZaloApiException("Failed to encrypt blockUser payload");
        }

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync(
            "friend",
            host,
            path,
            HttpMethod.Post,
            () => new FormUrlEncodedContent([new KeyValuePair<string, string>("params", encryptedParams)]),
            ct: ct).ConfigureAwait(false);
        JsonNode? node = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false)
                      ?? throw new ZaloApiException("Invalid JSON response from blockUser");

        int errorCode = node["error_code"]?.GetValue<int>() ?? -1;
        if (errorCode != 0)
        {
            string msg = node["error_message"]?.GetValue<string>() ?? $"Error {errorCode}";
            throw new ZaloApiException(msg, errorCode);
        }
    }

    public static async Task UnblockUserAsync(
        ZaloHttpClient http, ZaloSession session, string userId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);

        string host = GetHost(session, "friend", DefaultFriendHost);
        string path = $"/api/friend/unblock?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}";

        JsonObject payload = new()
        {
            ["fid"] = userId,
            ["imei"] = session.Material.Imei,
            ["language"] = session.Material.Language
        };

        string? encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
        if (string.IsNullOrEmpty(encryptedParams))
        {
            throw new ZaloApiException("Failed to encrypt unblockUser payload");
        }

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync(
            "friend",
            host,
            path,
            HttpMethod.Post,
            () => new FormUrlEncodedContent([new KeyValuePair<string, string>("params", encryptedParams)]),
            ct: ct).ConfigureAwait(false);
        JsonNode? node = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false)
                      ?? throw new ZaloApiException("Invalid JSON response from unblockUser");

        int errorCode = node["error_code"]?.GetValue<int>() ?? -1;
        if (errorCode != 0)
        {
            string msg = node["error_message"]?.GetValue<string>() ?? $"Error {errorCode}";
            throw new ZaloApiException(msg, errorCode);
        }
    }

    public static async Task ChangeFriendAliasAsync(
        ZaloHttpClient http, ZaloSession session, string userId, string alias, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);

        string host = GetHost(session, "alias", ZaloConstants.Hosts.Alias);
        string path = $"/api/alias/update?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}";

        JsonObject payload = new()
        {
            ["friendId"] = userId,
            ["alias"] = alias ?? "",
            ["imei"] = session.Material.Imei
        };

        string? encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
        if (string.IsNullOrEmpty(encryptedParams))
        {
            throw new ZaloApiException("Failed to encrypt changeFriendAlias payload");
        }

        string pathAndQuery = $"{path}&params={Uri.EscapeDataString(encryptedParams)}";
        using HttpResponseMessage resp = await http.RequestWithFailoverAsync("alias", host, pathAndQuery, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? node = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false)
                      ?? throw new ZaloApiException("Invalid JSON response from changeFriendAlias");

        int errorCode = node["error_code"]?.GetValue<int>() ?? -1;
        if (errorCode != 0)
        {
            string msg = node["error_message"]?.GetValue<string>() ?? $"Error {errorCode}";
            throw new ZaloApiException(msg, errorCode);
        }
    }

    public static async Task<ZaloOnlineStatus> GetUserLastOnlineAsync(
        ZaloHttpClient http, ZaloSession session, string userId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);

        string cleanUid = userId.Trim();
        string primaryHost = GetHost(session, "profile", DefaultProfileHost);

        JsonObject payload = new()
        {
            ["uid"] = cleanUid,
            ["conv_type"] = 1,
            ["imei"] = session.Material.Imei,
        };

        string enc = Uri.EscapeDataString(ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString()));
        string path = $"/api/social/profile/lastOnline?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}&params={enc}";

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync("profile", primaryHost, path, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? node = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? d = DecryptDataNode(session, node);
        if (d?["data"] is JsonObject innerData)
        {
            d = innerData;
        }

        bool showOnline = true;
        if (d?["settings"]?["show_online_status"] is JsonValue showVal)
        {
            if (showVal.TryGetValue(out bool b))
            {
                showOnline = b;
            }
            else if (showVal.TryGetValue(out int n))
            {
                showOnline = n != 0;
            }
        }

        if (!showOnline)
        {
            return new ZaloOnlineStatus(cleanUid, false, 0, string.Empty);
        }

        long lastOnlRaw = 0;
        if (d?["lastOnline"] is JsonValue loVal)
        {
            if (!loVal.TryGetValue(out lastOnlRaw) && loVal.TryGetValue(out string? loStr))
            {
                _ = long.TryParse(loStr?.Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out lastOnlRaw);
            }
        }

        if (lastOnlRaw <= 0)
        {
            return new ZaloOnlineStatus(cleanUid, false, 0, string.Empty);
        }

        long lastSec = lastOnlRaw > 10_000_000_000L ? lastOnlRaw / 1000 : lastOnlRaw;
        long nowSec = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        long diffSec = Math.Max(0, nowSec - lastSec);

        if (diffSec <= 300)
        {
            return new ZaloOnlineStatus(cleanUid, true, lastSec, "Vừa mới truy cập");
        }

        long mins = diffSec / 60;
        if (mins < 60)
        {
            return new ZaloOnlineStatus(cleanUid, false, lastSec, $"Truy cập {mins} phút trước");
        }

        long hours = diffSec / 3600;
        if (hours < 24)
        {
            return new ZaloOnlineStatus(cleanUid, false, lastSec, $"Truy cập {hours} giờ trước");
        }

        long days = Math.Min(7, diffSec / 86400);
        return new ZaloOnlineStatus(cleanUid, false, lastSec, $"Truy cập {days} ngày trước");
    }

    public static async Task<ZaloFriendshipStatus> GetFriendRequestStatusAsync(
        ZaloHttpClient http, ZaloSession session, string targetUserId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetUserId);

        string primaryHost = GetHost(session, "friend", DefaultFriendHost);
        JsonObject payload = new()
        {
            ["fid"] = targetUserId.Trim(),
            ["imei"] = session.Material.Imei,
        };

        string enc = Uri.EscapeDataString(ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString()));
        string path = $"/api/friend/reqstatus?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}&params={enc}";

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync("friend", primaryHost, path, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        if (await ReadAnswerAsync(resp, session, "getFriendRequestStatus", ct).ConfigureAwait(false) is not JsonObject d)
        {
            return ZaloFriendshipStatus.Unknown;
        }
        if (d["data"] is JsonObject innerData)
        {
            d = innerData;
        }

        static bool IsTruthy(JsonNode? n)
        {
            if (n is JsonValue v)
            {
                if (v.TryGetValue(out int i))
                {
                    return i == 1;
                }
                if (v.TryGetValue(out bool b))
                {
                    return b;
                }
            }
            return false;
        }

        JsonNode? isFriend = d["is_friend"] ?? d["isFriend"];
        JsonNode? isRequesting = d["is_requesting"] ?? d["isRequesting"];
        JsonNode? isRequested = d["is_requested"] ?? d["isRequested"];
        if (isFriend is null && isRequesting is null && isRequested is null)
        {
            return ZaloFriendshipStatus.Unknown;
        }

        if (IsTruthy(isFriend))
        {
            return ZaloFriendshipStatus.Friend;
        }
        if (IsTruthy(isRequesting))
        {
            return ZaloFriendshipStatus.IncomingPending;
        }
        if (IsTruthy(isRequested))
        {
            return ZaloFriendshipStatus.OutgoingPending;
        }
        return ZaloFriendshipStatus.Stranger;
    }

    public static async Task RejectFriendRequestAsync(
        ZaloHttpClient http, ZaloSession session, string targetUserId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetUserId);

        string primaryHost = GetHost(session, "friend", DefaultFriendHost);
        JsonObject payload = new()
        {
            ["fid"] = targetUserId.Trim(),
            ["imei"] = session.Material.Imei,
        };

        string encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
        string path = $"/api/friend/reject?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}";

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync(
            "friend",
            primaryHost,
            path,
            HttpMethod.Post,
            () => new FormUrlEncodedContent([new KeyValuePair<string, string>("params", encryptedParams)]),
            ct: ct).ConfigureAwait(false);

        _ = await ReadAnswerAsync(resp, session, "rejectFriendRequest", ct).ConfigureAwait(false);
    }

    public static async Task UndoFriendRequestAsync(
        ZaloHttpClient http, ZaloSession session, string targetUserId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetUserId);

        string primaryHost = GetHost(session, "friend", DefaultFriendHost);
        JsonObject payload = new()
        {
            ["fid"] = targetUserId.Trim(),
            ["imei"] = session.Material.Imei,
        };

        string encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
        string path = $"/api/friend/undo?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}";

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync(
            "friend",
            primaryHost,
            path,
            HttpMethod.Post,
            () => new FormUrlEncodedContent([new KeyValuePair<string, string>("params", encryptedParams)]),
            ct: ct).ConfigureAwait(false);

        _ = await ReadAnswerAsync(resp, session, "undoFriendRequest", ct).ConfigureAwait(false);
    }

    public static async Task<IReadOnlyList<ZaloUserProfile>> GetMiniProfilesAsync(
        ZaloHttpClient http, ZaloSession session, string[] userIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);

        if (userIds is null || userIds.Length == 0)
        {
            return [];
        }

        JsonArray versionedIds = new();
        foreach (string rawUid in userIds)
        {
            if (string.IsNullOrWhiteSpace(rawUid))
            {
                continue;
            }
            string clean = rawUid.Trim();
            versionedIds.Add((JsonNode?)(clean.Contains('_', StringComparison.Ordinal) ? clean : $"{clean}_0"));
        }

        if (versionedIds.Count == 0)
        {
            return [];
        }

        JsonObject payload = new()
        {
            ["friend_pversion_map"] = versionedIds,
        };

        string primaryHost = GetHost(session, "profile", DefaultProfileHost);
        string encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
        string path = $"/api/social/group/members?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}";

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
            return [];
        }

        List<ZaloUserProfile> profiles = new(profilesObj.Count);
        foreach (KeyValuePair<string, JsonNode?> kvp in profilesObj)
        {
            if (kvp.Value is not JsonObject p)
            {
                continue;
            }
            string uid = p["id"]?.ToString() ?? kvp.Key;
            string name = p["zaloName"]?.GetValue<string>()
                       ?? p["displayName"]?.GetValue<string>()
                       ?? p["name"]?.GetValue<string>()
                       ?? p["display_name"]?.GetValue<string>()
                       ?? uid;
            string? avatar = p["avatar"]?.GetValue<string>() ?? p["avt"]?.GetValue<string>();
            profiles.Add(new ZaloUserProfile(uid, name, avatar));
        }

        return profiles;
    }

    public static async Task RemoveFriendAsync(
        ZaloHttpClient http, ZaloSession session, string friendId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(friendId);

        string primaryHost = GetHost(session, "friend", DefaultFriendHost);
        JsonObject payload = new()
        {
            ["fid"] = friendId.Trim(),
            ["imei"] = session.Material.Imei
        };

        string encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
        string path = $"/api/friend/remove?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}";

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync(
            "friend",
            primaryHost,
            path,
            HttpMethod.Post,
            () => new FormUrlEncodedContent([new KeyValuePair<string, string>("params", encryptedParams)]),
            ct: ct).ConfigureAwait(false);

        _ = await ReadAnswerAsync(resp, session, "removeFriend", ct).ConfigureAwait(false);
    }
}
