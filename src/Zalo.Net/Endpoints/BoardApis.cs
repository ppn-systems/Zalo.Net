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
internal static partial class BoardApis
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
        => EndpointSupport.MakePathAndQuery(path);

    private static string MakeUrl(string host, string path)
        => EndpointSupport.MakeUrl(host, path);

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
}
