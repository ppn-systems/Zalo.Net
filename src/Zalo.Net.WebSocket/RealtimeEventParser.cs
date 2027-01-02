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
/// Parses realtime WebSocket undo, reaction, typing, receipt, and conversation-sync frames.
/// </summary>
internal static class RealtimeEventParser
{
    public static ZaloUndoEvent? TryParseUndo(JsonNode msg, ZaloThreadType threadType, string ownUid)
    {
        JsonNode? content = msg["content"];
        if (content is JsonValue cVal && cVal.GetValueKind() == JsonValueKind.String)
        {
            string? raw = ReadText(cVal);
            if (!string.IsNullOrWhiteSpace(raw) && raw.TrimStart().StartsWith('{'))
            {
                try { content = JsonNode.Parse(raw); } catch { return null; }
            }
        }

        if (content is not JsonObject contentObj || !contentObj.ContainsKey("deleteMsg"))
        {
            return null;
        }

        string uidFrom = ReadStr(msg["uidFrom"]) ?? "";
        string idTo = ReadStr(msg["idTo"]) ?? ReadStr(msg["toUid"]) ?? "";
        bool isSelf = uidFrom == "0" || (!string.IsNullOrEmpty(ownUid) && uidFrom == ownUid);
        string senderUid = uidFrom == "0" ? ownUid : uidFrom;
        string threadId = threadType == ZaloThreadType.Group
            ? (ReadStr(msg["threadId"]) ?? idTo)
            : (string.IsNullOrEmpty(uidFrom) || uidFrom == "0" || uidFrom == ownUid ? idTo : uidFrom);

        if (string.IsNullOrWhiteSpace(threadId))
        {
            return null;
        }

        string globalMsgId = ReadStr(contentObj["globalMsgId"]) ?? ReadStr(msg["realMsgId"]) ?? ReadStr(msg["msgId"]) ?? "";
        string cliMsgId = ReadStr(contentObj["cliMsgId"]) ?? ReadStr(msg["cliMsgId"]) ?? "";
        long? ts = ReadLong(msg["ts"]);

        return new ZaloUndoEvent(threadId, threadType, globalMsgId, cliMsgId, senderUid, isSelf, ts);
    }

    public static List<ZaloReactionEvent> ParseReactions(JsonNode? payload, bool defaultGroup, string ownUid)
    {
        List<ZaloReactionEvent> results = [];
        JsonNode? data = payload?["data"] ?? payload;
        if (data is null)
        {
            return results;
        }

        void Collect(JsonNode? arrayNode, bool isGroup)
        {
            if (arrayNode is not JsonArray arr)
            {
                return;
            }

            foreach (JsonNode? item in arr)
            {
                if (item is null)
                {
                    continue;
                }

                JsonNode? content = item["content"];
                if (content is JsonValue cv && cv.GetValueKind() == JsonValueKind.String)
                {
                    string? raw = ReadText(cv);
                    if (!string.IsNullOrWhiteSpace(raw))
                    {
                        try { content = JsonNode.Parse(raw); } catch { continue; }
                    }
                }

                if (content is not JsonObject contentObj)
                {
                    continue;
                }

                string uidFrom = ReadStr(item["uidFrom"]) ?? "";
                string idTo = ReadStr(item["idTo"]) ?? "";
                bool isSelf = uidFrom == "0" || (!string.IsNullOrEmpty(ownUid) && uidFrom == ownUid);
                string senderUid = uidFrom == "0" ? ownUid : uidFrom;
                string threadId = isGroup || uidFrom == "0" ? idTo : uidFrom;
                if (string.IsNullOrWhiteSpace(threadId))
                {
                    continue;
                }

                string targetGlobalId = "";
                string targetCliId = "";
                if (contentObj["rMsg"] is JsonArray rMsgs && rMsgs.Count > 0 && rMsgs[0] is JsonObject firstTarget)
                {
                    targetGlobalId = ReadStr(firstTarget["gMsgID"]) ?? "";
                    targetCliId = ReadStr(firstTarget["cMsgID"]) ?? "";
                }

                results.Add(new ZaloReactionEvent(
                    ThreadId: threadId,
                    ThreadType: isGroup ? ZaloThreadType.Group : ZaloThreadType.User,
                    ActionId: ReadStr(item["actionId"]) ?? "",
                    MsgId: ReadStr(item["msgId"]) ?? "",
                    CliMsgId: ReadStr(item["cliMsgId"]) ?? "",
                    TargetGlobalMsgId: targetGlobalId,
                    TargetCliMsgId: targetCliId,
                    SenderUid: senderUid,
                    ReactionIcon: ReadStr(contentObj["rIcon"]) ?? "",
                    ReactionType: (int)(ReadLong(contentObj["rType"]) ?? 0),
                    IsSelf: isSelf,
                    TimestampMs: ReadLong(item["ts"])));
            }
        }

        Collect(data["reacts"], isGroup: false);
        Collect(data["reactGroups"], isGroup: true);
        if (results.Count == 0 && data is JsonArray directArr)
        {
            Collect(directArr, defaultGroup);
        }

        return results;
    }

    public static List<ZaloReceiptEvent> ParseReceipts(JsonNode? payload, bool isGroup, string ownUid)
    {
        List<ZaloReceiptEvent> results = [];
        JsonNode? data = payload?["data"] ?? payload;
        if (data is null)
        {
            return results;
        }

        if (data["delivereds"] is JsonArray deliveredArr)
        {
            foreach (JsonNode? item in deliveredArr)
            {
                if (item is not JsonObject obj)
                {
                    continue;
                }

                List<string> uids = ReadStringArray(obj["deliveredUids"]);
                string threadId = isGroup
                    ? (ReadStr(obj["groupId"]) ?? "")
                    : (uids.Count > 0 ? uids[0] : ReadStr(obj["idTo"]) ?? "");
                if (string.IsNullOrWhiteSpace(threadId))
                {
                    continue;
                }

                bool isSelf = !string.IsNullOrEmpty(ownUid) && uids.Contains(ownUid);
                results.Add(new ZaloReceiptEvent(
                    ZaloReceiptKind.Delivered,
                    threadId,
                    isGroup ? ZaloThreadType.Group : ZaloThreadType.User,
                    ReadStr(obj["msgId"]) ?? "",
                    ReadStr(obj["realMsgId"]) ?? "",
                    uids,
                    isSelf,
                    ReadLong(obj["mSTs"])));
            }
        }

        string seenKey = isGroup ? "groupSeens" : "seens";
        if (data[seenKey] is JsonArray seenArr)
        {
            foreach (JsonNode? item in seenArr)
            {
                if (item is not JsonObject obj)
                {
                    continue;
                }

                List<string> uids = isGroup
                    ? ReadStringArray(obj["seenUids"])
                    : (ReadStr(obj["idTo"]) is { Length: > 0 } peer ? [peer] : []);
                string threadId = isGroup
                    ? (ReadStr(obj["groupId"]) ?? "")
                    : (ReadStr(obj["idTo"]) ?? "");
                if (string.IsNullOrWhiteSpace(threadId))
                {
                    continue;
                }

                bool isSelf = isGroup && !string.IsNullOrEmpty(ownUid) && uids.Contains(ownUid);
                results.Add(new ZaloReceiptEvent(
                    ZaloReceiptKind.Seen,
                    threadId,
                    isGroup ? ZaloThreadType.Group : ZaloThreadType.User,
                    ReadStr(obj["msgId"]) ?? "",
                    ReadStr(obj["realMsgId"]) ?? "",
                    uids,
                    isSelf,
                    ReadLong(obj["mSTs"])));
            }
        }

        return results;
    }

    public static ZaloTypingEvent? TryParseTyping(JsonNode? content)
    {
        if (content is null)
        {
            return null;
        }

        string? actType = ReadStr(content["act_type"]);
        string? act = ReadStr(content["act"]);
        if (actType is not ("typing" or "gtyping") && act is not ("typing" or "gtyping"))
        {
            return null;
        }

        JsonNode? d = ParseLooseObject(content["data"] ?? content);
        if (d is not JsonObject obj)
        {
            return null;
        }

        string uid = ReadStr(obj["uid"]) ?? ReadStr(obj["fromUid"]) ?? ReadStr(obj["from"]) ?? "";
        string gid = ReadStr(obj["gid"]) ?? ReadStr(obj["grid"]) ?? ReadStr(obj["groupId"]) ?? "";
        bool isGroup = !string.IsNullOrWhiteSpace(gid) && gid != "0";
        string threadId = isGroup ? gid : uid;
        if (string.IsNullOrWhiteSpace(threadId))
        {
            return null;
        }

        bool isPc = (ReadLong(obj["isPC"]) ?? 0) == 1;
        long? ts = ReadLong(obj["ts"]);
        return new ZaloTypingEvent(
            threadId,
            isGroup ? ZaloThreadType.Group : ZaloThreadType.User,
            uid,
            isPc,
            ts);
    }

    public static ZaloConversationSyncEvent? TryParseConversationSync(JsonNode? content, string ownUid)
    {
        if (content is null)
        {
            return null;
        }

        string? actType = ReadStr(content["act_type"]);
        string? act = ReadStr(content["act"]);

        if (actType == "mute")
        {
            JsonNode? d = ParseLooseObject(content["data"] ?? content);
            if (d is not JsonObject obj)
            {
                return null;
            }

            string rawId = (ReadStr(obj["toId"]) ?? ReadStr(obj["toid"]) ?? ReadStr(obj["id"]) ?? "").Trim();
            bool isGroup = (ReadLong(obj["muteType"]) ?? 1) == 2
                || rawId.StartsWith("group_", StringComparison.OrdinalIgnoreCase)
                || rawId.StartsWith('g');
            string cleanId = rawId
                .TrimStart("group_")
                .TrimStart('g')
                .TrimStart('G');
            if (string.IsNullOrWhiteSpace(cleanId) || cleanId == "0")
            {
                return null;
            }

            long duration = ReadLong(obj["duration"]) ?? -1;
            bool isMuted = act switch
            {
                "set" => duration != 0,
                "unset" => false,
                _ => (ReadLong(obj["action"]) ?? 1) == 1 && duration != 0,
            };

            return new ZaloConversationSyncEvent(
                ZaloConversationSyncKind.MuteChanged,
                cleanId,
                isGroup ? ZaloThreadType.Group : ZaloThreadType.User,
                IsActive: isMuted,
                UntilTimestampSec: isMuted ? duration : 0);
        }

        if (actType == "archived_chat")
        {
            JsonNode? d = ParseLooseObject(content["data"] ?? content);
            long? version = d is JsonObject obj ? ReadLong(obj["version"]) : null;
            return new ZaloConversationSyncEvent(
                ZaloConversationSyncKind.ArchiveChanged,
                ThreadId: "",
                ZaloThreadType.User,
                Version: version);
        }

        if (actType == "fr" && act is "pin_create" or "pin_unpin")
        {
            JsonNode? d = ParseLooseObject(content["data"] ?? content);
            if (d is not JsonObject obj)
            {
                return null;
            }

            string threadId = ReadStr(obj["conversationId"]) ?? "";
            if (string.IsNullOrWhiteSpace(threadId) || threadId == ownUid)
            {
                return null;
            }

            string? topicId = ReadStr(obj["topic"]?["id"]) ?? ReadStr(obj["topic"]?["topicId"]);
            string? actorUid = ReadStr(obj["actorId"]);
            long? version = ReadLong(obj["version"]);
            return new ZaloConversationSyncEvent(
                act == "pin_create" ? ZaloConversationSyncKind.PinCreated : ZaloConversationSyncKind.PinRemoved,
                threadId,
                ZaloThreadType.User,
                TopicId: topicId,
                ActorUid: actorUid,
                Version: version);
        }

        return null;
    }

    public static ZaloSyncControlEvent? TryParseSyncControl(JsonNode? content)
    {
        if (content is null)
        {
            return null;
        }

        string? actType = ReadStr(content["act_type"]);
        if (actType is not ("transfer_sync2" or "transfer_msg" or "syncmsgmb"))
        {
            return null;
        }

        string action = ReadStr(content["act"]) ?? "";
        JsonNode? dataNode = ParseLooseObject(content["data"]) ?? content["data"];
        string rawJson = dataNode?.ToJsonString() ?? "";

        if (dataNode is not JsonObject obj)
        {
            return new ZaloSyncControlEvent(actType, action, RawDataJson: rawJson);
        }

        string? syncId = ReadStr(obj["syncId"]);
        int? deviceStatus = (int?)(ReadLong(obj["status"]) ?? ReadLong(obj["user_action"]));
        int? batchIndex = (int?)ReadLong(obj["idx"]);
        int? batchType = (int?)ReadLong(obj["batchType"]);
        bool isLast = (ReadLong(obj["isLast"]) ?? 0) == 1
            || (obj["isLast"] is JsonValue lv && lv.TryGetValue(out bool lb) && lb);
        string? dataUrl = ReadStr(obj["msgUrl"]) ?? ReadStr(obj["url"]);
        string? tempKey = ReadStr(obj["temp_key"]);
        int? errorCode = (int?)(ReadLong(obj["err"]) ?? ReadLong(obj["errorCode"]) ?? ReadLong(obj["error_code"]));

        return new ZaloSyncControlEvent(
            actType,
            action,
            syncId,
            deviceStatus,
            batchIndex,
            batchType,
            isLast,
            dataUrl,
            tempKey,
            errorCode,
            rawJson);
    }

    public static ZaloVoipEvent? TryParseVoipControl(JsonNode? content, string ownUid, string? ownSekUid32 = null)
    {
        if (content is null || ReadStr(content["act_type"]) != "voip")
        {
            return null;
        }

        string action = ReadStr(content["act"]) ?? "";
        JsonNode? dataNode = ParseLooseObject(content["data"]) ?? content["data"];
        if (dataNode is not JsonObject obj)
        {
            return null;
        }

        string rawJson = obj.ToJsonString();
        JsonObject? media = ParseLooseObject(obj["params"]) as JsonObject;

        long callId = ReadLong(obj["callId"]) ?? ReadLong(media?["callId"]) ?? 0;
        int rawCallType = (int)(ReadLong(obj["callType"]) ?? ReadLong(media?["callType"])
            ?? ReadLong(obj["type"]) ?? ReadLong(media?["type"])
            ?? (action.StartsWith("group_", StringComparison.OrdinalIgnoreCase) ? 5L : 1L));
        ZaloCallType callType = Enum.IsDefined(typeof(ZaloCallType), rawCallType)
            ? (ZaloCallType)rawCallType
            : (action.StartsWith("group_", StringComparison.OrdinalIgnoreCase) ? ZaloCallType.GroupAudio : ZaloCallType.DirectAudio);

        string callerUid = ReadStr(obj["uidN"])
            ?? ReadStr(obj["uidFrom"])
            ?? ReadStr(obj["fromId"])
            ?? ReadStr(obj["callerId"])
            ?? ReadStr(media?["uidN"])
            ?? ReadStr(media?["uidFrom"])
            ?? ReadStr(media?["fromId"])
            ?? ReadStr(media?["callerId"])
            ?? "";
        string calleeUid = ReadStr(obj["uidTo"])
            ?? ReadStr(obj["toId"])
            ?? ReadStr(obj["calleeId"])
            ?? ReadStr(media?["uidTo"])
            ?? ReadStr(media?["toId"])
            ?? ReadStr(media?["calleeId"])
            ?? "";
        string? groupId = ReadStr(obj["groupId"]) ?? ReadStr(obj["grid"]) ?? ReadStr(media?["groupId"]);
        string? hostUid = ReadStr(obj["hostCall"]) ?? ReadStr(media?["hostCall"]);

        bool isGroup = action.StartsWith("group_", StringComparison.OrdinalIgnoreCase)
            || callType is ZaloCallType.GroupAudio or ZaloCallType.GroupVideo;
        bool MatchesOwn(string? id) => !string.IsNullOrWhiteSpace(id)
            && ((!string.IsNullOrWhiteSpace(ownUid) && id == ownUid)
                || (!string.IsNullOrWhiteSpace(ownSekUid32) && id == ownSekUid32));
        bool isSelf = MatchesOwn(callerUid) || (isGroup && string.IsNullOrEmpty(callerUid) && MatchesOwn(hostUid));

        string? sessionId = ReadStr(media?["sessId"]) ?? ReadStr(media?["session"]) ?? ReadStr(media?["session_id"])
            ?? ReadStr(obj["sessId"]) ?? ReadStr(obj["session"]);
        string? rtp = ReadStr(media?["rtpIP"]) ?? ReadStr(media?["rtpAddress"]) ?? ReadStr(obj["rtpAddress"]);
        string? rtcp = ReadStr(media?["rtcpIP"]) ?? ReadStr(media?["rtcpAddress"]) ?? ReadStr(obj["rtcpAddress"]);
        string? codec = (media?["codec"] ?? obj["codec"]) is { } cNode ? (ReadStr(cNode) ?? cNode.ToJsonString()) : null;
        string? extendData = ReadStr(media?["extendData"]) ?? ReadStr(obj["extendData"]);
        long? ts = ReadLong(obj["ts"]) ?? ReadLong(media?["ts"]);

        return new ZaloVoipEvent(
            action,
            callId,
            callType,
            callerUid,
            calleeUid,
            groupId,
            hostUid,
            isSelf,
            sessionId,
            rtp,
            rtcp,
            codec,
            extendData,
            ts,
            rawJson);
    }

    public static string? ExtractUid32FromSek(string? zpwSek)
    {
        if (string.IsNullOrWhiteSpace(zpwSek))
        {
            return null;
        }
        int firstDot = zpwSek.IndexOf('.', StringComparison.Ordinal);
        if (firstDot < 0)
        {
            return null;
        }
        int secondDot = zpwSek.IndexOf('.', firstDot + 1);
        string seg = (secondDot < 0 ? zpwSek[(firstDot + 1)..] : zpwSek[(firstDot + 1)..secondDot]).Trim();
        return seg.Length > 0 ? seg : null;
    }

    private static string TrimStart(this string value, string prefix)
        => value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? value[prefix.Length..] : value;

    private static JsonNode? ParseLooseObject(JsonNode? node)
    {
        if (node is null)
        {
            return null;
        }
        if (node is JsonObject)
        {
            return node;
        }
        if (node is JsonValue val && val.GetValueKind() == JsonValueKind.String)
        {
            string? raw = ReadText(val)?.Trim();
            if (string.IsNullOrEmpty(raw))
            {
                return null;
            }
            string json = raw.StartsWith('{') ? raw : $"{{{raw}}}";
            try { return JsonNode.Parse(json); } catch { return null; }
        }
        return null;
    }

    private static List<string> ReadStringArray(JsonNode? node)
    {
        List<string> list = [];
        if (node is JsonArray arr)
        {
            foreach (JsonNode? item in arr)
            {
                if (ReadStr(item) is { Length: > 0 } s)
                {
                    list.Add(s);
                }
            }
        }
        return list;
    }

    private static string? ReadStr(JsonNode? node)
    {
        if (node is null)
        {
            return null;
        }
        if (node is JsonValue val)
        {
            return ReadText(val);
        }
        return null;
    }

    private static long? ReadLong(JsonNode? node)
    {
        if (node is not JsonValue val)
        {
            return null;
        }
        if (val.TryGetValue(out long l))
        {
            return l;
        }
        if (val.TryGetValue(out int i))
        {
            return i;
        }
        if (val.TryGetValue(out string? s) && long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed))
        {
            return parsed;
        }
        return null;
    }

    private static string? ReadText(JsonValue value)
    {
        try
        {
            return value.ToString();
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }
}
