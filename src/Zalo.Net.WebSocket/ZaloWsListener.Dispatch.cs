// Copyright (c) 2026 PPN Corporation. All rights reserved.
// Licensed under the Apache License, Version 2.0.

using System;
using System.Collections.Generic;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Zalo.Net.Auth;
using Zalo.Net.Contracts;
using Zalo.Net.Cryptography;

namespace Zalo.Net.WebSocket;

public sealed partial class ZaloWsListener
{
    internal Task DispatchFrameAsync(byte[] frameBytes, CipherState state, CancellationToken ct) =>
        this.DispatchFrameInternalAsync(null, frameBytes, frameBytes.Length, state, ct);

    private async Task<DisconnectReason?> DispatchFrameInternalAsync(
        ClientWebSocket? ws, byte[] frameBytes, int length, CipherState state, CancellationToken ct)
    {
        (_, int cmd, byte subCmd) = WsFrameCodec.ParseHeader(frameBytes.AsSpan(0, length));
        ReadOnlyMemory<byte> body = new(frameBytes, 4, length - 4);

        if (Environment.GetEnvironmentVariable("ZALO_WS_DEBUG") == "1")
        {
            await Console.Error.WriteLineAsync($"[ws-debug] khung vào cmd={cmd} sub={subCmd} dài={body.Length}").ConfigureAwait(false);
        }

        if (!_pendingWsRequests.IsEmpty)
        {
            await this.TryResolvePendingRequestAsync((ushort)cmd, body, state, ct).ConfigureAwait(false);
        }

        switch (cmd)
        {
            case 1:
                {
                    state.Key = await ExtractCipherKeyAsync(body).ConfigureAwait(false);
                    state.KeyBytes = state.Key is not null ? Convert.FromBase64String(state.Key) : null;

                    JsonNode? authEnvelope = null;
                    try
                    {
                        if (body.Length > 0)
                        {
                            authEnvelope = JsonNode.Parse(Encoding.UTF8.GetString(body.Span));
                        }
                    }
                    catch { /* non-json key frame */ }

                    JsonNode? authPayload = authEnvelope;
                    if (authEnvelope?["data"] is not null)
                    {
                        try
                        {
                            authPayload = await WsFrameCodec.DecodeFrameBodyAsync(body, state.KeyBytes, ct).ConfigureAwait(false);
                        }
                        catch { /* keep outer envelope */ }
                    }

                    int? authErr = TryGetInt(authPayload?["error_code"]) ?? TryGetInt(authEnvelope?["error_code"]);
                    if (authErr is 102 or -102 or 600 or 2 or 4 or -101)
                    {
                        return DisconnectReason.SessionExpired;
                    }
                    if (authErr == 3000)
                    {
                        return DisconnectReason.Duplicate;
                    }

                    if ((authErr is null or 0) && ws is { State: WebSocketState.Open })
                    {
                        await this.PullAuthQueuesAsync(ws, authPayload, state, ct).ConfigureAwait(false);
                    }
                    break;
                }

            case 533:
                {
                    try
                    {
                        if (state.KeyBytes == null && state.Key != null)
                        {
                            state.KeyBytes = Convert.FromBase64String(state.Key);
                        }

                        JsonNode? payload = await WsFrameCodec.DecodeFrameBodyAsync(body, state.KeyBytes, ct).ConfigureAwait(false);
                        JsonNode? data = payload?["data"] ?? payload;
                        if (ws is { State: WebSocketState.Open } && data?["queueId"] is { } qid && data?["ids"] is { } ids)
                        {
                            int reqId = Interlocked.Increment(ref state.ReqSeq);
                            string reqJson = $"{{\"queueId\":{qid.ToJsonString()},\"reqId\":\"req_{reqId}\",\"ids\":{ids.ToJsonString()}}}";
                            byte[] reqFrame = BuildFrame(570, 1, Encoding.UTF8.GetBytes(reqJson));
                            await ws.SendAsync(reqFrame, WebSocketMessageType.Binary, endOfMessage: true, ct).ConfigureAwait(false);
                        }
                    }
                    catch (Exception ex)
                    {
                        if (ZaloDiagnosticsEvents.Source.IsEnabled(ZaloDiagnosticsEvents.WebSocket.FrameError))
                        {
                            ZaloDiagnosticsEvents.Write(ZaloDiagnosticsEvents.WebSocket.FrameError, new { Cmd = cmd, SubCmd = subCmd, Error = ex.Message });
                        }
                    }
                    break;
                }

            case 501:
            case 510:
            case 513:
            case 514:
            case 515:
            case 534:
            case 551:
            case 570:
                await this.DecodeAndDispatchMessagesAsync(ws, cmd, subCmd, body, state, ZaloThreadType.User, pullQueueCmd: 510, ct).ConfigureAwait(false);
                break;

            case 521:
            case 511:
            case 517:
            case 518:
                await this.DecodeAndDispatchMessagesAsync(ws, cmd, subCmd, body, state, ZaloThreadType.Group, pullQueueCmd: 511, ct).ConfigureAwait(false);
                break;

            case 601:
            case 602:
            case 603:
            case 604:
                try
                {
                    JsonNode? payload = await WsFrameCodec.DecodeFrameBodyAsync(body, state.Key, ct).ConfigureAwait(false);
                    this.DispatchControls(payload, cmd, subCmd);
                    if (ws is { State: WebSocketState.Open } && cmd == 603)
                    {
                        await this.PullNextQueuePageIfNeededAsync(ws, (ushort)cmd, subCmd, payload, state, ct).ConfigureAwait(false);
                    }
                }
                catch (Exception ex)
                {
                    if (ZaloDiagnosticsEvents.Source.IsEnabled(ZaloDiagnosticsEvents.WebSocket.FrameError))
                    {
                        ZaloDiagnosticsEvents.Write(ZaloDiagnosticsEvents.WebSocket.FrameError, new { Cmd = cmd, SubCmd = subCmd, Error = ex.Message });
                    }
                }
                break;

            case 610:
            case 611:
            case 612:
                try
                {
                    JsonNode? payload = await WsFrameCodec.DecodeFrameBodyAsync(body, state.Key, ct).ConfigureAwait(false);
                    if (this.OnReactionEvent is { } onReaction)
                    {
                        foreach (ZaloReactionEvent reaction in RealtimeEventParser.ParseReactions(payload, cmd == 611, _session.Uid))
                        {
                            try
                            {
                                onReaction(reaction);
                            }
                            catch (Exception ex)
                            {
                                WriteControlError(cmd, subCmd, ex.GetType().Name);
                            }
                        }
                    }
                    if (ws is { State: WebSocketState.Open } && cmd is 610 or 611)
                    {
                        await this.PullNextQueuePageIfNeededAsync(ws, (ushort)cmd, subCmd, payload, state, ct).ConfigureAwait(false);
                    }
                }
                catch (Exception ex)
                {
                    WriteControlError(cmd, subCmd, ex.GetType().Name);
                }
                break;

            case 502:
            case 522:
                try
                {
                    JsonNode? payload = await WsFrameCodec.DecodeFrameBodyAsync(body, state.Key, ct).ConfigureAwait(false);
                    if (this.OnReceiptEvent is { } onReceipt)
                    {
                        foreach (ZaloReceiptEvent receipt in RealtimeEventParser.ParseReceipts(payload, cmd == 522, _session.Uid))
                        {
                            try
                            {
                                onReceipt(receipt);
                            }
                            catch (Exception ex)
                            {
                                WriteControlError(cmd, subCmd, ex.GetType().Name);
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    WriteControlError(cmd, subCmd, ex.GetType().Name);
                }
                break;

            default:
                break;
        }

        return null;
    }

    private async Task DecodeAndDispatchMessagesAsync(
        ClientWebSocket? ws,
        int cmd,
        byte subCmd,
        ReadOnlyMemory<byte> body,
        CipherState state,
        ZaloThreadType threadType,
        int pullQueueCmd,
        CancellationToken ct)
    {
        try
        {
            if (state.KeyBytes == null && state.Key != null)
            {
                state.KeyBytes = Convert.FromBase64String(state.Key);
            }

            JsonNode? payload = await WsFrameCodec.DecodeFrameBodyAsync(body, state.KeyBytes, ct).ConfigureAwait(false);
            if (Environment.GetEnvironmentVariable("ZALO_WS_DEBUG") == "1")
            {
                string dump = payload?.ToJsonString() ?? "(null)";
                await Console.Error.WriteLineAsync($"[ws-debug] cmd={cmd} payload={dump[..Math.Min(600, dump.Length)]}").ConfigureAwait(false);
            }
            if (ZaloDiagnosticsEvents.Source.IsEnabled(ZaloDiagnosticsEvents.WebSocket.FrameDecoded))
            {
                ZaloDiagnosticsEvents.Write(ZaloDiagnosticsEvents.WebSocket.FrameDecoded, new { Cmd = cmd, SubCmd = subCmd, FrameLength = body.Length });
            }
            this.DispatchMessages(payload, threadType);
            if (ws is { State: WebSocketState.Open } && cmd == pullQueueCmd)
            {
                await this.PullNextQueuePageIfNeededAsync(ws, (ushort)cmd, subCmd, payload, state, ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            if (Environment.GetEnvironmentVariable("ZALO_WS_DEBUG") == "1")
            {
                await Console.Error.WriteLineAsync($"[ws-debug] LỖI giải mã cmd={cmd} sub={subCmd}: {ex.GetType().Name}: {ex.Message}").ConfigureAwait(false);
            }
            if (ZaloDiagnosticsEvents.Source.IsEnabled(ZaloDiagnosticsEvents.WebSocket.FrameError))
            {
                ZaloDiagnosticsEvents.Write(ZaloDiagnosticsEvents.WebSocket.FrameError, new { Cmd = cmd, SubCmd = subCmd, Error = ex.Message });
            }
        }
    }

    private async Task PullAuthQueuesAsync(ClientWebSocket ws, JsonNode? authPayload, CipherState state, CancellationToken ct)
    {
        JsonNode? data = authPayload?["data"] ?? authPayload;
        if (data is null)
        {
            return;
        }

        HashSet<(ushort Cmd, byte Sub)> queues = [];
        static void Collect(JsonArray? arr, HashSet<(ushort Cmd, byte Sub)> target)
        {
            if (arr is null)
            {
                return;
            }
            foreach (JsonNode? item in arr)
            {
                string? raw = GetStringOrValue(item);
                if (string.IsNullOrWhiteSpace(raw))
                {
                    continue;
                }
                int sep = raw.IndexOf('_', StringComparison.Ordinal);
                if (sep <= 0 || sep >= raw.Length - 1)
                {
                    continue;
                }
                if (ushort.TryParse(raw.AsSpan(0, sep), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out ushort qCmd)
                    && byte.TryParse(raw.AsSpan(sep + 1), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out byte qSub))
                {
                    _ = target.Add((qCmd, qSub));
                }
            }
        }

        Collect(data["ctrl_qCmds"] as JsonArray, queues);
        Collect(data["qCmds"] as JsonArray, queues);

        foreach ((ushort qCmd, byte qSub) in queues)
        {
            if (ws.State != WebSocketState.Open)
            {
                break;
            }
            int reqId = Interlocked.Increment(ref state.ReqSeq);
            string lastIdJson = qCmd == 603 ? "1" : "null";
            string bodyJson = $"{{\"first\":true,\"reqId\":\"req_{reqId}\",\"lastId\":{lastIdJson},\"preIds\":[]}}";
            byte[] frame = BuildFrame(qCmd, qSub, Encoding.UTF8.GetBytes(bodyJson));
            await ws.SendAsync(frame, WebSocketMessageType.Binary, endOfMessage: true, ct).ConfigureAwait(false);
        }
    }

    private async Task PullNextQueuePageIfNeededAsync(
        ClientWebSocket ws, ushort cmd, byte subCmd, JsonNode? payload, CipherState state, CancellationToken ct)
    {
        JsonNode? data = payload?["data"] ?? payload;
        if (data is null)
        {
            return;
        }

        int more = TryGetInt(data["more"]) ?? 0;
        if (more != 1)
        {
            _ = state.QueueCursors.Remove((cmd, subCmd));
            return;
        }

        JsonNode? cursorNode = data["maxId"] ?? data["lastId"];
        string? cursor = cursorNode?.ToJsonString();
        if (string.IsNullOrWhiteSpace(cursor) || cursor == "null")
        {
            return;
        }

        (string? prevCursor, int pages) = state.QueueCursors.GetValueOrDefault((cmd, subCmd));
        if (string.Equals(prevCursor, cursor, StringComparison.Ordinal) || pages >= 10)
        {
            return;
        }

        state.QueueCursors[(cmd, subCmd)] = (cursor, pages + 1);
        int reqId = Interlocked.Increment(ref state.ReqSeq);
        string bodyJson = $"{{\"first\":false,\"reqId\":\"req_{reqId}\",\"lastId\":{cursor},\"preIds\":[]}}";
        byte[] frame = BuildFrame(cmd, subCmd, Encoding.UTF8.GetBytes(bodyJson));
        await ws.SendAsync(frame, WebSocketMessageType.Binary, endOfMessage: true, ct).ConfigureAwait(false);
    }

    private static int? TryGetInt(JsonNode? node)
    {
        if (node is not JsonValue val)
        {
            return null;
        }
        if (val.TryGetValue(out int i))
        {
            return i;
        }
        if (val.TryGetValue(out long l) && l is >= int.MinValue and <= int.MaxValue)
        {
            return (int)l;
        }
        if (val.TryGetValue(out string? s) && int.TryParse(s, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int parsed))
        {
            return parsed;
        }
        return null;
    }

    private static string? GetStringSafe(JsonNode? node)
    {
        if (node is null)
        {
            return null;
        }
        if (node is JsonValue val)
        {
            return val.ToString();
        }
        return node.GetValue<string>();
    }

    private void DispatchControls(JsonNode? payload, int cmd, byte subCmd)
    {
        if (payload is null)
        {
            return;
        }
        JsonNode? data = payload["data"];
        void DispatchArray(JsonArray? arr)
        {
            if (arr is null)
            {
                return;
            }
            foreach (JsonNode? control in arr)
            {
                try
                {
                    this.DispatchControl(control, cmd, subCmd);
                }
                catch (Exception ex)
                {
                    // Only the type: the message of a subscriber's exception could name a person.
                    WriteControlError(cmd, subCmd, ex.GetType().Name);
                }
            }
        }

        DispatchArray(data?["controls"] as JsonArray);
        DispatchArray(data?["actions"] as JsonArray);
    }

    private void DispatchControl(JsonNode? control, int cmd, byte subCmd)
    {
        JsonNode? content = control?["content"] ?? control;
        string? actType = GetStringSafe(content?["act_type"]);
        string? act = GetStringSafe(content?["act"]);

        switch (actType)
        {
            case "file_done":
            case "voice_aac_success":
                RegisterFileDone(content);
                break;

            case "fr" when act is "pin_create" or "pin_unpin":
                if (this.OnConversationSyncEvent is { } onPinSync
                    && RealtimeEventParser.TryParseConversationSync(content, _session.Uid) is { } pinSync)
                {
                    onPinSync(pinSync);
                }
                break;

            case "fr" when this.OnFriendEvent is { } onFriendEvent
                && FriendControlParser.KindOf(act) is { } kind:
                if (FriendControlParser.Parse(control!, kind, _session.Uid) is { } friendEvent)
                {
                    onFriendEvent(friendEvent);
                }
                else
                {
                    WriteControlError(cmd, subCmd, "The friend event names no other person.");
                }
                break;

            case "group" when this.OnGroupEvent is { } onGroupEvent:
                if (GroupControlParser.Parse(control!) is { } groupEvent)
                {
                    onGroupEvent(groupEvent);
                }
                break;

            case "typing":
            case "gtyping":
                if (this.OnTypingEvent is { } onTyping
                    && RealtimeEventParser.TryParseTyping(content) is { } typingEvent)
                {
                    onTyping(typingEvent);
                }
                break;

            case "mute":
            case "archived_chat":
                if (this.OnConversationSyncEvent is { } onSync
                    && RealtimeEventParser.TryParseConversationSync(content, _session.Uid) is { } syncEvent)
                {
                    onSync(syncEvent);
                }
                break;

            case "transfer_sync2":
            case "transfer_msg":
            case "syncmsgmb":
                if (this.OnSyncEvent is { } onSyncCtrl
                    && RealtimeEventParser.TryParseSyncControl(content) is { } syncCtrl)
                {
                    onSyncCtrl(syncCtrl);
                }
                break;

            case "voip":
                if (this.OnVoipEvent is { } onVoip)
                {
                    string? sekUid32 = RealtimeEventParser.ExtractUid32FromSek(CookieStore.ForMaterial(_session.Material).GetEffectiveZpwSek());
                    if (RealtimeEventParser.TryParseVoipControl(content, _session.Uid, sekUid32) is { } voipEvt)
                    {
                        onVoip(voipEvt);
                    }
                }
                break;

            default:
                if (act is "typing" or "gtyping"
                    && this.OnTypingEvent is { } onActionTyping
                    && RealtimeEventParser.TryParseTyping(content) is { } actionTypingEvent)
                {
                    onActionTyping(actionTypingEvent);
                }
                break;
        }
    }

    private static void WriteControlError(int cmd, byte subCmd, string error)
    {
        if (ZaloDiagnosticsEvents.Source.IsEnabled(ZaloDiagnosticsEvents.WebSocket.FrameError))
        {
            ZaloDiagnosticsEvents.Write(ZaloDiagnosticsEvents.WebSocket.FrameError, new { Cmd = cmd, SubCmd = subCmd, Error = error });
        }
    }

    private static void RegisterFileDone(JsonNode? content)
    {
        string? fileId = GetStringSafe(content?["fileId"])
                      ?? GetStringSafe(content?["file_id"])
                      ?? GetStringSafe(content?["data"]?["fileId"]);

        JsonNode? data = content?["data"];
        string? fileUrl = GetStringSafe(data?["6"])
                       ?? GetStringSafe(data?["aac"])
                       ?? GetStringSafe(data?["m4a"])
                       ?? GetStringSafe(data?["m4aUrl"])
                       ?? GetStringSafe(data?["5"])
                       ?? GetStringSafe(data?["amr"])
                       ?? GetStringSafe(data?["voiceUrl"])
                       ?? GetStringSafe(data?["url"])
                       ?? GetStringSafe(content?["fileUrl"])
                       ?? GetStringSafe(content?["url"]);

        if (!string.IsNullOrEmpty(fileId) && !string.IsNullOrEmpty(fileUrl))
        {
            if (ZaloDiagnosticsEvents.Source.IsEnabled(ZaloDiagnosticsEvents.Internal.Information))
            {
                ZaloDiagnosticsEvents.Write(ZaloDiagnosticsEvents.Internal.Information, new { FileId = fileId, FileUrl = fileUrl });
            }
            ZaloFileDoneRegistry.Set(fileId, fileUrl);
        }
    }

    private static Task<string?> ExtractCipherKeyAsync(ReadOnlyMemory<byte> body)
    {
        if (body.Length == 0)
        {
            return Task.FromResult<string?>(null);
        }
        string text = Encoding.UTF8.GetString(body.Span);
        try
        {
            JsonNode? node = JsonNode.Parse(text);
            string? key = node?["key"]?.GetValue<string>()
                ?? node?["cipherKey"]?.GetValue<string>();
            return Task.FromResult(key);
        }
        catch { return Task.FromResult<string?>(text.Trim()); }
    }

    private void DispatchMessages(JsonNode? payload, ZaloThreadType threadType)
    {
        if (payload is null)
        {
            return;
        }

        JsonNode? data = payload["data"] ?? payload;
        bool dispatchedAny = false;

        if (data?["msgs"] is JsonArray userMsgs)
        {
            dispatchedAny = true;
            foreach (JsonNode? msg in userMsgs)
            {
                if (msg is null)
                {
                    continue;
                }
                ZaloMessageEvent? evt = this.ParseMessageEvent(msg, ZaloThreadType.User);
                if (evt is not null)
                {
                    _onMessage(evt);
                }
                this.TryDispatchUndo(msg, ZaloThreadType.User);
            }
        }

        if (data?["groupMsgs"] is JsonArray groupMsgs)
        {
            dispatchedAny = true;
            foreach (JsonNode? msg in groupMsgs)
            {
                if (msg is null)
                {
                    continue;
                }
                ZaloMessageEvent? evt = this.ParseMessageEvent(msg, ZaloThreadType.Group);
                if (evt is not null)
                {
                    _onMessage(evt);
                }
                this.TryDispatchUndo(msg, ZaloThreadType.Group);
            }
        }

        if (!dispatchedAny && data is JsonObject)
        {
            ZaloMessageEvent? single = this.ParseMessageEvent(data, threadType);
            if (single is not null)
            {
                _onMessage(single);
            }
            this.TryDispatchUndo(data, threadType);
        }
    }

    private void TryDispatchUndo(JsonNode msg, ZaloThreadType threadType)
    {
        if (this.OnMessageUndone is { } onUndone
            && RealtimeEventParser.TryParseUndo(msg, threadType, _session.Uid) is { } undoEvt)
        {
            try
            {
                onUndone(undoEvt);
            }
            catch (Exception ex)
            {
                WriteControlError(0, 0, ex.GetType().Name);
            }
        }
    }

    private ZaloMessageEvent? ParseMessageEvent(JsonNode msg, ZaloThreadType threadType)
    {
        string? msgId = GetStringOrValue(msg["msgId"]);
        string? cliMsgId = GetStringOrValue(msg["cliMsgId"]);
        if (string.IsNullOrEmpty(msgId))
        {
            return null;
        }

        string uidFrom = msg["uidFrom"]?.GetValue<string>() ?? "";
        string idTo = msg["idTo"]?.GetValue<string>() ?? msg["toUid"]?.GetValue<string>() ?? "";

        string threadId = threadType == ZaloThreadType.Group
            ? (msg["threadId"]?.GetValue<string>() ?? idTo)
            : (string.IsNullOrEmpty(uidFrom) || uidFrom == "0" || uidFrom == _session.Uid ? idTo : uidFrom);

        bool isSelf = ParseIsSelf(msg["isSelf"], uidFrom, _session.Uid);

        string msgType = msg["msgType"]?.GetValue<string>() ?? "";
        JsonNode? content = msg["content"];
        List<ZaloAttachment>? attachments = null;

        if (content is JsonObject contentObj &&
            (msgType == "chat.photo" || msgType == "chat.gif" || msgType == "chat.video.msg" || msgType == "share.file" || msgType == "chat.voice"))
        {
            string? url = contentObj["href"]?.GetValue<string>() ?? contentObj["url"]?.GetValue<string>() ?? contentObj["thumb"]?.GetValue<string>();
            if (!string.IsNullOrEmpty(url))
            {
                string fileName = contentObj["title"]?.GetValue<string>() ?? contentObj["description"]?.GetValue<string>() ?? "attachment";
                attachments = [new ZaloAttachment(url, fileName, msgType)];
            }
        }

        List<string>? mentionedUids = null;
        bool isMentionAll = false;
        JsonNode? mentionsNode = msg["mentions"] ?? msg["meta"]?["mentionsList"];
        if (mentionsNode is JsonArray mentionsArr && mentionsArr.Count > 0)
        {
            mentionedUids = new List<string>(mentionsArr.Count);
            foreach (JsonNode? m in mentionsArr)
            {
                string? mUid = GetStringOrValue(m?["uid"]);
                if (!string.IsNullOrWhiteSpace(mUid))
                {
                    if (mUid == ZaloConstants.Protocol.MentionAllUid)
                    {
                        isMentionAll = true;
                    }
                    if (!mentionedUids.Contains(mUid))
                    {
                        mentionedUids.Add(mUid);
                    }
                }
            }
        }

        return new ZaloMessageEvent(
            MsgId: msgId,
            CliMsgId: cliMsgId ?? "",
            MsgType: msgType,
            UidFrom: uidFrom,
            IdTo: idTo,
            DisplayName: msg["dName"]?.GetValue<string>() ?? "",
            ThreadId: threadId,
            ThreadType: threadType,
            TimestampMs: GetStringOrValue(msg["ts"]) ?? "",
            Content: content,
            Attachments: attachments,
            IsSelf: isSelf,
            RawJson: msg.ToJsonString(),
            MentionedUids: mentionedUids,
            IsMentionAll: isMentionAll);
    }
}
