// Copyright (c) 2026 PPN Corporation. All rights reserved.
// Licensed under the Apache License, Version 2.0.


namespace Zalo.Net.Contracts;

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
/// Bidirectional map between local canonical IDs and global noised IDs returned by <c>/api/znoise</c>.
/// </summary>
public sealed record ZaloNoiseIdMap(
    System.Collections.Generic.IReadOnlyDictionary<string, string> LocalToGlobal,
    System.Collections.Generic.IReadOnlyDictionary<string, string> GlobalToLocal);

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
/// Member response lists (accepted and rejected) for a Zalo reminder (<c>/api/board/topic/listResponseEvent</c>).
/// </summary>
public sealed record ZaloReminderResponses(
    System.Collections.Generic.IReadOnlyList<string> AcceptedUids,
    System.Collections.Generic.IReadOnlyList<string> RejectedUids);
