// Copyright (c) 2026 PPN Corporation. All rights reserved.
// Licensed under the Apache License, Version 2.0.

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Zalo.Net.Auth;
using Zalo.Net.Contracts;
using Zalo.Net.Contracts.Exceptions;
using Zalo.Net.Cryptography;

namespace Zalo.Net.Endpoints;

internal static class GroupApis
{
    private static string GetGroupHost(ZaloSession session)
    {
        if (session.ServiceMap.TryGetValue("group", out string[]? hosts) && hosts.Length > 0)
        {
            return hosts[0].StartsWith("http", StringComparison.OrdinalIgnoreCase) ? hosts[0] : $"https://{hosts[0]}";
        }

        return ZaloConstants.Hosts.Group;
    }

    private static string MakePathAndQuery(string path)
        => $"{path}{(path.Contains('?', StringComparison.Ordinal) ? "&" : "?")}zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}";

    private static string MakeUrl(string baseUrl, string path)
    {
        string baseClean = baseUrl.EndsWith('/') ? baseUrl[..^1] : baseUrl;
        string sep = path.Contains('?', StringComparison.Ordinal) ? "&" : "?";
        return $"{baseClean}{path}{sep}zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}";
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
        return val.GetValueKind() == System.Text.Json.JsonValueKind.Number ? val.ToString() : null;
    }

    private static int ReadInt(JsonNode? node, int fallback = 0)
    {
        if (node is not JsonValue val)
        {
            return fallback;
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
        return fallback;
    }

    private static bool ReadFlag(JsonNode? node, bool fallback = false)
    {
        if (node is not JsonValue val)
        {
            return fallback;
        }
        if (val.TryGetValue(out bool b))
        {
            return b;
        }
        if (val.TryGetValue(out int i))
        {
            return i != 0;
        }
        if (val.TryGetValue(out string? s))
        {
            return s == "1" || string.Equals(s, "true", StringComparison.OrdinalIgnoreCase);
        }
        return fallback;
    }

    [SuppressMessage("Trimming", "IL2026:Members annotated with 'RequiresUnreferencedCodeAttribute' may break when trimming", Justification = "JsonArray Add primitive string")]
    [SuppressMessage("AOT", "IL3050:Calling members annotated with 'RequiresDynamicCodeAttribute' may break in AOT", Justification = "JsonArray Add primitive string")]
    private static JsonArray ToJsonArray(IEnumerable<string> items)
    {
        JsonArray arr = [];
        foreach (string item in items)
        {
            arr.Add((JsonNode?)item);
        }
        return arr;
    }

    [SuppressMessage("Trimming", "IL2026:Members annotated with 'RequiresUnreferencedCodeAttribute' may break when trimming", Justification = "JsonArray Add primitive int")]
    [SuppressMessage("AOT", "IL3050:Calling members annotated with 'RequiresDynamicCodeAttribute' may break in AOT", Justification = "JsonArray Add primitive int")]
    private static JsonArray ToJsonArray(IEnumerable<int> items)
    {
        JsonArray arr = [];
        foreach (int item in items)
        {
            arr.Add((JsonNode?)item);
        }
        return arr;
    }

    private static string[] ToStringArray(JsonNode? node)
    {
        if (node is JsonArray arr)
        {
            List<string> list = [];
            foreach (JsonNode? item in arr)
            {
                if (item?.GetValue<string>() is { Length: > 0 } str)
                {
                    list.Add(str);
                }
            }
            return [.. list];
        }
        return [];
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
            return null;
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
                    // Fallback to raw data node
                }
            }
        }

        return dataNode;
    }

    public static async Task<ZaloGroupCreateResult> CreateGroupAsync(
        ZaloHttpClient http, ZaloSession session, string groupName, IEnumerable<string> memberIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(groupName);
        ArgumentNullException.ThrowIfNull(memberIds);

        string[] members = [.. memberIds];
        if (members.Length == 0)
        {
            throw new ZaloApiException("Group must have at least one member");
        }

        string host = GetGroupHost(session);
        string url = MakeUrl(host, "/api/group/create/v2");

        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        JsonObject payload = new()
        {
            ["clientId"] = now,
            ["gname"] = groupName,
            ["gdesc"] = null,
            ["members"] = ToJsonArray(members),
            ["membersTypes"] = ToJsonArray(Enumerable.Repeat(-1, members.Length)),
            ["nameChanged"] = 1,
            ["createLink"] = 1,
            ["clientLang"] = session.Material.Language,
            ["imei"] = session.Material.Imei,
            ["zsource"] = 601
        };

        string? encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
        if (string.IsNullOrEmpty(encryptedParams))
        {
            throw new ZaloApiException("Failed to encrypt group creation payload");
        }

        string requestUrl = $"{url}&params={Uri.EscapeDataString(encryptedParams)}";
        using HttpResponseMessage resp = await http.RequestAsync(requestUrl, HttpMethod.Post, ct: ct).ConfigureAwait(false);
        JsonNode? node = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false)
                      ?? throw new ZaloApiException("Invalid JSON response from createGroup");

        int errorCode = node["error_code"]?.GetValue<int>() ?? -1;
        if (errorCode != 0)
        {
            string msg = node["error_message"]?.GetValue<string>() ?? node["message"]?.GetValue<string>() ?? $"Error {errorCode}";
            throw new ZaloApiException(msg, errorCode);
        }

        JsonNode? data = DecryptDataNode(session, node);
        string groupId = data?["groupId"]?.GetValue<string>()
                      ?? data?["grid"]?.GetValue<string>()
                      ?? "";

        string[] successMembers = ToStringArray(data?["sucessMembers"] ?? data?["successMembers"]);
        string[] errorMembers = ToStringArray(data?["errorMembers"]);

        if (ZaloDiagnosticsEvents.Source.IsEnabled(ZaloDiagnosticsEvents.Group.Created))
        {
            ZaloDiagnosticsEvents.Write(ZaloDiagnosticsEvents.Group.Created, new { CreatedGroupId = groupId, Name = groupName });
        }

        return new ZaloGroupCreateResult(groupId, successMembers, errorMembers);
    }

    public static async Task LeaveGroupAsync(
        ZaloHttpClient http, ZaloSession session, string groupId, bool silent, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(groupId);

        string host = GetGroupHost(session);
        string url = MakeUrl(host, "/api/group/leave");

        JsonObject payload = new()
        {
            ["grids"] = new JsonArray { (JsonNode?)groupId },
            ["imei"] = session.Material.Imei,
            ["silent"] = silent ? 1 : 0,
            ["language"] = session.Material.Language
        };

        string? encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
        if (string.IsNullOrEmpty(encryptedParams))
        {
            throw new ZaloApiException("Failed to encrypt leaveGroup payload");
        }

        string requestUrl = $"{url}&params={Uri.EscapeDataString(encryptedParams)}";
        using HttpResponseMessage resp = await http.RequestAsync(requestUrl, HttpMethod.Post, ct: ct).ConfigureAwait(false);
        JsonNode? node = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false)
                      ?? throw new ZaloApiException("Invalid JSON response from leaveGroup");

        int errorCode = node["error_code"]?.GetValue<int>() ?? -1;
        if (errorCode != 0)
        {
            string msg = node["error_message"]?.GetValue<string>() ?? $"Error {errorCode}";
            throw new ZaloApiException(msg, errorCode);
        }

        if (ZaloDiagnosticsEvents.Source.IsEnabled(ZaloDiagnosticsEvents.Group.Left))
        {
            ZaloDiagnosticsEvents.Write(ZaloDiagnosticsEvents.Group.Left, new { TargetGroupId = groupId });
        }
    }

    public static async Task AddUserToGroupAsync(
        ZaloHttpClient http, ZaloSession session, string groupId, IEnumerable<string> memberIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(groupId);
        ArgumentNullException.ThrowIfNull(memberIds);

        string[] members = [.. memberIds];
        if (members.Length == 0)
        {
            return;
        }

        string host = GetGroupHost(session);
        string url = MakeUrl(host, "/api/group/invite/v2");

        JsonObject payload = new()
        {
            ["grid"] = groupId,
            ["members"] = ToJsonArray(members),
            ["membersTypes"] = ToJsonArray(Enumerable.Repeat(-1, members.Length)),
            ["clientLang"] = session.Material.Language,
            ["imei"] = session.Material.Imei
        };

        string? encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
        if (string.IsNullOrEmpty(encryptedParams))
        {
            throw new ZaloApiException("Failed to encrypt addUserToGroup payload");
        }

        string requestUrl = $"{url}&params={Uri.EscapeDataString(encryptedParams)}";
        using HttpResponseMessage resp = await http.RequestAsync(requestUrl, HttpMethod.Post, ct: ct).ConfigureAwait(false);
        JsonNode? node = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false)
                      ?? throw new ZaloApiException("Invalid JSON response from addUserToGroup");

        int errorCode = node["error_code"]?.GetValue<int>() ?? -1;
        if (errorCode != 0)
        {
            string msg = node["error_message"]?.GetValue<string>() ?? $"Error {errorCode}";
            throw new ZaloApiException(msg, errorCode);
        }

        if (ZaloDiagnosticsEvents.Source.IsEnabled(ZaloDiagnosticsEvents.Group.MemberAdded))
        {
            ZaloDiagnosticsEvents.Write(ZaloDiagnosticsEvents.Group.MemberAdded, new { TargetGroupId = groupId, MemberCount = members.Length });
        }
    }

    public static async Task RemoveUserFromGroupAsync(
        ZaloHttpClient http, ZaloSession session, string groupId, IEnumerable<string> memberIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(groupId);
        ArgumentNullException.ThrowIfNull(memberIds);

        string[] members = [.. memberIds];
        if (members.Length == 0)
        {
            return;
        }

        string host = GetGroupHost(session);
        string url = MakeUrl(host, "/api/group/kickmember");

        JsonObject payload = new()
        {
            ["grid"] = groupId,
            ["members"] = ToJsonArray(members),
            ["clientLang"] = session.Material.Language,
            ["imei"] = session.Material.Imei
        };

        string? encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
        if (string.IsNullOrEmpty(encryptedParams))
        {
            throw new ZaloApiException("Failed to encrypt removeUserFromGroup payload");
        }

        string requestUrl = $"{url}&params={Uri.EscapeDataString(encryptedParams)}";
        using HttpResponseMessage resp = await http.RequestAsync(requestUrl, HttpMethod.Post, ct: ct).ConfigureAwait(false);
        JsonNode? node = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false)
                      ?? throw new ZaloApiException("Invalid JSON response from removeUserFromGroup");

        int errorCode = node["error_code"]?.GetValue<int>() ?? -1;
        if (errorCode != 0)
        {
            string msg = node["error_message"]?.GetValue<string>() ?? $"Error {errorCode}";
            throw new ZaloApiException(msg, errorCode);
        }

        if (ZaloDiagnosticsEvents.Source.IsEnabled(ZaloDiagnosticsEvents.Group.MemberRemoved))
        {
            ZaloDiagnosticsEvents.Write(ZaloDiagnosticsEvents.Group.MemberRemoved, new { TargetGroupId = groupId, MemberCount = members.Length });
        }
    }

    public static async Task ChangeGroupNameAsync(
        ZaloHttpClient http, ZaloSession session, string groupId, string newName, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(groupId);
        ArgumentException.ThrowIfNullOrWhiteSpace(newName);

        string host = GetGroupHost(session);
        string url = MakeUrl(host, "/api/group/updateinfo");

        JsonObject payload = new()
        {
            ["grid"] = groupId,
            ["gname"] = newName,
            ["imei"] = session.Material.Imei,
            ["clientLang"] = session.Material.Language
        };

        string? encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
        if (string.IsNullOrEmpty(encryptedParams))
        {
            throw new ZaloApiException("Failed to encrypt changeGroupName payload");
        }

        using FormUrlEncodedContent body = new([new KeyValuePair<string, string>("params", encryptedParams)]);
        using HttpResponseMessage resp = await http.RequestAsync(url, HttpMethod.Post, body: body, ct: ct).ConfigureAwait(false);
        JsonNode? node = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false)
                      ?? throw new ZaloApiException("Invalid JSON response from changeGroupName");

        int errorCode = node["error_code"]?.GetValue<int>() ?? -1;
        if (errorCode != 0)
        {
            string msg = node["error_message"]?.GetValue<string>() ?? $"Error {errorCode}";
            throw new ZaloApiException(msg, errorCode);
        }
    }

    public static async Task<IReadOnlyList<ZaloGroupInfo>> GetAllGroupsAsync(
        ZaloHttpClient http, ZaloSession session, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);

        string host = GetGroupHost(session);
        string pathAndQuery = MakePathAndQuery("/api/group/getlg/v4");

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync("group", host, pathAndQuery, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? node = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? dataNode = DecryptDataNode(session, node) ?? node?["data"];

        List<string> groupIds = [];
        if (dataNode?["gridVerMap"] is JsonObject gridVerMap)
        {
            foreach (KeyValuePair<string, JsonNode?> kvp in gridVerMap)
            {
                if (!string.IsNullOrEmpty(kvp.Key))
                {
                    groupIds.Add(kvp.Key);
                }
            }
        }
        else if (dataNode is JsonObject rootObj)
        {
            foreach (KeyValuePair<string, JsonNode?> kvp in rootObj)
            {
                if (!string.IsNullOrEmpty(kvp.Key) && kvp.Key != "version")
                {
                    groupIds.Add(kvp.Key);
                }
            }
        }

        if (groupIds.Count == 0)
        {
            return [];
        }

        IReadOnlyList<ZaloGroupDetail> details = await GetGroupInfosAsync(http, session, groupIds, ct).ConfigureAwait(false);
        if (details.Count > 0)
        {
            return [.. details.Select(static d => new ZaloGroupInfo(d.GroupId, d.Name, d.AvatarUrl, d.TotalMembers, d.CreatorId))];
        }

        return [.. groupIds.Select(id => new ZaloGroupInfo(id, $"Group {id}", null, 0, ""))];
    }

    public static async Task<IReadOnlyList<ZaloGroupDetail>> GetGroupInfosAsync(
        ZaloHttpClient http, ZaloSession session, IReadOnlyList<string> groupIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);

        if (groupIds is null || groupIds.Count == 0)
        {
            return [];
        }

        JsonObject gridMap = [];
        foreach (string rawId in groupIds)
        {
            if (string.IsNullOrWhiteSpace(rawId))
            {
                continue;
            }
            string clean = UndoApis.CleanGroupId(rawId);
            if (!string.IsNullOrEmpty(clean))
            {
                gridMap[clean] = 0;
            }
        }

        if (gridMap.Count == 0)
        {
            return [];
        }

        string host = GetGroupHost(session);
        string pathAndQuery = MakePathAndQuery("/api/group/getmg-v2");
        JsonObject payload = new()
        {
            ["gridVerMap"] = gridMap.ToJsonString(),
            ["imei"] = session.Material.Imei,
        };

        string? encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
        if (string.IsNullOrEmpty(encryptedParams))
        {
            throw new ZaloApiException("Failed to encrypt getmg-v2 payload");
        }

        using HttpResponseMessage mgResp = await http.RequestWithFailoverAsync(
            "group",
            host,
            pathAndQuery,
            HttpMethod.Post,
            () => new FormUrlEncodedContent([new KeyValuePair<string, string>("params", encryptedParams)]),
            ct: ct).ConfigureAwait(false);
        JsonNode? mgNode = await ZaloHttpClient.ReadJsonAsync(mgResp, ct).ConfigureAwait(false);
        JsonNode? mgDataNode = DecryptDataNode(session, mgNode) ?? mgNode?["data"];
        if (mgDataNode is JsonValue strVal && strVal.TryGetValue(out string? innerJson) && !string.IsNullOrWhiteSpace(innerJson))
        {
            try { mgDataNode = JsonNode.Parse(innerJson.Trim()); } catch { }
        }
        mgDataNode = mgDataNode?["data"] ?? mgDataNode;

        HashSet<string> removed = new(StringComparer.Ordinal);
        if (mgDataNode?["removedsGroup"] is JsonArray remArr)
        {
            foreach (JsonNode? r in remArr)
            {
                if (ReadIdOrStr(r) is { Length: > 0 } rId)
                {
                    _ = removed.Add(UndoApis.CleanGroupId(rId));
                }
            }
        }

        if (mgDataNode?["gridInfoMap"] is not JsonObject infoMap)
        {
            return [];
        }

        List<ZaloGroupDetail> result = new(infoMap.Count);
        foreach (KeyValuePair<string, JsonNode?> kvp in infoMap)
        {
            string gId = UndoApis.CleanGroupId(kvp.Key);
            if (removed.Contains(gId) || kvp.Value is not JsonObject item)
            {
                continue;
            }

            result.Add(ParseGroupDetail(gId, item, session.Uid));
        }

        return result;
    }

    public static async Task<ZaloGroupDetail?> GetGroupInfoAsync(
        ZaloHttpClient http, ZaloSession session, string groupId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(groupId);
        IReadOnlyList<ZaloGroupDetail> list = await GetGroupInfosAsync(http, session, [groupId], ct).ConfigureAwait(false);
        return list.Count > 0 ? list[0] : null;
    }

    public static async Task<IReadOnlyList<ZaloGroupMember>> GetGroupMembersAsync(
        ZaloHttpClient http, ZaloSession session, string groupId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(groupId);

        ZaloGroupDetail? detail = await GetGroupInfoAsync(http, session, groupId, ct).ConfigureAwait(false);
        if (detail is null || detail.MemberIds.Count == 0)
        {
            return [];
        }

        Dictionary<string, (string DisplayName, string ZaloName, string? AvatarUrl)> profiles =
            await FriendApis.GetGroupMemberProfilesMapAsync(http, session, detail.MemberIds, ct).ConfigureAwait(false);

        HashSet<string> adminSet = new(detail.AdminIds, StringComparer.Ordinal);
        List<ZaloGroupMember> members = new(detail.MemberIds.Count);
        foreach (string uid in detail.MemberIds)
        {
            ZaloGroupMemberRole role = string.Equals(uid, detail.CreatorId, StringComparison.Ordinal)
                ? ZaloGroupMemberRole.Owner
                : adminSet.Contains(uid)
                    ? ZaloGroupMemberRole.Deputy
                    : ZaloGroupMemberRole.Member;

            if (profiles.TryGetValue(uid, out (string DisplayName, string ZaloName, string? AvatarUrl) p))
            {
                members.Add(new ZaloGroupMember(uid, p.DisplayName, p.ZaloName, p.AvatarUrl, role));
            }
            else
            {
                members.Add(new ZaloGroupMember(uid, uid, string.Empty, null, role));
            }
        }

        return members;
    }

    private static ZaloGroupDetail ParseGroupDetail(string groupId, JsonObject item, string selfUid)
    {
        string gName = ReadIdOrStr(item["name"])
                    ?? ReadIdOrStr(item["groupName"])
                    ?? ReadIdOrStr(item["gname"])
                    ?? ReadIdOrStr(item["displayName"])
                    ?? $"Group {groupId}";
        string desc = ReadIdOrStr(item["desc"]) ?? string.Empty;
        string? avatar = ReadIdOrStr(item["fullAvt"]) ?? ReadIdOrStr(item["avt"]) ?? ReadIdOrStr(item["avatar"]) ?? ReadIdOrStr(item["gavatar"]);
        if (!string.IsNullOrEmpty(avatar) && avatar.EndsWith("/default", StringComparison.OrdinalIgnoreCase))
        {
            avatar = null;
        }

        string creatorId = ReadIdOrStr(item["creatorId"]) ?? ReadIdOrStr(item["ownerId"]) ?? string.Empty;
        string globalId = ReadIdOrStr(item["globalId"]) ?? string.Empty;

        List<string> adminIds = [];
        if (item["adminIds"] is JsonArray adminsArr)
        {
            foreach (JsonNode? a in adminsArr)
            {
                if (ReadIdOrStr(a) is { Length: > 0 } aid && !adminIds.Contains(aid))
                {
                    adminIds.Add(aid);
                }
            }
        }

        List<string> rawMemberIds = [];
        if (item["memVerList"] is JsonArray memVerArr)
        {
            foreach (JsonNode? m in memVerArr)
            {
                if (ReadIdOrStr(m) is { Length: > 0 } verStr)
                {
                    string uid = verStr.Split('_')[0].Trim();
                    if (!string.IsNullOrEmpty(uid) && !rawMemberIds.Contains(uid))
                    {
                        rawMemberIds.Add(uid);
                    }
                }
            }
        }
        if (item["currentMems"] is JsonArray currentMemsArr)
        {
            foreach (JsonNode? m in currentMemsArr)
            {
                string? uid = ReadIdOrStr(m?["id"] ?? m?["uid"] ?? m);
                if (!string.IsNullOrEmpty(uid) && !rawMemberIds.Contains(uid))
                {
                    rawMemberIds.Add(uid);
                }
            }
        }

        List<string> orderedMemberIds = new(rawMemberIds.Count + adminIds.Count + 1);
        if (!string.IsNullOrEmpty(creatorId))
        {
            orderedMemberIds.Add(creatorId);
        }
        foreach (string aid in adminIds)
        {
            if (!orderedMemberIds.Contains(aid))
            {
                orderedMemberIds.Add(aid);
            }
        }
        foreach (string uid in rawMemberIds)
        {
            if (!orderedMemberIds.Contains(uid))
            {
                orderedMemberIds.Add(uid);
            }
        }

        int reportedTotal = ReadInt(item["totalMember"] ?? item["totalMem"] ?? item["memCount"]);
        int totalMembers = Math.Max(reportedTotal, orderedMemberIds.Count);

        ZaloGroupSettingsOptions? settings = null;
        bool lockSendMsg = false;
        if (item["setting"] is JsonObject sObj)
        {
            lockSendMsg = ReadFlag(sObj["lockSendMsg"]);
            settings = new ZaloGroupSettingsOptions(
                BlockName: ReadFlag(sObj["blockName"]),
                SignAdminMsg: ReadFlag(sObj["signAdminMsg"]),
                SetTopicOnly: ReadFlag(sObj["setTopicOnly"]),
                EnableMsgHistory: ReadFlag(sObj["enableMsgHistory"], fallback: true),
                JoinApproval: ReadFlag(sObj["joinAppr"]),
                LockCreatePost: ReadFlag(sObj["lockCreatePost"]),
                LockCreatePoll: ReadFlag(sObj["lockCreatePoll"]),
                LockSendMsg: lockSendMsg,
                LockViewMember: ReadFlag(sObj["lockViewMember"]));
        }

        bool isPostingRestricted = lockSendMsg
            && !string.IsNullOrEmpty(selfUid)
            && !string.Equals(selfUid, creatorId, StringComparison.Ordinal)
            && !adminIds.Contains(selfUid);

        return new ZaloGroupDetail(
            GroupId: groupId,
            Name: gName,
            Description: desc,
            AvatarUrl: avatar,
            TotalMembers: totalMembers,
            CreatorId: creatorId,
            AdminIds: adminIds,
            MemberIds: orderedMemberIds,
            GlobalId: globalId,
            Settings: settings,
            IsPostingRestricted: isPostingRestricted);
    }

    /// <summary>
    /// Joins a group via invite link (e.g. https://zalo.me/g/XXXXXXXXX).
    /// </summary>
    public static async Task JoinGroupViaLinkAsync(
        this ZaloHttpClient http,
        ZaloSession session,
        string inviteUrl,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(inviteUrl);

        string host = GetGroupHost(session);
        string url = MakeUrl(host, "/api/group/link/join");

        JsonObject payload = new()
        {
            ["link"] = inviteUrl,
            ["clientLang"] = session.Material.Language
        };

        string? encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
        if (string.IsNullOrEmpty(encryptedParams))
        {
            throw new ZaloApiException("Failed to encrypt JoinGroupViaLink payload");
        }

        string requestUrl = $"{url}&params={Uri.EscapeDataString(encryptedParams)}";
        using HttpResponseMessage resp = await http.RequestAsync(requestUrl, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? node = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        int errorCode = node?["error_code"]?.GetValue<int>() ?? node?["error"]?.GetValue<int>() ?? 0;
        if (errorCode != 0)
        {
            throw new ZaloApiException(node?["error_message"]?.GetValue<string>() ?? $"JoinGroupViaLink failed with code {errorCode}", errorCode);
        }
    }

    /// <summary>
    /// Reviews pending group join requests (approves or rejects member requests).
    /// </summary>
    public static async Task ReviewJoinRequestsAsync(
        this ZaloHttpClient http,
        ZaloSession session,
        string groupId,
        string[] memberUids,
        bool approve,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(groupId);
        ArgumentNullException.ThrowIfNull(memberUids);

        string host = GetGroupHost(session);
        string url = MakeUrl(host, "/api/group/pending-mems/review");

        JsonObject payload = new()
        {
            ["grid"] = groupId,
            ["members"] = ToJsonArray(memberUids),
            ["isApprove"] = approve ? 1 : 0
        };

        string? encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
        if (string.IsNullOrEmpty(encryptedParams))
        {
            throw new ZaloApiException("Failed to encrypt ReviewJoinRequests payload");
        }

        string requestUrl = $"{url}&params={Uri.EscapeDataString(encryptedParams)}";
        using HttpResponseMessage resp = await http.RequestAsync(requestUrl, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? node = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        int errorCode = node?["error_code"]?.GetValue<int>() ?? node?["error"]?.GetValue<int>() ?? 0;
        if (errorCode != 0)
        {
            throw new ZaloApiException(node?["error_message"]?.GetValue<string>() ?? $"ReviewJoinRequests failed with code {errorCode}", errorCode);
        }
    }

    /// <summary>
    /// Leaves a group silently without broadcasting a leave message.
    /// </summary>
    public static async Task LeaveGroupSilentlyAsync(
        this ZaloHttpClient http,
        ZaloSession session,
        string groupId,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(groupId);

        string host = GetGroupHost(session);
        string url = MakeUrl(host, "/api/group/leave");

        JsonObject payload = new()
        {
            ["grids"] = ToJsonArray([groupId]),
            ["imei"] = session.Material.Imei,
            ["silent"] = 1,
            ["language"] = session.Material.Language
        };

        string? encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
        if (string.IsNullOrEmpty(encryptedParams))
        {
            throw new ZaloApiException("Failed to encrypt LeaveGroupSilently payload");
        }

        using FormUrlEncodedContent content = new([new KeyValuePair<string, string>("params", encryptedParams)]);

        using HttpResponseMessage resp = await http.RequestAsync(url, HttpMethod.Post, body: content, ct: ct).ConfigureAwait(false);
        JsonNode? node = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        int errorCode = node?["error_code"]?.GetValue<int>() ?? node?["error"]?.GetValue<int>() ?? 0;
        if (errorCode != 0)
        {
            throw new ZaloApiException(node?["error_message"]?.GetValue<string>() ?? $"LeaveGroupSilently failed with code {errorCode}", errorCode);
        }
    }

    public static async Task PromoteGroupAdminAsync(
        ZaloHttpClient http, ZaloSession session, string groupId, string memberUid, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(groupId);
        ArgumentException.ThrowIfNullOrWhiteSpace(memberUid);

        string host = GetGroupHost(session);
        string url = MakeUrl(host, "/api/group/admins/add");

        JsonObject payload = new()
        {
            ["grid"] = groupId,
            ["members"] = ToJsonArray([memberUid]),
            ["imei"] = session.Material.Imei
        };

        string? encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
        if (string.IsNullOrEmpty(encryptedParams))
        {
            throw new ZaloApiException("Failed to encrypt PromoteGroupAdmin payload");
        }

        string requestUrl = $"{url}&params={Uri.EscapeDataString(encryptedParams)}";
        using HttpResponseMessage resp = await http.RequestAsync(requestUrl, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? node = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        int errorCode = node?["error_code"]?.GetValue<int>() ?? 0;
        if (errorCode != 0)
        {
            throw new ZaloApiException(node?["error_message"]?.GetValue<string>() ?? $"PromoteGroupAdmin failed with code {errorCode}", errorCode);
        }
    }

    public static async Task RemoveGroupDeputyAsync(
        ZaloHttpClient http, ZaloSession session, string groupId, string[] memberIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(groupId);
        ArgumentNullException.ThrowIfNull(memberIds);

        if (memberIds.Length == 0)
        {
            return;
        }

        string host = GetGroupHost(session);
        string url = MakeUrl(host, "/api/group/admins/remove");

        JsonObject payload = new()
        {
            ["grid"] = groupId,
            ["members"] = ToJsonArray(memberIds),
            ["imei"] = session.Material.Imei
        };

        string? encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
        if (string.IsNullOrEmpty(encryptedParams))
        {
            throw new ZaloApiException("Failed to encrypt RemoveGroupDeputy payload");
        }

        string requestUrl = $"{url}&params={Uri.EscapeDataString(encryptedParams)}";
        using HttpResponseMessage resp = await http.RequestAsync(requestUrl, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? node = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        int errorCode = node?["error_code"]?.GetValue<int>() ?? 0;
        if (errorCode != 0)
        {
            throw new ZaloApiException(node?["error_message"]?.GetValue<string>() ?? $"RemoveGroupDeputy failed with code {errorCode}", errorCode);
        }
    }

    public static async Task DisperseGroupAsync(
        ZaloHttpClient http, ZaloSession session, string groupId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(groupId);

        string host = GetGroupHost(session);
        string url = MakeUrl(host, "/api/group/disperse");

        JsonObject payload = new()
        {
            ["grid"] = groupId,
            ["imei"] = session.Material.Imei
        };

        string? encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
        if (string.IsNullOrEmpty(encryptedParams))
        {
            throw new ZaloApiException("Failed to encrypt DisperseGroup payload");
        }

        using FormUrlEncodedContent body = new([new KeyValuePair<string, string>("params", encryptedParams)]);
        using HttpResponseMessage resp = await http.RequestAsync(url, HttpMethod.Post, body: body, ct: ct).ConfigureAwait(false);
        JsonNode? node = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        int errorCode = node?["error_code"]?.GetValue<int>() ?? 0;
        if (errorCode != 0)
        {
            throw new ZaloApiException(node?["error_message"]?.GetValue<string>() ?? $"DisperseGroup failed with code {errorCode}", errorCode);
        }
    }

    public static async Task ChangeGroupOwnerAsync(
        ZaloHttpClient http, ZaloSession session, string groupId, string newOwnerId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(groupId);
        ArgumentException.ThrowIfNullOrWhiteSpace(newOwnerId);

        string host = GetGroupHost(session);
        string url = MakeUrl(host, "/api/group/change-owner");

        JsonObject payload = new()
        {
            ["grid"] = groupId,
            ["newAdminId"] = newOwnerId,
            ["imei"] = session.Material.Imei,
            ["language"] = session.Material.Language
        };

        string? encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
        if (string.IsNullOrEmpty(encryptedParams))
        {
            throw new ZaloApiException("Failed to encrypt ChangeGroupOwner payload");
        }

        string requestUrl = $"{url}&params={Uri.EscapeDataString(encryptedParams)}";
        using HttpResponseMessage resp = await http.RequestAsync(requestUrl, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? node = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        int errorCode = node?["error_code"]?.GetValue<int>() ?? 0;
        if (errorCode != 0)
        {
            throw new ZaloApiException(node?["error_message"]?.GetValue<string>() ?? $"ChangeGroupOwner failed with code {errorCode}", errorCode);
        }
    }

    public static async Task<ZaloGroupLinkDetail> GetGroupLinkDetailAsync(
        ZaloHttpClient http, ZaloSession session, string groupId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(groupId);

        string host = GetGroupHost(session);
        string url = MakeUrl(host, "/api/group/link/detail");

        JsonObject payload = new()
        {
            ["grid"] = groupId,
            ["imei"] = session.Material.Imei
        };

        string? encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
        if (string.IsNullOrEmpty(encryptedParams))
        {
            throw new ZaloApiException("Failed to encrypt GetGroupLinkDetail payload");
        }

        string requestUrl = $"{url}&params={Uri.EscapeDataString(encryptedParams)}";
        using HttpResponseMessage resp = await http.RequestAsync(requestUrl, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? node = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? dataNode = DecryptDataNode(session, node) ?? node?["data"];

        string link = dataNode?["link"]?.GetValue<string>() ?? string.Empty;
        long exp = dataNode?["expiration_date"]?.GetValue<long>() ?? 0;
        int enabledVal = dataNode?["enabled"]?.GetValue<int>() ?? (string.IsNullOrEmpty(link) ? 0 : 1);
        return new ZaloGroupLinkDetail(link, exp, enabledVal == 1);
    }

    public static async Task<ZaloGroupLinkDetail> EnableGroupLinkAsync(
        ZaloHttpClient http, ZaloSession session, string groupId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(groupId);

        string host = GetGroupHost(session);
        string url = MakeUrl(host, "/api/group/link/new");

        JsonObject payload = new()
        {
            ["grid"] = groupId,
            ["imei"] = session.Material.Imei
        };

        string? encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
        if (string.IsNullOrEmpty(encryptedParams))
        {
            throw new ZaloApiException("Failed to encrypt EnableGroupLink payload");
        }

        string requestUrl = $"{url}&params={Uri.EscapeDataString(encryptedParams)}";
        using HttpResponseMessage resp = await http.RequestAsync(requestUrl, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? node = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? dataNode = DecryptDataNode(session, node) ?? node?["data"];

        string link = dataNode?["link"]?.GetValue<string>() ?? string.Empty;
        long exp = dataNode?["expiration_date"]?.GetValue<long>() ?? 0;
        int enabledVal = dataNode?["enabled"]?.GetValue<int>() ?? 1;
        return new ZaloGroupLinkDetail(link, exp, enabledVal == 1);
    }

    public static async Task DisableGroupLinkAsync(
        ZaloHttpClient http, ZaloSession session, string groupId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(groupId);

        string host = GetGroupHost(session);
        string url = MakeUrl(host, "/api/group/link/disable");

        JsonObject payload = new()
        {
            ["grid"] = groupId
        };

        string? encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
        if (string.IsNullOrEmpty(encryptedParams))
        {
            throw new ZaloApiException("Failed to encrypt DisableGroupLink payload");
        }

        string requestUrl = $"{url}&params={Uri.EscapeDataString(encryptedParams)}";
        using HttpResponseMessage resp = await http.RequestAsync(requestUrl, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? node = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        int errorCode = node?["error_code"]?.GetValue<int>() ?? 0;
        if (errorCode != 0)
        {
            throw new ZaloApiException(node?["error_message"]?.GetValue<string>() ?? $"DisableGroupLink failed with code {errorCode}", errorCode);
        }
    }

    public static async Task<ZaloGroupInfo> GetGroupLinkInfoAsync(
        ZaloHttpClient http, ZaloSession session, string groupLink, int memberPage, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(groupLink);

        string host = GetGroupHost(session);
        string url = MakeUrl(host, "/api/group/link/ginfo");

        JsonObject payload = new()
        {
            ["link"] = groupLink,
            ["avatar_size"] = 120,
            ["member_avatar_size"] = 120,
            ["mpage"] = memberPage > 0 ? memberPage : 1
        };

        string? encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
        if (string.IsNullOrEmpty(encryptedParams))
        {
            throw new ZaloApiException("Failed to encrypt GetGroupLinkInfo payload");
        }

        string requestUrl = $"{url}&params={Uri.EscapeDataString(encryptedParams)}";
        using HttpResponseMessage resp = await http.RequestAsync(requestUrl, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? node = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? dataNode = DecryptDataNode(session, node) ?? node?["data"];

        string gId = dataNode?["groupId"]?.GetValue<string>() ?? dataNode?["grid"]?.GetValue<string>() ?? string.Empty;
        string name = dataNode?["name"]?.GetValue<string>() ?? string.Empty;
        string? avatar = dataNode?["avt"]?.GetValue<string>() ?? dataNode?["fullAvt"]?.GetValue<string>();
        int totalMem = dataNode?["totalMember"]?.GetValue<int>() ?? 0;
        string creatorId = dataNode?["creatorId"]?.GetValue<string>() ?? string.Empty;

        return new ZaloGroupInfo(gId, name, avatar, totalMem, creatorId);
    }

    public static async Task UpdateGroupSettingsAsync(
        ZaloHttpClient http, ZaloSession session, string groupId, ZaloGroupSettingsOptions options, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(groupId);
        ArgumentNullException.ThrowIfNull(options);

        string host = GetGroupHost(session);
        string url = MakeUrl(host, "/api/group/setting/update");

        JsonObject payload = new()
        {
            ["blockName"] = options.BlockName ? 1 : 0,
            ["signAdminMsg"] = options.SignAdminMsg ? 1 : 0,
            ["setTopicOnly"] = options.SetTopicOnly ? 1 : 0,
            ["enableMsgHistory"] = options.EnableMsgHistory ? 1 : 0,
            ["joinAppr"] = options.JoinApproval ? 1 : 0,
            ["lockCreatePost"] = options.LockCreatePost ? 1 : 0,
            ["lockCreatePoll"] = options.LockCreatePoll ? 1 : 0,
            ["lockSendMsg"] = options.LockSendMsg ? 1 : 0,
            ["lockViewMember"] = options.LockViewMember ? 1 : 0,
            ["bannFeature"] = 0,
            ["dirtyMedia"] = 0,
            ["banDuration"] = 0,
            ["blocked_members"] = new JsonArray(),
            ["grid"] = groupId,
            ["imei"] = session.Material.Imei
        };

        string? encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
        if (string.IsNullOrEmpty(encryptedParams))
        {
            throw new ZaloApiException("Failed to encrypt UpdateGroupSettings payload");
        }

        string requestUrl = $"{url}&params={Uri.EscapeDataString(encryptedParams)}";
        using HttpResponseMessage resp = await http.RequestAsync(requestUrl, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? node = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        int errorCode = node?["error_code"]?.GetValue<int>() ?? 0;
        if (errorCode != 0)
        {
            throw new ZaloApiException(node?["error_message"]?.GetValue<string>() ?? $"UpdateGroupSettings failed with code {errorCode}", errorCode);
        }
    }

    public static async Task<IReadOnlyList<string>> GetPendingGroupMembersAsync(
        ZaloHttpClient http, ZaloSession session, string groupId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(groupId);

        string host = GetGroupHost(session);
        string url = MakeUrl(host, "/api/group/pending-mems/list");

        JsonObject payload = new()
        {
            ["grid"] = groupId,
            ["imei"] = session.Material.Imei
        };

        string? encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
        if (string.IsNullOrEmpty(encryptedParams))
        {
            throw new ZaloApiException("Failed to encrypt GetPendingGroupMembers payload");
        }

        string requestUrl = $"{url}&params={Uri.EscapeDataString(encryptedParams)}";
        using HttpResponseMessage resp = await http.RequestAsync(requestUrl, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? node = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? dataNode = DecryptDataNode(session, node) ?? node?["data"];

        List<string> results = [];
        if (dataNode?["users"] is JsonArray usersArr)
        {
            foreach (JsonNode? item in usersArr)
            {
                string? uid = item?["uid"]?.GetValue<string>() ?? item?["id"]?.GetValue<string>();
                if (!string.IsNullOrWhiteSpace(uid))
                {
                    results.Add(uid);
                }
            }
        }
        return results;
    }

    public static async Task<IReadOnlyList<string>> GetGroupBlockedMembersAsync(
        ZaloHttpClient http, ZaloSession session, string groupId, int page, int count, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(groupId);

        string host = GetGroupHost(session);
        string url = MakeUrl(host, "/api/group/blockedmems/list");

        JsonObject payload = new()
        {
            ["grid"] = groupId,
            ["page"] = page > 0 ? page : 1,
            ["count"] = count > 0 ? count : 50,
            ["imei"] = session.Material.Imei
        };

        string? encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
        if (string.IsNullOrEmpty(encryptedParams))
        {
            throw new ZaloApiException("Failed to encrypt GetGroupBlockedMembers payload");
        }

        string requestUrl = $"{url}&params={Uri.EscapeDataString(encryptedParams)}";
        using HttpResponseMessage resp = await http.RequestAsync(requestUrl, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? node = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? dataNode = DecryptDataNode(session, node) ?? node?["data"];

        List<string> results = [];
        if (dataNode?["blocked_members"] is JsonArray blockedArr)
        {
            foreach (JsonNode? item in blockedArr)
            {
                string? uid = item?["id"]?.GetValue<string>() ?? item?["uid"]?.GetValue<string>();
                if (!string.IsNullOrWhiteSpace(uid))
                {
                    results.Add(uid);
                }
            }
        }
        return results;
    }

    public static async Task AddGroupBlockedMemberAsync(
        ZaloHttpClient http, ZaloSession session, string groupId, string[] memberIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(groupId);
        ArgumentNullException.ThrowIfNull(memberIds);

        if (memberIds.Length == 0)
        {
            return;
        }

        string host = GetGroupHost(session);
        string url = MakeUrl(host, "/api/group/blockedmems/add");

        JsonObject payload = new()
        {
            ["grid"] = groupId,
            ["members"] = ToJsonArray(memberIds)
        };

        string? encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
        if (string.IsNullOrEmpty(encryptedParams))
        {
            throw new ZaloApiException("Failed to encrypt AddGroupBlockedMember payload");
        }

        string requestUrl = $"{url}&params={Uri.EscapeDataString(encryptedParams)}";
        using HttpResponseMessage resp = await http.RequestAsync(requestUrl, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? node = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        int errorCode = node?["error_code"]?.GetValue<int>() ?? 0;
        if (errorCode != 0)
        {
            throw new ZaloApiException(node?["error_message"]?.GetValue<string>() ?? $"AddGroupBlockedMember failed with code {errorCode}", errorCode);
        }
    }

    public static async Task RemoveGroupBlockedMemberAsync(
        ZaloHttpClient http, ZaloSession session, string groupId, string[] memberIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(groupId);
        ArgumentNullException.ThrowIfNull(memberIds);

        if (memberIds.Length == 0)
        {
            return;
        }

        string host = GetGroupHost(session);
        string url = MakeUrl(host, "/api/group/blockedmems/remove");

        JsonObject payload = new()
        {
            ["grid"] = groupId,
            ["members"] = ToJsonArray(memberIds)
        };

        string? encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
        if (string.IsNullOrEmpty(encryptedParams))
        {
            throw new ZaloApiException("Failed to encrypt RemoveGroupBlockedMember payload");
        }

        string requestUrl = $"{url}&params={Uri.EscapeDataString(encryptedParams)}";
        using HttpResponseMessage resp = await http.RequestAsync(requestUrl, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? node = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        int errorCode = node?["error_code"]?.GetValue<int>() ?? 0;
        if (errorCode != 0)
        {
            throw new ZaloApiException(node?["error_message"]?.GetValue<string>() ?? $"RemoveGroupBlockedMember failed with code {errorCode}", errorCode);
        }
    }

    public static Task PinGroupMessageAsync(
        ZaloHttpClient http, ZaloSession session, string groupId, string msgId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(groupId);
        ArgumentException.ThrowIfNullOrWhiteSpace(msgId);

        return BoardApis.PinMessageAsync(
            http,
            session,
            groupId,
            ZaloThreadType.Group,
            new ZaloPinMessageOptions(msgId, msgId, session.Uid),
            ct);
    }

    public static async Task<IReadOnlyList<ZaloGroupInvitation>> GetGroupInviteBoxListAsync(
        ZaloHttpClient http, ZaloSession session, int page = 0, int count = 12, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);

        string host = GetGroupHost(session);
        JsonObject payload = new()
        {
            ["mpage"] = 1,
            ["page"] = Math.Max(0, page),
            ["invPerPage"] = count > 0 ? count : 12,
            ["mcount"] = 10,
            ["lastGroupId"] = null,
            ["avatar_size"] = 120,
            ["member_avatar_size"] = 120,
        };

        string enc = Uri.EscapeDataString(ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString()));
        string path = $"/api/group/inv-box/list?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}&params={enc}";

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync("group", host, path, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? json = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? root = StickerApis.UnwrapDecrypt(json, session.Material.SecretKey);
        int errorCode = root?["error_code"]?.GetValue<int>() ?? json?["error_code"]?.GetValue<int>() ?? 0;
        if (errorCode != 0)
        {
            throw new ZaloApiException(root?["error_message"]?.GetValue<string>() ?? $"GetGroupInviteBoxList failed ({errorCode})", errorCode);
        }

        JsonNode? data = root?["data"] ?? root;
        List<ZaloGroupInvitation> list = [];
        if (data?["invitations"] is JsonArray arr)
        {
            foreach (JsonNode? entry in arr)
            {
                if (entry is not JsonObject obj)
                {
                    continue;
                }
                JsonNode? groupInfo = obj["groupInfo"];
                string grid = ReadIdOrStr(groupInfo?["groupId"]) ?? ReadIdOrStr(groupInfo?["id"]) ?? "";
                if (string.IsNullOrEmpty(grid))
                {
                    continue;
                }
                string name = groupInfo?["name"]?.GetValue<string>() ?? "";
                string? avt = groupInfo?["avt"]?.GetValue<string>() ?? groupInfo?["fullAvt"]?.GetValue<string>();
                int total = ReadInt(groupInfo?["totalMember"]);
                JsonNode? inviter = obj["inviterInfo"];
                string inviterUid = ReadIdOrStr(inviter?["id"]) ?? "";
                string inviterName = inviter?["dName"]?.GetValue<string>() ?? inviter?["zaloName"]?.GetValue<string>() ?? "";
                long expiredTs = long.TryParse(ReadIdOrStr(obj["expiredTs"]), NumberStyles.Integer, CultureInfo.InvariantCulture, out long exp) ? exp : 0;

                list.Add(new ZaloGroupInvitation(grid, name, avt, total, inviterUid, inviterName, expiredTs));
            }
        }

        return list;
    }

    public static async Task JoinGroupInviteBoxAsync(
        ZaloHttpClient http, ZaloSession session, string groupId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(groupId);

        string host = GetGroupHost(session);
        JsonObject payload = new()
        {
            ["grid"] = groupId.Trim(),
            ["lang"] = session.Material.Language,
        };

        string enc = Uri.EscapeDataString(ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString()));
        string path = $"/api/group/inv-box/join?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}&params={enc}";

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync("group", host, path, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? json = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? root = StickerApis.UnwrapDecrypt(json, session.Material.SecretKey);
        int errorCode = root?["error_code"]?.GetValue<int>() ?? json?["error_code"]?.GetValue<int>() ?? 0;
        if (errorCode != 0)
        {
            throw new ZaloApiException(root?["error_message"]?.GetValue<string>() ?? $"JoinGroupInviteBox failed ({errorCode})", errorCode);
        }
    }

    public static async Task DeleteGroupInviteBoxAsync(
        ZaloHttpClient http, ZaloSession session, IReadOnlyList<string> groupIds, bool blockFutureInvites = false, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(groupIds);

        JsonArray invArr = new();
        foreach (string gid in groupIds)
        {
            if (!string.IsNullOrWhiteSpace(gid))
            {
                invArr.Add((JsonNode?)new JsonObject { ["grid"] = gid.Trim() });
            }
        }
        if (invArr.Count == 0)
        {
            return;
        }

        string host = GetGroupHost(session);
        JsonObject payload = new()
        {
            ["invitations"] = invArr.ToJsonString(),
            ["block"] = blockFutureInvites ? 1 : 0,
        };

        string enc = Uri.EscapeDataString(ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString()));
        string path = $"/api/group/inv-box/mdel-inv?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}&params={enc}";

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync("group", host, path, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? json = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? root = StickerApis.UnwrapDecrypt(json, session.Material.SecretKey);
        int errorCode = root?["error_code"]?.GetValue<int>() ?? json?["error_code"]?.GetValue<int>() ?? 0;
        if (errorCode != 0)
        {
            throw new ZaloApiException(root?["error_message"]?.GetValue<string>() ?? $"DeleteGroupInviteBox failed ({errorCode})", errorCode);
        }
    }

    public static async Task<ZaloGroupInvitation?> GetGroupInviteBoxInfoAsync(
        ZaloHttpClient http, ZaloSession session, string groupId, int mpage = 1, int mcount = 10, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(groupId);

        string host = GetGroupHost(session);
        JsonObject payload = new()
        {
            ["grId"] = groupId.Trim(),
            ["mcount"] = mcount > 0 ? mcount : 10,
            ["mpage"] = mpage > 0 ? mpage : 1,
        };

        string enc = Uri.EscapeDataString(ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString()));
        string path = $"/api/group/inv-box/inv-info?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}&params={enc}";

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync("group", host, path, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? json = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? root = StickerApis.UnwrapDecrypt(json, session.Material.SecretKey);
        int errorCode = root?["error_code"]?.GetValue<int>() ?? json?["error_code"]?.GetValue<int>() ?? 0;
        if (errorCode != 0)
        {
            throw new ZaloApiException(root?["error_message"]?.GetValue<string>() ?? $"GetGroupInviteBoxInfo failed ({errorCode})", errorCode);
        }

        JsonNode? data = root?["data"] ?? root;
        JsonNode? groupInfo = data?["groupInfo"];
        if (groupInfo is null)
        {
            return null;
        }

        string grid = ReadIdOrStr(groupInfo["groupId"]) ?? ReadIdOrStr(groupInfo["id"]) ?? groupId.Trim();
        string name = groupInfo["name"]?.GetValue<string>() ?? "";
        string? avt = groupInfo["avt"]?.GetValue<string>() ?? groupInfo["fullAvt"]?.GetValue<string>();
        int total = ReadInt(groupInfo["totalMember"]);
        JsonNode? inviter = data?["inviterInfo"];
        string inviterUid = ReadIdOrStr(inviter?["id"]) ?? "";
        string inviterName = inviter?["dName"]?.GetValue<string>() ?? inviter?["zaloName"]?.GetValue<string>() ?? "";
        long expiredTs = long.TryParse(ReadIdOrStr(data?["expiredTs"]), NumberStyles.Integer, CultureInfo.InvariantCulture, out long exp) ? exp : 0;

        return new ZaloGroupInvitation(grid, name, avt, total, inviterUid, inviterName, expiredTs);
    }

    public static async Task InviteUserToGroupsAsync(
        ZaloHttpClient http, ZaloSession session, string userId, IReadOnlyList<string> groupIds, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentNullException.ThrowIfNull(groupIds);

        JsonArray grids = new();
        foreach (string gid in groupIds)
        {
            if (!string.IsNullOrWhiteSpace(gid))
            {
                grids.Add((JsonNode?)gid.Trim());
            }
        }
        if (grids.Count == 0)
        {
            return;
        }

        string host = GetGroupHost(session);
        JsonObject payload = new()
        {
            ["grids"] = grids,
            ["member"] = userId.Trim(),
            ["memberType"] = -1,
            ["srcInteraction"] = 2,
            ["clientLang"] = session.Material.Language,
        };

        string enc = Uri.EscapeDataString(ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString()));
        string path = $"/api/group/invite/multi?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}&params={enc}";

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync("group", host, path, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? json = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? root = StickerApis.UnwrapDecrypt(json, session.Material.SecretKey);
        int errorCode = root?["error_code"]?.GetValue<int>() ?? json?["error_code"]?.GetValue<int>() ?? 0;
        if (errorCode != 0)
        {
            throw new ZaloApiException(root?["error_message"]?.GetValue<string>() ?? $"InviteUserToGroups failed ({errorCode})", errorCode);
        }
    }
}
