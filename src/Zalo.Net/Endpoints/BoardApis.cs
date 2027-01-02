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
/// Endpoints for Group Polls (<c>/api/poll/*</c>), Group Board Notes (<c>/api/board/*</c>), and Official Zalo Reminders.
/// </summary>
internal static class BoardApis
{
    private const int DefaultZaloBoardColor = -16777216;

    private static string GetPollHost(ZaloSession session)
        => session.GetServiceUrl("group_poll")
        ?? session.GetServiceUrl("group")
        ?? ZaloConstants.Hosts.Group;

    private static string GetBoardHost(ZaloSession session)
        => session.GetServiceUrl("group_board")
        ?? session.GetServiceUrl("boards")
        ?? ZaloConstants.Hosts.GroupBoard;

    private static string GetFriendBoardHost(ZaloSession session)
        => session.GetServiceUrl("friend_board")
        ?? ZaloConstants.Hosts.FriendBoard;

    private static string MakePathAndQuery(string path)
        => $"{path}?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}";

    private static string MakeUrl(string host, string path)
        => $"{host.TrimEnd('/')}{path}?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}";

    private static JsonNode? DecryptDataNode(ZaloSession session, JsonNode? root)
    {
        if (root is null)
        {
            return null;
        }

        int topErr = root["error_code"]?.GetValue<int>() ?? 0;
        if (topErr != 0)
        {
            string msg = root["error_message"]?.GetValue<string>() ?? $"API error {topErr}";
            throw new ZaloApiException(msg, topErr);
        }

        JsonNode? dataField = root["data"];
        if (dataField is JsonValue val && val.TryGetValue(out string? encStr) && !string.IsNullOrEmpty(encStr))
        {
            string? decrypted = ZaloCipher.DecodeAes(session.Material.SecretKey, encStr);
            if (!string.IsNullOrEmpty(decrypted))
            {
                JsonNode? inner = JsonNode.Parse(decrypted);
                int innerErr = (inner as JsonObject)?["error_code"]?.GetValue<int>() ?? 0;
                if (innerErr != 0)
                {
                    string msg = (inner as JsonObject)?["error_message"]?.GetValue<string>() ?? $"API inner error {innerErr}";
                    throw new ZaloApiException(msg, innerErr);
                }
                JsonNode? innerData = (inner as JsonObject)?["data"] ?? inner;
                if (innerData is JsonValue strVal && strVal.TryGetValue(out string? nestedJson) && !string.IsNullOrWhiteSpace(nestedJson))
                {
                    string trimmed = nestedJson.Trim();
                    if ((trimmed.StartsWith('{') && trimmed.EndsWith('}')) || (trimmed.StartsWith('[') && trimmed.EndsWith(']')))
                    {
                        try { innerData = JsonNode.Parse(trimmed); } catch { }
                    }
                }
                return innerData;
            }
        }

        return dataField;
    }

    private static string? ReadIdString(JsonNode? node)
    {
        if (node is not JsonValue val)
        {
            return null;
        }
        if (val.TryGetValue(out string? s))
        {
            return s;
        }
        if (val.TryGetValue(out long l))
        {
            return l.ToString(CultureInfo.InvariantCulture);
        }
        return val.GetValueKind() == System.Text.Json.JsonValueKind.Number ? val.ToString() : null;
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
        if (val.TryGetValue(out string? s) && long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed))
        {
            return parsed;
        }
        return null;
    }

    private static int? ReadInt(JsonNode? node)
    {
        long? l = ReadLong(node);
        return l is >= int.MinValue and <= int.MaxValue ? (int)l.Value : null;
    }

    private static bool? ReadBool(JsonNode? node)
    {
        if (node is not JsonValue val)
        {
            return null;
        }
        if (val.TryGetValue(out bool b))
        {
            return b;
        }
        if (val.TryGetValue(out int i))
        {
            return i != 0;
        }
        if (val.TryGetValue(out long l))
        {
            return l != 0;
        }
        if (val.TryGetValue(out string? s))
        {
            if (bool.TryParse(s, out bool pb))
            {
                return pb;
            }
            if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int pi))
            {
                return pi != 0;
            }
        }
        return null;
    }

    private static ZaloPollDetail ParsePollDetail(JsonNode? dataNode, long fallbackPollId = 0, string fallbackQuestion = "")
    {
        if (dataNode is null)
        {
            return new ZaloPollDetail(fallbackPollId, "", fallbackQuestion, false, true, true, false, false, 0, 0, 0, []);
        }

        long pollId = ReadLong(dataNode["poll_id"]) ?? fallbackPollId;
        string creator = ReadIdString(dataNode["creator"]) ?? string.Empty;
        string question = ReadIdString(dataNode["question"]) ?? fallbackQuestion;
        bool closed = ReadBool(dataNode["closed"]) ?? false;
        bool multi = ReadBool(dataNode["allow_multi_choices"]) ?? true;
        bool addOpt = ReadBool(dataNode["allow_add_new_option"]) ?? true;
        bool anon = ReadBool(dataNode["is_anonymous"]) ?? false;
        bool hidePreview = ReadBool(dataNode["is_hide_vote_preview"]) ?? false;
        int numVote = ReadInt(dataNode["num_vote"]) ?? 0;
        long createdTime = ReadLong(dataNode["created_time"]) ?? 0;
        long expiredTime = ReadLong(dataNode["expired_time"]) ?? 0;

        List<ZaloPollOption> options = [];
        HashSet<string> distinctVoters = new(StringComparer.Ordinal);
        if (dataNode["options"] is JsonArray optsArr)
        {
            foreach (JsonNode? opt in optsArr)
            {
                if (opt is null)
                {
                    continue;
                }

                long optId = ReadLong(opt["option_id"]) ?? 0;
                string content = ReadIdString(opt["content"]) ?? string.Empty;
                int votes = ReadInt(opt["votes"]) ?? 0;
                bool voted = ReadBool(opt["voted"]) ?? false;
                List<string> voters = [];
                if (opt["voters"] is JsonArray votersArr)
                {
                    foreach (JsonNode? v in votersArr)
                    {
                        string? vId = ReadIdString(v);
                        if (!string.IsNullOrEmpty(vId))
                        {
                            voters.Add(vId);
                            _ = distinctVoters.Add(vId);
                        }
                    }
                }

                options.Add(new ZaloPollOption(optId, content, votes, voted, voters));
            }
        }

        if (numVote <= 0 && distinctVoters.Count > 0)
        {
            numVote = distinctVoters.Count;
        }

        return new ZaloPollDetail(
            pollId,
            creator,
            question,
            closed,
            multi,
            addOpt,
            anon,
            hidePreview,
            numVote,
            createdTime,
            expiredTime,
            options);
    }

    public static async Task<ZaloPollDetail> CreatePollAsync(
        ZaloHttpClient http, ZaloSession session, string groupId, ZaloPollCreateOptions options, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(groupId);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.Question);

        string host = GetPollHost(session);
        string pathAndQuery = MakePathAndQuery("/api/poll/create");

        JsonArray optsArray = [];
        if (options.Options is not null)
        {
            foreach (string optText in options.Options)
            {
                if (!string.IsNullOrWhiteSpace(optText))
                {
                    optsArray.Add((JsonNode?)optText.Trim());
                }
            }
        }

        JsonObject payload = new()
        {
            ["group_id"] = UndoApis.CleanGroupId(groupId),
            ["question"] = options.Question,
            ["options"] = optsArray,
            ["expired_time"] = options.ExpiredTime,
            ["pinAct"] = false,
            ["allow_multi_choices"] = options.AllowMultiChoices,
            ["allow_add_new_option"] = options.AllowAddNewOption,
            ["is_hide_vote_preview"] = options.HideVotePreview,
            ["is_anonymous"] = options.IsAnonymous,
            ["poll_type"] = 0,
            ["src"] = 1,
            ["imei"] = session.Material.Imei
        };

        string? encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
        if (string.IsNullOrEmpty(encryptedParams))
        {
            throw new ZaloApiException("Failed to encrypt CreatePoll payload");
        }

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync(
            "group_poll",
            host,
            pathAndQuery,
            HttpMethod.Post,
            () => new FormUrlEncodedContent([new KeyValuePair<string, string>("params", encryptedParams)]),
            ct: ct).ConfigureAwait(false);
        JsonNode? node = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? dataNode = DecryptDataNode(session, node) ?? node?["data"];

        return ParsePollDetail(dataNode, 0, options.Question);
    }

    public static async Task<ZaloPollDetail> GetPollDetailAsync(
        ZaloHttpClient http, ZaloSession session, long pollId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);

        string host = GetPollHost(session);

        JsonObject payload = new()
        {
            ["poll_id"] = pollId,
            ["imei"] = session.Material.Imei
        };

        string? encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
        if (string.IsNullOrEmpty(encryptedParams))
        {
            throw new ZaloApiException("Failed to encrypt GetPollDetail payload");
        }

        string pathAndQuery = $"{MakePathAndQuery("/api/poll/detail")}&params={Uri.EscapeDataString(encryptedParams)}";
        using HttpResponseMessage resp = await http.RequestWithFailoverAsync(
            "group_poll",
            host,
            pathAndQuery,
            HttpMethod.Get,
            ct: ct).ConfigureAwait(false);
        JsonNode? node = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? dataNode = DecryptDataNode(session, node) ?? node?["data"];

        return ParsePollDetail(dataNode, pollId);
    }

    public static async Task<ZaloPollDetail> VotePollAsync(
        ZaloHttpClient http, ZaloSession session, long pollId, long[] optionIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(optionIds);

        string host = GetPollHost(session);

        JsonArray optIdsArr = [];
        foreach (long id in optionIds)
        {
            optIdsArr.Add((JsonNode?)id);
        }

        JsonObject payload = new()
        {
            ["poll_id"] = pollId,
            ["option_ids"] = optIdsArr,
            ["imei"] = session.Material.Imei
        };

        string? encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
        if (string.IsNullOrEmpty(encryptedParams))
        {
            throw new ZaloApiException("Failed to encrypt VotePoll payload");
        }

        string pathAndQuery = $"{MakePathAndQuery("/api/poll/vote")}&params={Uri.EscapeDataString(encryptedParams)}";
        using HttpResponseMessage resp = await http.RequestWithFailoverAsync(
            "group_poll",
            host,
            pathAndQuery,
            HttpMethod.Get,
            ct: ct).ConfigureAwait(false);
        JsonNode? node = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? dataNode = DecryptDataNode(session, node) ?? node?["data"];

        return ParsePollDetail(dataNode, pollId);
    }

    public static async Task LockPollAsync(
        ZaloHttpClient http, ZaloSession session, long pollId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);

        string host = GetPollHost(session);
        string pathAndQuery = MakePathAndQuery("/api/poll/end");

        JsonObject payload = new()
        {
            ["poll_id"] = pollId,
            ["imei"] = session.Material.Imei
        };

        string? encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
        if (string.IsNullOrEmpty(encryptedParams))
        {
            throw new ZaloApiException("Failed to encrypt LockPoll payload");
        }

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync(
            "group_poll",
            host,
            pathAndQuery,
            HttpMethod.Post,
            () => new FormUrlEncodedContent([new KeyValuePair<string, string>("params", encryptedParams)]),
            ct: ct).ConfigureAwait(false);
        JsonNode? node = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        _ = DecryptDataNode(session, node);
    }

    public static async Task SharePollAsync(
        ZaloHttpClient http, ZaloSession session, long pollId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);

        string host = GetPollHost(session);
        string pathAndQuery = MakePathAndQuery("/api/poll/share");

        JsonObject payload = new()
        {
            ["poll_id"] = pollId,
            ["imei"] = session.Material.Imei
        };

        string? encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
        if (string.IsNullOrEmpty(encryptedParams))
        {
            throw new ZaloApiException("Failed to encrypt SharePoll payload");
        }

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync(
            "group_poll",
            host,
            pathAndQuery,
            HttpMethod.Post,
            () => new FormUrlEncodedContent([new KeyValuePair<string, string>("params", encryptedParams)]),
            ct: ct).ConfigureAwait(false);
        JsonNode? node = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        _ = DecryptDataNode(session, node);
    }

    public static async Task<ZaloBoardItem> CreateGroupNoteAsync(
        ZaloHttpClient http, ZaloSession session, string groupId, string title, bool pinToTop, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(groupId);
        ArgumentException.ThrowIfNullOrWhiteSpace(title);

        string host = GetBoardHost(session);
        string url = MakeUrl(host, "/api/board/topic/createv2");

        JsonObject titleParams = new()
        {
            ["title"] = title
        };

        JsonObject payload = new()
        {
            ["grid"] = UndoApis.CleanGroupId(groupId),
            ["type"] = 0,
            ["color"] = DefaultZaloBoardColor,
            ["emoji"] = string.Empty,
            ["startTime"] = -1,
            ["duration"] = -1,
            ["params"] = titleParams.ToJsonString(),
            ["repeat"] = 0,
            ["src"] = 1,
            ["imei"] = session.Material.Imei,
            ["pinAct"] = pinToTop ? 1 : 0
        };

        string? encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
        if (string.IsNullOrEmpty(encryptedParams))
        {
            throw new ZaloApiException("Failed to encrypt CreateGroupNote payload");
        }

        using FormUrlEncodedContent body = new([new KeyValuePair<string, string>("params", encryptedParams)]);
        using HttpResponseMessage resp = await http.RequestAsync(url, HttpMethod.Post, body: body, ct: ct).ConfigureAwait(false);
        JsonNode? node = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? dataNode = DecryptDataNode(session, node) ?? node?["data"];

        string id = dataNode?["id"]?.GetValue<string>() ?? string.Empty;
        string creatorId = dataNode?["creatorId"]?.GetValue<string>() ?? session.Material.Uid;
        long createTime = dataNode?["createTime"]?.GetValue<long>() ?? 0;
        long editTime = dataNode?["editTime"]?.GetValue<long>() ?? createTime;

        return new ZaloBoardItem(id, 1, title, creatorId, createTime, editTime);
    }

    public static async Task<ZaloBoardItem> EditGroupNoteAsync(
        ZaloHttpClient http, ZaloSession session, string groupId, string topicId, string title, bool pinToTop, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(groupId);
        ArgumentException.ThrowIfNullOrWhiteSpace(topicId);
        ArgumentException.ThrowIfNullOrWhiteSpace(title);

        string host = GetBoardHost(session);
        string url = MakeUrl(host, "/api/board/topic/updatev2");

        JsonObject titleParams = new()
        {
            ["title"] = title
        };

        JsonObject payload = new()
        {
            ["grid"] = UndoApis.CleanGroupId(groupId),
            ["type"] = 0,
            ["color"] = DefaultZaloBoardColor,
            ["emoji"] = string.Empty,
            ["startTime"] = -1,
            ["duration"] = -1,
            ["params"] = titleParams.ToJsonString(),
            ["topicId"] = topicId,
            ["repeat"] = 0,
            ["imei"] = session.Material.Imei,
            ["pinAct"] = pinToTop ? 1 : 2
        };

        string? encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
        if (string.IsNullOrEmpty(encryptedParams))
        {
            throw new ZaloApiException("Failed to encrypt EditGroupNote payload");
        }

        using FormUrlEncodedContent body = new([new KeyValuePair<string, string>("params", encryptedParams)]);
        using HttpResponseMessage resp = await http.RequestAsync(url, HttpMethod.Post, body: body, ct: ct).ConfigureAwait(false);
        JsonNode? node = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? dataNode = DecryptDataNode(session, node) ?? node?["data"];

        string id = dataNode?["id"]?.GetValue<string>() ?? topicId;
        string creatorId = dataNode?["creatorId"]?.GetValue<string>() ?? session.Material.Uid;
        long createTime = dataNode?["createTime"]?.GetValue<long>() ?? 0;
        long editTime = dataNode?["editTime"]?.GetValue<long>() ?? createTime;

        return new ZaloBoardItem(id, 1, title, creatorId, createTime, editTime);
    }

    public static async Task<IReadOnlyList<ZaloBoardItem>> GetGroupBoardListAsync(
        ZaloHttpClient http, ZaloSession session, string groupId, int page, int count, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(groupId);

        string host = GetBoardHost(session);
        string url = MakeUrl(host, "/api/board/list");

        JsonObject payload = new()
        {
            ["group_id"] = UndoApis.CleanGroupId(groupId),
            ["board_type"] = 0,
            ["page"] = page > 0 ? page : 1,
            ["count"] = count > 0 ? count : 20,
            ["last_id"] = 0,
            ["last_type"] = 0,
            ["imei"] = session.Material.Imei
        };

        string? encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
        if (string.IsNullOrEmpty(encryptedParams))
        {
            throw new ZaloApiException("Failed to encrypt GetGroupBoardList payload");
        }

        string requestUrl = $"{url}&params={Uri.EscapeDataString(encryptedParams)}";
        using HttpResponseMessage resp = await http.RequestAsync(requestUrl, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? node = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? dataNode;
        try
        {
            dataNode = DecryptDataNode(session, node) ?? node?["data"];
        }
        catch (ZaloApiException ex) when (ex.Code is -1 or 211)
        {
            return [];
        }

        List<ZaloBoardItem> results = [];
        if (dataNode?["items"] is JsonArray itemsArr)
        {
            foreach (JsonNode? item in itemsArr)
            {
                if (item is null)
                {
                    continue;
                }

                int boardType = item["board_type"]?.GetValue<int>() ?? 1;
                JsonNode? detail = item["data"];
                if (detail is null)
                {
                    continue;
                }

                if (boardType == 3)
                {
                    string pollId = (ReadLong(detail["poll_id"]) ?? 0).ToString(CultureInfo.InvariantCulture);
                    string question = ReadIdString(detail["question"]) ?? string.Empty;
                    string creator = ReadIdString(detail["creator"]) ?? string.Empty;
                    long created = ReadLong(detail["created_time"]) ?? 0;
                    long updated = ReadLong(detail["updated_time"]) ?? created;
                    results.Add(new ZaloBoardItem(pollId, boardType, question, creator, created, updated));
                }
                else
                {
                    string id = detail["id"]?.ToString() ?? string.Empty;
                    string creator = detail["creatorId"]?.ToString() ?? string.Empty;
                    long created = detail["createTime"]?.GetValue<long>() ?? 0;
                    long updated = detail["editTime"]?.GetValue<long>() ?? created;
                    string title = string.Empty;

                    JsonNode? paramsField = detail["params"];
                    if (paramsField is JsonValue pVal && pVal.TryGetValue(out string? pStr) && !string.IsNullOrWhiteSpace(pStr))
                    {
                        try
                        {
                            JsonNode? parsedP = JsonNode.Parse(pStr);
                            title = parsedP?["title"]?.GetValue<string>() ?? pStr;
                        }
                        catch
                        {
                            title = pStr;
                        }
                    }
                    else if (paramsField is JsonObject pObj)
                    {
                        title = pObj["title"]?.GetValue<string>() ?? string.Empty;
                    }

                    results.Add(new ZaloBoardItem(id, boardType, title, creator, created, updated));
                }
            }
        }

        return results;
    }

    private static ZaloReminderItem ParseReminderItem(JsonNode? node, string fallbackThreadId, bool isGroup, string fallbackId = "", string fallbackTitle = "")
    {
        if (node is null)
        {
            return new ZaloReminderItem(fallbackId, fallbackThreadId, isGroup, fallbackTitle);
        }

        string id = node["reminderId"]?.ToString() ?? node["id"]?.ToString() ?? fallbackId;
        string creatorId = node["creatorUid"]?.ToString() ?? node["creatorId"]?.ToString() ?? string.Empty;
        string emoji = node["emoji"]?.GetValue<string>() ?? "⏰";
        long startTime = node["startTime"]?.GetValue<long>() ?? 0;
        long createTime = node["createTime"]?.GetValue<long>() ?? 0;
        int repeatInt = node["repeat"]?.GetValue<int>() ?? 0;
        ZaloReminderRepeatMode repeat = Enum.IsDefined(typeof(ZaloReminderRepeatMode), repeatInt)
            ? (ZaloReminderRepeatMode)repeatInt
            : ZaloReminderRepeatMode.None;

        string title = fallbackTitle;
        JsonNode? paramsNode = node["params"];
        if (paramsNode is JsonObject pObj)
        {
            title = pObj["title"]?.GetValue<string>() ?? fallbackTitle;
        }
        else if (paramsNode is JsonValue pVal && pVal.TryGetValue(out string? pStr) && !string.IsNullOrWhiteSpace(pStr))
        {
            try
            {
                JsonNode? parsed = JsonNode.Parse(pStr);
                title = parsed?["title"]?.GetValue<string>() ?? fallbackTitle;
            }
            catch
            {
                title = pStr;
            }
        }

        return new ZaloReminderItem(id, fallbackThreadId, isGroup, title, creatorId, emoji, startTime, repeat, createTime);
    }

    public static async Task<ZaloReminderItem> CreateReminderAsync(
        ZaloHttpClient http, ZaloSession session, string threadId, bool isGroup, ZaloReminderOptions options, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(threadId);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.Title);

        string host = GetBoardHost(session);
        string path = isGroup ? "/api/board/topic/createv2" : "/api/board/oneone/create";
        string url = MakeUrl(host, path);

        long startTime = options.StartTimeMs > 0 ? options.StartTimeMs : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        string emoji = options.Emoji ?? "⏰";
        int repeat = (int)options.Repeat;

        JsonObject payload;
        if (!isGroup)
        {
            JsonObject objectData = new()
            {
                ["toUid"] = threadId,
                ["type"] = 0,
                ["color"] = -16245706,
                ["emoji"] = emoji,
                ["startTime"] = startTime,
                ["duration"] = -1,
                ["params"] = new JsonObject { ["title"] = options.Title },
                ["needPin"] = false,
                ["repeat"] = repeat,
                ["creatorUid"] = session.Uid,
                ["src"] = 1
            };

            payload = new JsonObject
            {
                ["objectData"] = objectData.ToJsonString(),
                ["imei"] = session.Material.Imei
            };
        }
        else
        {
            JsonObject titleObj = new() { ["title"] = options.Title };
            payload = new JsonObject
            {
                ["grid"] = threadId,
                ["type"] = 0,
                ["color"] = DefaultZaloBoardColor,
                ["emoji"] = emoji,
                ["startTime"] = startTime,
                ["duration"] = -1,
                ["params"] = titleObj.ToJsonString(),
                ["repeat"] = repeat,
                ["src"] = 1,
                ["imei"] = session.Material.Imei,
                ["pinAct"] = options.PinAct ? 1 : 0
            };
        }

        string? encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
        if (string.IsNullOrEmpty(encryptedParams))
        {
            throw new ZaloApiException("Failed to encrypt CreateReminder payload");
        }

        using FormUrlEncodedContent body = new([new KeyValuePair<string, string>("params", encryptedParams)]);
        using HttpResponseMessage resp = await http.RequestAsync(url, HttpMethod.Post, body: body, ct: ct).ConfigureAwait(false);
        JsonNode? node = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? dataNode = DecryptDataNode(session, node) ?? node?["data"];

        return ParseReminderItem(dataNode, threadId, isGroup, "", options.Title);
    }

    public static async Task<ZaloReminderItem> EditReminderAsync(
        ZaloHttpClient http, ZaloSession session, string threadId, bool isGroup, string reminderId, ZaloReminderOptions options, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(threadId);
        ArgumentException.ThrowIfNullOrWhiteSpace(reminderId);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.Title);

        string host = GetBoardHost(session);
        string path = isGroup ? "/api/board/topic/updatev2" : "/api/board/oneone/update";
        string url = MakeUrl(host, path);

        long startTime = options.StartTimeMs > 0 ? options.StartTimeMs : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        string emoji = options.Emoji ?? "⏰";
        int repeat = (int)options.Repeat;

        JsonObject payload;
        if (!isGroup)
        {
            JsonObject objectData = new()
            {
                ["toUid"] = threadId,
                ["type"] = 0,
                ["color"] = DefaultZaloBoardColor,
                ["emoji"] = emoji,
                ["startTime"] = startTime,
                ["duration"] = -1,
                ["params"] = new JsonObject { ["title"] = options.Title },
                ["needPin"] = false,
                ["reminderId"] = reminderId,
                ["repeat"] = repeat
            };

            payload = new JsonObject
            {
                ["objectData"] = objectData.ToJsonString()
            };
        }
        else
        {
            JsonObject titleObj = new() { ["title"] = options.Title };
            payload = new JsonObject
            {
                ["grid"] = threadId,
                ["type"] = 0,
                ["color"] = DefaultZaloBoardColor,
                ["emoji"] = emoji,
                ["startTime"] = startTime,
                ["duration"] = -1,
                ["params"] = titleObj.ToJsonString(),
                ["topicId"] = reminderId,
                ["repeat"] = repeat,
                ["imei"] = session.Material.Imei,
                ["pinAct"] = options.PinAct ? 1 : 2
            };
        }

        string? encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
        if (string.IsNullOrEmpty(encryptedParams))
        {
            throw new ZaloApiException("Failed to encrypt EditReminder payload");
        }

        using FormUrlEncodedContent body = new([new KeyValuePair<string, string>("params", encryptedParams)]);
        using HttpResponseMessage resp = await http.RequestAsync(url, HttpMethod.Post, body: body, ct: ct).ConfigureAwait(false);
        JsonNode? node = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? dataNode = DecryptDataNode(session, node) ?? node?["data"];

        return ParseReminderItem(dataNode, threadId, isGroup, reminderId, options.Title);
    }

    public static async Task RemoveReminderAsync(
        ZaloHttpClient http, ZaloSession session, string threadId, bool isGroup, string reminderId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(threadId);
        ArgumentException.ThrowIfNullOrWhiteSpace(reminderId);

        string host = GetBoardHost(session);
        string path = isGroup ? "/api/board/topic/remove" : "/api/board/oneone/remove";
        string url = MakeUrl(host, path);

        JsonObject payload = isGroup
            ? new JsonObject
            {
                ["grid"] = threadId,
                ["topicId"] = reminderId,
                ["imei"] = session.Material.Imei
            }
            : new JsonObject
            {
                ["uid"] = threadId,
                ["reminderId"] = reminderId
            };

        string? encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
        if (string.IsNullOrEmpty(encryptedParams))
        {
            throw new ZaloApiException("Failed to encrypt RemoveReminder payload");
        }

        using FormUrlEncodedContent body = new([new KeyValuePair<string, string>("params", encryptedParams)]);
        using HttpResponseMessage resp = await http.RequestAsync(url, HttpMethod.Post, body: body, ct: ct).ConfigureAwait(false);
        JsonNode? node = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        _ = DecryptDataNode(session, node);
    }

    public static async Task<ZaloReminderItem> GetReminderAsync(
        ZaloHttpClient http, ZaloSession session, string reminderId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(reminderId);

        string host = GetBoardHost(session);
        string url = MakeUrl(host, "/api/board/topic/getReminder");

        JsonObject payload = new()
        {
            ["eventId"] = reminderId,
            ["imei"] = session.Material.Imei
        };

        string? encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
        if (string.IsNullOrEmpty(encryptedParams))
        {
            throw new ZaloApiException("Failed to encrypt GetReminder payload");
        }

        string requestUrl = $"{url}&params={Uri.EscapeDataString(encryptedParams)}";
        using HttpResponseMessage resp = await http.RequestAsync(requestUrl, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? node = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? dataNode = DecryptDataNode(session, node) ?? node?["data"];

        string groupId = dataNode?["groupId"]?.GetValue<string>() ?? string.Empty;
        return ParseReminderItem(dataNode, groupId, true, reminderId);
    }

    public static async Task<IReadOnlyList<ZaloReminderItem>> GetListReminderAsync(
        ZaloHttpClient http, ZaloSession session, string threadId, bool isGroup, int page, int count, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(threadId);

        string host = GetBoardHost(session);
        string path = isGroup ? "/api/board/listReminder" : "/api/board/oneone/list";
        string url = MakeUrl(host, path);

        JsonObject objectData = new()
        {
            [isGroup ? "group_id" : "uid"] = isGroup ? UndoApis.CleanGroupId(threadId) : threadId,
            ["board_type"] = 1,
            ["page"] = page > 0 ? page : 1,
            ["count"] = count > 0 ? count : 20,
            ["last_id"] = 0,
            ["last_type"] = 0
        };

        JsonObject payload = new()
        {
            ["objectData"] = objectData.ToJsonString()
        };
        if (isGroup)
        {
            payload["imei"] = session.Material.Imei;
        }

        string? encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
        if (string.IsNullOrEmpty(encryptedParams))
        {
            throw new ZaloApiException("Failed to encrypt GetListReminder payload");
        }

        string requestUrl = $"{url}&params={Uri.EscapeDataString(encryptedParams)}";
        using HttpResponseMessage resp = await http.RequestAsync(requestUrl, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? node = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? dataNode;
        try
        {
            dataNode = DecryptDataNode(session, node) ?? node?["data"];
        }
        catch (ZaloApiException ex) when (ex.Code is -1 or 211)
        {
            return [];
        }

        List<ZaloReminderItem> results = [];
        JsonArray? arr = dataNode as JsonArray ?? (dataNode as JsonObject)?["items"] as JsonArray;
        if (arr is not null)
        {
            foreach (JsonNode? item in arr)
            {
                if (item is not null)
                {
                    results.Add(ParseReminderItem(item, threadId, isGroup));
                }
            }
        }

        return results;
    }

    public static async Task<IReadOnlyList<ZaloPollOption>> AddPollOptionsAsync(
        ZaloHttpClient http, ZaloSession session, long pollId, IReadOnlyList<string> newOptions, long[]? votedOptionIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(newOptions);

        JsonArray entries = [];
        foreach (string raw in newOptions)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }
            entries.Add((JsonNode)new JsonObject
            {
                ["content"] = raw.Trim(),
                ["voted"] = true,
            });
        }

        if (entries.Count == 0)
        {
            throw new ArgumentException("At least one non-empty poll option is required.", nameof(newOptions));
        }

        JsonArray votedArr = [];
        if (votedOptionIds is not null)
        {
            foreach (long id in votedOptionIds)
            {
                votedArr.Add((JsonNode?)id);
            }
        }

        JsonObject payload = new()
        {
            ["poll_id"] = pollId,
            ["new_options"] = entries.ToJsonString(),
            ["voted_option_ids"] = votedArr,
            ["imei"] = session.Material.Imei,
        };

        string host = GetPollHost(session);
        string? encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
        if (string.IsNullOrEmpty(encryptedParams))
        {
            throw new ZaloApiException("Failed to encrypt AddPollOptions payload");
        }

        string pathAndQuery = $"{MakePathAndQuery("/api/poll/option/add")}&params={Uri.EscapeDataString(encryptedParams)}";
        using HttpResponseMessage resp = await http.RequestWithFailoverAsync("group_poll", host, pathAndQuery, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? node = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? dataNode = DecryptDataNode(session, node) ?? node?["data"];

        ZaloPollDetail parsed = ParsePollDetail(dataNode, pollId);
        return parsed.Options;
    }

    public static async Task<string> PinMessageAsync(
        ZaloHttpClient http, ZaloSession session, string threadId, ZaloThreadType threadType, ZaloPinMessageOptions message, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(threadId);
        ArgumentNullException.ThrowIfNull(message);
        ArgumentException.ThrowIfNullOrWhiteSpace(message.MsgId);

        bool isGroup = threadType == ZaloThreadType.Group;
        string cleanTarget = isGroup ? UndoApis.CleanGroupId(threadId) : threadId.Trim();
        string senderUid = string.IsNullOrWhiteSpace(message.SenderUid) ? session.Uid : message.SenderUid.Trim();

        JsonObject topicParams = new()
        {
            ["client_msg_id"] = string.IsNullOrWhiteSpace(message.CliMsgId) ? message.MsgId : message.CliMsgId,
            ["global_msg_id"] = message.MsgId,
            ["senderUid"] = senderUid,
            ["senderName"] = message.SenderName ?? string.Empty,
            ["title"] = string.IsNullOrWhiteSpace(message.PreviewText) ? "[Tin nhắn]" : message.PreviewText.Trim(),
            ["msg_type"] = message.CliMsgType > 0 ? message.CliMsgType : 1,
        };
        string topicParamsJson = topicParams.ToJsonString();

        if (isGroup)
        {
            string host = GetBoardHost(session);
            JsonObject payload = new()
            {
                ["grid"] = cleanTarget,
                ["type"] = 2,
                ["color"] = DefaultZaloBoardColor,
                ["emoji"] = string.Empty,
                ["startTime"] = -1,
                ["duration"] = -1,
                ["params"] = topicParamsJson,
                ["pinAct"] = 1,
                ["repeat"] = 0,
                ["imei"] = session.Material.Imei,
            };

            string encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
            string pathAndQuery = MakePathAndQuery("/api/board/topic/createv2");
            using HttpResponseMessage resp = await http.RequestWithFailoverAsync(
                "group_board",
                host,
                pathAndQuery,
                HttpMethod.Post,
                () => new FormUrlEncodedContent([new KeyValuePair<string, string>("params", encryptedParams)]),
                ct: ct).ConfigureAwait(false);
            JsonNode? node = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
            JsonNode? dataNode = DecryptDataNode(session, node);
            return ExtractTopicId(dataNode, node);
        }

        string friendHost = GetFriendBoardHost(session);
        async Task<(int ErrorCode, string? ErrorMessage, string TopicId)> SendOneOnePinAsync(long version)
        {
            JsonObject payload = new()
            {
                ["conversationId"] = cleanTarget,
                ["topic"] = new JsonObject
                {
                    ["type"] = 2,
                    ["color"] = DefaultZaloBoardColor,
                    ["emoji"] = string.Empty,
                    ["startTime"] = -1,
                    ["duration"] = -1,
                    ["repeat"] = 0,
                    ["src"] = -1,
                    ["pinAct"] = 1,
                    ["params"] = topicParamsJson,
                },
                ["version"] = version,
                ["lang"] = "vi",
            };
            string enc = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
            string pathAndQuery = $"{MakePathAndQuery("/api/friendboard/create")}&params={Uri.EscapeDataString(enc)}";
            using HttpResponseMessage resp = await http.RequestWithFailoverAsync("friend_board", friendHost, pathAndQuery, HttpMethod.Get, ct: ct).ConfigureAwait(false);
            JsonNode? node = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
            JsonNode? unwrapped = StickerApis.UnwrapDecrypt(node, session.Material.SecretKey);
            int code = ReadInt(unwrapped?["error_code"]) ?? ReadInt(node?["error_code"]) ?? 0;
            string? msg = ReadIdString(unwrapped?["error_message"]) ?? ReadIdString(node?["error_message"]);
            string topicId = code == 0 ? ExtractTopicId(unwrapped?["data"] ?? unwrapped, node) : string.Empty;
            return (code, msg, topicId);
        }

        (int errCode, string? errMsg, string createdTopicId) = await SendOneOnePinAsync(0).ConfigureAwait(false);
        if (errCode == 183)
        {
            (_, long liveVer) = await GetPinnedMessagesWithVersionAsync(http, session, threadId, threadType, ct).ConfigureAwait(false);
            (errCode, errMsg, createdTopicId) = await SendOneOnePinAsync(liveVer).ConfigureAwait(false);
        }

        if (errCode != 0)
        {
            throw new ZaloApiException(errMsg ?? $"PinMessage failed ({errCode})", errCode);
        }

        return createdTopicId;
    }

    public static async Task UnpinMessageAsync(
        ZaloHttpClient http, ZaloSession session, string threadId, ZaloThreadType threadType, string topicId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(threadId);
        ArgumentException.ThrowIfNullOrWhiteSpace(topicId);

        bool isGroup = threadType == ZaloThreadType.Group;
        string cleanTarget = isGroup ? UndoApis.CleanGroupId(threadId) : threadId.Trim();
        string serviceKey = isGroup ? "group_board" : "friend_board";
        string host = isGroup ? GetBoardHost(session) : GetFriendBoardHost(session);
        string path = isGroup ? "/api/board/multi_unpin" : "/api/friendboard/multi_unpin";

        async Task<(int ErrorCode, string? ErrorMessage)> SendUnpinAsync(long version)
        {
            JsonArray topicsArr =
            [
                new JsonObject
                {
                    ["topicId"] = topicId.Trim(),
                    ["topicType"] = 2,
                }
            ];
            JsonObject payload = isGroup
                ? new JsonObject
                {
                    ["grid"] = cleanTarget,
                    ["topics"] = topicsArr,
                    ["boardVersion"] = version,
                }
                : new JsonObject
                {
                    ["conversationId"] = cleanTarget,
                    ["topics"] = topicsArr,
                    ["version"] = version,
                    ["lang"] = "vi",
                };

            string enc = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
            string pathAndQuery = $"{MakePathAndQuery(path)}&params={Uri.EscapeDataString(enc)}";
            using HttpResponseMessage resp = await http.RequestWithFailoverAsync(serviceKey, host, pathAndQuery, HttpMethod.Get, ct: ct).ConfigureAwait(false);
            JsonNode? node = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
            JsonNode? unwrapped = StickerApis.UnwrapDecrypt(node, session.Material.SecretKey);
            int code = ReadInt(unwrapped?["error_code"]) ?? ReadInt(node?["error_code"]) ?? 0;
            string? msg = ReadIdString(unwrapped?["error_message"]) ?? ReadIdString(node?["error_message"]);
            return (code, msg);
        }

        (int errCode, string? errMsg) = await SendUnpinAsync(0).ConfigureAwait(false);
        if (errCode == 183)
        {
            (_, long liveVer) = await GetPinnedMessagesWithVersionAsync(http, session, threadId, threadType, ct).ConfigureAwait(false);
            (errCode, errMsg) = await SendUnpinAsync(liveVer).ConfigureAwait(false);
        }

        if (errCode != 0)
        {
            throw new ZaloApiException(errMsg ?? $"UnpinMessage failed ({errCode})", errCode);
        }
    }

    public static async Task<IReadOnlyList<ZaloPinnedMessageTopic>> GetPinnedMessagesAsync(
        ZaloHttpClient http, ZaloSession session, string threadId, ZaloThreadType threadType, CancellationToken ct)
    {
        (IReadOnlyList<ZaloPinnedMessageTopic> topics, _) = await GetPinnedMessagesWithVersionAsync(http, session, threadId, threadType, ct).ConfigureAwait(false);
        return topics;
    }

    private static async Task<(IReadOnlyList<ZaloPinnedMessageTopic> Topics, long Version)> GetPinnedMessagesWithVersionAsync(
        ZaloHttpClient http, ZaloSession session, string threadId, ZaloThreadType threadType, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(threadId);

        bool isGroup = threadType == ZaloThreadType.Group;
        string cleanTarget = isGroup ? UndoApis.CleanGroupId(threadId) : threadId.Trim();

        if (isGroup)
        {
            string host = GetBoardHost(session);
            JsonObject pinListPayload = new()
            {
                ["groupId"] = cleanTarget,
                ["boardVersion"] = 0,
                ["imei"] = session.Material.Imei,
            };
            string encPinList = ZaloCipher.EncodeAes(session.Material.SecretKey, pinListPayload.ToJsonString());
            string pinListPath = $"{MakePathAndQuery("/api/board/pin/list")}&params={Uri.EscapeDataString(encPinList)}";

            try
            {
                using HttpResponseMessage resp = await http.RequestWithFailoverAsync("group_board", host, pinListPath, HttpMethod.Get, ct: ct).ConfigureAwait(false);
                JsonNode? node = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
                JsonNode? dataNode = DecryptDataNode(session, node);
                return ParsePinnedMessageTopics(dataNode, node);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                JsonObject boardListPayload = new()
                {
                    ["group_id"] = cleanTarget,
                    ["board_type"] = 0,
                    ["page"] = 0,
                    ["count"] = 50,
                    ["last_id"] = 0,
                    ["last_type"] = 0,
                    ["imei"] = session.Material.Imei,
                };
                string encBoardList = ZaloCipher.EncodeAes(session.Material.SecretKey, boardListPayload.ToJsonString());
                string boardListPath = $"{MakePathAndQuery("/api/board/list")}&params={Uri.EscapeDataString(encBoardList)}";
                using HttpResponseMessage fbResp = await http.RequestWithFailoverAsync("group_board", host, boardListPath, HttpMethod.Get, ct: ct).ConfigureAwait(false);
                JsonNode? fbNode = await ZaloHttpClient.ReadJsonAsync(fbResp, ct).ConfigureAwait(false);
                JsonNode? fbData = DecryptDataNode(session, fbNode);
                return ParsePinnedMessageTopics(fbData, fbNode);
            }
        }

        string friendHost = GetFriendBoardHost(session);
        JsonObject oneOnePayload = new()
        {
            ["conversationId"] = cleanTarget,
            ["version"] = 0,
        };
        string encOneOne = ZaloCipher.EncodeAes(session.Material.SecretKey, oneOnePayload.ToJsonString());
        string oneOnePath = $"{MakePathAndQuery("/api/friendboard/list")}&params={Uri.EscapeDataString(encOneOne)}";
        using HttpResponseMessage ooResp = await http.RequestWithFailoverAsync("friend_board", friendHost, oneOnePath, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? ooNode = await ZaloHttpClient.ReadJsonAsync(ooResp, ct).ConfigureAwait(false);
        JsonNode? ooData = DecryptDataNode(session, ooNode);
        return ParsePinnedMessageTopics(ooData, ooNode);
    }

    private static string ExtractTopicId(JsonNode? dataNode, JsonNode? rootNode)
    {
        if (dataNode is JsonValue dv && dv.TryGetValue(out string? str) && !string.IsNullOrWhiteSpace(str))
        {
            if (str.TrimStart().StartsWith('{'))
            {
                try { dataNode = JsonNode.Parse(str.Trim()); } catch { return str.Trim(); }
            }
            else
            {
                return str.Trim();
            }
        }

        return ReadIdString(dataNode?["topic"]?["id"])
            ?? ReadIdString(dataNode?["topic"]?["topicId"])
            ?? ReadIdString(dataNode?["id"])
            ?? ReadIdString(dataNode?["topicId"])
            ?? ReadIdString(dataNode?["data"]?["id"])
            ?? ReadIdString(dataNode?["data"]?["topicId"])
            ?? ReadIdString(rootNode?["id"])
            ?? string.Empty;
    }

    private static (IReadOnlyList<ZaloPinnedMessageTopic> Topics, long Version) ParsePinnedMessageTopics(JsonNode? dataNode, JsonNode? rootNode)
    {
        if (dataNode is JsonValue sv && sv.TryGetValue(out string? s) && !string.IsNullOrWhiteSpace(s))
        {
            try { dataNode = JsonNode.Parse(s.Trim()); } catch { }
        }

        long version = ReadLong(dataNode?["version"] ?? dataNode?["boardVersion"] ?? rootNode?["version"] ?? rootNode?["boardVersion"]) ?? 0;

        List<JsonNode> rawItems = [];
        if (dataNode is JsonArray directArr)
        {
            foreach (JsonNode? it in directArr)
            {
                if (it is not null)
                {
                    rawItems.Add(it);
                }
            }
        }
        else if (dataNode is JsonObject map)
        {
            foreach (string key in new[] { "topics", "topic", "items", "data", "boards" })
            {
                if (map[key] is JsonArray subArr)
                {
                    foreach (JsonNode? it in subArr)
                    {
                        if (it is not null)
                        {
                            rawItems.Add(it);
                        }
                    }
                }
                else if (map[key] is JsonObject singleObj)
                {
                    rawItems.Add(singleObj);
                }
            }
        }

        List<ZaloPinnedMessageTopic> topics = [];
        foreach (JsonNode item in rawItems)
        {
            string topicId = ReadIdString(item["id"] ?? item["topicId"]) ?? string.Empty;
            if (string.IsNullOrEmpty(topicId))
            {
                continue;
            }

            List<string> msgIds = [];
            string senderName = string.Empty;
            string preview = string.Empty;

            JsonNode? paramsNode = item["params"];
            if (paramsNode is JsonValue pv && pv.TryGetValue(out string? pStr) && !string.IsNullOrWhiteSpace(pStr))
            {
                try { paramsNode = JsonNode.Parse(pStr.Trim()); } catch { paramsNode = null; }
            }

            if (paramsNode is JsonObject pObj)
            {
                foreach (string msgKey in new[] { "global_msg_id", "client_msg_id", "msgId", "cliMsgId" })
                {
                    string? mid = ReadIdString(pObj[msgKey]);
                    if (!string.IsNullOrEmpty(mid) && mid != "0" && !msgIds.Contains(mid))
                    {
                        msgIds.Add(mid);
                    }
                }

                senderName = ReadIdString(pObj["senderName"] ?? pObj["sender"])?.Trim() ?? string.Empty;
                preview = ReadIdString(pObj["title"] ?? pObj["msg"])?.Trim() ?? string.Empty;
            }

            topics.Add(new ZaloPinnedMessageTopic(topicId, msgIds, senderName, preview, version));
        }

        return (topics, version);
    }

    public static async Task<ZaloReminderResponses> GetReminderResponsesAsync(
        ZaloHttpClient http, ZaloSession session, string reminderId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(reminderId);

        string host = GetBoardHost(session);
        JsonObject payload = new() { ["eventId"] = reminderId.Trim() };
        string enc = Uri.EscapeDataString(ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString()));
        string path = $"{MakePathAndQuery("/api/board/topic/listResponseEvent")}&params={enc}";

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync("group_board", host, path, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? json = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? root = StickerApis.UnwrapDecrypt(json, session.Material.SecretKey);
        int errorCode = root?["error_code"]?.GetValue<int>() ?? json?["error_code"]?.GetValue<int>() ?? 0;
        if (errorCode != 0)
        {
            throw new ZaloApiException(ReadIdString(root?["error_message"] ?? json?["error_message"]) ?? $"GetReminderResponses failed ({errorCode})", errorCode);
        }

        JsonNode? data = root?["data"] ?? root;
        static List<string> ReadUidList(JsonNode? node)
        {
            List<string> list = [];
            if (node is JsonArray arr)
            {
                foreach (JsonNode? item in arr)
                {
                    if (ReadIdString(item) is { Length: > 0 } uid)
                    {
                        list.Add(uid);
                    }
                }
            }
            return list;
        }

        return new ZaloReminderResponses(
            ReadUidList(data?["acceptMember"]),
            ReadUidList(data?["rejectMember"]));
    }
}
