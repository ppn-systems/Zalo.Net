// Copyright (c) 2026 PPN Corporation. All rights reserved.
// Licensed under the Apache License, Version 2.0.

using System;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Zalo.Net.Contracts;

namespace Zalo.Net.WebSocket;

/// <summary>
/// Reads the controls with <c>act_type "fr"</c>. Zalo does not document them: the format is the one public clients (zca-js)
/// describe.
/// </summary>
internal static class FriendControlParser
{
    /// <summary>
    /// Maps an <c>act</c> to its kind, or <c>null</c> for one that is not reported. <c>req</c> is left out on purpose: Zalo
    /// sends it together with <c>req_v2</c> for one and the same request.
    /// </summary>
    public static ZaloFriendEventKind? KindOf(string? act) => act switch
    {
        "req_v2" => ZaloFriendEventKind.Requested,
        "undo_req" => ZaloFriendEventKind.Withdrawn,
        "reject" => ZaloFriendEventKind.Rejected,
        "add" => ZaloFriendEventKind.Added,
        "remove" => ZaloFriendEventKind.Removed,
        _ => null,
    };

    /// <summary>
    /// Reads one control, or returns <c>null</c> when it does not say who the other person is.
    /// </summary>
    /// <exception cref="JsonException">The data is a string that holds neither JSON nor a user id.</exception>
    public static ZaloFriendEvent? Parse(JsonNode control, ZaloFriendEventKind kind, string ownUid)
    {
        JsonNode? data = control["content"]?["data"];
        if (data is JsonValue text && text.GetValueKind() == JsonValueKind.String && ReadUid(text) is null)
        {
            data = JsonNode.Parse(text.GetValue<string>());
        }

        string? fromUid = null;
        string? toUid = null;
        string? userId;
        string greeting = "";
        if (data is JsonObject fields)
        {
            fromUid = ReadUid(fields["fromUid"]);
            toUid = ReadUid(fields["toUid"]);
            userId = OtherPerson(fromUid, toUid, ownUid);
            greeting = fields["message"] is JsonValue message && message.GetValueKind() == JsonValueKind.String
                ? ReadText(message) ?? ""
                : "";
        }
        else
        {
            userId = ReadUid(data);
        }

        if (userId is null || userId == ownUid)
        {
            return null;
        }

        return new ZaloFriendEvent(
            Kind: kind,
            UserId: userId,
            FromUid: fromUid,
            ToUid: toUid,
            IsSelf: fromUid is null ? null : fromUid == ownUid,
            Greeting: greeting,
            ControlId: ReadId(control["controlId"]) ?? ReadId(control["id"]),
            TimestampMs: ReadTimestamp(control["ts"]));
    }

    // With two strangers nobody can say whom the event is about, so it is not guessed.
    private static string? OtherPerson(string? fromUid, string? toUid, string ownUid)
    {
        if (fromUid is null || fromUid == ownUid)
        {
            return toUid;
        }
        return toUid is null || toUid == ownUid ? fromUid : null;
    }

    // A user id has up to 19 digits, more than a double can hold, so a number keeps the text it was sent with.
    // "0" stands for "nobody in particular" elsewhere in the protocol and names no person.
    private static string? ReadUid(JsonNode? node)
        => ReadId(node) is { } id && id != "0" && id.All(char.IsAsciiDigit) ? id : null;

    private static string? ReadId(JsonNode? node)
        => node is JsonValue value
            && value.GetValueKind() is JsonValueKind.String or JsonValueKind.Number
            && ReadText(value) is { Length: > 0 } text
            ? text
            : null;

    // Valid JSON can hold half a surrogate pair, such as a greeting cut inside an emoji, which cannot become a string.
    private static string? ReadText(JsonValue value)
    {
        try
        {
            return value.ToString();
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static long? ReadTimestamp(JsonNode? node)
        => long.TryParse(ReadId(node), NumberStyles.None, CultureInfo.InvariantCulture, out long ms) && ms > 0 ? ms : null;
}
