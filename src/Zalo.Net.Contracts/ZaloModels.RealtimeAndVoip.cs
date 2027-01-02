// Copyright (c) 2026 PPN Corporation. All rights reserved.
// Licensed under the Apache License, Version 2.0.


namespace Zalo.Net.Contracts;

/// <summary>
/// Event payload emitted when a message is recalled/undone in a 1-on-1 or group conversation.
/// </summary>
/// <param name="ThreadId">Conversation thread ID.</param>
/// <param name="ThreadType">Whether the conversation is 1-on-1 or group.</param>
/// <param name="GlobalMsgId">Global server message ID of the recalled message.</param>
/// <param name="CliMsgId">Client message ID of the recalled message.</param>
/// <param name="SenderUid">UID of the user who recalled the message.</param>
/// <param name="IsSelf">Whether the recall originated from the signed-in account.</param>
/// <param name="TimestampMs">Server timestamp in milliseconds, if present.</param>
public sealed record ZaloUndoEvent(
    string ThreadId,
    ZaloThreadType ThreadType,
    string GlobalMsgId,
    string CliMsgId,
    string SenderUid,
    bool IsSelf,
    long? TimestampMs = null);

/// <summary>
/// Event payload emitted when an emoji reaction is received on a message (<c>cmd 610/611/612</c>).
/// </summary>
/// <param name="ThreadId">Conversation thread ID.</param>
/// <param name="ThreadType">Whether the conversation is 1-on-1 or group.</param>
/// <param name="ActionId">Action ID assigned by Zalo.</param>
/// <param name="MsgId">Reaction event message ID.</param>
/// <param name="CliMsgId">Reaction event client message ID.</param>
/// <param name="TargetGlobalMsgId">Target message's global ID (<c>gMsgID</c>).</param>
/// <param name="TargetCliMsgId">Target message's client ID (<c>cMsgID</c>).</param>
/// <param name="SenderUid">UID of the user who reacted.</param>
/// <param name="ReactionIcon">Reaction icon token (for example <c>/-heart</c>).</param>
/// <param name="ReactionType">Numeric reaction type (<c>rType</c>).</param>
/// <param name="IsSelf">Whether the reaction was sent by the signed-in account.</param>
/// <param name="TimestampMs">Server timestamp in milliseconds, if present.</param>
public sealed record ZaloReactionEvent(
    string ThreadId,
    ZaloThreadType ThreadType,
    string ActionId,
    string MsgId,
    string CliMsgId,
    string TargetGlobalMsgId,
    string TargetCliMsgId,
    string SenderUid,
    string ReactionIcon,
    int ReactionType,
    bool IsSelf,
    long? TimestampMs = null);

/// <summary>
/// Event payload emitted when a user starts typing in a 1-on-1 or group conversation (<c>cmd 602</c>).
/// </summary>
/// <param name="ThreadId">Conversation thread ID.</param>
/// <param name="ThreadType">Whether the conversation is 1-on-1 or group.</param>
/// <param name="UserId">UID of the user who is typing.</param>
/// <param name="IsPc">Whether the typing indicator came from Zalo PC/Web.</param>
/// <param name="TimestampMs">Server timestamp in milliseconds, if present.</param>
public sealed record ZaloTypingEvent(
    string ThreadId,
    ZaloThreadType ThreadType,
    string UserId,
    bool IsPc,
    long? TimestampMs = null);

/// <summary>
/// Kind of message delivery or read receipt (<c>cmd 502/522</c>).
/// </summary>
public enum ZaloReceiptKind
{
    /// <summary>Message was delivered to recipient device(s).</summary>
    Delivered,

    /// <summary>Message was seen/read by recipient(s).</summary>
    Seen
}

/// <summary>
/// Event payload emitted when a delivery or read receipt arrives (<c>cmd 502/522</c>).
/// </summary>
/// <param name="Kind">Whether this receipt is a delivery or seen receipt.</param>
/// <param name="ThreadId">Conversation thread ID.</param>
/// <param name="ThreadType">Whether the conversation is 1-on-1 or group.</param>
/// <param name="MsgId">Server message ID.</param>
/// <param name="RealMsgId">Real message ID.</param>
/// <param name="UserIds">UIDs of users who received or saw the message.</param>
/// <param name="IsSelf">Whether the signed-in account is among <paramref name="UserIds"/>.</param>
/// <param name="TimestampMs">Server timestamp in milliseconds, if present.</param>
public sealed record ZaloReceiptEvent(
    ZaloReceiptKind Kind,
    string ThreadId,
    ZaloThreadType ThreadType,
    string MsgId,
    string RealMsgId,
    System.Collections.Generic.IReadOnlyList<string> UserIds,
    bool IsSelf,
    long? TimestampMs = null);

/// <summary>
/// Kind of cross-device conversation state synchronization control (<c>cmd 601/603</c>).
/// </summary>
public enum ZaloConversationSyncKind
{
    /// <summary>Conversation mute setting changed (<c>act_type "mute"</c>).</summary>
    MuteChanged,

    /// <summary>Archived ("Khác") conversation list changed (<c>act_type "archived_chat"</c>).</summary>
    ArchiveChanged,

    /// <summary>A 1-on-1 message was pinned (<c>act_type "fr"</c>, <c>act "pin_create"</c>).</summary>
    PinCreated,

    /// <summary>A 1-on-1 message was unpinned (<c>act_type "fr"</c>, <c>act "pin_unpin"</c>).</summary>
    PinRemoved
}

/// <summary>
/// Event payload emitted when conversation state changes on another device.
/// </summary>
/// <param name="Kind">Which state changed.</param>
/// <param name="ThreadId">Affected conversation thread ID (empty if global).</param>
/// <param name="ThreadType">Whether the conversation is 1-on-1 or group.</param>
/// <param name="IsActive">Whether mute/archive is enabled, when applicable.</param>
/// <param name="UntilTimestampSec">Mute expiry Unix timestamp in seconds (<c>-1</c> for indefinite), if applicable.</param>
/// <param name="TopicId">Pinned board topic ID, if applicable.</param>
/// <param name="ActorUid">UID of the acting user, if reported.</param>
/// <param name="Version">Server state version, if reported.</param>
public sealed record ZaloConversationSyncEvent(
    ZaloConversationSyncKind Kind,
    string ThreadId,
    ZaloThreadType ThreadType,
    bool? IsActive = null,
    long? UntilTimestampSec = null,
    string? TopicId = null,
    string? ActorUid = null,
    long? Version = null);

/// <summary>
/// One Sync V2 query range entry inside <c>cmd 590</c> (<c>req.queries</c>).
/// </summary>
/// <param name="Partition">Target partition (<c>""</c> for discovery, <c>"oneone/&lt;gid&gt;"</c>, or <c>"group/&lt;gid&gt;"</c>).</param>
/// <param name="FromTimestampMs">Inclusive start timestamp in milliseconds.</param>
/// <param name="ToTimestampMs">Inclusive end timestamp in milliseconds.</param>
/// <param name="Limit">Maximum items requested for this partition.</param>
public sealed record ZaloSyncQuerySpec(
    string Partition,
    long FromTimestampMs,
    long ToTimestampMs,
    long Limit = 2000);

/// <summary>
/// Parameters for initiating a Sync V2 request over WebSocket (<c>cmd 590</c>).
/// </summary>
public sealed record ZaloSyncV2RequestOptions(
    string SyncId,
    string IdentityPublicKeyBase64,
    string EphemeralPublicKeyBase64,
    string RequestType = "conversation",
    int Priority = 0,
    int SequenceIndex = 0,
    string DeviceName = "Chrome - Windows",
    string TempKey = "",
    System.Collections.Generic.IReadOnlyList<ZaloSyncQuerySpec>? Queries = null,
    int BatchSize = 2000);

/// <summary>
/// Control event emitted during mobile-to-Web/PC message sync (<c>transfer_sync2</c>, <c>transfer_msg</c>, <c>syncmsgmb</c>).
/// </summary>
public sealed record ZaloSyncControlEvent(
    string ActType,
    string Action,
    string? SyncId = null,
    int? DeviceStatus = null,
    int? BatchIndex = null,
    int? BatchType = null,
    bool IsLast = false,
    string? DataUrl = null,
    string? TempKey = null,
    int? ErrorCode = null,
    string RawDataJson = "");

/// <summary>
/// Zalo VoIP call type constants matching <c>zcall-v2</c>.
/// </summary>
public enum ZaloCallType
{
    /// <summary>1-on-1 audio call.</summary>
    DirectAudio = 1,

    /// <summary>1-on-1 video call.</summary>
    DirectVideo = 3,

    /// <summary>Group audio call.</summary>
    GroupAudio = 5,

    /// <summary>Group video call.</summary>
    GroupVideo = 6
}

/// <summary>
/// Signaling commands dispatched to <c>/api/voicecall/*</c> and <c>/api/voicecall/group/*</c>.
/// </summary>
public enum ZaloVoipSignalCommand
{
    /// <summary>1-on-1 call setup request (<c>/api/voicecall/requestcall</c>).</summary>
    RequestCall = 401,

    /// <summary>1-on-1 call answer (<c>/api/voicecall/answer</c>).</summary>
    Answer = 402,

    /// <summary>1-on-1 call cancel (<c>/api/voicecall/cancel</c>).</summary>
    Cancel = 405,

    /// <summary>Log call termination (<c>/api/voicecall/logendcall</c>).</summary>
    LogEndCall = 406,

    /// <summary>Acknowledge incoming ringing (<c>/api/voicecall/ringring</c>).</summary>
    RingRing = 407,

    /// <summary>Acknowledge call answer (<c>/api/voicecall/answerack</c>).</summary>
    AnswerAck = 408,

    /// <summary>1-on-1 call end (<c>/api/voicecall/endcall</c>).</summary>
    EndCall = 409,

    /// <summary>1-on-1 call hold request (<c>/api/voicecall/holdreq</c>).</summary>
    HoldRequest = 411,

    /// <summary>1-on-1 call hold response (<c>/api/voicecall/holdresp</c>).</summary>
    HoldResponse = 412,

    /// <summary>1-on-1 call unhold request (<c>/api/voicecall/unholdreq</c>).</summary>
    UnholdRequest = 413,

    /// <summary>1-on-1 call unhold response (<c>/api/voicecall/unholdresp</c>).</summary>
    UnholdResponse = 414,

    /// <summary>1-on-1 media offer request (<c>/api/voicecall/request</c>).</summary>
    RequestMedia = 416,

    /// <summary>Audio/video mute or upgrade config (<c>/api/voicecall/conf</c>).</summary>
    Config = 12006,

    /// <summary>Join group call (<c>/api/voicecall/group/join</c>).</summary>
    GroupJoin = 12043,

    /// <summary>Group call screen share (<c>/api/voicecall/group/sharescreen</c>).</summary>
    GroupShareScreen = 12044,

    /// <summary>1-on-1 screen share request (<c>/api/voicecall/requestsharescreen</c>).</summary>
    RequestShareScreen = 12064,

    /// <summary>Group call heartbeat ping (<c>/api/voicecall/group/ping</c>).</summary>
    GroupPing = 12097,

    /// <summary>Group call audio/video state broadcast (<c>/api/voicecall/group/broadcast</c>).</summary>
    GroupBroadcast = 12098,

    /// <summary>Group call setup request (<c>/api/voicecall/group/requestcall</c>).</summary>
    GroupRequestCall = 12433,

    /// <summary>Group call media request (<c>/api/voicecall/group/request</c>).</summary>
    GroupRequest = 12434,

    /// <summary>Add participant to group call (<c>/api/voicecall/group/adduser</c>).</summary>
    GroupAddUser = 12435,

    /// <summary>Answer group call (<c>/api/voicecall/group/answer</c>).</summary>
    GroupAnswer = 12436,

    /// <summary>Cancel group call (<c>/api/voicecall/group/cancel</c>).</summary>
    GroupCancel = 12437,

    /// <summary>End group call (<c>/api/voicecall/group/endcall</c>).</summary>
    GroupEndCall = 12438,

    /// <summary>Group call ringing acknowledgement (<c>/api/voicecall/group/ringring</c>).</summary>
    GroupRingRing = 12439,

    /// <summary>Query group call state (<c>/api/voicecall/group/state</c>).</summary>
    GroupState = 12445,

    /// <summary>Finish group call (<c>/api/voicecall/group/finish</c>).</summary>
    GroupFinish = 12446,

    /// <summary>Notify group call event (<c>/api/voicecall/group/notify</c>).</summary>
    GroupNotify = 12447
}

/// <summary>
/// Realtime VoIP signaling control event (<c>act_type "voip"</c>).
/// </summary>
public sealed record ZaloVoipEvent(
    string Action,
    long CallId,
    ZaloCallType CallType,
    string CallerUid,
    string CalleeUid = "",
    string? GroupId = null,
    string? HostUid = null,
    bool IsSelf = false,
    string? SessionId = null,
    string? RtpAddress = null,
    string? RtcpAddress = null,
    string? CodecJson = null,
    string? ExtendData = null,
    long? TimestampMs = null,
    string RawDataJson = "");
