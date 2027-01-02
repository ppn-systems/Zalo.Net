// Copyright (c) 2026 PPN Corporation. All rights reserved.
// Licensed under the Apache License, Version 2.0.

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Zalo.Net.WebSocket;

/// <summary>
/// Shared AOT-safe JSON value readers and embedded-object parsers for WebSocket frames and control payloads.
/// </summary>
internal static class WsJsonHelpers
{
    public static string? ReadString(JsonNode? node)
    {
        if (node is null)
        {
            return null;
        }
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
        return node.ToString();
    }

    public static int? ReadInt(JsonNode? node)
    {
        if (node is null)
        {
            return null;
        }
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
        return null;
    }

    public static long? ReadLong(JsonNode? node)
    {
        if (node is null)
        {
            return null;
        }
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
        return null;
    }

    public static JsonObject? TryParseEmbeddedObject(JsonNode? node)
    {
        if (node is JsonObject obj)
        {
            return obj;
        }
        if (node is JsonValue v && v.TryGetValue(out string? raw) && !string.IsNullOrWhiteSpace(raw))
        {
            string trimmed = raw.Trim();
            try
            {
                if (trimmed.StartsWith('{') && trimmed.EndsWith('}'))
                {
                    return JsonNode.Parse(trimmed) as JsonObject;
                }
                if (trimmed.Contains(':', System.StringComparison.Ordinal))
                {
                    return JsonNode.Parse($"{{{trimmed}}}") as JsonObject;
                }
            }
            catch (JsonException)
            {
                return null;
            }
        }
        return null;
    }
}
