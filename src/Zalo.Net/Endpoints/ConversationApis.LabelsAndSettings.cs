// Copyright (c) 2026 PPN Corporation. All rights reserved.
// Licensed under the Apache License, Version 2.0.

using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Zalo.Net.Auth;
using Zalo.Net.Contracts;
using Zalo.Net.Contracts.Exceptions;
using Zalo.Net.Cryptography;

namespace Zalo.Net.Endpoints;

public static partial class ConversationApis
{
    private static IReadOnlyList<ZaloLabelItem> ParseLabelDataNode(JsonNode? labelDataNode)
    {
        JsonArray? arr = null;
        if (labelDataNode is JsonArray directArr)
        {
            arr = directArr;
        }
        else if (labelDataNode is JsonValue strVal && strVal.TryGetValue(out string? rawJson) && !string.IsNullOrWhiteSpace(rawJson))
        {
            try
            {
                arr = JsonNode.Parse(rawJson) as JsonArray;
            }
            catch
            {
                // Ignore malformed inner labelData string
            }
        }

        if (arr is null)
        {
            return [];
        }

        List<ZaloLabelItem> items = [];
        foreach (JsonNode? item in arr)
        {
            if (item is null)
            {
                continue;
            }

            int id = item["id"]?.GetValue<int>() ?? 0;
            string text = item["text"]?.GetValue<string>() ?? string.Empty;
            string textKey = item["textKey"]?.GetValue<string>() ?? string.Empty;
            string color = item["color"]?.GetValue<string>() ?? string.Empty;
            string emoji = item["emoji"]?.GetValue<string>() ?? string.Empty;
            long createTime = item["createTime"]?.GetValue<long>() ?? 0;

            List<string> convs = [];
            if (item["conversations"] is JsonArray convsArr)
            {
                foreach (JsonNode? c in convsArr)
                {
                    string? cId = c?.GetValue<string>();
                    if (!string.IsNullOrEmpty(cId))
                    {
                        convs.Add(cId);
                    }
                }
            }

            items.Add(new ZaloLabelItem(id, text, textKey, color, emoji, convs, createTime));
        }

        return items;
    }

    public static async Task<IReadOnlyList<ZaloLabelItem>> GetLabelsAsync(
        ZaloHttpClient http, ZaloSession session, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);

        string primaryHost = session.GetServiceUrl("label") ?? ZaloConstants.Hosts.Label;
        JsonObject payload = new()
        {
            ["imei"] = session.Material.Imei
        };

        string enc = Uri.EscapeDataString(ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString()));
        string path = $"/api/convlabel/get?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}&params={enc}";

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync("label", primaryHost, path, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? json = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? root = EndpointSupport.UnwrapDecrypt(json, session.Material.SecretKey);
        JsonNode? data = root?["data"] ?? root;

        return ParseLabelDataNode(data?["labelData"]);
    }

    public static async Task<IReadOnlyList<ZaloLabelItem>> UpdateLabelsAsync(
        ZaloHttpClient http, ZaloSession session, IReadOnlyList<ZaloLabelItem> labels, int version, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(labels);

        string primaryHost = session.GetServiceUrl("label") ?? ZaloConstants.Hosts.Label;
        JsonArray labelArray = [];
        int offset = 0;
        foreach (ZaloLabelItem label in labels)
        {
            JsonArray convArr = [];
            if (label.Conversations is not null)
            {
                foreach (string c in label.Conversations)
                {
                    convArr.Add((JsonNode?)c);
                }
            }

            JsonObject lObj = new()
            {
                ["id"] = label.Id,
                ["text"] = label.Text,
                ["textKey"] = label.TextKey,
                ["conversations"] = convArr,
                ["color"] = label.Color,
                ["offset"] = offset++,
                ["emoji"] = label.Emoji,
                ["createTime"] = label.CreateTime
            };
            labelArray.Add((JsonNode?)lObj);
        }

        JsonObject payload = new()
        {
            ["labelData"] = labelArray.ToJsonString(),
            ["version"] = version,
            ["imei"] = session.Material.Imei
        };

        string encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
        string path = $"/api/convlabel/update?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}";

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync(
            "label",
            primaryHost,
            path,
            HttpMethod.Post,
            () => new FormUrlEncodedContent([new KeyValuePair<string, string>("params", encryptedParams)]),
            ct: ct).ConfigureAwait(false);

        JsonNode? json = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? root = EndpointSupport.UnwrapDecrypt(json, session.Material.SecretKey);
        JsonNode? data = root?["data"] ?? root;

        IReadOnlyList<ZaloLabelItem> parsed = ParseLabelDataNode(data?["labelData"]);
        return parsed.Count > 0 ? parsed : labels;
    }

    private static ZaloQuickMessage ParseQuickMessageItem(JsonNode? item, int fallbackId = 0, string fallbackKeyword = "", string fallbackTitle = "")
    {
        if (item is null)
        {
            return new ZaloQuickMessage(fallbackId, fallbackKeyword, fallbackTitle);
        }

        int id = item["id"]?.GetValue<int>() ?? fallbackId;
        string keyword = item["keyword"]?.GetValue<string>() ?? fallbackKeyword;
        int type = item["type"]?.GetValue<int>() ?? 0;
        long created = item["createdTime"]?.GetValue<long>() ?? 0;
        long modified = item["lastModified"]?.GetValue<long>() ?? created;
        string title = item["message"]?["title"]?.GetValue<string>() ?? fallbackTitle;

        return new ZaloQuickMessage(id, keyword, title, type, created, modified);
    }

    public static async Task<IReadOnlyList<ZaloQuickMessage>> GetQuickMessagesAsync(
        ZaloHttpClient http, ZaloSession session, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);

        string primaryHost = session.GetServiceUrl("quick_message") ?? ZaloConstants.Hosts.QuickMessage;
        JsonObject payload = new()
        {
            ["version"] = 0,
            ["lang"] = 0,
            ["imei"] = session.Material.Imei
        };

        string enc = Uri.EscapeDataString(ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString()));
        string path = $"/api/quickmessage/list?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}&params={enc}";

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync("quick_message", primaryHost, path, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? json = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? root = EndpointSupport.UnwrapDecrypt(json, session.Material.SecretKey);
        JsonNode? data = root?["data"] ?? root;

        List<ZaloQuickMessage> results = [];
        if (data?["items"] is JsonArray itemsArr)
        {
            foreach (JsonNode? item in itemsArr)
            {
                if (item is not null)
                {
                    results.Add(ParseQuickMessageItem(item));
                }
            }
        }

        return results;
    }

    public static async Task<ZaloQuickMessage> AddQuickMessageAsync(
        ZaloHttpClient http, ZaloSession session, string keyword, string title, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(keyword);
        ArgumentException.ThrowIfNullOrWhiteSpace(title);

        string primaryHost = session.GetServiceUrl("quick_message") ?? ZaloConstants.Hosts.QuickMessage;
        JsonObject payload = new()
        {
            ["keyword"] = keyword,
            ["message"] = new JsonObject
            {
                ["title"] = title,
                ["params"] = string.Empty
            },
            ["type"] = 0,
            ["imei"] = session.Material.Imei
        };

        string enc = Uri.EscapeDataString(ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString()));
        string path = $"/api/quickmessage/create?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}&params={enc}";

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync("quick_message", primaryHost, path, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? json = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? root = EndpointSupport.UnwrapDecrypt(json, session.Material.SecretKey);
        JsonNode? data = root?["data"] ?? root;

        return ParseQuickMessageItem(data?["item"] ?? data, 0, keyword, title);
    }

    public static async Task<ZaloQuickMessage> UpdateQuickMessageAsync(
        ZaloHttpClient http, ZaloSession session, int itemId, string keyword, string title, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(keyword);
        ArgumentException.ThrowIfNullOrWhiteSpace(title);

        string primaryHost = session.GetServiceUrl("quick_message") ?? ZaloConstants.Hosts.QuickMessage;
        JsonObject payload = new()
        {
            ["itemId"] = itemId,
            ["keyword"] = keyword,
            ["message"] = new JsonObject
            {
                ["title"] = title,
                ["params"] = string.Empty
            },
            ["type"] = 0
        };

        string enc = Uri.EscapeDataString(ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString()));
        string path = $"/api/quickmessage/update?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}&params={enc}";

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync("quick_message", primaryHost, path, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? json = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? root = EndpointSupport.UnwrapDecrypt(json, session.Material.SecretKey);
        JsonNode? data = root?["data"] ?? root;

        return ParseQuickMessageItem(data?["item"] ?? data, itemId, keyword, title);
    }

    public static async Task RemoveQuickMessageAsync(
        ZaloHttpClient http, ZaloSession session, int[] itemIds, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(itemIds);

        if (itemIds.Length == 0)
        {
            return;
        }

        string primaryHost = session.GetServiceUrl("quick_message") ?? ZaloConstants.Hosts.QuickMessage;
        JsonArray idsArr = [];
        foreach (int id in itemIds)
        {
            idsArr.Add((JsonNode?)id);
        }

        JsonObject payload = new()
        {
            ["itemIds"] = idsArr
        };

        string enc = Uri.EscapeDataString(ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString()));
        string path = $"/api/quickmessage/delete?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}&params={enc}";

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync("quick_message", primaryHost, path, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? json = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? root = EndpointSupport.UnwrapDecrypt(json, session.Material.SecretKey);
        int errorCode = root?["error_code"]?.GetValue<int>() ?? json?["error_code"]?.GetValue<int>() ?? 0;
        if (errorCode != 0)
        {
            throw new ZaloApiException(root?["error_message"]?.GetValue<string>() ?? $"RemoveQuickMessage failed ({errorCode})", errorCode);
        }
    }

    public static async Task UpdateProfileAsync(
        ZaloHttpClient http, ZaloSession session, ZaloProfileUpdateOptions options, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.Name);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.DateOfBirth);

        string primaryHost = session.GetServiceUrl("profile") ?? ZaloConstants.Hosts.Profile;

        JsonObject profileObj = new()
        {
            ["name"] = options.Name,
            ["dob"] = options.DateOfBirth,
            ["gender"] = options.Gender
        };

        JsonObject bizObj = new();
        if (options.BizDescription is not null)
        {
            bizObj["desc"] = options.BizDescription;
        }
        if (options.BizCategory.HasValue)
        {
            bizObj["cate"] = options.BizCategory.Value;
        }
        if (options.BizAddress is not null)
        {
            bizObj["addr"] = options.BizAddress;
        }
        if (options.BizWebsite is not null)
        {
            bizObj["website"] = options.BizWebsite;
        }
        if (options.BizEmail is not null)
        {
            bizObj["email"] = options.BizEmail;
        }

        JsonObject payload = new()
        {
            ["profile"] = profileObj.ToJsonString(),
            ["biz"] = bizObj.ToJsonString(),
            ["language"] = session.Material.Language
        };

        string encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
        string path = $"/api/social/profile/update?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}";

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync(
            "profile",
            primaryHost,
            path,
            HttpMethod.Post,
            () => new FormUrlEncodedContent([new KeyValuePair<string, string>("params", encryptedParams)]),
            ct: ct).ConfigureAwait(false);

        JsonNode? json = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? root = EndpointSupport.UnwrapDecrypt(json, session.Material.SecretKey);
        int errorCode = root?["error_code"]?.GetValue<int>() ?? json?["error_code"]?.GetValue<int>() ?? 0;
        if (errorCode != 0)
        {
            throw new ZaloApiException(root?["error_message"]?.GetValue<string>() ?? $"UpdateProfile failed ({errorCode})", errorCode);
        }
    }

    public static async Task UpdateSettingsAsync(
        ZaloHttpClient http, ZaloSession session, string settingKey, int value, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(settingKey);

        JsonObject payload = new()
        {
            [settingKey] = value
        };

        string enc = Uri.EscapeDataString(ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString()));
        string path = $"/api/setting/update?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}&params={enc}";

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync("login", ZaloConstants.Hosts.Login, path, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? json = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? root = EndpointSupport.UnwrapDecrypt(json, session.Material.SecretKey);
        int errorCode = root?["error_code"]?.GetValue<int>() ?? json?["error_code"]?.GetValue<int>() ?? 0;
        if (errorCode != 0)
        {
            throw new ZaloApiException(root?["error_message"]?.GetValue<string>() ?? $"UpdateSettings failed ({errorCode})", errorCode);
        }
    }

    public static async Task UpdateActiveStatusAsync(
        ZaloHttpClient http, ZaloSession session, bool isActive, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);

        string primaryHost = session.GetServiceUrl("profile") ?? ZaloConstants.Hosts.Profile;
        JsonObject payload = new()
        {
            ["status"] = isActive ? 1 : 0,
            ["imei"] = session.Material.Imei
        };

        string enc = Uri.EscapeDataString(ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString()));
        string endpoint = isActive ? "/api/social/profile/ping" : "/api/social/profile/deactive";
        string path = $"{endpoint}?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}&params={enc}";

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync("profile", primaryHost, path, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? json = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? root = EndpointSupport.UnwrapDecrypt(json, session.Material.SecretKey);
        int errorCode = root?["error_code"]?.GetValue<int>() ?? json?["error_code"]?.GetValue<int>() ?? 0;
        if (errorCode != 0)
        {
            throw new ZaloApiException(root?["error_message"]?.GetValue<string>() ?? $"UpdateActiveStatus failed ({errorCode})", errorCode);
        }
    }
}
