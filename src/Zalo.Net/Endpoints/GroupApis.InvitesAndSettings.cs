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

internal static partial class GroupApis
{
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
        JsonNode? root = EndpointSupport.UnwrapDecrypt(json, session.Material.SecretKey);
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
        JsonNode? root = EndpointSupport.UnwrapDecrypt(json, session.Material.SecretKey);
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
        JsonNode? root = EndpointSupport.UnwrapDecrypt(json, session.Material.SecretKey);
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
        JsonNode? root = EndpointSupport.UnwrapDecrypt(json, session.Material.SecretKey);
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
        JsonNode? root = EndpointSupport.UnwrapDecrypt(json, session.Material.SecretKey);
        int errorCode = root?["error_code"]?.GetValue<int>() ?? json?["error_code"]?.GetValue<int>() ?? 0;
        if (errorCode != 0)
        {
            throw new ZaloApiException(root?["error_message"]?.GetValue<string>() ?? $"InviteUserToGroups failed ({errorCode})", errorCode);
        }
    }
}
