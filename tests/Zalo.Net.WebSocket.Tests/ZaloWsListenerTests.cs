// Copyright (c) 2026 PPN Corporation. All rights reserved.
// Licensed under the Apache License, Version 2.0.

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Zalo.Net.Contracts;
using Zalo.Net.Cryptography;

namespace Zalo.Net.WebSocket.Tests;

public sealed class ZaloWsListenerTests
{
    [Fact]
    public async Task Cmd501Frame_RaisesMessageEvent_WithCorrectFields()
    {
        List<ZaloMessageEvent> events = [];
        ZaloSession session = MakeSession();
        ZaloWsListener listener = new(session, events.Add, _ => { });

        const string innerJson = """
            {"data":{"msgs":[{"msgId":"9007199254740993","cliMsgId":"9007199254740994",
             "msgType":"webchat","uidFrom":"111","idTo":"222","dName":"Alice",
             "ts":"1700000000000","content":"hello","isSelf":0}]}}
            """;
        byte[] frame = BuildFrame(cmd: 501, subCmd: 0, bodyJson: innerJson, encrypt: 0, keyBytes: null);
        await InvokeDispatch(listener, frame);

        _ = Assert.Single(events);
        ZaloMessageEvent e = events[0];
        Assert.Equal("9007199254740993", e.MsgId);
        Assert.Equal("9007199254740994", e.CliMsgId);
        Assert.Equal("111", e.UidFrom);
        Assert.Equal("Alice", e.DisplayName);
        Assert.False(e.IsSelf);
        Assert.Equal(ZaloThreadType.User, e.ThreadType);
    }

    [Fact]
    public async Task Cmd501Frame_IsSelf_True_WhenValueIs1()
    {
        List<ZaloMessageEvent> events = [];
        ZaloWsListener listener = new(MakeSession(), events.Add, _ => { });

        const string innerJson = """{"data":{"msgs":[{"msgId":"1","cliMsgId":"2","uidFrom":"me","idTo":"you","isSelf":1}]}}""";
        byte[] frame = BuildFrame(501, 0, innerJson, encrypt: 0, keyBytes: null);
        await InvokeDispatch(listener, frame);

        _ = Assert.Single(events);
        Assert.True(events[0].IsSelf);
    }

    [Fact]
    public async Task Cmd501Frame_IsSelf_True_WhenUidFromIsZero()
    {
        List<ZaloMessageEvent> events = [];
        ZaloWsListener listener = new(MakeSession(), events.Add, _ => { });

        const string innerJson = """{"data":{"msgs":[{"msgId":"1","uidFrom":"0","isSelf":0,"cliMsgId":"2","idTo":"other"}]}}""";
        byte[] frame = BuildFrame(501, 0, innerJson, encrypt: 0, keyBytes: null);
        await InvokeDispatch(listener, frame);

        _ = Assert.Single(events);
        Assert.True(events[0].IsSelf);
    }

    [Fact]
    public async Task Cmd501Frame_IsSelf_True_WhenUidFromEqualsSessionUid()
    {
        List<ZaloMessageEvent> events = [];
        ZaloWsListener listener = new(MakeSession(), events.Add, _ => { });

        const string innerJson = """{"data":{"msgs":[{"msgId":"11","cliMsgId":"12","uidFrom":"uid","idTo":"other"}]}}""";
        byte[] frame = BuildFrame(501, 0, innerJson, encrypt: 0, keyBytes: null);
        await InvokeDispatch(listener, frame);

        _ = Assert.Single(events);
        Assert.True(events[0].IsSelf);
    }

    [Fact]
    public async Task Cmd521Frame_ThreadType_IsGroup()
    {
        List<ZaloMessageEvent> events = [];
        ZaloWsListener listener = new(MakeSession(), events.Add, _ => { });

        const string innerJson = """{"data":{"groupMsgs":[{"msgId":"42","cliMsgId":"43","uidFrom":"u1","idTo":"g1","threadId":"g1"}]}}""";
        byte[] frame = BuildFrame(521, 0, innerJson, encrypt: 0, keyBytes: null);
        await InvokeDispatch(listener, frame);

        _ = Assert.Single(events);
        Assert.Equal(ZaloThreadType.Group, events[0].ThreadType);
        Assert.Equal("g1", events[0].ThreadId);
    }

    [Fact]
    public async Task UnknownCmd_NoEvents_Raised()
    {
        List<ZaloMessageEvent> events = [];
        ZaloWsListener listener = new(MakeSession(), events.Add, _ => { });

        byte[] frame = BuildFrame(999, 0, """{"data":"irrelevant","encrypt":0}""", encrypt: 0, keyBytes: null);
        await InvokeDispatch(listener, frame);

        Assert.Empty(events);
    }

    [Fact]
    public async Task Cmd501Frame_Encrypt1_InflatedPayload_ParsedCorrectly()
    {
        List<ZaloMessageEvent> events = [];
        ZaloWsListener listener = new(MakeSession(), events.Add, _ => { });

        const string innerJson = """{"data":{"msgs":[{"msgId":"555","cliMsgId":"556","uidFrom":"a","idTo":"b"}]}}""";
        byte[] frame = BuildFrame(501, 0, innerJson, encrypt: 1, keyBytes: null);
        await InvokeDispatch(listener, frame);

        _ = Assert.Single(events);
        Assert.Equal("555", events[0].MsgId);
    }

    [Fact]
    public async Task Cmd501Frame_Encrypt2_AesGcm_ParsedCorrectly()
    {
        byte[] keyBytes = new byte[32];
        RandomNumberGenerator.Fill(keyBytes);
        string cipherKey = Convert.ToBase64String(keyBytes);

        List<ZaloMessageEvent> events = [];
        ZaloWsListener listener = new(MakeSession(cipherKey), events.Add, _ => { });

        const string innerJson = """{"data":{"msgs":[{"msgId":"777","cliMsgId":"778","uidFrom":"x","idTo":"y"}]}}""";
        byte[] frame = BuildFrame(501, 0, innerJson, encrypt: 2, keyBytes);
        await InvokeDispatch(listener, frame);

        _ = Assert.Single(events);
        Assert.Equal("777", events[0].MsgId);
    }

    [Fact]
    public async Task Cmd501Frame_MultipleMessages_RaisesMultipleEvents()
    {
        List<ZaloMessageEvent> events = [];
        ZaloWsListener listener = new(MakeSession(), events.Add, _ => { });

        const string innerJson = """
            {"data":{"msgs":[
                {"msgId":"101","cliMsgId":"102","uidFrom":"u1","idTo":"u2","content":"msg1"},
                {"msgId":"201","cliMsgId":"202","uidFrom":"u3","idTo":"u4","content":"msg2"}
            ]}}
            """;
        byte[] frame = BuildFrame(501, 0, innerJson, encrypt: 0, keyBytes: null);
        await InvokeDispatch(listener, frame);

        Assert.Equal(2, events.Count);
        Assert.Equal("101", events[0].MsgId);
        Assert.Equal("201", events[1].MsgId);
    }

    [Fact]
    public async Task Cmd521Frame_ExtractsMentions_AndDetectsMentionAll()
    {
        List<ZaloMessageEvent> events = [];
        ZaloWsListener listener = new(MakeSession(), events.Add, _ => { });

        const string innerJson = """
            {"data":{"groupMsgs":[
                {"msgId":"801","cliMsgId":"802","uidFrom":"u1","idTo":"g1","content":"@All hello @Bob",
                 "mentions":[{"uid":"-1","pos":0,"len":4},{"uid":"999888","pos":11,"len":4}]}
            ]}}
            """;
        byte[] frame = BuildFrame(521, 0, innerJson, encrypt: 0, keyBytes: null);
        await InvokeDispatch(listener, frame);

        _ = Assert.Single(events);
        Assert.True(events[0].IsMentionAll);
        Assert.NotNull(events[0].MentionedUids);
        Assert.Contains("-1", events[0].MentionedUids!);
        Assert.Contains("999888", events[0].MentionedUids!);
    }

    [Fact]
    public async Task Cmd515Frame_BothMsgsAndGroupMsgs_DispatchesAll()
    {
        List<ZaloMessageEvent> events = [];
        ZaloWsListener listener = new(MakeSession(), events.Add, _ => { });

        const string innerJson = """
            {"data":{
                "msgs":[{"msgId":"d1","cliMsgId":"c1","uidFrom":"u1","idTo":"uid","content":"dm"}],
                "groupMsgs":[{"msgId":"g1","cliMsgId":"c2","uidFrom":"u2","idTo":"grp99","content":"grp"}]
            }}
            """;
        byte[] frame = BuildFrame(515, 0, innerJson, encrypt: 0, keyBytes: null);
        await InvokeDispatch(listener, frame);

        Assert.Equal(2, events.Count);
        Assert.Equal(ZaloThreadType.User, events[0].ThreadType);
        Assert.Equal(ZaloThreadType.Group, events[1].ThreadType);
    }

    [Fact]
    public async Task Cmd1Frame_WithAuthError102_ReturnsSessionExpired()
    {
        ZaloWsListener listener = new(MakeSession(), _ => { }, _ => { });
        byte[] body = Encoding.UTF8.GetBytes("""{"error_code":102,"key":"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA="}""");
        byte[] frame = [0x01, 0x01, 0x00, 0x01, .. body];

        MethodInfo method = typeof(ZaloWsListener).GetMethod("DispatchFrameAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
        object state = Activator.CreateInstance(typeof(ZaloWsListener).GetNestedType("CipherState", BindingFlags.NonPublic)!)!;
        Task<ZaloWsListener.DisconnectReason?> task = (Task<ZaloWsListener.DisconnectReason?>)method.Invoke(listener, [frame, state, CancellationToken.None])!;
        ZaloWsListener.DisconnectReason? reason = await task;

        Assert.Equal(ZaloWsListener.DisconnectReason.SessionExpired, reason);
    }

    [Fact]
    public async Task Cmd601Frame_GroupControlEvents_RaiseOnGroupEvent_AndVoiceDoneRegistersUrl()
    {
        List<ZaloGroupEvent> groupEvents = [];
        ZaloWsListener listener = new(MakeSession(), _ => { }, _ => { })
        {
            OnGroupEvent = groupEvents.Add,
        };

        const string payload = """
            {"data":{"controls":[
                {"content":{"act_type":"group","act":"join","data":{"groupId":"g999","sourceId":"1001","groupName":"Team A","updateMembers":[{"id":"1002","dName":"Binh"}]}}},
                {"content":{"act_type":"group","act":"leave","data":{"groupId":"999","sourceId":"1001","extraData":{"prjName":"zalo"}}}},
                {"content":{"act_type":"voice_aac_success","fileId":"voice-fid-1","data":{"6":"https://cdn.test/v1.aac"}}}
            ]}}
            """;
        byte[] frame = BuildFrame(cmd: 601, subCmd: 0, bodyJson: payload, encrypt: 0, keyBytes: null);
        await InvokeDispatch(listener, frame);

        Assert.Equal(2, groupEvents.Count);
        Assert.Equal(ZaloGroupEventKind.Join, groupEvents[0].Kind);
        Assert.Equal("999", groupEvents[0].GroupId);
        Assert.Equal("Binh", groupEvents[0].UpdatedMembers![0].DisplayName);

        Assert.Equal(ZaloGroupEventKind.Disband, groupEvents[1].Kind);
        Assert.True(groupEvents[1].IsDisbanded);

        Assert.True(ZaloFileDoneRegistry.TryGet("voice-fid-1", out string? voiceUrl));
        Assert.Equal("https://cdn.test/v1.aac", voiceUrl);
    }

    [Fact]
    public async Task DispatchFrameAsync_RealtimeEvents_551_Undo_Reaction_Typing_Receipt_Sync()
    {
        List<ZaloMessageEvent> messages = [];
        List<ZaloUndoEvent> undos = [];
        List<ZaloReactionEvent> reactions = [];
        List<ZaloTypingEvent> typings = [];
        List<ZaloReceiptEvent> receipts = [];
        List<ZaloConversationSyncEvent> syncs = [];

        ZaloWsListener listener = new(MakeSession(), messages.Add, _ => { })
        {
            OnMessageUndone = undos.Add,
            OnReactionEvent = reactions.Add,
            OnTypingEvent = typings.Add,
            OnReceiptEvent = receipts.Add,
            OnConversationSyncEvent = syncs.Add,
        };

        // cmd 551: self-sent message from mobile + recall (deleteMsg) must emit BOTH MessageReceived and MessageUndone
        await InvokeDispatch(listener, BuildFrame(551, 0, """{"data":{"msgs":[{"msgId":"m551","cliMsgId":"c551","uidFrom":"0","idTo":"222","msgType":"webchat","ts":"1700000000000","content":"Hi from phone"}]}}""", 0));
        await InvokeDispatch(listener, BuildFrame(501, 0, """{"data":{"msgs":[{"msgId":"m-undo","cliMsgId":"c-undo","uidFrom":"222","idTo":"uid","msgType":"chat.undo","ts":"1700000000001","content":{"deleteMsg":1,"globalMsgId":"g100","cliMsgId":"c100"}}]}}""", 0));

        // cmd 612: reactions
        await InvokeDispatch(listener, BuildFrame(612, 0, """{"data":{"reacts":[{"actionId":"a1","msgId":"rm1","cliMsgId":"rc1","uidFrom":"222","idTo":"uid","ts":"1700000000002","content":"{\"rMsg\":[{\"gMsgID\":\"g100\",\"cMsgID\":\"c100\",\"msgType\":1}],\"rIcon\":\"/-heart\",\"rType\":5}"}],"reactGroups":[]}}""", 0));

        // cmd 602: braceless typing action
        await InvokeDispatch(listener, BuildFrame(602, 0, """{"data":{"actions":[{"act_type":"typing","act":"typing","data":"\"uid\":\"222\",\"ts\":\"1700000000003\",\"isPC\":1"}]}}""", 0));

        // cmd 502 / 522: delivered and seen receipts
        await InvokeDispatch(listener, BuildFrame(502, 0, """{"data":{"delivereds":[{"msgId":"m1","realMsgId":"rm1","deliveredUids":["222"],"mSTs":1700000000004}],"seens":[{"msgId":"m1","realMsgId":"rm1","idTo":"222","mSTs":1700000000005}]}}""", 0));
        await InvokeDispatch(listener, BuildFrame(522, 0, """{"data":{"delivereds":[],"groupSeens":[{"msgId":"gm1","groupId":"g99","seenUids":["222","uid"]}]}}""", 0));

        // cmd 601: mute, archived_chat, 1-1 pin_create
        await InvokeDispatch(listener, BuildFrame(601, 0, """{"data":{"controls":[{"content":{"act_type":"mute","act":"set","data":{"toId":"222","muteType":1,"duration":-1}}},{"content":{"act_type":"archived_chat","act":"update","data":{"version":12}}},{"content":{"act_type":"fr","act":"pin_create","data":{"conversationId":"222","actorId":"uid","version":4,"topic":{"id":"top1"}}}}]}}""", 0));

        Assert.Equal(2, messages.Count);
        Assert.True(messages[0].IsSelf);
        Assert.Equal("m551", messages[0].MsgId);

        ZaloUndoEvent undo = Assert.Single(undos);
        Assert.Equal("222", undo.ThreadId);
        Assert.Equal("g100", undo.GlobalMsgId);

        ZaloReactionEvent react = Assert.Single(reactions);
        Assert.Equal("/-heart", react.ReactionIcon);
        Assert.Equal("g100", react.TargetGlobalMsgId);

        ZaloTypingEvent typing = Assert.Single(typings);
        Assert.Equal("222", typing.UserId);
        Assert.True(typing.IsPc);

        Assert.Equal(3, receipts.Count);
        Assert.Equal(ZaloReceiptKind.Delivered, receipts[0].Kind);
        Assert.Equal(ZaloReceiptKind.Seen, receipts[1].Kind);
        Assert.True(receipts[2].IsSelf);

        Assert.Equal(3, syncs.Count);
        Assert.Equal(ZaloConversationSyncKind.MuteChanged, syncs[0].Kind);
        Assert.True(syncs[0].IsActive);
        Assert.Equal(ZaloConversationSyncKind.ArchiveChanged, syncs[1].Kind);
        Assert.Equal(12, syncs[1].Version);
        Assert.Equal(ZaloConversationSyncKind.PinCreated, syncs[2].Kind);
        Assert.Equal("top1", syncs[2].TopicId);
    }

    [Fact]
    public async Task DispatchFrameAsync_SyncAndVoipEvents_AreParsedAndDispatched()
    {
        List<ZaloSyncControlEvent> syncControls = [];
        List<ZaloVoipEvent> voipEvents = [];

        ZaloSession session = MakeSession();
        ZaloWsListener listener = new(session, _ => { }, _ => { })
        {
            OnSyncEvent = syncControls.Add,
            OnVoipEvent = voipEvents.Add,
        };

        const string syncJson = """
            {
              "data": {
                "controls": [
                  {
                    "content": {
                      "act_type": "transfer_sync2",
                      "act": "done",
                      "data": { "total": 42, "reqId": "s1" }
                    }
                  },
                  {
                    "content": {
                      "act_type": "voip",
                      "act": "offer",
                      "data": {
                        "callId": 987654,
                        "callerId": "uid",
                        "calleeId": "peer1",
                        "callType": 3,
                        "params": "{\"sdp\":\"v=0\"}"
                      }
                    }
                  }
                ]
              }
            }
            """;
        await InvokeDispatch(listener, BuildFrame(601, 1, syncJson, encrypt: 0));

        ZaloSyncControlEvent syncEvt = Assert.Single(syncControls);
        Assert.Equal("transfer_sync2", syncEvt.ActType);
        Assert.Equal("done", syncEvt.Action);
        Assert.Contains("\"total\":42", syncEvt.RawDataJson, StringComparison.Ordinal);

        ZaloVoipEvent voipEvt = Assert.Single(voipEvents);
        Assert.Equal("offer", voipEvt.Action);
        Assert.Equal(987654L, voipEvt.CallId);
        Assert.Equal("uid", voipEvt.CallerUid);
        Assert.Equal("peer1", voipEvt.CalleeUid);
        Assert.Equal(ZaloCallType.DirectVideo, voipEvt.CallType);
        Assert.True(voipEvt.IsSelf);
        Assert.Contains("v=0", voipEvt.RawDataJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_SendRequestAsync_CorrelatesCmd590ResponseByReqId()
    {
        int port;
        using (System.Net.Sockets.TcpListener probe = new(System.Net.IPAddress.Loopback, 0))
        {
            probe.Start();
            port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
        }

        string httpPrefix = $"http://127.0.0.1:{port}/ws/";
        string wsUrl = $"ws://127.0.0.1:{port}/ws/";

        using System.Net.HttpListener server = new();
        server.Prefixes.Add(httpPrefix);
        server.Start();

        using CancellationTokenSource cts = new(TimeSpan.FromSeconds(10));
        Task serverTask = Task.Run(async () =>
        {
            System.Net.HttpListenerContext ctx = await server.GetContextAsync().WaitAsync(cts.Token).ConfigureAwait(false);
            System.Net.WebSockets.HttpListenerWebSocketContext wsCtx = await ctx.AcceptWebSocketAsync(null).ConfigureAwait(false);
            System.Net.WebSockets.WebSocket serverWs = wsCtx.WebSocket;

            byte[] buf = new byte[4096];
            while (serverWs.State == System.Net.WebSockets.WebSocketState.Open && !cts.IsCancellationRequested)
            {
                System.Net.WebSockets.WebSocketReceiveResult recv = await serverWs.ReceiveAsync(buf, cts.Token).ConfigureAwait(false);
                if (recv.MessageType == System.Net.WebSockets.WebSocketMessageType.Close)
                {
                    break;
                }

                if (recv.Count < 4)
                {
                    continue;
                }

                int cmd = buf[1] | (buf[2] << 8);
                int subCmd = buf[3];
                if (cmd != 590)
                {
                    continue;
                }

                string bodyStr = Encoding.UTF8.GetString(buf, 4, recv.Count - 4);
                System.Text.Json.Nodes.JsonNode? reqNode = System.Text.Json.Nodes.JsonNode.Parse(bodyStr);
                string reqId = reqNode?["reqId"]?.GetValue<string>() ?? "";

                string replyJson = $$$"""{"reqId":"{{{reqId}}}","data":{"ok":true,"synced":12}}""";
                byte[] replyBody = Encoding.UTF8.GetBytes(replyJson);
                byte[] replyFrame = new byte[4 + replyBody.Length];
                replyFrame[0] = 0x01;
                replyFrame[1] = 590 & 0xFF;
                replyFrame[2] = (590 >> 8) & 0xFF;
                replyFrame[3] = (byte)subCmd;
                replyBody.CopyTo(replyFrame, 4);

                await serverWs.SendAsync(replyFrame, System.Net.WebSockets.WebSocketMessageType.Binary, true, cts.Token).ConfigureAwait(false);
            }
        }, cts.Token);

        TaskCompletionSource connectedTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ZaloSession session = MakeSession();
        ZaloWsListener listener = new(session, _ => { }, status =>
        {
            if (status.Status == ZaloConnectionStatus.Connected)
            {
                _ = connectedTcs.TrySetResult();
            }
        });

        Task<ZaloWsListener.DisconnectReason> runTask = listener.RunAsync(wsUrl, cts.Token);
        await connectedTcs.Task.WaitAsync(cts.Token);

        System.Text.Json.Nodes.JsonNode? response = await listener.SendRequestAsync(
            590,
            1,
            new System.Text.Json.Nodes.JsonObject { ["action"] = "sync" },
            TimeSpan.FromSeconds(5),
            cts.Token);

        Assert.NotNull(response);
        Assert.True(response["data"]?["ok"]?.GetValue<bool>());
        Assert.Equal(12, response["data"]?["synced"]?.GetValue<int>());

        await cts.CancelAsync();
        _ = await runTask;
        try
        {
            await serverTask;
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static ZaloSession MakeSession(string? cipherKey = null) =>
        new(new ZaloSessionMaterial("[]", cipherKey ?? "", "imei", "uid", "ua"),
            "uid", ["wss://ws.zalo.me"], new Dictionary<string, string[]>(), 20_000);

    [SuppressMessage("Trimming", "IL2075", Justification = "Reflection test helper")]
    private static async Task InvokeDispatch(ZaloWsListener listener, byte[] frame)
    {
        MethodInfo method = typeof(ZaloWsListener).GetMethod(
            "DispatchFrameAsync",
            BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("DispatchFrameAsync not found via reflection");

        object state = Activator.CreateInstance(
            typeof(ZaloWsListener).GetNestedType("CipherState", BindingFlags.NonPublic)!)!;

        FieldInfo sessionField = typeof(ZaloWsListener).GetField("_session", BindingFlags.NonPublic | BindingFlags.Instance)!;
        ZaloSession session = (ZaloSession)sessionField.GetValue(listener)!;
        if (!string.IsNullOrEmpty(session.Material.SecretKey))
        {
            FieldInfo keyProp = state.GetType().GetField("Key", BindingFlags.Public | BindingFlags.Instance)!;
            keyProp.SetValue(state, session.Material.SecretKey);
        }

        Task task = (Task)method.Invoke(listener, [frame, state, CancellationToken.None])!;
        await task;
    }

    [SuppressMessage("Trimming", "IL2026", Justification = "Test helper")]
    [SuppressMessage("AOT", "IL3050", Justification = "Test helper")]
    private static byte[] BuildFrame(int cmd, int subCmd, string bodyJson, int encrypt, byte[]? keyBytes = null)
    {
        string data;
        if (encrypt == 0)
        {
            data = System.Text.Json.JsonSerializer.Serialize(bodyJson);
        }
        else if (encrypt == 1)
        {
            string b64 = Convert.ToBase64String(DeflateZlib(Encoding.UTF8.GetBytes(bodyJson)));
            data = $"\"{b64}\"";
        }
        else
        {
            string b64 = Convert.ToBase64String(EncryptGcm(bodyJson, keyBytes!, inflate: encrypt == 2));
            data = $"\"{b64}\"";
        }

        string envelope = $$$"""{"data":{{{data}}},"encrypt":{{{encrypt}}}}""";
        byte[] bodyBytes = Encoding.UTF8.GetBytes(envelope);

        byte[] header =
        [
            0x01,
            (byte)(cmd & 0xFF),
            (byte)((cmd >> 8) & 0xFF),
            (byte)subCmd,
        ];

        byte[] frame = new byte[4 + bodyBytes.Length];
        header.CopyTo(frame, 0);
        bodyBytes.CopyTo(frame, 4);
        return frame;
    }

    private static byte[] DeflateZlib(byte[] data)
    {
        using MemoryStream ms = new();
        using ZLibStream zlib = new(ms, CompressionLevel.Optimal);
        zlib.Write(data);
        zlib.Flush();
        zlib.Dispose();
        return ms.ToArray();
    }

    private static byte[] EncryptGcm(string json, byte[] keyBytes, bool inflate)
    {
        byte[] plain = inflate
            ? DeflateZlib(Encoding.UTF8.GetBytes(json))
            : Encoding.UTF8.GetBytes(json);

        byte[] iv = new byte[16];
        byte[] aad = new byte[16];
        RandomNumberGenerator.Fill(iv);
        RandomNumberGenerator.Fill(aad);

        (byte[] ciphertext, byte[] tag) = AesGcmAnyNonce.Encrypt(keyBytes, iv, aad, plain);

        byte[] buf = new byte[16 + 16 + ciphertext.Length + 16];
        iv.CopyTo(buf, 0);
        aad.CopyTo(buf, 16);
        ciphertext.CopyTo(buf, 32);
        tag.CopyTo(buf, 32 + ciphertext.Length);
        return buf;
    }
}
