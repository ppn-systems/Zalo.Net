// Copyright (c) 2026 PPN Corporation. All rights reserved.
// Licensed under the Apache License, Version 2.0.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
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

internal static partial class FriendApis
{
    [GeneratedRegex("""listSetSidUrls\s*:\s*(\[[^\]]*\])""", RegexOptions.CultureInvariant)]
    private static partial Regex SetSidUrlsRegex();
    private const string DefaultProfileHost = ZaloConstants.Hosts.Profile;
    private const string DefaultFriendHost = ZaloConstants.Hosts.Friend;

    private static string GetHost(ZaloSession session, string serviceKey, string defaultHost)
    {
        if (session.ServiceMap.TryGetValue(serviceKey, out string[]? hosts) && hosts.Length > 0)
        {
            return hosts[0].StartsWith("http", StringComparison.OrdinalIgnoreCase) ? hosts[0] : $"https://{hosts[0]}";
        }
        return defaultHost;
    }

    private static JsonNode? DecryptDataNode(ZaloSession session, JsonNode? node)
    {
        if (node is null)
        {
            return null;
        }
        JsonNode? dataNode = node["data"];
        if (dataNode is null)
        {
            return node;
        }

        if (dataNode.GetValueKind() == System.Text.Json.JsonValueKind.String)
        {
            string encStr = dataNode.GetValue<string>();
            if (string.IsNullOrWhiteSpace(encStr))
            {
                return null;
            }

            string? decrypted = ZaloCipher.DecodeAes(session.Material.SecretKey, encStr)
                             ?? ZaloCipher.DecodeAesUtf8Key(session.Material.SecretKey, encStr);
            if (!string.IsNullOrWhiteSpace(decrypted))
            {
                try
                {
                    JsonNode? decodedJson = JsonNode.Parse(decrypted);
                    if (decodedJson is JsonObject obj && obj.ContainsKey("data"))
                    {
                        return obj["data"];
                    }
                    return decodedJson;
                }
                catch
                {
                    // Fallback to raw data node if parse fails
                }
            }
        }

        return dataNode;
    }

    /// <summary>
    /// Reads the answer to a friend call and returns its data: <c>null</c> when Zalo sent none, and the whole decrypted
    /// object when that has no <c>data</c> of its own. Zalo can refuse in two places: in the answer itself and in the encrypted
    /// data it carries.
    /// </summary>
    /// <exception cref="ZaloApiException">
    /// With <see cref="ZaloApiException.Code"/>: Zalo refused. Without it: the answer cannot be read, so the outcome is unknown.
    /// </exception>
    private static Task<JsonNode?> ReadAnswerAsync(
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

    private static ZaloApiException Unreadable(string operation, Exception? cause = null)
    {
        string message = $"The answer to {operation} could not be read; its outcome is unknown";
        return cause is null ? new ZaloApiException(message) : new ZaloApiException(message, cause);
    }

    private static string? ReadIdOrStr(JsonNode? node)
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

    public static async Task<ZaloAccountInfo> FetchAccountInfoAsync(
        ZaloHttpClient http, ZaloSession session, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);

        string primaryHost = GetHost(session, "profile", DefaultProfileHost);
        string path = $"/api/social/profile/me-v2?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}";

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync("profile", primaryHost, path, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? answer = await ReadAnswerAsync(resp, session, "fetchAccountInfo", ct).ConfigureAwait(false);
        JsonNode? profile = answer?["profile"] ?? answer?["data"]?["profile"] ?? answer;
        if (profile is not JsonObject obj)
        {
            throw Unreadable("fetchAccountInfo");
        }

        string uid = ReadIdOrStr(obj["userId"]) ?? ReadIdOrStr(obj["uid"]) ?? session.Uid;
        string displayName = ReadIdOrStr(obj["displayName"]) ?? ReadIdOrStr(obj["zaloName"]) ?? "";
        string zaloName = ReadIdOrStr(obj["zaloName"]) ?? displayName;
        string? avatar = ReadIdOrStr(obj["avatar"]);
        string phone = ReadIdOrStr(obj["phoneNumber"]) ?? "";
        int gender = int.TryParse(ReadIdOrStr(obj["gender"]), NumberStyles.Integer, CultureInfo.InvariantCulture, out int g) ? g : 0;
        long dob = long.TryParse(ReadIdOrStr(obj["dob"]), NumberStyles.Integer, CultureInfo.InvariantCulture, out long d) ? d : 0;
        string status = ReadIdOrStr(obj["status"]) ?? "";
        string globalId = ReadIdOrStr(obj["globalId"]) ?? "";
        bool isBiz = obj["bizPkg"]?["label"] is not null || (int.TryParse(ReadIdOrStr(obj["bizPkg"]?["pkgId"]), NumberStyles.Integer, CultureInfo.InvariantCulture, out int pkg) && pkg > 0);

        return new ZaloAccountInfo(uid, displayName, zaloName, avatar, phone, gender, dob, status, globalId, isBiz);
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

        string primaryHost = GetHost(session, "profile", DefaultProfileHost);
        JsonObject payload = new()
        {
            ["delPhotos"] = delArr.ToJsonString(),
            ["imei"] = session.Material.Imei,
        };
        string enc = Uri.EscapeDataString(ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString()));
        string path = $"/api/social/del-avatars?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}&params={enc}";

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync("profile", primaryHost, path, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        _ = await ReadAnswerAsync(resp, session, "deleteAvatar", ct).ConfigureAwait(false);
    }

    public static async Task ReuseAvatarAsync(
        ZaloHttpClient http, ZaloSession session, string photoId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(photoId);

        string primaryHost = GetHost(session, "profile", DefaultProfileHost);
        JsonObject payload = new()
        {
            ["photoId"] = photoId.Trim(),
            ["isPostSocial"] = 0,
            ["imei"] = session.Material.Imei,
        };
        string enc = Uri.EscapeDataString(ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString()));
        string path = $"/api/social/reuse-avatar?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}&params={enc}";

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync("profile", primaryHost, path, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        _ = await ReadAnswerAsync(resp, session, "reuseAvatar", ct).ConfigureAwait(false);
    }

    public static async Task UpdateProfileBioAsync(
        ZaloHttpClient http, ZaloSession session, string bioText, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);

        string primaryHost = GetHost(session, "profile", DefaultProfileHost);
        JsonObject payload = new() { ["status"] = bioText ?? "" };
        string enc = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
        string path = $"/api/social/profile/status?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}&params={Uri.EscapeDataString(enc)}";

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync(
            "profile",
            primaryHost,
            path,
            HttpMethod.Post,
            () => new FormUrlEncodedContent([new KeyValuePair<string, string>("params", enc)]),
            ct: ct).ConfigureAwait(false);

        _ = await ReadAnswerAsync(resp, session, "updateProfileBio", ct).ConfigureAwait(false);
    }

    public static async Task<ZaloLinkedDevicesSnapshot> GetListDeviceAsync(
        ZaloHttpClient http, ZaloSession session, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);

        string primaryHost = GetHost(session, "aext", ZaloConstants.Hosts.Aext);
        JsonObject payload = new() { ["imei"] = session.Material.Imei };
        string enc = Uri.EscapeDataString(ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString()));
        string path = $"/api/devices/linked?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}&params={enc}";

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync("aext", primaryHost, path, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? answer = await ReadAnswerAsync(resp, session, "getListDevice", ct).ConfigureAwait(false);
        JsonNode? devices = answer?["devices"] ?? answer?["data"]?["devices"] ?? answer;
        string masterId = ReadIdOrStr(devices?["masterId"]) ?? "";
        long lastTs = long.TryParse(ReadIdOrStr(devices?["lastUpdateTs"]), NumberStyles.Integer, CultureInfo.InvariantCulture, out long ts) ? ts : 0;
        int companions = devices?["companions"] is JsonArray compArr ? compArr.Count : 0;
        return new ZaloLinkedDevicesSnapshot(masterId, lastTs, companions, devices?.ToJsonString() ?? "");
    }

    public static async Task<long> KeepAliveAsync(
        ZaloHttpClient http, ZaloSession session, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);

        string primaryHost = GetHost(session, "chat", ZaloConstants.Hosts.Chat);
        JsonObject payload = new() { ["imei"] = session.Material.Imei };
        string enc = Uri.EscapeDataString(ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString()));
        string path = $"/keepalive?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}&params={enc}";

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync("chat", primaryHost, path, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? json = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? root = StickerApis.UnwrapDecrypt(json, session.Material.SecretKey);
        int err = root?["error_code"]?.GetValue<int>() ?? json?["error_code"]?.GetValue<int>() ?? 0;
        if (err != 0)
        {
            throw new ZaloApiException(ReadIdOrStr(root?["error_message"] ?? json?["error_message"]) ?? $"KeepAlive failed ({err})", err);
        }

        JsonNode? data = root?["data"] ?? root ?? json?["data"] ?? json;
        string? rawVer = ReadIdOrStr(data?["config_vesion"] ?? data?["config_version"]);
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
        string? token = ReadIdOrStr(tokenJson?["data"]?["token"]);
        if (tokenErr != 0 || string.IsNullOrEmpty(token))
        {
            throw new ZaloApiException(ReadIdOrStr(tokenJson?["error_message"]) ?? "Failed to get logout token", tokenErr);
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
                        if (ReadIdOrStr(u) is { Length: > 0 } sidUrl)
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
                            catch { /* best-effort cookie clear per domain */ }
                        }
                    }
                }
            }
            catch (JsonException) { /* ignore malformed listSetSidUrls */ }
        }

        return true;
    }
}
