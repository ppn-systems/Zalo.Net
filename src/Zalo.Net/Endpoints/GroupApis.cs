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

internal static partial class GroupApis
{
    private static string GetGroupHost(ZaloSession session)
        => EndpointSupport.GetHost(session, "group", ZaloConstants.Hosts.Group);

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
        => EndpointSupport.DecryptDataNode(session, node);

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
}
