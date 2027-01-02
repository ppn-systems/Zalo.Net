// Copyright (c) 2026 PPN Corporation. All rights reserved.
// Licensed under the Apache License, Version 2.0.

using System;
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
/// Endpoint helpers for Zalo VoIP 1-on-1 and group call signaling (<c>/api/voicecall/*</c>).
/// </summary>
internal static class VoipApis
{
    public static async Task<string> SendVoipSignalAsync(
        ZaloHttpClient http,
        ZaloSession session,
        ZaloVoipSignalCommand command,
        string payloadJson,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);

        JsonObject input = string.IsNullOrWhiteSpace(payloadJson)
            ? new JsonObject()
            : (JsonNode.Parse(payloadJson) as JsonObject ?? throw new ZaloApiException("VoIP payload must be a JSON object"));

        (string endpointPath, JsonObject wirePayload) = BuildSignalRequest(command, input, session.Material.Imei, session.Uid);
        string host = session.GetServiceUrl("voice_call") ?? session.GetServiceUrl("voicecall") ?? ZaloConstants.Hosts.VoiceCall;
        string enc = Uri.EscapeDataString(ZaloCipher.EncodeAes(session.Material.SecretKey, wirePayload.ToJsonString()));
        string path = $"{endpointPath}?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}&params={enc}";

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync("voice_call", host, path, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? json = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? root = StickerApis.UnwrapDecrypt(json, session.Material.SecretKey);
        int errorCode = root?["error_code"]?.GetValue<int>() ?? json?["error_code"]?.GetValue<int>() ?? 0;
        if (errorCode != 0)
        {
            string msg = root?["error_message"]?.GetValue<string>()
                ?? json?["error_message"]?.GetValue<string>()
                ?? $"VoIP signal {(int)command} failed ({errorCode})";
            throw new ZaloApiException(msg, errorCode);
        }

        return NormalizeVoicecallData(root?["data"] ?? json?["data"]);
    }

    public static Task<string> RequestVoipCallAsync(
        ZaloHttpClient http,
        ZaloSession session,
        string calleeId,
        ZaloCallType callType,
        long callId,
        string codecJson,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(calleeId);
        JsonObject payload = new()
        {
            ["calleeId"] = calleeId.Trim(),
            ["callId"] = callId,
            ["typeRequest"] = (int)callType,
            ["codec"] = string.IsNullOrWhiteSpace(codecJson) ? "[]" : codecJson,
        };
        return SendVoipSignalAsync(http, session, ZaloVoipSignalCommand.RequestCall, payload.ToJsonString(), ct);
    }

    public static Task<string> RingVoipCallAsync(
        ZaloHttpClient http,
        ZaloSession session,
        string callerId,
        long callId,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(callerId);
        JsonObject payload = new()
        {
            ["callerId"] = callerId.Trim(),
            ["callId"] = callId,
        };
        return SendVoipSignalAsync(http, session, ZaloVoipSignalCommand.RingRing, payload.ToJsonString(), ct);
    }

    public static Task<string> CancelVoipCallAsync(
        ZaloHttpClient http,
        ZaloSession session,
        string targetUserId,
        long callId,
        ZaloCallType callType,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetUserId);
        JsonObject payload = new()
        {
            ["toId"] = targetUserId.Trim(),
            ["callId"] = callId,
            ["callType"] = (int)callType,
        };
        return SendVoipSignalAsync(http, session, ZaloVoipSignalCommand.Cancel, payload.ToJsonString(), ct);
    }

    public static Task<string> EndVoipCallAsync(
        ZaloHttpClient http,
        ZaloSession session,
        string targetUserId,
        long callId,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetUserId);
        JsonObject payload = new()
        {
            ["toId"] = targetUserId.Trim(),
            ["callId"] = callId,
        };
        return SendVoipSignalAsync(http, session, ZaloVoipSignalCommand.EndCall, payload.ToJsonString(), ct);
    }

    private static (string Path, JsonObject Body) BuildSignalRequest(
        ZaloVoipSignalCommand command, JsonObject n, string imei, string ownUid)
    {
        static JsonNode CloneOr(JsonObject obj, string key, JsonNode fallback)
            => obj[key]?.DeepClone() ?? fallback;

        static JsonNode CloneOr2(JsonObject obj, string key1, string key2, JsonNode fallback)
            => (obj[key1] ?? obj[key2])?.DeepClone() ?? fallback;

        switch (command)
        {
            case ZaloVoipSignalCommand.RequestCall:
                if (n["extendData"] is JsonValue ext && !string.IsNullOrEmpty(ext.ToString()))
                {
                    return ("/api/voicecall/requestcall", new JsonObject
                    {
                        ["callId"] = CloneOr(n, "callId", JsonValue.Create(0)),
                        ["calleeId"] = CloneOr(n, "calleeId", JsonValue.Create("")),
                        ["codec"] = CloneOr(n, "codec", JsonValue.Create("[]")),
                        ["extendData"] = ext.DeepClone(),
                        ["rtcpAddress"] = CloneOr(n, "rtcpAddress", JsonValue.Create("")),
                        ["rtpAddress"] = CloneOr(n, "rtpAddress", JsonValue.Create("")),
                        ["session"] = CloneOr(n, "session", JsonValue.Create("")),
                    });
                }
                return ("/api/voicecall/requestcall", new JsonObject
                {
                    ["calleeId"] = CloneOr(n, "calleeId", JsonValue.Create("")),
                    ["callId"] = CloneOr(n, "callId", JsonValue.Create(0)),
                    ["codec"] = CloneOr(n, "codec", JsonValue.Create("[]")),
                    ["typeRequest"] = CloneOr2(n, "typeRequest", "type", JsonValue.Create(1)),
                    ["imei"] = imei,
                });

            case ZaloVoipSignalCommand.RequestMedia:
                {
                    JsonObject body = new()
                    {
                        ["calleeId"] = CloneOr(n, "calleeId", JsonValue.Create("")),
                        ["rtcpAddress"] = CloneOr(n, "rtcpAddress", JsonValue.Create("")),
                        ["rtpAddress"] = CloneOr(n, "rtpAddress", JsonValue.Create("")),
                        ["codec"] = CloneOr(n, "codec", JsonValue.Create("[]")),
                        ["session"] = CloneOr(n, "session", JsonValue.Create("")),
                        ["callId"] = CloneOr(n, "callId", JsonValue.Create(0)),
                        ["imei"] = imei,
                    };
                    if (n["extendData"] is { } extNode)
                    {
                        body["extendData"] = extNode.DeepClone();
                        body["subCommand"] = 3;
                    }
                    return ("/api/voicecall/request", body);
                }

            case ZaloVoipSignalCommand.RingRing:
                return ("/api/voicecall/ringring", new JsonObject
                {
                    ["callerId"] = CloneOr(n, "callerId", JsonValue.Create("")),
                    ["callId"] = CloneOr(n, "callId", JsonValue.Create(0)),
                    ["status"] = 0,
                    ["imei"] = imei,
                });

            case ZaloVoipSignalCommand.Answer:
                {
                    JsonObject body = new();
                    foreach (string k in new[] { "callerId", "callId", "status", "codec", "rtcpAddress", "rtpAddress" })
                    {
                        if (n[k] is { } v)
                        {
                            body[k] = v.DeepClone();
                        }
                    }
                    JsonNode? sess = n["session_id"] ?? n["session"];
                    if (sess is not null && !string.IsNullOrEmpty(sess.ToString()))
                    {
                        body["session_id"] = sess.DeepClone();
                    }
                    if (n["imei"] is { } im)
                    {
                        body["imei"] = im.DeepClone();
                    }
                    if (n["extendData"] is { } extNode)
                    {
                        body["extendData"] = extNode.DeepClone();
                        body["subCommand"] = 3;
                    }
                    return ("/api/voicecall/answer", body);
                }

            case ZaloVoipSignalCommand.AnswerAck:
                return ("/api/voicecall/answerack", new JsonObject
                {
                    ["calleeId"] = CloneOr(n, "calleeId", JsonValue.Create("")),
                    ["callId"] = CloneOr(n, "callId", JsonValue.Create(0)),
                    ["status"] = 0,
                    ["imei"] = imei,
                });

            case ZaloVoipSignalCommand.Cancel:
                return ("/api/voicecall/cancel", new JsonObject
                {
                    ["callerId"] = CloneOr2(n, "toId", "callerId", JsonValue.Create("")),
                    ["callId"] = CloneOr(n, "callId", JsonValue.Create(0)),
                    ["callType"] = CloneOr(n, "callType", JsonValue.Create(1)),
                    ["status"] = 0,
                    ["imei"] = imei,
                });

            case ZaloVoipSignalCommand.EndCall:
                return ("/api/voicecall/endcall", new JsonObject
                {
                    ["uidTo"] = CloneOr2(n, "toId", "uidTo", JsonValue.Create("")),
                    ["callId"] = CloneOr(n, "callId", JsonValue.Create(0)),
                    ["status"] = 3,
                    ["imei"] = imei,
                });

            case ZaloVoipSignalCommand.HoldRequest:
                return ("/api/voicecall/holdreq", new JsonObject { ["toId"] = CloneOr(n, "toId", JsonValue.Create("")) });
            case ZaloVoipSignalCommand.HoldResponse:
                return ("/api/voicecall/holdresp", new JsonObject { ["toId"] = CloneOr(n, "toId", JsonValue.Create("")) });
            case ZaloVoipSignalCommand.UnholdRequest:
                return ("/api/voicecall/unholdreq", new JsonObject { ["toId"] = CloneOr(n, "toId", JsonValue.Create("")) });
            case ZaloVoipSignalCommand.UnholdResponse:
                return ("/api/voicecall/unholdresp", new JsonObject { ["toId"] = CloneOr(n, "toId", JsonValue.Create("")) });

            case ZaloVoipSignalCommand.LogEndCall:
                return ("/api/voicecall/logendcall", new JsonObject
                {
                    ["call_id"] = CloneOr(n, "callId", JsonValue.Create(0)),
                    ["partner_id"] = CloneOr(n, "partnerId", JsonValue.Create("")),
                    ["status"] = CloneOr(n, "status", JsonValue.Create(0)),
                    ["logdata"] = CloneOr(n, "data", JsonValue.Create("")),
                    ["duration"] = CloneOr(n, "duration", JsonValue.Create(0)),
                    ["role"] = CloneOr(n, "role", JsonValue.Create(0)),
                    ["imei"] = imei,
                });

            case ZaloVoipSignalCommand.Config:
                return ("/api/voicecall/conf", new JsonObject
                {
                    ["calleeId"] = CloneOr(n, "calleeId", JsonValue.Create("")),
                    ["callId"] = CloneOr(n, "callId", JsonValue.Create(0)),
                    ["isOnCam"] = CloneOr(n, "isOnCam", JsonValue.Create(0)),
                    ["isOnMic"] = CloneOr(n, "isOnMic", JsonValue.Create(0)),
                    ["data"] = CloneOr(n, "data", JsonValue.Create("")),
                });

            case ZaloVoipSignalCommand.RequestShareScreen:
                return ("/api/voicecall/requestsharescreen", new JsonObject
                {
                    ["uidTo"] = CloneOr(n, "uidTo", JsonValue.Create("")),
                    ["callId"] = CloneOr(n, "callId", JsonValue.Create(0)),
                    ["status"] = CloneOr(n, "status", JsonValue.Create(0)),
                });

            case ZaloVoipSignalCommand.GroupRequestCall:
                return ("/api/voicecall/group/requestcall", new JsonObject
                {
                    ["groupId"] = CloneOr(n, "groupId", JsonValue.Create("")),
                    ["callId"] = CloneOr(n, "callId", JsonValue.Create(0)),
                    ["typeRequest"] = CloneOr(n, "typeRequest", JsonValue.Create(5)),
                    ["data"] = CloneOr(n, "data", JsonValue.Create("")),
                    ["partners"] = CloneOr(n, "partners", new JsonArray()),
                });

            case ZaloVoipSignalCommand.GroupRequest:
                return ("/api/voicecall/group/request", new JsonObject
                {
                    ["calleeId"] = CloneOr(n, "calleeId", JsonValue.Create("")),
                    ["callId"] = CloneOr(n, "callId", JsonValue.Create(0)),
                    ["callType"] = CloneOr(n, "callType", JsonValue.Create(5)),
                    ["data"] = CloneOr(n, "data", JsonValue.Create("")),
                    ["session"] = CloneOr(n, "session", JsonValue.Create("")),
                    ["partners"] = CloneOr(n, "partners", new JsonArray()),
                    ["groupId"] = CloneOr(n, "groupId", JsonValue.Create("")),
                });

            case ZaloVoipSignalCommand.GroupAddUser:
                return ("/api/voicecall/group/adduser", new JsonObject
                {
                    ["calleeId"] = CloneOr(n, "calleeId", JsonValue.Create("")),
                    ["callId"] = CloneOr(n, "callId", JsonValue.Create(0)),
                    ["callType"] = CloneOr(n, "callType", JsonValue.Create(5)),
                    ["hostCall"] = CloneOr(n, "hostCall", JsonValue.Create("")),
                    ["data"] = CloneOr(n, "data", JsonValue.Create("")),
                    ["session"] = CloneOr(n, "session", JsonValue.Create("")),
                    ["partners"] = CloneOr(n, "partners", new JsonArray()),
                    ["groupId"] = CloneOr(n, "groupId", JsonValue.Create("")),
                });

            case ZaloVoipSignalCommand.GroupAnswer:
                return ("/api/voicecall/group/answer", new JsonObject
                {
                    ["calleeId"] = CloneOr(n, "calleeId", JsonValue.Create("")),
                    ["callId"] = CloneOr(n, "callId", JsonValue.Create(0)),
                    ["callType"] = CloneOr(n, "callType", JsonValue.Create(5)),
                    ["hostCall"] = CloneOr(n, "hostCall", JsonValue.Create("")),
                    ["data"] = CloneOr(n, "data", JsonValue.Create("")),
                    ["partners"] = CloneOr(n, "partners", new JsonArray()),
                    ["groupId"] = CloneOr(n, "groupId", JsonValue.Create("")),
                });

            case ZaloVoipSignalCommand.GroupCancel:
                return ("/api/voicecall/group/cancel", new JsonObject
                {
                    ["calleeId"] = CloneOr(n, "calleeId", JsonValue.Create("")),
                    ["callId"] = CloneOr(n, "callId", JsonValue.Create(0)),
                    ["callType"] = CloneOr(n, "callType", JsonValue.Create(5)),
                    ["hostCall"] = CloneOr(n, "hostCall", JsonValue.Create("")),
                    ["data"] = CloneOr(n, "data", JsonValue.Create("")),
                    ["partners"] = CloneOr(n, "partners", new JsonArray()),
                    ["groupId"] = CloneOr(n, "groupId", JsonValue.Create("")),
                });

            case ZaloVoipSignalCommand.GroupEndCall:
                return ("/api/voicecall/group/endcall", new JsonObject
                {
                    ["calleeId"] = CloneOr(n, "calleeId", JsonValue.Create("")),
                    ["callId"] = CloneOr(n, "callId", JsonValue.Create(0)),
                    ["callType"] = CloneOr(n, "callType", JsonValue.Create(5)),
                    ["hostCall"] = CloneOr(n, "hostCall", JsonValue.Create("")),
                    ["data"] = CloneOr(n, "data", JsonValue.Create("")),
                    ["partners"] = CloneOr(n, "partners", new JsonArray()),
                    ["groupId"] = CloneOr(n, "groupId", JsonValue.Create("")),
                });

            case ZaloVoipSignalCommand.GroupRingRing:
                return ("/api/voicecall/group/ringring", new JsonObject
                {
                    ["calleeId"] = CloneOr(n, "calleeId", JsonValue.Create("")),
                    ["callId"] = CloneOr(n, "callId", JsonValue.Create(0)),
                    ["callType"] = CloneOr(n, "callType", JsonValue.Create(5)),
                    ["hostCall"] = CloneOr(n, "hostCall", JsonValue.Create("")),
                    ["data"] = CloneOr(n, "data", JsonValue.Create("")),
                    ["partners"] = CloneOr(n, "partners", new JsonArray()),
                });

            case ZaloVoipSignalCommand.GroupState:
                return ("/api/voicecall/group/state", new JsonObject
                {
                    ["callId"] = CloneOr(n, "callId", JsonValue.Create(0)),
                    ["hostCall"] = CloneOr(n, "hostCall", JsonValue.Create("")),
                    ["callType"] = CloneOr(n, "callType", JsonValue.Create(5)),
                });

            case ZaloVoipSignalCommand.GroupFinish:
                return ("/api/voicecall/group/finish", new JsonObject
                {
                    ["callId"] = CloneOr(n, "callId", JsonValue.Create(0)),
                    ["callType"] = CloneOr(n, "callType", JsonValue.Create(5)),
                    ["data"] = CloneOr(n, "data", JsonValue.Create("")),
                    ["duration"] = CloneOr(n, "duration", JsonValue.Create(0)),
                    ["hostCall"] = CloneOr(n, "hostCall", JsonValue.Create("")),
                    ["partners"] = CloneOr(n, "partners", new JsonArray()),
                    ["status"] = CloneOr(n, "status", JsonValue.Create(0)),
                    ["joinTime"] = CloneOr(n, "joinTime", JsonValue.Create(0)),
                });

            case ZaloVoipSignalCommand.GroupNotify:
                return ("/api/voicecall/group/notify", new JsonObject
                {
                    ["callId"] = CloneOr(n, "callId", JsonValue.Create(0)),
                    ["hostCall"] = CloneOr(n, "hostCall", JsonValue.Create("")),
                    ["callType"] = CloneOr(n, "callType", JsonValue.Create(5)),
                    ["status"] = CloneOr(n, "status", JsonValue.Create(0)),
                    ["data"] = CloneOr(n, "data", JsonValue.Create("")),
                });

            case ZaloVoipSignalCommand.GroupPing:
                return ("/api/voicecall/group/ping", new JsonObject
                {
                    ["callId"] = CloneOr(n, "callId", JsonValue.Create(0)),
                    ["hostCall"] = CloneOr(n, "hostCall", JsonValue.Create("")),
                    ["userId"] = CloneOr(n, "userId", JsonValue.Create("")),
                    ["callstate"] = CloneOr(n, "callState", JsonValue.Create(0)),
                    ["audiostate"] = CloneOr(n, "audioState", JsonValue.Create(0)),
                    ["videostate"] = CloneOr(n, "videoState", JsonValue.Create(0)),
                    ["params"] = CloneOr(n, "params", JsonValue.Create("")),
                });

            case ZaloVoipSignalCommand.GroupBroadcast:
                return ("/api/voicecall/group/broadcast", new JsonObject
                {
                    ["callId"] = CloneOr(n, "callId", JsonValue.Create(0)),
                    ["hostCall"] = CloneOr2(n, "hostCall", "groupId", JsonValue.Create("")),
                    ["userId"] = CloneOr(n, "userId", JsonValue.Create(ownUid)),
                    ["callstate"] = CloneOr2(n, "callState", "callstate", JsonValue.Create(3)),
                    ["audiostate"] = (n["audioState"] ?? n["audiostate"] ?? n["isOnMic"])?.DeepClone() ?? JsonValue.Create(1),
                    ["videostate"] = (n["videoState"] ?? n["videostate"] ?? n["isOnCam"])?.DeepClone() ?? JsonValue.Create(0),
                    ["params"] = CloneOr(n, "params", JsonValue.Create("")),
                });

            case ZaloVoipSignalCommand.GroupJoin:
                return ("/api/voicecall/group/join", new JsonObject
                {
                    ["userId"] = CloneOr(n, "userId", JsonValue.Create("")),
                    ["callId"] = CloneOr(n, "callId", JsonValue.Create(0)),
                    ["hostCall"] = CloneOr(n, "hostCall", JsonValue.Create("")),
                    ["status"] = CloneOr(n, "status", JsonValue.Create(0)),
                    ["srcJoinCall"] = CloneOr(n, "srcJoinCall", JsonValue.Create(0)),
                    ["audiostate"] = CloneOr(n, "audioState", JsonValue.Create(0)),
                    ["videostate"] = CloneOr(n, "videoState", JsonValue.Create(0)),
                    ["data"] = CloneOr(n, "data", JsonValue.Create("")),
                });

            case ZaloVoipSignalCommand.GroupShareScreen:
                return ("/api/voicecall/group/sharescreen", new JsonObject
                {
                    ["userId"] = CloneOr(n, "userId", JsonValue.Create("")),
                    ["callId"] = CloneOr(n, "callId", JsonValue.Create(0)),
                    ["hostCall"] = CloneOr(n, "hostCall", JsonValue.Create("")),
                    ["status"] = CloneOr(n, "status", JsonValue.Create(0)),
                    ["audiostate"] = CloneOr(n, "audioState", JsonValue.Create(0)),
                    ["videostate"] = CloneOr(n, "videoState", JsonValue.Create(0)),
                    ["data"] = CloneOr(n, "data", JsonValue.Create("")),
                });

            default:
                throw new ZaloApiException(string.Create(CultureInfo.InvariantCulture, $"Unsupported VoIP signal command: {(int)command}"));
        }
    }

    private static string NormalizeVoicecallData(JsonNode? raw)
    {
        if (raw is JsonObject obj)
        {
            return obj.ToJsonString();
        }
        if (raw is JsonValue val && val.TryGetValue(out string? s))
        {
            string trimmed = s.Trim();
            if (string.IsNullOrEmpty(trimmed))
            {
                return "{}";
            }
            if (trimmed.StartsWith('{'))
            {
                try
                {
                    if (JsonNode.Parse(trimmed) is JsonObject parsed)
                    {
                        return parsed.ToJsonString();
                    }
                }
                catch { /* wrap as value */ }
            }
            return new JsonObject { ["value"] = s }.ToJsonString();
        }
        return raw is null ? "{}" : new JsonObject { ["value"] = raw.DeepClone() }.ToJsonString();
    }
}
