// Copyright (c) 2026 PPN Corporation. All rights reserved.
// Licensed under the Apache License, Version 2.0.

using System;
using System.Globalization;
using System.Text.Json.Nodes;

namespace Zalo.Net.Contracts;

/// <summary>
/// Parses structured WGS-84 location metadata from Zalo wire message payloads.
/// </summary>
public static class ZaloLocationParser
{
    private static readonly string[] s_latKeys = ["lat", "latitude"];
    private static readonly string[] s_latLocKeys = ["lat", "latitude", "y"];
    private static readonly string[] s_lonKeys = ["lon", "lng", "longitude"];
    private static readonly string[] s_lonLocKeys = ["lon", "lng", "longitude", "long", "x"];

    /// <summary>
    /// Returns whether a Zalo wire <paramref name="msgType"/> represents a location message.
    /// </summary>
    public static bool IsLocationMessageType(string? msgType)
    {
        if (string.IsNullOrWhiteSpace(msgType))
        {
            return false;
        }

        return msgType.Trim().ToLowerInvariant() switch
        {
            "chat.location" or "chat.location.new" or "location" or "17" or "24" => true,
            _ => false,
        };
    }

    /// <summary>
    /// Attempts to parse a <see cref="ZaloLocationInfo"/> from a message <paramref name="content"/> object or JSON string.
    /// </summary>
    public static ZaloLocationInfo? TryParse(object? content, string? msgType = null)
    {
        if (content is null)
        {
            return null;
        }

        JsonObject? rootObj = content switch
        {
            JsonObject o => o,
            JsonNode n => n as JsonObject,
            string s when s.TrimStart().StartsWith('{') => TryParseObject(s),
            _ => null,
        };

        if (rootObj is null)
        {
            return null;
        }

        bool isLocType = IsLocationMessageType(msgType);
        JsonObject? paramsObj = rootObj["params"] switch
        {
            JsonObject po => po,
            JsonValue pv when pv.TryGetValue(out string? ps) && ps.TrimStart().StartsWith('{') => TryParseObject(ps),
            _ => null,
        };

        string[] latKeys = isLocType ? s_latLocKeys : s_latKeys;
        string[] lonKeys = isLocType ? s_lonLocKeys : s_lonKeys;

        JsonObject? matchedObj = null;
        double lat = 0;
        double lon = 0;

        if (paramsObj is not null && TryReadCoords(paramsObj, latKeys, lonKeys, out double pLat, out double pLon))
        {
            matchedObj = paramsObj;
            lat = pLat;
            lon = pLon;
        }
        else if (TryReadCoords(rootObj, latKeys, lonKeys, out double rLat, out double rLon))
        {
            matchedObj = rootObj;
            lat = rLat;
            lon = rLon;
        }

        if (matchedObj is null)
        {
            return null;
        }

        string? label = ReadString(matchedObj, "title", "name", "locationName")
                     ?? ReadString(rootObj, "title", "name", "locationName");
        string? address = ReadString(matchedObj, "address", "desc", "description")
                       ?? ReadString(rootObj, "address", "desc", "description");
        string? thumbUrl = ReadString(matchedObj, "thumb", "thumbUrl")
                        ?? ReadString(rootObj, "thumb", "thumbUrl");
        string? mapUrl = ReadString(matchedObj, "href", "url")
                      ?? ReadString(rootObj, "href", "url");
        bool isLive = ReadBool(matchedObj["isLive"] ?? matchedObj["live"] ?? rootObj["isLive"] ?? rootObj["live"]);

        return new ZaloLocationInfo(lat, lon, label, address, thumbUrl, mapUrl, isLive);
    }

    private static JsonObject? TryParseObject(string raw)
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

    private static bool TryReadCoords(
        JsonObject obj,
        string[] latKeys,
        string[] lonKeys,
        out double lat,
        out double lon)
    {
        lat = 0;
        lon = 0;

        double? foundLat = null;
        foreach (string key in latKeys)
        {
            if (TryReadDouble(obj[key], out double v))
            {
                foundLat = v;
                break;
            }
        }

        double? foundLon = null;
        foreach (string key in lonKeys)
        {
            if (TryReadDouble(obj[key], out double v))
            {
                foundLon = v;
                break;
            }
        }

        if (foundLat is not { } la || foundLon is not { } lo)
        {
            return false;
        }

        if (!double.IsFinite(la) || !double.IsFinite(lo) || la is < -90.0 or > 90.0 || lo is < -180.0 or > 180.0)
        {
            return false;
        }

        lat = la;
        lon = lo;
        return true;
    }

    private static bool TryReadDouble(JsonNode? node, out double value)
    {
        value = 0;
        if (node is not JsonValue val)
        {
            return false;
        }

        if (val.TryGetValue(out double d))
        {
            value = d;
            return true;
        }

        if (val.TryGetValue(out long l))
        {
            value = l;
            return true;
        }

        if (val.TryGetValue(out string? s) && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed))
        {
            value = parsed;
            return true;
        }

        return false;
    }

    private static string? ReadString(JsonObject obj, params string[] keys)
    {
        foreach (string key in keys)
        {
            if (obj[key] is JsonValue val && val.TryGetValue(out string? s) && !string.IsNullOrWhiteSpace(s))
            {
                return s.Trim();
            }
        }

        return null;
    }

    private static bool ReadBool(JsonNode? node)
    {
        if (node is not JsonValue val)
        {
            return false;
        }

        if (val.TryGetValue(out bool b))
        {
            return b;
        }

        if (val.TryGetValue(out long l))
        {
            return l != 0;
        }

        if (val.TryGetValue(out string? s))
        {
            return string.Equals(s, "true", StringComparison.OrdinalIgnoreCase) || s == "1";
        }

        return false;
    }
}
