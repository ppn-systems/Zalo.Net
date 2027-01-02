// Copyright (c) 2026 PPN Corporation. All rights reserved.
// Licensed under the Apache License, Version 2.0.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;
using Zalo.Net.Auth;
using Zalo.Net.Contracts;
using Zalo.Net.Endpoints;

namespace Zalo.Net.Tests;

public sealed class AdvancedApisTests
{
    [Fact]
    public void Hosts_GetCandidates_IncludesBoardLabelQuickMessageAndAlias()
    {
        string[] boardHosts = ZaloConstants.Hosts.GetCandidates("group_board");
        Assert.Contains(ZaloConstants.Hosts.GroupBoard, boardHosts);

        string[] labelHosts = ZaloConstants.Hosts.GetCandidates("label");
        Assert.Contains(ZaloConstants.Hosts.Label, labelHosts);

        string[] qmHosts = ZaloConstants.Hosts.GetCandidates("quick_message");
        Assert.Contains(ZaloConstants.Hosts.QuickMessage, qmHosts);

        string[] aliasHosts = ZaloConstants.Hosts.GetCandidates("alias");
        Assert.Contains(ZaloConstants.Hosts.Alias, aliasHosts);
    }

    [Fact]
    public void ZaloSession_GetServiceUrl_ResolvesFromServiceMap()
    {
        Dictionary<string, string[]> map = new()
        {
            ["group_board"] = ["https://custom-board.chat.zalo.me"],
            ["empty"] = []
        };
        ZaloSessionMaterial mat = new("[]", "dGVzdC1zZWNyZXQta2V5LTI0Ynl0ZXM=", "imei", "uid", "ua");
        ZaloSession session = new(mat, "uid", [], map, 20000);

        Assert.Equal("https://custom-board.chat.zalo.me", session.GetServiceUrl("group_board"));
        Assert.Null(session.GetServiceUrl("empty"));
        Assert.Null(session.GetServiceUrl("missing"));
    }

    [Fact]
    public void ZaloJsonContext_SerializesAllAdvancedModels_AotSafe()
    {
        ZaloGroupLinkDetail link = new("https://zalo.me/g/abc123", 1700000000, true);
        string linkJson = JsonSerializer.Serialize(link, ZaloJsonContext.Default.ZaloGroupLinkDetail);
        Assert.Contains("abc123", linkJson, StringComparison.Ordinal);

        ZaloPollDetail poll = new(
            PollId: 99,
            CreatorId: "u1",
            Question: "Lunch?",
            Closed: false,
            AllowMultiChoices: true,
            AllowAddNewOption: false,
            IsAnonymous: false,
            HideVotePreview: false,
            TotalVotes: 3,
            CreatedTime: 100,
            ExpiredTime: 200,
            Options: [new ZaloPollOption(1, "Pho", 3, true, ["u1"])]);
        string pollJson = JsonSerializer.Serialize(poll, ZaloJsonContext.Default.ZaloPollDetail);
        Assert.Contains("Pho", pollJson, StringComparison.Ordinal);

        ZaloBoardItem note = new("n1", 1, "Meeting notes", "u1", 100, 100);
        string noteJson = JsonSerializer.Serialize(note, ZaloJsonContext.Default.ZaloBoardItem);
        Assert.Contains("Meeting notes", noteJson, StringComparison.Ordinal);

        ZaloReminderItem rem = new("r1", "g1", true, "Standup", "u1", "⏰", 1000, ZaloReminderRepeatMode.Daily, 900);
        string remJson = JsonSerializer.Serialize(rem, ZaloJsonContext.Default.ZaloReminderItem);
        Assert.Contains("Standup", remJson, StringComparison.Ordinal);

        ZaloLabelItem label = new(1, "VIP", "vip", "#FF0000", "⭐", ["u1", "u2"], 100);
        string labelJson = JsonSerializer.Serialize(label, ZaloJsonContext.Default.ZaloLabelItem);
        Assert.Contains("VIP", labelJson, StringComparison.Ordinal);

        ZaloQuickMessage qm = new(5, "hi", "Xin chào quý khách!", 0, 100, 100);
        string qmJson = JsonSerializer.Serialize(qm, ZaloJsonContext.Default.ZaloQuickMessage);
        Assert.Contains("Xin ch", qmJson, StringComparison.Ordinal);

        ZaloGroupDetail gDetail = new("g1", "Team", "Desc", null, 3, "u1", ["u2"], ["u1", "u2", "u3"], "glob-1", new ZaloGroupSettingsOptions(LockSendMsg: true), true);
        Assert.Contains("glob-1", JsonSerializer.Serialize(gDetail, ZaloJsonContext.Default.ZaloGroupDetail), StringComparison.Ordinal);

        ZaloGroupMember gMem = new("u1", "An", "An Zalo", null, ZaloGroupMemberRole.Owner);
        Assert.Contains("An Zalo", JsonSerializer.Serialize(gMem, ZaloJsonContext.Default.ZaloGroupMember), StringComparison.Ordinal);

        ZaloGroupEvent gEvt = new(ZaloGroupEventKind.Join, "join", "g1", "u1", "Team", "", [new ZaloGroupEventMember("u2", "Binh")]);
        Assert.Contains("Binh", JsonSerializer.Serialize(gEvt, ZaloJsonContext.Default.ZaloGroupEvent), StringComparison.Ordinal);

        ZaloPinnedMessageTopic pinTopic = new("t1", ["m1"], "An", "Hello", 12);
        Assert.Contains("Hello", JsonSerializer.Serialize(pinTopic, ZaloJsonContext.Default.ZaloPinnedMessageTopic), StringComparison.Ordinal);

        ZaloArchivedChatSnapshot archSnap = new(5, [new ZaloArchivedChatItem("u2", ZaloThreadType.User)]);
        Assert.Contains("u2", JsonSerializer.Serialize(archSnap, ZaloJsonContext.Default.ZaloArchivedChatSnapshot), StringComparison.Ordinal);

        ZaloArchivedChatUpdateResult archUpd = new(6, true);
        Assert.Contains("true", JsonSerializer.Serialize(archUpd, ZaloJsonContext.Default.ZaloArchivedChatUpdateResult), StringComparison.Ordinal);

        ZaloNoiseIdMap noiseMap = new(new Dictionary<string, string> { ["1"] = "g1" }, new Dictionary<string, string> { ["g1"] = "1" });
        Assert.Contains("g1", JsonSerializer.Serialize(noiseMap, ZaloJsonContext.Default.ZaloNoiseIdMap), StringComparison.Ordinal);

        ZaloLocationInfo locInfo = new(10.7769, 106.7009, "Office", "District 1");
        Assert.Contains("Office", JsonSerializer.Serialize(locInfo, ZaloJsonContext.Default.ZaloLocationInfo), StringComparison.Ordinal);
    }

    [Fact]
    public async Task UpdateHiddenConversPin_ValidatesFourDigitPin()
    {
        ZaloSessionMaterial mat = new("[]", "dGVzdC1zZWNyZXQta2V5LTI0Ynl0ZXM=", "imei", "uid", "ua");
        ZaloSession session = new(mat, "uid", [], new Dictionary<string, string[]>(), 20000);
        using ZaloHttpClient http = new("ua");

        _ = await Assert.ThrowsAsync<ArgumentException>(() =>
            ConversationApis.UpdateHiddenConversPinAsync(http, session, "12ab"));
        _ = await Assert.ThrowsAsync<ArgumentException>(() =>
            ConversationApis.UpdateHiddenConversPinAsync(http, session, "12345"));
    }

    [Fact]
    public async Task StartListenerAsync_NormalizesAuthorityOnlyWsUrlWithSlashBeforeQuery()
    {
        using System.Net.Sockets.TcpListener listener = new(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;

        Task<string> acceptTask = Task.Run(async () =>
        {
            using System.Net.Sockets.TcpClient tcp = await listener.AcceptTcpClientAsync();
            await using System.Net.Sockets.NetworkStream stream = tcp.GetStream();
            byte[] buf = new byte[2048];
            int read = await stream.ReadAsync(buf);
            string req = System.Text.Encoding.ASCII.GetString(buf, 0, read);
            await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes("HTTP/1.1 503 Unavailable\r\nContent-Length: 0\r\n\r\n"));
            return req.Split("\r\n")[0];
        });

        ZaloSessionMaterial mat = new("[]", "dGVzdC1zZWNyZXQta2V5LTI0Ynl0ZXM=", "imei-1", "1001", "ua");
        ZaloSession session = new(mat, "1001", [$"ws://127.0.0.1:{port}"], new Dictionary<string, string[]>(), 20_000);
        using ZaloWebClient client = new();
        await client.StartListenerAsync(session, default);

        string requestLine = await acceptTask;
        Assert.StartsWith("GET /?zpw_ver=697&zpw_type=30&t=", requestLine, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Endpoints_AlignWithCtdozliteProtocol()
    {
        const string key = "MDEyMzQ1Njc4OWFiY2RlZg==";
        using RoutingProxy proxy = new(key);
        ZaloSessionMaterial mat = new("[]", key, "imei-1", "1001", "ua");
        ZaloSession session = new(
            mat,
            "1001",
            [],
            new Dictionary<string, string[]>
            {
                ["group"] = ["http://group.test"],
                ["group_poll"] = ["http://poll.test"],
                ["profile"] = ["http://profile.test"],
                ["friend"] = ["http://friend.test"],
            },
            20_000,
            proxy);

        using ZaloWebClient client = new(proxy);

        // 1. Group @mention routes to /api/group/mention; plain group message routes to /api/group/sendmsg
        _ = await ZaloWebClient.SendTextAsync(session, "group_999", ZaloThreadType.Group, "@All hello", default);
        _ = await ZaloWebClient.SendTextAsync(session, "group_999", ZaloThreadType.Group, "plain text", default);

        // 2. Poll detail uses GET on group_poll host and handles numeric creator/voters + distinct count
        ZaloPollDetail poll = await client.GetPollDetailAsync(session, 42);
        Assert.Equal(42, poll.PollId);
        Assert.Equal("1001", poll.CreatorId);
        Assert.Equal(2, poll.TotalVotes);
        Assert.Equal(["1001", "1002"], poll.Options[0].Voters);

        // 3. FindUserByPhone normalizes punctuation/spaces and +84
        ZaloUserProfile found = await ZaloWebClient.FindUserByPhoneAsync(session, "+84 900-000.001");
        Assert.Equal("2002", found.Uid);

        // 4. GetUserInfo stranger fallback (POST getprofiles/v2 -> GET getprofiles)
        ZaloUserProfile stranger = await ZaloWebClient.GetUserInfoAsync(session, "3003", default);
        Assert.Equal("3003", stranger.Uid);
        Assert.Equal("Stranger Name", stranger.DisplayName);

        Assert.Contains(proxy.Calls, static c => c.StartsWith("POST http://group.test/api/group/mention", StringComparison.Ordinal));
        Assert.Contains(proxy.Calls, static c => c.StartsWith("POST http://group.test/api/group/sendmsg", StringComparison.Ordinal));
        Assert.Contains(proxy.Calls, static c => c.StartsWith("GET http://poll.test/api/poll/detail", StringComparison.Ordinal));
        Assert.Contains(proxy.Calls, static c => c.StartsWith("GET http://friend.test/api/friend/profile/get", StringComparison.Ordinal));
        Assert.Contains(proxy.Calls, static c => c.StartsWith("POST http://profile.test/api/social/friend/getprofiles/v2", StringComparison.Ordinal));
        Assert.Contains(proxy.Calls, static c => c.StartsWith("GET http://profile.test/api/social/friend/getprofiles", StringComparison.Ordinal));
    }

    [Fact]
    public async Task NewApis_GroupMembersPinVoiceArchiveAndIdResolution_WorkEndToEnd()
    {
        const string key = "MDEyMzQ1Njc4OWFiY2RlZg==";
        using RoutingProxy proxy = new(key);
        ZaloSessionMaterial mat = new("[]", key, "imei-1", "1003", "ua");
        ZaloSession session = new(
            mat,
            "1003",
            [],
            new Dictionary<string, string[]>
            {
                ["group"] = ["http://group.test"],
                ["group_poll"] = ["http://poll.test"],
                ["group_board"] = ["http://board.test"],
                ["friend_board"] = ["http://fboard.test"],
                ["friend"] = ["http://friend.test"],
                ["conversation"] = ["http://conv.test"],
                ["profile"] = ["http://profile.test"],
                ["file"] = ["http://file.test"],
                ["label"] = ["http://label.test"],
                ["zwid"] = ["http://zwid.test"],
                ["sticker"] = ["http://sticker.test"],
                ["aext"] = ["http://aext.test"],
                ["chat"] = ["http://chat.test"],
                ["voice_call"] = ["http://voice.test"],
                ["sync_action"] = ["http://sync.test"],
                ["auth"] = ["http://auth.test"],
            },
            20_000,
            proxy);

        using ZaloWebClient client = new(proxy);

        // 1. Group detail & members (Owner -> Deputy -> Member)
        ZaloGroupDetail? gDetail = await client.GetGroupInfoAsync(session, "group_999");
        Assert.NotNull(gDetail);
        Assert.Equal("Team A", gDetail!.Name);
        Assert.True(gDetail.IsPostingRestricted);
        Assert.Equal(["1001", "1002", "1003"], gDetail.MemberIds);

        IReadOnlyList<ZaloGroupMember> members = await client.GetGroupMembersAsync(session, "group_999");
        Assert.Equal(3, members.Count);
        Assert.Equal(("1001", ZaloGroupMemberRole.Owner), (members[0].UserId, members[0].Role));
        Assert.Equal(("1002", ZaloGroupMemberRole.Deputy), (members[1].UserId, members[1].Role));
        Assert.Equal(("1003", ZaloGroupMemberRole.Member), (members[2].UserId, members[2].Role));

        // 2. Add poll options
        IReadOnlyList<ZaloPollOption> opts = await client.AddPollOptionsAsync(session, 42, ["Bun bo"]);
        _ = Assert.Single(opts);
        Assert.Equal("Bun bo", opts[0].Content);

        // 3. 1-1 Pin with 183 version-mismatch retry & Unpin & List
        string topicId = await client.PinMessageAsync(session, "2002", ZaloThreadType.User, new ZaloPinMessageOptions("m1", "c1", "2002", "Ban", "Hello"));
        Assert.Equal("topic-99", topicId);
        IReadOnlyList<ZaloPinnedMessageTopic> pins = await client.GetPinnedMessagesAsync(session, "2002", ZaloThreadType.User);
        _ = Assert.Single(pins);
        await client.UnpinMessageAsync(session, "2002", ZaloThreadType.User, topicId);

        // 4. Voice upload + forward commit
        ZaloSendResult voiceRes = await client.SendVoiceAsync(session, "2002", ZaloThreadType.User, [1, 2, 3, 4], "clip.aac", 5);
        Assert.Equal("voice-msg-1", voiceRes.MsgId);

        // 5. Archived chat list & update + settings
        ZaloArchivedChatSnapshot arch = await client.GetArchivedChatsAsync(session);
        Assert.Equal(7, arch.Version);
        _ = Assert.Single(arch.Items!);
        ZaloArchivedChatUpdateResult archUpd = await client.SetArchivedChatAsync(session, "2002", ZaloThreadType.User, true, 7);
        Assert.Equal(8, archUpd.Version);
        Assert.True(archUpd.NeedSync);

        // 6. ID resolution (encrypt/decrypt/znoise)
        IReadOnlyDictionary<string, string> encIds = await client.EncryptGlobalIdsAsync(session, ["1001"]);
        Assert.Equal("g_abc123456789", encIds["1001"]);
        IReadOnlyDictionary<string, string> decIds = await client.DecryptGlobalIdsAsync(session, ["g_abc123456789"]);
        Assert.Equal("1001", decIds["g_abc123456789"]);
        ZaloNoiseIdMap zmap = await client.ResolveZNoiseIdsAsync(session, ["1001"], ["999"]);
        Assert.Equal("z_1001", zmap.LocalToGlobal["1001"]);
        Assert.Equal("999", zmap.GlobalToLocal["z_999"]);

        // 7. Location parser
        ZaloLocationInfo? loc = ZaloLocationParser.TryParse("""{"params":{"lat":10.7769,"lon":106.7009,"title":"Saigon","isLive":1}}""", "chat.location");
        Assert.NotNull(loc);
        Assert.Equal("Saigon", loc!.Label);
        Assert.True(loc.IsLive);

        // 8. Remaining Web HTTP APIs
        ZaloAccountInfo me = await client.FetchAccountInfoAsync(session);
        Assert.Equal("My Zalo Name", me.DisplayName);

        ZaloUserProfile byUser = await client.FindUserByUsernameAsync(session, "@nguyena");
        Assert.Equal("4004", byUser.Uid);

        IReadOnlyDictionary<string, string> qrs = await client.GetUserQrUrlsAsync(session, ["2002"]);
        Assert.Equal("https://zalo.me/qr/2002", qrs["2002"]);

        IReadOnlyDictionary<string, IReadOnlyList<string>> rel = await client.GetRelatedFriendGroupsAsync(session, ["2002"]);
        Assert.Equal(["g1", "g2"], rel["2002"]);

        IReadOnlyList<ZaloFriendOnlineEntry> onlines = await client.GetFriendOnlinesAsync(session);
        Assert.Equal(("2002", "Online"), (onlines[0].UserId, onlines[0].Status));

        ZaloHiddenConversationsSnapshot hidden = await client.GetHiddenConversationsAsync(session);
        Assert.Equal("hash123", hidden.EncryptedPinHash);
        _ = Assert.Single(hidden.Threads);

        IReadOnlyList<ZaloAutoDeleteConversation> autoDel = await client.GetAutoDeleteConversationsAsync(session);
        Assert.Equal(86400000, autoDel[0].TtlMs);

        ZaloSendResult videoRes = await client.SendVideoAsync(session, "2002", ZaloThreadType.User, new ZaloSendVideoOptions("https://cdn.test/v.mp4", "https://cdn.test/t.jpg", "Clip", 5000, 1280, 720, 1024));
        Assert.Equal("voice-msg-1", videoRes.MsgId);

        IReadOnlyList<ZaloGroupInvitation> invs = await client.GetGroupInviteBoxListAsync(session);
        Assert.Equal("inv-g1", invs[0].GroupId);
        await client.JoinGroupInviteBoxAsync(session, "inv-g1");
        await client.DeleteGroupInviteBoxAsync(session, ["inv-g1"], blockFutureInvites: true);

        // 2A: SendOriginalPhotoAsync & Mobile Sync APIs
        byte[] pngHeader =
        [
            0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
            0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52,
            0x00, 0x00, 0x00, 0x64, 0x00, 0x00, 0x00, 0xC8
        ];
        ZaloSendResult origPhoto = await client.SendOriginalPhotoAsync(
            session,
            "2002",
            ZaloThreadType.User,
            pngHeader,
            "hd.png",
            caption: "HD photo",
            albumLayout: new ZaloMediaAlbumLayout("alb-1", 0, 2));
        Assert.Equal("orig-m1", origPhoto.MsgId);

        _ = await client.RequestMessageSyncAsync(session, "pub-k", "tmp-k", "Web");
        await client.CancelMessageSyncAsync(session, "pub-k", "Web");
        await client.DeleteMessageSyncSnapshotAsync(session, "pub-k");
        await client.ConfirmMessageSyncAsync(session, "sync-1", confirmed: true);

        // 2B: Friends, Account, Devices & Session APIs
        IReadOnlyList<ZaloAutoDeleteConversation> autoDelAlias = await client.GetAutoDeleteChatAsync(session);
        Assert.Equal(86400000L, autoDelAlias[0].TtlMs);

        string? qrUrl = await client.GetUserQrAsync(session, "2002");
        Assert.Equal("https://zalo.me/qr/2002", qrUrl);

        IReadOnlyList<ZaloUserProfile> closeFriends = await client.GetCloseFriendsAsync(session);
        Assert.Equal("3003", Assert.Single(closeFriends).Uid);

        await client.ChangeAccountAvatarAsync(session, pngHeader);
        await client.DeleteAvatarAsync(session, ["av1"]);
        await client.ReuseAvatarAsync(session, "av2");
        await client.UpdateProfileBioAsync(session, "Hello Nx");

        ZaloLinkedDevicesSnapshot devices = await client.GetListDeviceAsync(session);
        Assert.Equal("master-1", devices.MasterId);
        Assert.Equal(1, devices.CompanionCount);

        long cfgVer = await client.KeepAliveAsync(session);
        Assert.Equal(777L, cfgVer);

        // 2C: Group Invite Box Info, Group Avatar, Multi-Group Invite, Reminder Responses
        ZaloGroupInvitation? invInfo = await client.GetGroupInviteBoxInfoAsync(session, "inv-g1");
        Assert.NotNull(invInfo);
        Assert.Equal("inv-g1", invInfo.GroupId);

        await client.ChangeGroupAvatarAsync(session, "g1", pngHeader);
        await client.InviteUserToGroupsAsync(session, "2002", ["g1", "g2"]);

        ZaloReminderResponses remResp = await client.GetReminderResponsesAsync(session, "rem1");
        Assert.Contains("2002", remResp.AcceptedUids);

        // Giphy & Tenor APIs
        IReadOnlyList<ZaloGiphyCategory> giphyCats = await client.GetGiphyCategoriesAsync(session);
        Assert.Equal("reactions", Assert.Single(giphyCats).Name);

        IReadOnlyList<ZaloGiphyDictionaryEntry> giphyDicts = await client.GetGiphyDictionariesAsync(session);
        Assert.Equal("d1", Assert.Single(giphyDicts).Id);

        IReadOnlyList<ZaloGiphyGif> trending = await client.GetGiphyTrendingAsync(session);
        Assert.Equal("g1", Assert.Single(trending).Id);

        IReadOnlyList<ZaloGiphyGif> searched = await client.SearchGiphyGifsAsync(session, "cat");
        Assert.Equal("g2", Assert.Single(searched).Id);

        IReadOnlyList<ZaloTenorSticker> tenor = await client.GetTenorStickerMappingAsync(session);
        Assert.Equal(101, Assert.Single(tenor).StickerId);

        // VoIP Call Signaling APIs
        _ = await client.RequestVoipCallAsync(session, "2002", ZaloCallType.DirectVideo);
        _ = await client.RingVoipCallAsync(session, "2002", 999L);
        _ = await client.CancelVoipCallAsync(session, "2002", 999L);
        _ = await client.EndVoipCallAsync(session, "2002", 999L);
        _ = await client.SendVoipSignalAsync(session, ZaloVoipSignalCommand.GroupState, """{"groupId":"g1"}""");
    }

    [Fact]
    public async Task LogoutAsync_CallsIdZaloMeLogoutEndpoint()
    {
        bool logoutCalled = false;
        using DelegateHttpHandler handler = new(req =>
        {
            if (req.RequestUri?.AbsolutePath == "/jr/logout-token")
            {
                return new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new System.Net.Http.StringContent("""{"error_code":0,"data":{"token":"tok-123"}}""", System.Text.Encoding.UTF8, "application/json"),
                };
            }

            if (req.RequestUri?.AbsolutePath == "/account/logout")
            {
                logoutCalled = true;
                return new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new System.Net.Http.StringContent("<html><script>var listSetSidUrls = [];</script></html>", System.Text.Encoding.UTF8, "text/html"),
                };
            }

            return new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.NotFound);
        });

        using ZaloWebClient client = ZaloWebClient.CreateWithHandler(handler);
        ZaloSession session = new(
            new ZaloSessionMaterial("[]", "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=", "imei-1", "1001", "ua"),
            "1001",
            ["wss://ws.test"],
            new Dictionary<string, string[]> { ["auth"] = ["https://id.zalo.me"] },
            20_000);

        Assert.True(await client.LogoutAsync(session));
        Assert.True(logoutCalled);
    }

    private sealed class DelegateHttpHandler(Func<System.Net.Http.HttpRequestMessage, System.Net.Http.HttpResponseMessage> responder) : System.Net.Http.HttpMessageHandler
    {
        protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage request, System.Threading.CancellationToken cancellationToken)
            => Task.FromResult(responder(request));
    }

    private sealed class RoutingProxy : System.Net.IWebProxy, IDisposable
    {
        private readonly System.Net.Sockets.TcpListener _listener = new(System.Net.IPAddress.Loopback, 0);
        private readonly System.Threading.CancellationTokenSource _stop = new();
        private readonly string _key;

        public RoutingProxy(string key)
        {
            _key = key;
            _listener.Start();
            _ = this.AcceptAsync();
        }

        public System.Net.ICredentials? Credentials { get; set; }

        public System.Collections.Concurrent.ConcurrentQueue<string> Calls { get; } = new();

        public Uri? GetProxy(Uri destination) => new($"http://127.0.0.1:{((System.Net.IPEndPoint)_listener.LocalEndpoint).Port}");

        public bool IsBypassed(Uri host) => false;

        public void Dispose()
        {
            _stop.Cancel();
            _listener.Dispose();
            _stop.Dispose();
        }

        private async Task AcceptAsync()
        {
            try
            {
                while (true)
                {
                    using System.Net.Sockets.TcpClient tcp = await _listener.AcceptTcpClientAsync(_stop.Token);
                    await this.HandleAsync(tcp.GetStream());
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or System.Net.Sockets.SocketException or ObjectDisposedException)
            {
            }
        }

        private async Task HandleAsync(System.Net.Sockets.NetworkStream stream)
        {
            byte[] buf = new byte[8192];
            System.Text.StringBuilder sb = new();
            string req;
            while (true)
            {
                int read = await stream.ReadAsync(buf);
                if (read == 0)
                {
                    break;
                }
                req = sb.Append(System.Text.Encoding.ASCII.GetString(buf, 0, read)).ToString();
                int hdrEnd = req.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                if (hdrEnd >= 0)
                {
                    string? cl = req[..hdrEnd].Split("\r\n").FirstOrDefault(l => l.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase));
                    int contentLen = cl is null ? 0 : int.Parse(cl.Split(':')[1], System.Globalization.CultureInfo.InvariantCulture);
                    if (req.Length - hdrEnd - 4 >= contentLen)
                    {
                        break;
                    }
                }
            }

            req = sb.ToString();
            if (string.IsNullOrEmpty(req))
            {
                return;
            }
            string firstLine = req.Split("\r\n")[0];
            this.Calls.Enqueue(firstLine);
            string target = firstLine.Split(' ')[1];
            string path = Uri.TryCreate(target, UriKind.Absolute, out Uri? u) ? u.AbsolutePath : target;

            string body = path switch
            {
                "/api/poll/detail" => this.Wrap("""{"poll_id":"42","creator":1001,"question":"Q?","closed":0,"num_vote":0,"options":[{"option_id":"1","content":"A","votes":2,"voted":1,"voters":[1001,1002]}]}"""),
                "/api/poll/option/add" => this.Wrap("""{"options":[{"option_id":2,"content":"Bun bo","votes":1,"voted":true,"voters":["1003"]}]}"""),
                "/api/friend/profile/get" => this.Wrap("""{"uid":2002,"display_name":"Found"}"""),
                "/api/social/friend/getprofiles/v2" => this.Wrap("""{"changed_profiles":{}}"""),
                "/api/social/friend/getprofiles" => this.Wrap("""{"3003":{"uid":3003,"displayName":"Stranger Name"}}"""),
                "/api/group/getmg-v2" => this.Wrap("""{"gridInfoMap":{"999":{"name":"Team A","desc":"Desc","creatorId":"1001","adminIds":["1002"],"memVerList":["1003_1","1002_1","1001_1"],"totalMember":3,"setting":{"lockSendMsg":1}}},"removedsGroup":[]}"""),
                "/api/social/group/members" => this.Wrap("""{"profiles":{"1001":{"id":"1001","displayName":"Owner"},"1002":{"id":"1002","displayName":"Deputy"},"1003":{"id":"1003","displayName":"Member"}}}"""),
                "/api/friendboard/create" when target.Contains("version=0", StringComparison.Ordinal) || !this.Calls.Any(static c => c.Contains("/api/friendboard/list", StringComparison.Ordinal)) => """{"error_code":183,"error_message":"version"}""",
                "/api/friendboard/create" => this.Wrap("""{"id":"topic-99"}"""),
                "/api/friendboard/list" => this.Wrap("""{"version":15,"topics":[{"id":"topic-99","params":"{\"global_msg_id\":\"m1\",\"senderName\":\"Ban\",\"title\":\"Hello\"}"}]}"""),
                "/api/friendboard/multi_unpin" => """{"error_code":0,"data":{}}""",
                "/api/message/voice/upload" => this.Wrap("""{"aac":"https://cdn.test/voice.aac"}"""),
                "/api/message/forward" => this.Wrap("""{"msgId":"voice-msg-1"}"""),
                "/api/archivedchat/list" => this.Wrap("""{"version":7,"items":[{"id":"2002","type":0}]}"""),
                "/api/archivedchat/update" => this.Wrap("""{"version":8,"needSync":true}"""),
                "/api/gid/encrypt" => this.Wrap("""{"1001":"g_abc123456789"}"""),
                "/api/gid/decrypt" => this.Wrap("""{"g_abc123456789":"1001"}"""),
                "/api/znoise" => this.Wrap("""{"fids":{"1001":"z_1001"},"gids":["z_999"]}"""),
                "/api/social/profile/me-v2" => this.Wrap("""{"profile":{"userId":"1000","displayName":"My Zalo Name","zaloName":"My Zalo Name"}}"""),
                "/api/friend/search/by-user-name" => this.Wrap("""{"userId":"4004","displayName":"Nguyen A"}"""),
                "/api/friend/mget-qr" => this.Wrap("""{"2002":"https://zalo.me/qr/2002"}"""),
                "/api/friend/group/related" => this.Wrap("""{"groupRelateds":{"2002":["g1","g2"]}}"""),
                "/api/social/friend/onlines" => this.Wrap("""{"onlines":[{"userId":"2002","status":"{\"status\":\"Online\"}"}]}"""),
                "/api/hiddenconvers/get-all" => this.Wrap("""{"pin":"hash123","threads":[{"thread_id":"2002","is_group":0}]}"""),
                "/api/conv/autodelete/getConvers" => this.Wrap("""{"convers":[{"destId":"2002","isGroup":false,"ttl":86400000,"createdAt":1700000}]}"""),
                "/api/group/inv-box/list" => this.Wrap("""{"invitations":[{"groupInfo":{"groupId":"inv-g1","name":"Invite Group","totalMember":5},"inviterInfo":{"id":"2002","dName":"Ban"},"expiredTs":"1700009999"}]}"""),
                "/api/group/inv-box/join" or "/api/group/inv-box/mdel-inv" => """{"error_code":0,"data":{}}""",
                "/api/group/inv-box/inv-info" => this.Wrap("""{"groupInfo":{"groupId":"inv-g1","name":"Invite Group","totalMember":5},"inviterInfo":{"id":"2002","dName":"Ban"},"expiredTs":"1700009999"}"""),
                "/api/message/photo_original/upload" => this.Wrap("""{"finished":1,"chunkId":1,"photoId":"12345","normalUrl":"https://n.test/1.jpg","hdUrl":"https://h.test/1.jpg","thumbUrl":"https://t.test/1.jpg"}"""),
                "/api/message/photo_original/send" => this.Wrap("""{"msgId":"orig-m1"}"""),
                "/api/message/pull_mobile_msg" => this.Wrap("""{"status":1}"""),
                "/api/message/cancel_pull_mobile_msg" or "/api/message/delete_snapshot_mobile_msg" or "/api/syncmsg/confirm" => """{"error_code":0,"data":{}}""",
                "/api/social/friend/getclosedfriends" => this.Wrap("""[{"userId":"3003","displayName":"Close Friend","avatar":""}]"""),
                "/api/profile/upavatar" or "/api/social/del-avatars" or "/api/social/reuse-avatar" or "/api/social/profile/status" => this.Wrap("""{}"""),
                "/api/devices/linked" => this.Wrap("""{"devices":{"masterId":"master-1","lastUpdateTs":1700000000,"companions":[{"id":"c1"}]}}"""),
                "/keepalive" => this.Wrap("""{"config_version":777}"""),
                "/api/group/upavatar" or "/api/group/invite/multi" => this.Wrap("""{}"""),
                "/api/board/topic/listResponseEvent" => this.Wrap("""{"acceptMember":["2002"],"rejectMember":[]}"""),
                "/api/message/giphy/cates" => this.Wrap("""{"data_list":[{"id":1,"name":"reactions","enName":"Reactions","icon":"","type":1,"keywords":["hi"]}]}"""),
                "/api/message/giphy/dicts" => this.Wrap("""{"data_list":[{"id":"d1","enKeywords":["hello"],"viKeywords":["xin chao"]}]}"""),
                "/api/message/giphy/trending" => this.Wrap("""{"data_list":[{"id":"g1","original":{"url":"https://g.test/1.gif","width":100,"height":100}}]}"""),
                "/api/message/giphy/search" => this.Wrap("""{"data_list":[{"id":"g2","original":{"url":"https://g.test/2.gif","width":100,"height":100}}]}"""),
                "/api/message/sticker/tenor/mapping" => this.Wrap("""{"tenor_sticker_map":{"t1":{"id":"t1","cid":10,"eid":101}}}"""),
                var p when p.StartsWith("/api/voicecall/", StringComparison.Ordinal) => this.Wrap("""{"callId":999}"""),
                _ => """{"error_code":0,"data":{"msgId":"m1"}}""",
            };

            byte[] bytes = System.Text.Encoding.UTF8.GetBytes(body);
            string head = $"HTTP/1.1 200 OK\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n";
            await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes(head));
            await stream.WriteAsync(bytes);
        }

        private string Wrap(string innerJson)
        {
            string enc = Cryptography.ZaloCipher.EncodeAes(_key, $$"""{"error_code":0,"data":{{innerJson}}}""");
            return $$"""{"error_code":0,"data":{{JsonSerializer.Serialize(enc, ZaloJsonContext.Default.String)}}}""";
        }
    }
}
