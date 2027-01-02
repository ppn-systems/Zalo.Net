// Copyright (c) 2026 PPN Corporation. All rights reserved.
// Licensed under the Apache License, Version 2.0.

namespace Zalo.Net.Contracts;

/// <summary>
/// Specifies the type of Zalo chat thread (User DM or Group).
/// </summary>
public enum ZaloThreadType
{
    /// <summary>Direct message thread with a single user.</summary>
    User,

    /// <summary>Group chat thread.</summary>
    Group
}

/// <summary>
/// Status of an active QR code login attempt.
/// </summary>
public enum ZaloLoginStatus
{
    /// <summary>QR login initialized, waiting for user scan.</summary>
    Pending,

    /// <summary>QR code scanned by mobile app, waiting for user confirmation.</summary>
    Scanned,

    /// <summary>Login confirmed and session material retrieved successfully.</summary>
    Connected,

    /// <summary>QR code session expired.</summary>
    Expired,

    /// <summary>Login attempt declined by user.</summary>
    Declined,

    /// <summary>Login attempt failed due to an unexpected error (see <see cref="ZaloLoginState.ErrorMessage"/>).</summary>
    Failed,

    /// <summary>No login session exists for the given session id (unknown or already consumed).</summary>
    NotFound
}

/// <summary>
/// Real-time connection status for Zalo WebSocket sessions.
/// </summary>
public enum ZaloConnectionStatus
{
    /// <summary>WebSocket listener is connected.</summary>
    Connected,

    /// <summary>WebSocket listener disconnected.</summary>
    Disconnected,

    /// <summary>Session is attempting automatic reconnection.</summary>
    Reconnecting,

    /// <summary>Session has expired or credentials became invalid.</summary>
    SessionExpired,

    /// <summary>Connection rejected due to duplicate login session elsewhere.</summary>
    DuplicateConnection
}

/// <summary>
/// Log levels for Zalo client diagnostics.
/// </summary>
public enum ZaloLogLevel
{
    /// <summary>Detailed diagnostic information.</summary>
    Debug,

    /// <summary>General informational operational messages.</summary>
    Information,

    /// <summary>Warning messages for non-fatal issues.</summary>
    Warning,

    /// <summary>Error messages for failed operations.</summary>
    Error
}

/// <summary>
/// Serialized material describing an authenticated Zalo session.
/// </summary>
public sealed record ZaloSessionMaterial(
    string CookiesJson,
    string SecretKey,
    string Imei,
    string Uid,
    string UserAgent,
    string Language = "vi");

/// <summary>
/// Session details returned when initiating QR code login.
/// </summary>
public sealed record ZaloQrSession(
    System.Guid SessionId,
    string QrImageBase64,
    string QrCode,
    System.DateTimeOffset ExpiresAt);

/// <summary>
/// The step a QR login had reached when it failed.
/// </summary>
public enum ZaloLoginStep
{
    /// <summary>Waiting for the QR code to be scanned.</summary>
    Scan,

    /// <summary>Waiting for the confirmation on the phone.</summary>
    Confirm,

    /// <summary>Turning the confirmation into session cookies.</summary>
    CheckSession,

    /// <summary>Asking for the keys of the new session.</summary>
    LoginInfo
}

/// <summary>
/// Why a QR login failed. It carries codes and type names only, never text from Zalo, a URL or a proxy, so it can be logged.
/// </summary>
/// <param name="Step">The step that failed.</param>
/// <param name="ErrorCode">Zalo's own error code, if it gave one.</param>
/// <param name="HttpStatus">The HTTP status of the refused request, if that was the failure.</param>
/// <param name="ErrorType">The type name of the exception, if one ended the login.</param>
public sealed record ZaloLoginFailure(
    ZaloLoginStep Step,
    int? ErrorCode = null,
    int? HttpStatus = null,
    string? ErrorType = null);

/// <summary>
/// State snapshot during QR code login polling.
/// </summary>
public sealed record ZaloLoginState(
    System.Guid SessionId,
    ZaloLoginStatus Status,
    string? DisplayName = null,
    string? AvatarUrl = null,
    string? ErrorMessage = null,
    ZaloLoginFailure? Failure = null,
    string? QrImageBase64 = null,
    string? QrCode = null);

/// <summary>
/// Active Zalo session details including service mappings, WS endpoints, and optional Proxy routing.
/// </summary>
public sealed record ZaloSession(
    ZaloSessionMaterial Material,
    string Uid,
    string[] WsUrls,
    System.Collections.Generic.IReadOnlyDictionary<string, string[]> ServiceMap,
    int PingIntervalMs,
    System.Net.IWebProxy? Proxy = null)
{
    /// <summary>
    /// Resolves the primary gateway URL for the specified <paramref name="serviceKey"/> from <see cref="ServiceMap"/>, or <c>null</c> if not present.
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1055:URI-like return values should not be strings", Justification = "Gateway host strings are combined with relative paths.")]
    public string? GetServiceUrl(string serviceKey)
    {
        if (this.ServiceMap is not null &&
            this.ServiceMap.TryGetValue(serviceKey, out string[]? urls) &&
            urls is { Length: > 0 } &&
            !string.IsNullOrWhiteSpace(urls[0]))
        {
            return urls[0];
        }

        return null;
    }
}

/// <summary>
/// Represents a message media or file attachment.
/// </summary>
public sealed record ZaloAttachment(
    string Url,
    string FileName,
    string Type);

/// <summary>
/// Event payload emitted when a message is received over WebSocket.
/// </summary>
public sealed record ZaloMessageEvent(
    string MsgId,
    string CliMsgId,
    string MsgType,
    string UidFrom,
    string IdTo,
    string DisplayName,
    string ThreadId,
    ZaloThreadType ThreadType,
    string TimestampMs,
    object? Content,
    System.Collections.Generic.IReadOnlyList<ZaloAttachment>? Attachments,
    bool IsSelf,
    string? RawJson = null,
    System.Collections.Generic.IReadOnlyList<string>? MentionedUids = null,
    bool IsMentionAll = false);

/// <summary>
/// What happened to a friend request or a friendship.
/// </summary>
public enum ZaloFriendEventKind
{
    /// <summary>A friend request was sent (<c>act "req_v2"</c>).</summary>
    Requested,

    /// <summary>A pending friend request was withdrawn by its sender (<c>act "undo_req"</c>).</summary>
    Withdrawn,

    /// <summary>A friend request was rejected (<c>act "reject"</c>).</summary>
    Rejected,

    /// <summary>The two users are now friends (<c>act "add"</c>). Zalo does not say who accepted, or on which device.</summary>
    Added,

    /// <summary>The two users are no longer friends (<c>act "remove"</c>).</summary>
    Removed
}

/// <summary>
/// Event payload emitted when a friend request or a friendship changes.
/// </summary>
/// <remarks>
/// Zalo does not document these events. What they carry is known only from public clients (zca-js): the ids and the
/// greeting, but no name, no picture and no request id. Whether Zalo sends again the events that were missed while
/// disconnected is unknown, so do not rely on them alone. The ids and the greeting are personal data.
/// </remarks>
/// <param name="Kind">What happened.</param>
/// <param name="UserId">The other person: never the account of the session.</param>
/// <param name="FromUid">
/// The acting side as Zalo names it, or <c>null</c> when the event names only one person, as <see cref="ZaloFriendEventKind.Added"/>
/// and <see cref="ZaloFriendEventKind.Removed"/> do.
/// </param>
/// <param name="ToUid">The other side as Zalo names it, or <c>null</c> under the same condition.</param>
/// <param name="IsSelf">
/// Whether <paramref name="FromUid"/> is the account of the session; <c>null</c> when Zalo does not say who acted.
/// </param>
/// <param name="Greeting">The text sent with a friend request; empty when there is none.</param>
/// <param name="ControlId">
/// The id of the control that carried the event, or <c>null</c> when it has none. No public client describes one.
/// </param>
/// <param name="TimestampMs">
/// The time of the control that carried the event, as sent (Zalo uses milliseconds for <c>ts</c> elsewhere), or <c>null</c>
/// when it has none. No public client describes one, and the local time is never put in its place.
/// </param>
public sealed record ZaloFriendEvent(
    ZaloFriendEventKind Kind,
    string UserId,
    string? FromUid = null,
    string? ToUid = null,
    bool? IsSelf = null,
    string Greeting = "",
    string? ControlId = null,
    long? TimestampMs = null);

/// <summary>
/// Event payload emitted when the WebSocket connection status changes.
/// </summary>
public sealed record ZaloSessionStatusChanged(
    string Uid,
    ZaloConnectionStatus Status,
    string? Reason = null);

/// <summary>
/// Result returned after sending a message.
/// </summary>
/// <param name="MsgId">Server-assigned message id.</param>
/// <param name="CliMsgId">Client-generated message id sent in the request, echoed back so callers can de-duplicate.</param>
public sealed record ZaloSendResult(string MsgId, string CliMsgId = "");

/// <summary>
/// Profile information for a Zalo user.
/// </summary>
public sealed record ZaloUserProfile(
    string Uid,
    string DisplayName,
    string? AvatarUrl);

/// <summary>
/// Result returned after creating a new Zalo group.
/// </summary>
public sealed record ZaloGroupCreateResult(
    string GroupId,
    System.Collections.Generic.IReadOnlyList<string> SuccessMembers,
    System.Collections.Generic.IReadOnlyList<string> ErrorMembers);

/// <summary>
/// Information describing a Zalo group chat.
/// </summary>
public sealed record ZaloGroupInfo(
    string GroupId,
    string Name,
    string? AvatarUrl,
    int MemberCount,
    string OwnerId);

/// <summary>
/// Detailed contact information for a Zalo friend.
/// </summary>
public sealed record ZaloFriendInfo(
    string UserId,
    string DisplayName,
    string? AvatarUrl,
    string? PhoneNumber = null,
    string? Alias = null);

/// <summary>
/// Represents a bank account card for Zalo transfer requests.
/// </summary>
/// <param name="BinBank">The bank BIN code (e.g. 970458 for TPBank, 970436 for Vietcombank).</param>
/// <param name="AccountNumber">The bank account number.</param>
/// <param name="AccountName">The bank account holder name.</param>
public sealed record ZaloBankCard(string BinBank, string AccountNumber, string AccountName);

/// <summary>
/// Represents a user contact card recommendation payload.
/// </summary>
/// <param name="UserId">The target user ID of the contact being shared.</param>
/// <param name="PhoneNumber">Optional phone number associated with the contact.</param>
/// <param name="QrCodeUrl">Optional QR Code profile URL for the contact.</param>
public sealed record ZaloContactCard(string UserId, string? PhoneNumber = null, string? QrCodeUrl = null);

/// <summary>
/// Client-side privacy guard options to suppress outbound typing, delivered, and seen receipts.
/// </summary>
public sealed record ZaloPrivacyOptions(
    bool BlockTyping = false,
    bool BlockDelivered = false,
    bool BlockSeen = false);

/// <summary>
/// Rich link preview metadata parsed from a URL via <c>/api/message/parselink</c>.
/// </summary>
public sealed record ZaloLinkMetadata(
    string Url,
    string Title,
    string Description = "",
    string ThumbnailUrl = "",
    string SourceDomain = "");

/// <summary>
/// Metadata for an official Zalo sticker pack in the Sticker Store.
/// </summary>
public sealed record ZaloStickerPack(
    long Id,
    string Name,
    int TotalImages,
    string IconUrl);

/// <summary>
/// Metadata for an individual Zalo sticker item returned from search/suggest or pack details.
/// </summary>
public sealed record ZaloStickerItem(
    int StickerId,
    int CateId,
    int StickerType = 7,
    string Label = "");

/// <summary>
/// Online status and last active timestamp for a Zalo user.
/// </summary>
public sealed record ZaloOnlineStatus(
    string UserId,
    bool IsOnline,
    long LastOnlineTimestamp,
    string StatusText);

/// <summary>
/// Friendship state between the authenticated account and a target user.
/// </summary>
public enum ZaloFriendshipStatus
{
    /// <summary>Status could not be determined.</summary>
    Unknown,

    /// <summary>Both users are friends.</summary>
    Friend,

    /// <summary>Current user sent a pending friend request to the target user.</summary>
    OutgoingPending,

    /// <summary>Target user sent a pending friend request to the current user.</summary>
    IncomingPending,

    /// <summary>Users are not friends and have no pending requests.</summary>
    Stranger
}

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
/// Represents an outbound or inbound @mention span within a group message.
/// </summary>
public sealed record ZaloMention(
    string Uid,
    int Position,
    int Length,
    bool IsMentionAll = false);

/// <summary>
/// Represents a historical message fetched from server history (<c>get-last-msgs</c>, <c>group/history</c>, or <c>cm/getrecentv2</c>).
/// </summary>
public sealed record ZaloHistoryMessage(
    string MsgId,
    string CliMsgId,
    string ThreadId,
    bool IsGroup,
    string SenderId,
    string SenderName,
    string Content,
    string MsgType,
    long Timestamp,
    bool IsSelf);

/// <summary>
/// Group permission and moderation settings for <c>/api/group/setting/update</c>.
/// </summary>
public sealed record ZaloGroupSettingsOptions(
    bool BlockName = false,
    bool SignAdminMsg = false,
    bool SetTopicOnly = false,
    bool EnableMsgHistory = true,
    bool JoinApproval = false,
    bool LockCreatePost = false,
    bool LockCreatePoll = false,
    bool LockSendMsg = false,
    bool LockViewMember = false);

/// <summary>
/// Details of a group invite link returned by <c>/api/group/link/detail</c> or <c>/api/group/link/new</c>.
/// </summary>
public sealed record ZaloGroupLinkDetail(
    string Link,
    long ExpirationDate = 0,
    bool Enabled = true);

/// <summary>
/// Options for creating a group poll via <c>/api/poll/create</c>.
/// </summary>
public sealed record ZaloPollCreateOptions(
    string Question,
    System.Collections.Generic.IReadOnlyList<string> Options,
    long ExpiredTime = 0,
    bool AllowMultiChoices = true,
    bool AllowAddNewOption = true,
    bool HideVotePreview = false,
    bool IsAnonymous = false);

/// <summary>
/// Represents an individual voting option in a Zalo group poll.
/// </summary>
public sealed record ZaloPollOption(
    long OptionId,
    string Content,
    int Votes,
    bool Voted,
    System.Collections.Generic.IReadOnlyList<string> Voters);

/// <summary>
/// Detailed state of a Zalo group poll returned by <c>/api/poll/create</c>, <c>/api/poll/detail</c>, or <c>/api/poll/vote</c>.
/// </summary>
public sealed record ZaloPollDetail(
    long PollId,
    string CreatorId,
    string Question,
    bool Closed,
    bool AllowMultiChoices,
    bool AllowAddNewOption,
    bool IsAnonymous,
    bool HideVotePreview,
    int TotalVotes,
    long CreatedTime,
    long ExpiredTime,
    System.Collections.Generic.IReadOnlyList<ZaloPollOption> Options);

/// <summary>
/// Represents a group board item (note, pinned topic, or poll) returned by <c>/api/board/list</c> or <c>/api/board/topic/createv2</c>.
/// </summary>
public sealed record ZaloBoardItem(
    string Id,
    int BoardType,
    string Title,
    string CreatorId = "",
    long CreatedTime = 0,
    long UpdatedTime = 0);

/// <summary>
/// Repeat schedule mode for official Zalo reminders.
/// </summary>
public enum ZaloReminderRepeatMode
{
    /// <summary>One-time reminder (no repeat).</summary>
    None = 0,

    /// <summary>Repeats every day.</summary>
    Daily = 1,

    /// <summary>Repeats every week.</summary>
    Weekly = 2,

    /// <summary>Repeats every month.</summary>
    Monthly = 3
}

/// <summary>
/// Options for creating or updating an official Zalo reminder (<c>/api/board/oneone/*</c> or <c>/api/board/topic/*</c>).
/// </summary>
public sealed record ZaloReminderOptions(
    string Title,
    string Emoji = "⏰",
    long StartTimeMs = 0,
    ZaloReminderRepeatMode Repeat = ZaloReminderRepeatMode.None,
    bool PinAct = false);

/// <summary>
/// Represents an official Zalo reminder entry in a 1-on-1 or group thread.
/// </summary>
public sealed record ZaloReminderItem(
    string ReminderId,
    string ThreadId,
    bool IsGroup,
    string Title,
    string CreatorId = "",
    string Emoji = "⏰",
    long StartTimeMs = 0,
    ZaloReminderRepeatMode Repeat = ZaloReminderRepeatMode.None,
    long CreatedTimeMs = 0);

/// <summary>
/// Represents an outgoing or incoming friend request / recommendation entry.
/// </summary>
public sealed record ZaloFriendRequestItem(
    string UserId,
    string DisplayName,
    string ZaloName = "",
    string AvatarUrl = "",
    string Message = "",
    long Timestamp = 0,
    bool IsIncoming = false);

/// <summary>
/// Represents a user alias mapping returned by <c>/api/alias/list</c>.
/// </summary>
public sealed record ZaloAliasEntry(
    string UserId,
    string Alias);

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
/// Options for updating the authenticated account's profile and business info via <c>/api/social/profile/update</c>.
/// </summary>
public sealed record ZaloProfileUpdateOptions(
    string Name,
    string DateOfBirth,
    int Gender = 0,
    string? BizDescription = null,
    int? BizCategory = null,
    string? BizAddress = null,
    string? BizWebsite = null,
    string? BizEmail = null);

/// <summary>
/// Role of a member inside a Zalo group chat.
/// </summary>
public enum ZaloGroupMemberRole
{
    /// <summary>Regular group member.</summary>
    Member = 0,

    /// <summary>Deputy administrator (silver key).</summary>
    Deputy = 1,

    /// <summary>Group owner / creator (golden key).</summary>
    Owner = 2
}

/// <summary>
/// Detailed profile and role information for a member of a Zalo group chat.
/// </summary>
public sealed record ZaloGroupMember(
    string UserId,
    string DisplayName,
    string ZaloName = "",
    string? AvatarUrl = null,
    ZaloGroupMemberRole Role = ZaloGroupMemberRole.Member);

/// <summary>
/// Full metadata and member IDs for a Zalo group returned by <c>/api/group/getmg-v2</c>.
/// </summary>
public sealed record ZaloGroupDetail(
    string GroupId,
    string Name,
    string Description,
    string? AvatarUrl,
    int TotalMembers,
    string CreatorId,
    System.Collections.Generic.IReadOnlyList<string> AdminIds,
    System.Collections.Generic.IReadOnlyList<string> MemberIds,
    string GlobalId = "",
    ZaloGroupSettingsOptions? Settings = null,
    bool IsPostingRestricted = false);

/// <summary>
/// Category of a real-time group control event (<c>act_type == "group"</c>).
/// </summary>
public enum ZaloGroupEventKind
{
    /// <summary>Member(s) joined or were added to the group.</summary>
    Join,

    /// <summary>Member(s) left the group.</summary>
    Leave,

    /// <summary>Member(s) were removed from the group.</summary>
    RemoveMember,

    /// <summary>Member(s) were blocked from the group.</summary>
    BlockMember,

    /// <summary>Member(s) were promoted to deputy admin.</summary>
    AddAdmin,

    /// <summary>Deputy admin privileges were removed from member(s).</summary>
    RemoveAdmin,

    /// <summary>Group name or settings were updated.</summary>
    UpdateInfo,

    /// <summary>Group avatar was updated.</summary>
    UpdateAvatar,

    /// <summary>Group invite link was renewed or changed.</summary>
    NewLink,

    /// <summary>Group was disbanded/destroyed.</summary>
    Disband,

    /// <summary>Other group control action.</summary>
    Other
}

/// <summary>
/// Member descriptor carried inside a real-time <see cref="ZaloGroupEvent"/>.
/// </summary>
public sealed record ZaloGroupEventMember(
    string UserId,
    string DisplayName = "",
    string AvatarUrl = "");

/// <summary>
/// Event payload emitted when a group membership or metadata control event arrives over WebSocket.
/// </summary>
public sealed record ZaloGroupEvent(
    ZaloGroupEventKind Kind,
    string Action,
    string GroupId,
    string SourceId = "",
    string GroupName = "",
    string GroupAvatarUrl = "",
    System.Collections.Generic.IReadOnlyList<ZaloGroupEventMember>? UpdatedMembers = null,
    bool IsDisbanded = false,
    long TimestampMs = 0);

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
/// Bidirectional map between local canonical IDs and global noised IDs returned by <c>/api/znoise</c>.
/// </summary>
public sealed record ZaloNoiseIdMap(
    System.Collections.Generic.IReadOnlyDictionary<string, string> LocalToGlobal,
    System.Collections.Generic.IReadOnlyDictionary<string, string> GlobalToLocal);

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
/// Authenticated account profile returned by <c>GET /api/social/profile/me-v2</c>.
/// </summary>
public sealed record ZaloAccountInfo(
    string Uid,
    string DisplayName,
    string ZaloName = "",
    string? AvatarUrl = null,
    string PhoneNumber = "",
    int Gender = 0,
    long Dob = 0,
    string Status = "",
    string GlobalId = "",
    bool IsBusiness = false);

/// <summary>
/// Online friend entry returned by <c>GET /api/social/friend/onlines</c>.
/// </summary>
public sealed record ZaloFriendOnlineEntry(
    string UserId,
    string Status = "");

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

/// <summary>
/// Options for sending a video message via <c>/api/message/forward</c> or <c>/api/group/forward</c>.
/// </summary>
public sealed record ZaloSendVideoOptions(
    string VideoUrl,
    string ThumbnailUrl,
    string? Caption = null,
    long DurationMs = 0,
    int Width = 1280,
    int Height = 720,
    long FileSize = 0,
    long TtlMs = 0);

/// <summary>
/// Group invitation entry returned by <c>GET /api/group/inv-box/list</c>.
/// </summary>
public sealed record ZaloGroupInvitation(
    string GroupId,
    string GroupName,
    string? GroupAvatarUrl,
    int TotalMembers,
    string InviterUid,
    string InviterName,
    long ExpiredTimestampMs = 0);

/// <summary>
/// Album group layout metadata for multi-photo sends via <c>photo_original/send</c>.
/// </summary>
/// <param name="LayoutId">Shared album identifier across all photos in the album.</param>
/// <param name="Index">Zero-based position of this photo inside the album.</param>
/// <param name="Total">Total number of photos in the album.</param>
public sealed record ZaloMediaAlbumLayout(
    string LayoutId,
    int Index,
    int Total);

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
/// Snapshot of linked companion/master devices returned by <c>GET /api/devices/linked</c>.
/// </summary>
public sealed record ZaloLinkedDevicesSnapshot(
    string MasterId,
    long LastUpdateTs,
    int CompanionCount,
    string RawJson = "");

/// <summary>
/// Member response lists (accepted and rejected) for a Zalo reminder (<c>/api/board/topic/listResponseEvent</c>).
/// </summary>
public sealed record ZaloReminderResponses(
    System.Collections.Generic.IReadOnlyList<string> AcceptedUids,
    System.Collections.Generic.IReadOnlyList<string> RejectedUids);

/// <summary>
/// Media rendition URL and dimensions for a Giphy GIF item.
/// </summary>
public sealed record ZaloGiphyMedia(
    string Url,
    int Width,
    int Height);

/// <summary>
/// Giphy GIF entry returned by <c>/api/message/giphy/trending</c> or <c>/api/message/giphy/search</c>.
/// </summary>
public sealed record ZaloGiphyGif(
    string Id,
    ZaloGiphyMedia? Original = null,
    ZaloGiphyMedia? Normal = null,
    ZaloGiphyMedia? Hd = null,
    ZaloGiphyMedia? Preview = null);

/// <summary>
/// Giphy category entry returned by <c>/api/message/giphy/cates</c>.
/// </summary>
public sealed record ZaloGiphyCategory(
    int Id,
    string Name,
    string EnName,
    string IconUrl,
    int Type,
    System.Collections.Generic.IReadOnlyList<string> Keywords);

/// <summary>
/// Giphy keyword dictionary entry returned by <c>/api/message/giphy/dicts</c>.
/// </summary>
public sealed record ZaloGiphyDictionaryEntry(
    string Id,
    System.Collections.Generic.IReadOnlyList<string> EnKeywords,
    System.Collections.Generic.IReadOnlyList<string> ViKeywords);

/// <summary>
/// Legacy Tenor sticker mapping entry returned by <c>/api/message/sticker/tenor/mapping</c>.
/// </summary>
public sealed record ZaloTenorSticker(
    string Id,
    int CateId,
    int StickerId);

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
