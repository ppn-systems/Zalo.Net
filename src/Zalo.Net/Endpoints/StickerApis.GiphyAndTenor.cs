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

namespace Zalo.Net.Endpoints;

public static partial class StickerApis
{
    public static async Task<IReadOnlyList<ZaloGiphyCategory>> GetGiphyCategoriesAsync(
        ZaloHttpClient http, ZaloSession session, int offset = 0, int limit = 10, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);

        string primaryHost = EndpointSupport.GetHost(session, "sticker", ZaloConstants.Hosts.Sticker);
        JsonObject payload = new()
        {
            ["offset"] = offset,
            ["limit"] = limit,
        };
        string path = EndpointSupport.MakeEncryptedGetPath("/api/message/giphy/cates", session.Material.SecretKey, payload.ToJsonString());

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync("sticker", primaryHost, path, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? json = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? root = EndpointSupport.UnwrapDecrypt(json, session.Material.SecretKey);
        EndpointSupport.EnsureSuccess(root, json, "GetGiphyCategories");
        JsonNode? data = root?["data"] ?? root;

        List<ZaloGiphyCategory> results = [];
        if (data?["data_list"] is JsonArray arr)
        {
            foreach (JsonNode? item in arr)
            {
                if (item is not JsonObject obj)
                {
                    continue;
                }
                List<string> kws = [];
                if (obj["keywords"] is JsonArray kwArr)
                {
                    foreach (JsonNode? k in kwArr)
                    {
                        if (k?.ToString() is { Length: > 0 } ks)
                        {
                            kws.Add(ks);
                        }
                    }
                }
                results.Add(new ZaloGiphyCategory(
                    EndpointSupport.ReadInt(obj["id"]),
                    obj["name"]?.ToString() ?? "",
                    obj["enName"]?.ToString() ?? "",
                    obj["icon"]?.ToString() ?? "",
                    EndpointSupport.ReadInt(obj["type"]),
                    kws));
            }
        }
        return results;
    }

    public static async Task<IReadOnlyList<ZaloGiphyDictionaryEntry>> GetGiphyDictionariesAsync(
        ZaloHttpClient http, ZaloSession session, int offset = 0, int limit = 10, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);

        string primaryHost = EndpointSupport.GetHost(session, "sticker", ZaloConstants.Hosts.Sticker);
        JsonObject payload = new()
        {
            ["offset"] = offset,
            ["limit"] = limit,
            ["imei"] = session.Material.Imei,
        };
        string path = EndpointSupport.MakeEncryptedGetPath("/api/message/giphy/dicts", session.Material.SecretKey, payload.ToJsonString());

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync("sticker", primaryHost, path, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? json = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? root = EndpointSupport.UnwrapDecrypt(json, session.Material.SecretKey);
        EndpointSupport.EnsureSuccess(root, json, "GetGiphyDictionaries");
        JsonNode? data = root?["data"] ?? root;

        static List<string> ReadStrList(JsonNode? n)
        {
            List<string> list = [];
            if (n is JsonArray a)
            {
                foreach (JsonNode? x in a)
                {
                    if (x?.ToString() is { Length: > 0 } s)
                    {
                        list.Add(s);
                    }
                }
            }
            return list;
        }

        List<ZaloGiphyDictionaryEntry> results = [];
        if (data?["data_list"] is JsonArray arr)
        {
            foreach (JsonNode? item in arr)
            {
                if (item is not JsonObject obj)
                {
                    continue;
                }
                results.Add(new ZaloGiphyDictionaryEntry(
                    obj["id"]?.ToString() ?? "",
                    ReadStrList(obj["enKeywords"]),
                    ReadStrList(obj["viKeywords"])));
            }
        }
        return results;
    }

    public static async Task<IReadOnlyList<ZaloGiphyGif>> GetGiphyTrendingAsync(
        ZaloHttpClient http, ZaloSession session, int offset = 0, int limit = 10, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);

        string primaryHost = EndpointSupport.GetHost(session, "sticker", ZaloConstants.Hosts.Sticker);
        JsonObject payload = new()
        {
            ["offset"] = offset,
            ["limit"] = limit,
            ["imei"] = session.Material.Imei,
        };
        string path = EndpointSupport.MakeEncryptedGetPath("/api/message/giphy/trending", session.Material.SecretKey, payload.ToJsonString());

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync("sticker", primaryHost, path, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? json = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? root = EndpointSupport.UnwrapDecrypt(json, session.Material.SecretKey);
        EndpointSupport.EnsureSuccess(root, json, "GetGiphyTrending");
        return ParseGiphyGifs(root?["data"] ?? root);
    }

    public static async Task<IReadOnlyList<ZaloGiphyGif>> SearchGiphyGifsAsync(
        ZaloHttpClient http, ZaloSession session, string keyword, int offset = 0, int limit = 10, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(keyword);

        string primaryHost = EndpointSupport.GetHost(session, "sticker", ZaloConstants.Hosts.Sticker);
        JsonObject payload = new()
        {
            ["keyword"] = keyword.Trim(),
            ["offset"] = offset,
            ["limit"] = limit,
        };
        string path = EndpointSupport.MakeEncryptedGetPath("/api/message/giphy/search", session.Material.SecretKey, payload.ToJsonString());

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync("sticker", primaryHost, path, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? json = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? root = EndpointSupport.UnwrapDecrypt(json, session.Material.SecretKey);
        EndpointSupport.EnsureSuccess(root, json, "SearchGiphyGifs");
        return ParseGiphyGifs(root?["data"] ?? root);
    }

    public static async Task<IReadOnlyList<ZaloTenorSticker>> GetTenorStickerMappingAsync(
        ZaloHttpClient http, ZaloSession session, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);

        string primaryHost = EndpointSupport.GetHost(session, "sticker", ZaloConstants.Hosts.Sticker);
        JsonObject payload = new() { ["imei"] = session.Material.Imei };
        string path = EndpointSupport.MakeEncryptedGetPath("/api/message/sticker/tenor/mapping", session.Material.SecretKey, payload.ToJsonString());

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync("sticker", primaryHost, path, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? json = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? root = EndpointSupport.UnwrapDecrypt(json, session.Material.SecretKey);
        EndpointSupport.EnsureSuccess(root, json, "GetTenorStickerMapping");
        JsonNode? data = root?["data"] ?? root;

        List<ZaloTenorSticker> results = [];
        if (data?["tenor_sticker_map"] is JsonObject mapObj)
        {
            foreach (KeyValuePair<string, JsonNode?> kvp in mapObj)
            {
                if (kvp.Value is not JsonObject obj)
                {
                    continue;
                }
                results.Add(new ZaloTenorSticker(
                    obj["id"]?.ToString() ?? kvp.Key,
                    EndpointSupport.ReadInt(obj["cid"]),
                    EndpointSupport.ReadInt(obj["eid"])));
            }
        }
        return results;
    }

    private static List<ZaloGiphyGif> ParseGiphyGifs(JsonNode? data)
    {
        static ZaloGiphyMedia? ParseMedia(JsonNode? n)
        {
            if (n is not JsonObject obj)
            {
                return null;
            }
            string url = obj["url"]?.ToString() ?? "";
            if (string.IsNullOrEmpty(url))
            {
                return null;
            }
            return new ZaloGiphyMedia(url, EndpointSupport.ReadInt(obj["width"]), EndpointSupport.ReadInt(obj["height"]));
        }

        List<ZaloGiphyGif> results = [];
        if (data?["data_list"] is JsonArray arr)
        {
            foreach (JsonNode? item in arr)
            {
                if (item is not JsonObject obj)
                {
                    continue;
                }
                string id = obj["id"]?.ToString() ?? "";
                if (string.IsNullOrEmpty(id))
                {
                    continue;
                }
                results.Add(new ZaloGiphyGif(
                    id,
                    ParseMedia(obj["original"]),
                    ParseMedia(obj["normal"]),
                    ParseMedia(obj["hd"]),
                    ParseMedia(obj["preview"])));
            }
        }
        return results;
    }
}
