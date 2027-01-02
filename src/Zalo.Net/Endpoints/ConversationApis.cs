// Copyright (c) 2026 PPN Corporation. All rights reserved.
// Licensed under the Apache License, Version 2.0.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Zalo.Net.Auth;
using Zalo.Net.Contracts;
using Zalo.Net.Contracts.Exceptions;
using Zalo.Net.Cryptography;

namespace Zalo.Net.Endpoints;

/// <summary>
/// Endpoint helpers for conversation state management (Pin/Unpin, Mute/Unmute, Unread Mark, Hide/Unhide, Delete Conversation).
/// </summary>
public static partial class ConversationApis
{
    private static readonly string[] s_pinnedArrayKeys = ["conversations", "pins", "pinned", "convs", "data", "list", "items"];
    private static readonly string[] s_pinnedIdKeys = ["convId", "id", "conversId", "threadId", "grid", "uid", "targetId"];

    /// <summary>
    /// Gets the list of pinned conversation thread IDs (<c>GET /api/pinconvers/list</c>, cmd 12120).
    /// </summary>
    public static async Task<IReadOnlyList<string>> GetPinnedConversationsAsync(
        ZaloHttpClient http, ZaloSession session, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);

        string primaryHost = session.ServiceMap.TryGetValue("conversation", out string[]? cHosts) && cHosts.Length > 0
            ? cHosts[0]
            : ZaloConstants.Hosts.Conversation;

        JsonObject body = new() { ["imei"] = session.Material.Imei };
        string enc = Uri.EscapeDataString(ZaloCipher.EncodeAes(session.Material.SecretKey, body.ToJsonString()));
        string path = $"/api/pinconvers/list?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}&params={enc}";
        using HttpResponseMessage resp = await http.RequestWithFailoverAsync("conversation", primaryHost, path, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? json = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? root = EndpointSupport.UnwrapDecrypt(json, session.Material.SecretKey);
        return ParsePinnedConversations(root);
    }

    internal static IReadOnlyList<string> ParsePinnedConversations(JsonNode? root)
    {
        if (root is null)
        {
            return [];
        }

        JsonNode? dataNode = root["data"] ?? root;
        if (dataNode is JsonValue strVal && strVal.TryGetValue(out string? s) && !string.IsNullOrWhiteSpace(s))
        {
            try { dataNode = JsonNode.Parse(s); } catch { /* ignore */ }
        }

        List<string> output = new();

        void CheckArray(JsonArray arr)
        {
            foreach (JsonNode? item in arr)
            {
                string? id = ExtractPinnedId(item);
                if (!string.IsNullOrEmpty(id) && !output.Contains(id))
                {
                    output.Add(id);
                }
            }
        }

        if (dataNode is JsonArray directArr)
        {
            CheckArray(directArr);
        }
        else if (dataNode is JsonObject obj)
        {
            foreach (string key in s_pinnedArrayKeys)
            {
                if (obj[key] is JsonArray subArr)
                {
                    CheckArray(subArr);
                }
            }
        }

        return output;
    }

    private static string? ExtractPinnedId(JsonNode? item)
    {
        if (item is null)
        {
            return null;
        }
        if (item is JsonValue val)
        {
            if (val.TryGetValue(out string? s) && !string.IsNullOrWhiteSpace(s))
            {
                return s.Trim();
            }
            if (val.TryGetValue(out long l) && l > 0)
            {
                return l.ToString(CultureInfo.InvariantCulture);
            }
        }
        else if (item is JsonObject obj)
        {
            foreach (string key in s_pinnedIdKeys)
            {
                if (obj[key] is JsonValue kv)
                {
                    if (kv.TryGetValue(out string? s) && !string.IsNullOrWhiteSpace(s))
                    {
                        return s.Trim();
                    }
                    if (kv.TryGetValue(out long l) && l > 0)
                    {
                        return l.ToString(CultureInfo.InvariantCulture);
                    }
                }
            }
        }
        return null;
    }

    /// <summary>
    /// Pins or unpins a conversation (<c>POST /api/pinconvers/updatev2</c>, cmd 12122).
    /// </summary>
    public static async Task SetPinnedConversationAsync(
        ZaloHttpClient http, ZaloSession session,
        string threadId, ZaloThreadType threadType, bool pin,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(threadId);

        string clean = UndoApis.CleanGroupId(threadId).TrimStart('u', 'U');
        string prefixed = threadType == ZaloThreadType.Group ? $"g{clean}" : $"u{clean}";

        JsonObject body = new()
        {
            ["actionType"] = pin ? 1 : 2,
            ["conversations"] = new JsonArray((JsonNode)prefixed),
            ["tab"] = 0,
        };

        string primaryHost = session.ServiceMap.TryGetValue("conversation", out string[]? cHosts) && cHosts.Length > 0
            ? cHosts[0]
            : ZaloConstants.Hosts.Conversation;

        string encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, body.ToJsonString());
        string path = $"/api/pinconvers/updatev2?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}";

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync(
            "conversation",
            primaryHost,
            path,
            HttpMethod.Post,
            () => new FormUrlEncodedContent([new KeyValuePair<string, string>("params", encryptedParams)]),
            ct: ct).ConfigureAwait(false);

        JsonNode? json = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? root = EndpointSupport.UnwrapDecrypt(json, session.Material.SecretKey);
        int errorCode = root?["error_code"]?.GetValue<int>() ?? json?["error_code"]?.GetValue<int>() ?? 0;
        if (errorCode != 0)
        {
            throw new ZaloApiException(root?["error_message"]?.GetValue<string>() ?? $"SetPinnedConversation failed ({errorCode})", errorCode);
        }
    }

    /// <summary>
    /// Gets all muted conversations (<c>GET /api/social/profile/getmute</c>, cmd 11280).
    /// </summary>
    public static async Task<IReadOnlyList<ZaloMutedConversation>> GetMutedConversationsAsync(
        ZaloHttpClient http, ZaloSession session, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);

        string primaryHost = session.ServiceMap.TryGetValue("profile", out string[]? pHosts) && pHosts.Length > 0
            ? pHosts[0]
            : ZaloConstants.Hosts.Profile;

        JsonObject body = new() { ["imei"] = session.Material.Imei };
        string enc = Uri.EscapeDataString(ZaloCipher.EncodeAes(session.Material.SecretKey, body.ToJsonString()));
        string path = $"/api/social/profile/getmute?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}&params={enc}";

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync("profile", primaryHost, path, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? json = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? root = EndpointSupport.UnwrapDecrypt(json, session.Material.SecretKey);
        JsonNode? payload = root?["data"] ?? root;

        List<ZaloMutedConversation> result = new();
        long nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        void ExtractEntries(JsonArray? entries, bool isGroup)
        {
            if (entries is null)
            {
                return;
            }
            foreach (JsonNode? entry in entries)
            {
                if (entry is null)
                {
                    continue;
                }
                string? rawId = entry["id"]?.ToString();
                if (string.IsNullOrWhiteSpace(rawId) || rawId == "0")
                {
                    continue;
                }
                int mode = entry["muteMode"]?.GetValue<int>() ?? 1;
                if (mode != 1)
                {
                    continue;
                }
                long duration = entry["duration"]?.GetValue<long>() ?? -1;
                if (duration == 0)
                {
                    continue;
                }
                long start = entry["startTime"]?.GetValue<long>() ?? entry["systemTime"]?.GetValue<long>() ?? nowUnix;
                long until = duration < 0 ? -1 : start + duration;
                if (until > 0 && until <= nowUnix)
                {
                    continue;
                }
                result.Add(new ZaloMutedConversation(UndoApis.CleanGroupId(rawId), isGroup, until));
            }
        }

        ExtractEntries(payload?["chatEntries"] as JsonArray, isGroup: false);
        ExtractEntries(payload?["groupChatEntries"] as JsonArray, isGroup: true);
        return result;
    }

    /// <summary>
    /// Mutes or unmutes notifications for a conversation (<c>POST /api/social/profile/setmute</c>, cmd 11288).
    /// </summary>
    public static async Task SetMuteConversationAsync(
        ZaloHttpClient http, ZaloSession session,
        string threadId, ZaloThreadType threadType, bool mute, long durationSeconds = -1,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(threadId);

        string clean = UndoApis.CleanGroupId(threadId);
        JsonObject body = new()
        {
            ["toid"] = clean,
            ["duration"] = mute ? durationSeconds : -1,
            ["action"] = mute ? 1 : 3,
            ["startTime"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            ["muteType"] = threadType == ZaloThreadType.Group ? 2 : 1,
            ["imei"] = session.Material.Imei,
        };

        string primaryHost = session.ServiceMap.TryGetValue("profile", out string[]? pHosts) && pHosts.Length > 0
            ? pHosts[0]
            : ZaloConstants.Hosts.Profile;

        string encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, body.ToJsonString());
        string path = $"/api/social/profile/setmute?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}";

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync(
            "profile",
            primaryHost,
            path,
            HttpMethod.Post,
            () => new FormUrlEncodedContent([new KeyValuePair<string, string>("params", encryptedParams)]),
            ct: ct).ConfigureAwait(false);

        JsonNode? json = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? root = EndpointSupport.UnwrapDecrypt(json, session.Material.SecretKey);
        int errorCode = root?["error_code"]?.GetValue<int>() ?? json?["error_code"]?.GetValue<int>() ?? 0;
        if (errorCode != 0)
        {
            throw new ZaloApiException(root?["error_message"]?.GetValue<string>() ?? $"SetMuteConversation failed ({errorCode})", errorCode);
        }
    }

    /// <summary>
    /// Gets manually marked unread conversations (<c>GET /api/conv/getUnreadMark</c>, cmd 12011).
    /// </summary>
    public static async Task<IReadOnlyList<ZaloUnreadMark>> GetUnreadMarksAsync(
        ZaloHttpClient http, ZaloSession session, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);

        string primaryHost = session.ServiceMap.TryGetValue("conversation", out string[]? cHosts) && cHosts.Length > 0
            ? cHosts[0]
            : ZaloConstants.Hosts.Conversation;

        string enc = Uri.EscapeDataString(ZaloCipher.EncodeAes(session.Material.SecretKey, "{}"));
        string path = $"/api/conv/getUnreadMark?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}&params={enc}";

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync("conversation", primaryHost, path, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? json = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? root = EndpointSupport.UnwrapDecrypt(json, session.Material.SecretKey);
        JsonNode? data = root?["data"] ?? root;
        if (data is JsonValue strVal && strVal.TryGetValue(out string? s) && !string.IsNullOrWhiteSpace(s))
        {
            try { data = JsonNode.Parse(s); } catch { /* ignore */ }
        }

        List<ZaloUnreadMark> marks = new();
        void ParseRows(JsonArray? rows, bool isGroup)
        {
            if (rows is null)
            {
                return;
            }
            foreach (JsonNode? row in rows)
            {
                string? id = row?["id"]?.ToString();
                if (string.IsNullOrWhiteSpace(id) || id == "0")
                {
                    continue;
                }
                string cliMsgId = row?["cliMsgId"]?.ToString() ?? string.Empty;
                string fromUid = row?["fromUid"]?.ToString() ?? string.Empty;
                marks.Add(new ZaloUnreadMark(UndoApis.CleanGroupId(id), isGroup, cliMsgId, fromUid));
            }
        }

        ParseRows(data?["convsGroup"] as JsonArray, isGroup: true);
        ParseRows(data?["convsUser"] as JsonArray, isGroup: false);
        return marks;
    }

    /// <summary>
    /// Marks a conversation as unread or read (<c>POST /api/conv/addUnreadMark</c> or <c>/api/conv/removeUnreadMark</c>, cmd 12013 / 12014).
    /// </summary>
    public static async Task SetUnreadMarkAsync(
        ZaloHttpClient http, ZaloSession session,
        string threadId, ZaloThreadType threadType, bool unread,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(threadId);

        string clean = UndoApis.CleanGroupId(threadId);
        bool isGroup = threadType == ZaloThreadType.Group;
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        string nowStr = now.ToString(CultureInfo.InvariantCulture);

        string endpointPath;
        JsonObject inner;
        if (unread)
        {
            endpointPath = "/api/conv/addUnreadMark";
            JsonObject markEntry = new()
            {
                ["id"] = clean,
                ["cliMsgId"] = nowStr,
                ["fromUid"] = "0",
                ["ts"] = now,
            };
            inner = new JsonObject
            {
                ["convsGroup"] = isGroup ? new JsonArray((JsonNode)markEntry) : new JsonArray(),
                ["convsUser"] = isGroup ? new JsonArray() : new JsonArray((JsonNode)markEntry),
                ["imei"] = session.Material.Imei,
            };
        }
        else
        {
            endpointPath = "/api/conv/removeUnreadMark";
            JsonObject dataEntry = new()
            {
                ["id"] = clean,
                ["ts"] = now,
            };
            inner = new JsonObject
            {
                ["convsGroup"] = isGroup ? new JsonArray((JsonNode)clean) : new JsonArray(),
                ["convsUser"] = isGroup ? new JsonArray() : new JsonArray((JsonNode)clean),
                ["convsGroupData"] = isGroup ? new JsonArray((JsonNode)dataEntry) : new JsonArray(),
                ["convsUserData"] = isGroup ? new JsonArray() : new JsonArray((JsonNode)dataEntry),
            };
        }

        JsonObject outer = new() { ["param"] = inner.ToJsonString() };
        string encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, outer.ToJsonString());

        string primaryHost = session.ServiceMap.TryGetValue("conversation", out string[]? cHosts) && cHosts.Length > 0
            ? cHosts[0]
            : ZaloConstants.Hosts.Conversation;

        string path = $"{endpointPath}?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}";
        using HttpResponseMessage resp = await http.RequestWithFailoverAsync(
            "conversation",
            primaryHost,
            path,
            HttpMethod.Post,
            () => new FormUrlEncodedContent([new KeyValuePair<string, string>("params", encryptedParams)]),
            ct: ct).ConfigureAwait(false);

        JsonNode? json = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? root = EndpointSupport.UnwrapDecrypt(json, session.Material.SecretKey);
        int errorCode = root?["error_code"]?.GetValue<int>() ?? json?["error_code"]?.GetValue<int>() ?? 0;
        if (errorCode != 0)
        {
            throw new ZaloApiException(root?["error_message"]?.GetValue<string>() ?? $"SetUnreadMark failed ({errorCode})", errorCode);
        }
    }

    /// <summary>
    /// Hides or unhides a conversation (<c>POST /api/hiddenconvers/add-remove</c>, cmd 10049).
    /// </summary>
    public static async Task SetHiddenConversationAsync(
        ZaloHttpClient http, ZaloSession session,
        string threadId, ZaloThreadType threadType, bool hide,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(threadId);

        string clean = UndoApis.CleanGroupId(threadId);
        JsonArray entry =
        [
            new JsonObject
            {
                ["thread_id"] = clean,
                ["is_group"] = threadType == ZaloThreadType.Group ? 1 : 0,
            }
        ];

        string entryJson = entry.ToJsonString();
        JsonObject body = new()
        {
            ["del_threads"] = hide ? "[]" : entryJson,
            ["add_threads"] = hide ? entryJson : "[]",
            ["imei"] = session.Material.Imei,
        };

        string primaryHost = session.ServiceMap.TryGetValue("conversation", out string[]? cHosts) && cHosts.Length > 0
            ? cHosts[0]
            : ZaloConstants.Hosts.Conversation;

        string encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, body.ToJsonString());
        string path = $"/api/hiddenconvers/add-remove?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}";

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync(
            "conversation",
            primaryHost,
            path,
            HttpMethod.Post,
            () => new FormUrlEncodedContent([new KeyValuePair<string, string>("params", encryptedParams)]),
            ct: ct).ConfigureAwait(false);

        JsonNode? json = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? root = EndpointSupport.UnwrapDecrypt(json, session.Material.SecretKey);
        int errorCode = root?["error_code"]?.GetValue<int>() ?? json?["error_code"]?.GetValue<int>() ?? 0;
        if (errorCode != 0)
        {
            throw new ZaloApiException(root?["error_message"]?.GetValue<string>() ?? $"SetHiddenConversation failed ({errorCode})", errorCode);
        }
    }

    /// <summary>
    /// Deletes conversation history for the current user (<c>POST /api/message/deleteconver</c> or <c>/api/group/deleteconver</c>, cmd 11778 / 11835).
    /// </summary>
    public static async Task DeleteConversationHistoryAsync(
        ZaloHttpClient http, ZaloSession session,
        string threadId, ZaloThreadType threadType, string? lastCliMsgId = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(threadId);

        bool isGroup = threadType == ZaloThreadType.Group;
        string clean = UndoApis.CleanGroupId(threadId);
        string cliId = string.IsNullOrWhiteSpace(lastCliMsgId)
            ? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture)
            : lastCliMsgId;

        JsonObject body = new()
        {
            ["cliMsgId"] = cliId,
            ["conver"] = new JsonObject(),
            ["onlyMe"] = 1,
            ["imei"] = session.Material.Imei,
        };

        if (isGroup)
        {
            body["grid"] = clean;
        }
        else
        {
            body["toid"] = clean;
        }

        string serviceKey = isGroup ? "group" : "chat";
        string primaryHost = isGroup
            ? (session.ServiceMap.TryGetValue("group", out string[]? gHosts) && gHosts.Length > 0 ? gHosts[0] : ZaloConstants.Hosts.Group)
            : (session.ServiceMap.TryGetValue("chat", out string[]? cHosts) && cHosts.Length > 0 ? cHosts[0] : ZaloConstants.Hosts.Chat);

        string encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, body.ToJsonString());
        string path = isGroup
            ? $"/api/group/deleteconver?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}"
            : $"/api/message/deleteconver?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}";

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync(
            serviceKey,
            primaryHost,
            path,
            HttpMethod.Post,
            () => new FormUrlEncodedContent([new KeyValuePair<string, string>("params", encryptedParams)]),
            ct: ct).ConfigureAwait(false);

        JsonNode? json = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? root = EndpointSupport.UnwrapDecrypt(json, session.Material.SecretKey);
        int errorCode = root?["error_code"]?.GetValue<int>() ?? json?["error_code"]?.GetValue<int>() ?? 0;
        if (errorCode != 0)
        {
            throw new ZaloApiException(root?["error_message"]?.GetValue<string>() ?? $"DeleteConversationHistory failed ({errorCode})", errorCode);
        }
    }

    public static async Task UpdateAutoDeleteChatAsync(
        ZaloHttpClient http, ZaloSession session, string threadId, bool isGroup, long ttlMs, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(threadId);

        string primaryHost = session.GetServiceUrl("conversation") ?? ZaloConstants.Hosts.Conversation;
        JsonObject payload = new()
        {
            ["threadId"] = UndoApis.CleanGroupId(threadId),
            ["isGroup"] = isGroup ? 1 : 0,
            ["ttl"] = ttlMs,
            ["clientLang"] = session.Material.Language
        };

        string encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
        string path = $"/api/conv/autodelete/updateConvers?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}";

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync(
            "conversation",
            primaryHost,
            path,
            HttpMethod.Post,
            () => new FormUrlEncodedContent([new KeyValuePair<string, string>("params", encryptedParams)]),
            ct: ct).ConfigureAwait(false);

        JsonNode? json = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? root = EndpointSupport.UnwrapDecrypt(json, session.Material.SecretKey);
        int errorCode = root?["error_code"]?.GetValue<int>() ?? json?["error_code"]?.GetValue<int>() ?? 0;
        if (errorCode != 0)
        {
            throw new ZaloApiException(root?["error_message"]?.GetValue<string>() ?? $"UpdateAutoDeleteChat failed ({errorCode})", errorCode);
        }
    }

    public static async Task UpdateHiddenConversPinAsync(
        ZaloHttpClient http, ZaloSession session, string fourDigitPin, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(fourDigitPin);

        if (fourDigitPin.Length != 4 || !int.TryParse(fourDigitPin, NumberStyles.None, CultureInfo.InvariantCulture, out _))
        {
            throw new ArgumentException("PIN must be a 4-digit number between 0000 and 9999.", nameof(fourDigitPin));
        }

        string primaryHost = session.GetServiceUrl("conversation") ?? ZaloConstants.Hosts.Conversation;
        JsonObject payload = new()
        {
            ["new_pin"] = Hashing.Md5Hex(fourDigitPin),
            ["imei"] = session.Material.Imei
        };

        string enc = Uri.EscapeDataString(ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString()));
        string path = $"/api/hiddenconvers/update-pin?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}&params={enc}";

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync("conversation", primaryHost, path, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? json = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? root = EndpointSupport.UnwrapDecrypt(json, session.Material.SecretKey);
        int errorCode = root?["error_code"]?.GetValue<int>() ?? json?["error_code"]?.GetValue<int>() ?? 0;
        if (errorCode != 0)
        {
            throw new ZaloApiException(root?["error_message"]?.GetValue<string>() ?? $"UpdateHiddenConversPin failed ({errorCode})", errorCode);
        }
    }

    public static async Task ResetHiddenConversPinAsync(
        ZaloHttpClient http, ZaloSession session, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);

        string primaryHost = session.GetServiceUrl("conversation") ?? ZaloConstants.Hosts.Conversation;
        string enc = Uri.EscapeDataString(ZaloCipher.EncodeAes(session.Material.SecretKey, "{}"));
        string path = $"/api/hiddenconvers/reset?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}&params={enc}";

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync("conversation", primaryHost, path, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? json = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? root = EndpointSupport.UnwrapDecrypt(json, session.Material.SecretKey);
        int errorCode = root?["error_code"]?.GetValue<int>() ?? json?["error_code"]?.GetValue<int>() ?? 0;
        if (errorCode != 0)
        {
            throw new ZaloApiException(root?["error_message"]?.GetValue<string>() ?? $"ResetHiddenConversPin failed ({errorCode})", errorCode);
        }
    }

    /// <summary>
    /// Fetches the archived ("Khác") conversation list (<c>GET /api/archivedchat/list</c>, cmd 12076).
    /// </summary>
    public static async Task<ZaloArchivedChatSnapshot> GetArchivedChatsAsync(
        ZaloHttpClient http, ZaloSession session, long version = 0, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);

        string primaryHost = session.GetServiceUrl("label") ?? ZaloConstants.Hosts.Label;
        JsonObject payload = new()
        {
            ["version"] = version,
            ["imei"] = session.Material.Imei,
        };

        string enc = Uri.EscapeDataString(ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString()));
        string path = $"/api/archivedchat/list?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}&params={enc}";

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync("label", primaryHost, path, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? json = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? root = EndpointSupport.UnwrapDecrypt(json, session.Material.SecretKey);
        int errorCode = root?["error_code"]?.GetValue<int>() ?? json?["error_code"]?.GetValue<int>() ?? 0;
        if (errorCode != 0)
        {
            throw new ZaloApiException(root?["error_message"]?.GetValue<string>() ?? $"GetArchivedChats failed ({errorCode})", errorCode);
        }

        JsonNode? data = root?["data"] ?? root;
        if (data is JsonValue sv && sv.TryGetValue(out string? s) && !string.IsNullOrWhiteSpace(s))
        {
            try { data = JsonNode.Parse(s); } catch { }
        }

        long resVersion = data?["version"]?.GetValue<long>() ?? 0;
        List<ZaloArchivedChatItem>? items = null;
        if (data?["items"] is JsonArray itemsArr)
        {
            items = new List<ZaloArchivedChatItem>(itemsArr.Count);
            foreach (JsonNode? item in itemsArr)
            {
                if (item is null)
                {
                    continue;
                }
                string? rawId = item["id"]?.ToString();
                if (string.IsNullOrWhiteSpace(rawId) || rawId == "0")
                {
                    continue;
                }
                int typeVal = item["type"]?.GetValue<int>() ?? 0;
                ZaloThreadType tt = typeVal == 1 ? ZaloThreadType.Group : ZaloThreadType.User;
                items.Add(new ZaloArchivedChatItem(UndoApis.CleanGroupId(rawId), tt));
            }
        }

        return new ZaloArchivedChatSnapshot(resVersion, items);
    }

    /// <summary>
    /// Moves a conversation between "Ưu tiên" and "Khác" (<c>POST /api/archivedchat/update</c>, cmd 12077).
    /// </summary>
    public static async Task<ZaloArchivedChatUpdateResult> SetArchivedChatAsync(
        ZaloHttpClient http, ZaloSession session,
        string threadId, ZaloThreadType threadType, bool archive, long version = 0,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(threadId);

        string clean = UndoApis.CleanGroupId(threadId);
        if (string.IsNullOrEmpty(clean) || clean == "0")
        {
            throw new ArgumentException("Thread ID is invalid.", nameof(threadId));
        }

        string primaryHost = session.GetServiceUrl("label") ?? ZaloConstants.Hosts.Label;
        JsonObject payload = new()
        {
            ["ids"] = new JsonArray(
                (JsonNode)new JsonObject
                {
                    ["id"] = clean,
                    ["type"] = threadType == ZaloThreadType.Group ? 1 : 0,
                }),
            ["version"] = version,
            ["actionType"] = archive ? 0 : 1,
            ["imei"] = session.Material.Imei,
        };

        string encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
        string path = $"/api/archivedchat/update?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}";

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync(
            "label",
            primaryHost,
            path,
            HttpMethod.Post,
            () => new FormUrlEncodedContent([new KeyValuePair<string, string>("params", encryptedParams)]),
            ct: ct).ConfigureAwait(false);

        JsonNode? json = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? root = EndpointSupport.UnwrapDecrypt(json, session.Material.SecretKey);
        int errorCode = root?["error_code"]?.GetValue<int>() ?? json?["error_code"]?.GetValue<int>() ?? 0;
        if (errorCode != 0)
        {
            throw new ZaloApiException(root?["error_message"]?.GetValue<string>() ?? $"SetArchivedChat failed ({errorCode})", errorCode);
        }

        JsonNode? data = root?["data"] ?? root;
        long resVersion = data?["version"]?.GetValue<long>() ?? 0;
        bool needSync = (data?["needSync"]?.GetValue<bool>() ?? false) || (data?["needResync"]?.GetValue<bool>() ?? false);
        return new ZaloArchivedChatUpdateResult(resVersion, needSync);
    }

    /// <summary>
    /// Fetches account privacy and inbox settings (<c>GET /api/setting/me</c>, cmd 12113).
    /// </summary>
    public static async Task<IReadOnlyDictionary<string, int>> GetSettingsAsync(
        ZaloHttpClient http, ZaloSession session, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);

        string path = $"/api/setting/me?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}";
        using HttpResponseMessage resp = await http.RequestWithFailoverAsync("login", ZaloConstants.Hosts.Login, path, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? json = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? root = EndpointSupport.UnwrapDecrypt(json, session.Material.SecretKey);
        int errorCode = root?["error_code"]?.GetValue<int>() ?? json?["error_code"]?.GetValue<int>() ?? 0;
        if (errorCode != 0)
        {
            throw new ZaloApiException(root?["error_message"]?.GetValue<string>() ?? $"GetSettings failed ({errorCode})", errorCode);
        }

        JsonNode? data = root?["data"] ?? root;
        if (data is JsonValue sv && sv.TryGetValue(out string? s) && !string.IsNullOrWhiteSpace(s))
        {
            try { data = JsonNode.Parse(s); } catch { }
        }

        Dictionary<string, int> settings = new(StringComparer.Ordinal);
        void CollectObject(JsonNode? node)
        {
            if (node is not JsonObject obj)
            {
                return;
            }
            foreach (KeyValuePair<string, JsonNode?> kvp in obj)
            {
                if (kvp.Value is not JsonValue val)
                {
                    continue;
                }
                if (val.TryGetValue(out int iv))
                {
                    settings[kvp.Key] = iv;
                }
                else if (val.TryGetValue(out bool bv))
                {
                    settings[kvp.Key] = bv ? 1 : 0;
                }
            }
        }

        CollectObject(data);
        CollectObject(data?["setting"]);
        CollectObject(data?["privacy_settings"]);
        return settings;
    }

    /// <summary>
    /// Lists all hidden conversations and the encrypted PIN hash (<c>GET /api/hiddenconvers/get-all</c>).
    /// </summary>
    public static async Task<ZaloHiddenConversationsSnapshot> GetHiddenConversationsAsync(
        ZaloHttpClient http, ZaloSession session, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);

        string primaryHost = session.ServiceMap.TryGetValue("conversation", out string[]? cHosts) && cHosts.Length > 0
            ? cHosts[0]
            : ZaloConstants.Hosts.Conversation;
        JsonObject payload = new() { ["imei"] = session.Material.Imei };
        string enc = Uri.EscapeDataString(ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString()));
        string path = $"/api/hiddenconvers/get-all?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}&params={enc}";

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync("conversation", primaryHost, path, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? json = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? root = EndpointSupport.UnwrapDecrypt(json, session.Material.SecretKey);
        int errorCode = root?["error_code"]?.GetValue<int>() ?? json?["error_code"]?.GetValue<int>() ?? 0;
        if (errorCode != 0)
        {
            throw new ZaloApiException(root?["error_message"]?.GetValue<string>() ?? $"GetHiddenConversations failed ({errorCode})", errorCode);
        }

        JsonNode? data = root?["data"] ?? root;
        string pin = data?["pin"]?.GetValue<string>() ?? "";
        List<ZaloHiddenThread> threads = [];
        if (data?["threads"] is JsonArray arr)
        {
            foreach (JsonNode? item in arr)
            {
                if (item is not JsonObject obj)
                {
                    continue;
                }
                string? tid = obj["thread_id"]?.ToString();
                if (string.IsNullOrWhiteSpace(tid))
                {
                    continue;
                }
                bool isGroup = (obj["is_group"]?.GetValue<int>() ?? 0) == 1;
                threads.Add(new ZaloHiddenThread(tid, isGroup));
            }
        }

        return new ZaloHiddenConversationsSnapshot(pin, threads);
    }

    /// <summary>
    /// Lists conversations that have disappearing messages configured (<c>GET /api/conv/autodelete/getConvers</c>).
    /// </summary>
    public static async Task<IReadOnlyList<ZaloAutoDeleteConversation>> GetAutoDeleteConversationsAsync(
        ZaloHttpClient http, ZaloSession session, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);

        string primaryHost = session.ServiceMap.TryGetValue("conversation", out string[]? cHosts) && cHosts.Length > 0
            ? cHosts[0]
            : ZaloConstants.Hosts.Conversation;
        string enc = Uri.EscapeDataString(ZaloCipher.EncodeAes(session.Material.SecretKey, "{}"));
        string path = $"/api/conv/autodelete/getConvers?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}&params={enc}";

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync("conversation", primaryHost, path, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? json = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? root = EndpointSupport.UnwrapDecrypt(json, session.Material.SecretKey);
        int errorCode = root?["error_code"]?.GetValue<int>() ?? json?["error_code"]?.GetValue<int>() ?? 0;
        if (errorCode != 0)
        {
            throw new ZaloApiException(root?["error_message"]?.GetValue<string>() ?? $"GetAutoDeleteConversations failed ({errorCode})", errorCode);
        }

        JsonNode? data = root?["data"] ?? root;
        List<ZaloAutoDeleteConversation> results = [];
        if (data?["convers"] is JsonArray arr)
        {
            foreach (JsonNode? item in arr)
            {
                if (item is not JsonObject obj)
                {
                    continue;
                }
                string? destId = obj["destId"]?.ToString();
                if (string.IsNullOrWhiteSpace(destId))
                {
                    continue;
                }
                bool isGroup = obj["isGroup"]?.GetValue<bool>() ?? false;
                long ttl = obj["ttl"]?.GetValue<long>() ?? 0;
                long createdAt = obj["createdAt"]?.GetValue<long>() ?? 0;
                results.Add(new ZaloAutoDeleteConversation(destId, isGroup, ttl, createdAt));
            }
        }

        return results;
    }
}
