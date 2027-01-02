// Copyright (c) 2026 PPN Corporation. All rights reserved.
// Licensed under the Apache License, Version 2.0.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Zalo.Net.Contracts;

namespace Zalo.Net.WebSocket;

/// <summary>
/// Parses <c>act_type == "group"</c> control items from WebSocket frames (<c>cmd 601..604</c>).
/// </summary>
internal static class GroupControlParser
{
    public static ZaloGroupEvent? Parse(JsonNode control)
    {
        JsonNode? content = UnwrapObject(control["content"]);
        if (content is null)
        {
            return null;
        }

        string? act = ReadString(content["act"])?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(act) || act == "join_reject")
        {
            return null;
        }

        JsonNode? data = UnwrapObject(content["data"]) ?? content;
        string rawGid = ReadId(data["groupId"] ?? data["group_id"] ?? data["grid"]);
        string groupId = CleanGroupId(rawGid);
        if (string.IsNullOrEmpty(groupId) || groupId == "0")
        {
            return null;
        }

        string sourceId = ReadId(data["sourceId"] ?? data["source_id"]);
        if (sourceId == "0")
        {
            sourceId = string.Empty;
        }

        string groupName = ReadString(data["groupName"] ?? data["group_name"])?.Trim() ?? string.Empty;

        JsonNode? extra = UnwrapObject(data["extraData"] ?? data["extra_data"] ?? content["extraData"] ?? content["extra_data"]);
        bool hasFeatureId = extra is not null && (extra["featureId"] ?? extra["feature_id"]) is not null;
        bool hasPrjName = extra is not null && (extra["prjName"] ?? extra["prj_name"]) is not null;

        bool isDisbanded = act is "destroy" or "disband"
            || (act == "leave" && hasPrjName && !hasFeatureId);

        ZaloGroupEventKind kind = isDisbanded
            ? ZaloGroupEventKind.Disband
            : act switch
            {
                "join" => ZaloGroupEventKind.Join,
                "leave" => ZaloGroupEventKind.Leave,
                "remove_member" => ZaloGroupEventKind.RemoveMember,
                "block_member" => ZaloGroupEventKind.BlockMember,
                "add_admin" => ZaloGroupEventKind.AddAdmin,
                "remove_admin" => ZaloGroupEventKind.RemoveAdmin,
                "update" or "update_setting" => ZaloGroupEventKind.UpdateInfo,
                "update_avatar" => ZaloGroupEventKind.UpdateAvatar,
                "new_link" => ZaloGroupEventKind.NewLink,
                _ => ZaloGroupEventKind.Other,
            };

        string groupAvatarUrl = PickAvatar(data)
            ?? (extra is not null ? PickAvatar(extra) : null)
            ?? string.Empty;

        List<ZaloGroupEventMember>? members = null;
        if ((data["updateMembers"] ?? data["update_members"]) is JsonArray arr && arr.Count > 0)
        {
            members = new List<ZaloGroupEventMember>(arr.Count);
            foreach (JsonNode? m in arr)
            {
                if (m is null)
                {
                    continue;
                }

                string mId = ReadId(m["id"] ?? m["uid"]);
                string mName = ReadString(m["dName"] ?? m["displayName"] ?? m["zaloName"] ?? m["name"])?.Trim() ?? string.Empty;
                string mAvt = ReadString(m["avatar"] ?? m["avt"])?.Trim() ?? string.Empty;
                if (!string.IsNullOrEmpty(mId) || !string.IsNullOrEmpty(mName))
                {
                    members.Add(new ZaloGroupEventMember(mId, mName, mAvt));
                }
            }
        }

        long rawTs = ReadLong(data["time"] ?? data["ts"] ?? data["createdTime"] ?? content["time"] ?? control["time"] ?? control["ts"]);
        long tsMs = rawTs is > 0 and < 10_000_000_000L ? rawTs * 1000L : Math.Max(0, rawTs);

        return new ZaloGroupEvent(
            Kind: kind,
            Action: act,
            GroupId: groupId,
            SourceId: sourceId,
            GroupName: groupName,
            GroupAvatarUrl: groupAvatarUrl,
            UpdatedMembers: members,
            IsDisbanded: isDisbanded,
            TimestampMs: tsMs);
    }

    private static string? PickAvatar(JsonNode node)
    {
        string? url = ReadString(node["fullAvt"] ?? node["full_avt"] ?? node["avt"] ?? node["avatar"] ?? node["groupAvatar"])?.Trim();
        if (string.IsNullOrEmpty(url) || url.EndsWith("/default", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        return url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            ? url
            : null;
    }

    private static JsonNode? UnwrapObject(JsonNode? node)
    {
        if (node is JsonObject obj)
        {
            return obj;
        }
        if (node is JsonValue val && val.TryGetValue(out string? raw) && !string.IsNullOrWhiteSpace(raw) && raw.TrimStart().StartsWith('{'))
        {
            try
            {
                return JsonNode.Parse(raw.Trim()) as JsonObject;
            }
            catch
            {
                return null;
            }
        }
        return null;
    }

    private static string CleanGroupId(string raw)
    {
        string s = raw.Trim();
        if (s.StartsWith("group/", StringComparison.OrdinalIgnoreCase) || s.StartsWith("group_", StringComparison.OrdinalIgnoreCase))
        {
            s = s[6..];
        }
        else if (s.StartsWith("g_", StringComparison.OrdinalIgnoreCase))
        {
            s = s[2..];
        }
        else if (s.Length > 1 && (s[0] == 'g' || s[0] == 'G') && char.IsDigit(s[1]))
        {
            s = s[1..];
        }
        return s.Trim();
    }

    private static string? ReadString(JsonNode? node)
        => node is JsonValue val && val.TryGetValue(out string? s) ? s : null;

    private static string ReadId(JsonNode? node)
    {
        if (node is not JsonValue val)
        {
            return string.Empty;
        }
        if (val.TryGetValue(out string? s))
        {
            return s.Trim();
        }
        return val.GetValueKind() == JsonValueKind.Number ? val.ToString() : string.Empty;
    }

    private static long ReadLong(JsonNode? node)
    {
        if (node is not JsonValue val)
        {
            return 0;
        }
        if (val.TryGetValue(out long l))
        {
            return l;
        }
        if (val.TryGetValue(out string? s) && long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed))
        {
            return parsed;
        }
        return 0;
    }
}
