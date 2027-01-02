// Copyright (c) 2026 PPN Corporation. All rights reserved.
// Licensed under the Apache License, Version 2.0.


namespace Zalo.Net.Contracts;

/// <summary>
/// Represents a muted conversation entry returned by <c>/api/social/profile/getmute</c>.
/// </summary>
public sealed record ZaloMutedConversation(
    string ThreadId,
    bool IsGroup,
    long UntilTimestamp);

/// <summary>
/// Represents a manually marked unread conversation returned by <c>/api/conv/getUnreadMark</c>.
/// </summary>
public sealed record ZaloUnreadMark(
    string ThreadId,
    bool IsGroup,
    string ClientMsgId = "",
    string FromUid = "");

/// <summary>
/// Represents a conversation CRM label returned by <c>/api/convlabel/get</c>.
/// </summary>
public sealed record ZaloLabelItem(
    int Id,
    string Text,
    string TextKey,
    string Color,
    string Emoji,
    System.Collections.Generic.IReadOnlyList<string> Conversations,
    long CreateTime = 0);

/// <summary>
/// Represents a quick message template returned by <c>/api/quickmessage/list</c>.
/// </summary>
public sealed record ZaloQuickMessage(
    int Id,
    string Keyword,
    string Title,
    int Type = 0,
    long CreatedTime = 0,
    long LastModified = 0);

/// <summary>
/// Parameters for pinning an existing message to a 1-on-1 or group conversation board.
/// </summary>
public sealed record ZaloPinMessageOptions(
    string MsgId,
    string CliMsgId,
    string SenderUid,
    string SenderName = "",
    string PreviewText = "",
    int CliMsgType = 1);

/// <summary>
/// Pinned message topic entry returned by <c>/api/board/pin/list</c> or <c>/api/friendboard/list</c>.
/// </summary>
public sealed record ZaloPinnedMessageTopic(
    string TopicId,
    System.Collections.Generic.IReadOnlyList<string> MessageIds,
    string SenderName = "",
    string PreviewText = "",
    long BoardVersion = 0);

/// <summary>
/// Conversation entry in Zalo's archived ("Khác") chat list.
/// </summary>
public sealed record ZaloArchivedChatItem(
    string ThreadId,
    ZaloThreadType ThreadType);

/// <summary>
/// Snapshot returned by <c>GET /api/archivedchat/list</c>.
/// </summary>
public sealed record ZaloArchivedChatSnapshot(
    long Version,
    System.Collections.Generic.IReadOnlyList<ZaloArchivedChatItem>? Items);

/// <summary>
/// Result returned by <c>POST /api/archivedchat/update</c>.
/// </summary>
public sealed record ZaloArchivedChatUpdateResult(
    long Version,
    bool NeedSync);

/// <summary>
/// Structured geographic location extracted from a Zalo location message.
/// </summary>
public sealed record ZaloLocationInfo(
    double Latitude,
    double Longitude,
    string? Label = null,
    string? Address = null,
    string? ThumbnailUrl = null,
    string? MapUrl = null,
    bool IsLive = false);

/// <summary>
/// Hidden conversation entry returned by <c>GET /api/hiddenconvers/get-all</c>.
/// </summary>
public sealed record ZaloHiddenThread(
    string ThreadId,
    bool IsGroup);

/// <summary>
/// Snapshot of hidden conversations and PIN hash returned by <c>GET /api/hiddenconvers/get-all</c>.
/// </summary>
public sealed record ZaloHiddenConversationsSnapshot(
    string EncryptedPinHash,
    System.Collections.Generic.IReadOnlyList<ZaloHiddenThread> Threads);

/// <summary>
/// Auto-delete (disappearing message) configuration entry returned by <c>GET /api/conv/autodelete/getConvers</c>.
/// </summary>
public sealed record ZaloAutoDeleteConversation(
    string ThreadId,
    bool IsGroup,
    long TtlMs,
    long CreatedAt = 0);
