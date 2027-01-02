// Copyright (c) 2026 PPN Corporation. All rights reserved.
// Licensed under the Apache License, Version 2.0.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using Zalo.Net.Contracts;
using Zalo.Net.Contracts.Exceptions;
using Zalo.Net.Cryptography;

namespace Zalo.Net.Endpoints;

/// <summary>
/// Shared host resolution, URL/form construction, AES envelope decryption, and JSON extraction helpers for endpoint classes.
/// </summary>
internal static class EndpointSupport
{
    public static string GetHost(ZaloSession session, string serviceKey, string defaultHost)
    {
        if (session.ServiceMap.TryGetValue(serviceKey, out string[]? hosts) && hosts.Length > 0)
        {
            string h = hosts[0];
            return h.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? h : $"https://{h}";
        }
        return defaultHost;
    }

    public static string MakePathAndQuery(string path)
        => $"{path}?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}";

    public static string MakeEncryptedGetPath(string path, string secretKey, string jsonPayload)
    {
        string enc = Uri.EscapeDataString(ZaloCipher.EncodeAes(secretKey, jsonPayload));
        return $"{MakePathAndQuery(path)}&params={enc}";
    }

    public static string MakeUrl(string baseUrl, string path)
        => $"{baseUrl.TrimEnd('/')}{MakePathAndQuery(path)}";

    public static FormUrlEncodedContent CreateParamsForm(string encryptedParams)
        => new([new KeyValuePair<string, string>("params", encryptedParams)]);

    public static JsonNode? UnwrapDecrypt(JsonNode? node, string secretKey)
    {
        if (node is null)
        {
            return null;
        }

        if (node["data"] is JsonValue dataVal && dataVal.TryGetValue(out string? encStr) && !string.IsNullOrWhiteSpace(encStr))
        {
            string trimmed = encStr.Trim();
            if ((trimmed.StartsWith('{') && trimmed.EndsWith('}')) || (trimmed.StartsWith('[') && trimmed.EndsWith(']')))
            {
                try
                {
                    return JsonNode.Parse(trimmed);
                }
                catch (JsonException)
                {
                    // Fall through to AES decryption.
                }
            }

            if (!string.IsNullOrEmpty(secretKey))
            {
                string? dec = ZaloCipher.DecodeAes(secretKey, trimmed)
                           ?? ZaloCipher.DecodeAesUtf8Key(secretKey, trimmed);
                if (!string.IsNullOrWhiteSpace(dec))
                {
                    try
                    {
                        return JsonNode.Parse(dec);
                    }
                    catch (JsonException)
                    {
                        // Ignore malformed inner payload.
                    }
                }
            }
        }

        return node;
    }

    public static JsonNode? DecryptDataNode(ZaloSession session, JsonNode? node)
    {
        if (node is null)
        {
            return null;
        }

        JsonNode? dataNode = node["data"];
        if (dataNode is null)
        {
            return node;
        }

        if (dataNode.GetValueKind() == JsonValueKind.String)
        {
            string encStr = dataNode.GetValue<string>();
            if (string.IsNullOrWhiteSpace(encStr))
            {
                return null;
            }

            string? decrypted = ZaloCipher.DecodeAes(session.Material.SecretKey, encStr)
                             ?? ZaloCipher.DecodeAesUtf8Key(session.Material.SecretKey, encStr);
            if (!string.IsNullOrWhiteSpace(decrypted))
            {
                try
                {
                    JsonNode? decodedJson = JsonNode.Parse(decrypted);
                    if (decodedJson is JsonObject obj && obj.ContainsKey("data"))
                    {
                        return obj["data"];
                    }
                    return decodedJson;
                }
                catch (JsonException)
                {
                    // Fallback to raw data node if parse fails.
                }
            }
        }

        return dataNode;
    }

    public static void EnsureSuccess(JsonNode? unwrappedRoot, JsonNode? rawJson, string operationName)
    {
        int errorCode = ReadInt(unwrappedRoot?["error_code"], ReadInt(rawJson?["error_code"], 0));
        if (errorCode != 0)
        {
            string msg = ReadString(unwrappedRoot?["error_message"] ?? rawJson?["error_message"])
                ?? $"{operationName} failed ({errorCode})";
            throw new ZaloApiException(msg, errorCode);
        }
    }

    public static string? ReadString(JsonNode? node)
    {
        if (node is JsonValue v)
        {
            if (v.TryGetValue(out string? s))
            {
                return s;
            }
            if (v.TryGetValue(out long l))
            {
                return l.ToString(CultureInfo.InvariantCulture);
            }
            if (v.TryGetValue(out int i))
            {
                return i.ToString(CultureInfo.InvariantCulture);
            }
            if (v.TryGetValue(out double d))
            {
                return d.ToString(CultureInfo.InvariantCulture);
            }
            if (v.TryGetValue(out bool b))
            {
                return b ? "true" : "false";
            }
        }
        return node?.ToString();
    }

    public static int ReadInt(JsonNode? node, int fallback = 0)
    {
        if (node is JsonValue v)
        {
            if (v.TryGetValue(out int i))
            {
                return i;
            }
            if (v.TryGetValue(out long l))
            {
                return (int)l;
            }
            if (v.TryGetValue(out string? s) && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
            {
                return parsed;
            }
        }
        return fallback;
    }

    public static long ReadLong(JsonNode? node, long fallback = 0)
    {
        if (node is JsonValue v)
        {
            if (v.TryGetValue(out long l))
            {
                return l;
            }
            if (v.TryGetValue(out int i))
            {
                return i;
            }
            if (v.TryGetValue(out string? s) && long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed))
            {
                return parsed;
            }
        }
        return fallback;
    }

    public static string CleanGroupId(string groupId)
    {
        if (string.IsNullOrEmpty(groupId))
        {
            return groupId;
        }
        string s = groupId.Trim();
        if (s.StartsWith("group_", StringComparison.OrdinalIgnoreCase))
        {
            s = s[6..];
        }
        else if (s.Length > 1 && (s[0] == 'g' || s[0] == 'G') && char.IsDigit(s[1]))
        {
            s = s[1..];
        }
        return s;
    }
}
