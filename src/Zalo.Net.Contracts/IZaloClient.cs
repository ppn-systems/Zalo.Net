// Copyright (c) 2026 PPN Corporation. All rights reserved.
// Licensed under the Apache License, Version 2.0.

using System;
using System.Net;
using System.Threading;
using System.Threading.Tasks;

namespace Zalo.Net.Contracts;

/// <summary>
/// Abstraction for Zalo Web client API operations, authentication flows, and real-time messaging.
/// Enables dependency injection and mocking for unit tests.
/// </summary>
public interface IZaloClient : IDisposable
{
    /// <summary>Gets the configured proxy instance for this client, if assigned.</summary>
    IWebProxy? Proxy { get; }

    /// <summary>Occurs when an inbound WebSocket message is received.</summary>
    event EventHandler<ZaloMessageEvent>? MessageReceived;

    /// <summary>
    /// Occurs when a friend request is sent, withdrawn or rejected, and when a friendship begins or ends; see
    /// <see cref="ZaloFriendEvent"/>. An implementation that does not provide this event never raises it.
    /// </summary>
    event EventHandler<ZaloFriendEvent>? FriendEventReceived { add { } remove { } }

    /// <summary>
    /// Occurs when a group membership or metadata control event arrives over WebSocket; see
    /// <see cref="ZaloGroupEvent"/>. An implementation that does not provide this event never raises it.
    /// </summary>
    event EventHandler<ZaloGroupEvent>? GroupEventReceived { add { } remove { } }

    /// <summary>Occurs when a message is recalled/undone in a conversation.</summary>
    event EventHandler<ZaloUndoEvent>? MessageUndone { add { } remove { } }

    /// <summary>Occurs when an emoji reaction is received on a message (<c>cmd 610/611/612</c>).</summary>
    event EventHandler<ZaloReactionEvent>? ReactionReceived { add { } remove { } }

    /// <summary>Occurs when a user starts typing in a conversation (<c>cmd 602</c>).</summary>
    event EventHandler<ZaloTypingEvent>? TypingReceived { add { } remove { } }

    /// <summary>Occurs when a delivery or seen receipt arrives (<c>cmd 502/522</c>).</summary>
    event EventHandler<ZaloReceiptEvent>? ReceiptReceived { add { } remove { } }

    /// <summary>Occurs when conversation mute, archive, or 1-on-1 pin state syncs from another device.</summary>
    event EventHandler<ZaloConversationSyncEvent>? ConversationSyncReceived { add { } remove { } }

    /// <summary>Occurs when a mobile-to-Web/PC message sync control event arrives (<c>transfer_sync2</c>, <c>transfer_msg</c>, <c>syncmsgmb</c>).</summary>
    event EventHandler<ZaloSyncControlEvent>? SyncEventReceived { add { } remove { } }

    /// <summary>Occurs when an inbound VoIP call signaling event arrives (<c>act_type "voip"</c>).</summary>
    event EventHandler<ZaloVoipEvent>? VoipEventReceived { add { } remove { } }

    /// <summary>Occurs when the session connection status changes.</summary>
    event EventHandler<ZaloSessionStatusChanged>? StatusChanged;

    /// <summary>Starts QR login flow.</summary>
    Task<ZaloQrSession> StartQrLoginAsync(CancellationToken ct = default);

    /// <summary>Polls for QR login status.</summary>
    Task<ZaloLoginState> PollQrStatusAsync(Guid sessionId, CancellationToken ct = default);

    /// <summary>Consumes and retrieves session material after login confirmation.</summary>
    ZaloSessionMaterial? ConsumePendingMaterial(Guid sessionId);

    /// <summary>Starts real-time WebSocket listener using an active session.</summary>
    Task StartListenerAsync(ZaloSession session, CancellationToken ct = default);

    /// <summary>Runs WebSocket listener with automatic exponential backoff reconnects.</summary>
    Task RunWithReconnectAsync(ZaloSessionMaterial material, IWebProxy? proxy = null, CancellationToken ct = default);

    /// <summary>Sends a bank account card for quick transfer via Zalo API.</summary>
    Task SendBankCardAsync(ZaloSession session, string threadId, ZaloThreadType threadType, ZaloBankCard bankCard, CancellationToken ct = default);

    /// <summary>Sends a bank account card for quick transfer via Zalo API.</summary>
    Task SendBankCardAsync(ZaloSession session, string threadId, ZaloThreadType threadType, string binBank, string accountNumber, string accountName, CancellationToken ct = default);

    /// <summary>Sends a user contact card recommendation via Zalo API.</summary>
    Task SendContactCardAsync(ZaloSession session, string threadId, ZaloThreadType threadType, ZaloContactCard contactCard, CancellationToken ct = default);

    /// <summary>Sends a user contact card recommendation via Zalo API.</summary>
    Task SendContactCardAsync(ZaloSession session, string threadId, ZaloThreadType threadType, string userId, string? phoneNumber = null, string? qrCodeUrl = null, CancellationToken ct = default);

    /// <summary>Joins a group via invite link (e.g. https://zalo.me/g/XXXXXXXXX).</summary>
    Task JoinGroupViaLinkAsync(ZaloSession session, string inviteUrl, CancellationToken ct = default);

    /// <summary>Reviews pending group join requests (approves or rejects).</summary>
    Task ReviewJoinRequestsAsync(ZaloSession session, string groupId, string[] memberUids, bool approve, CancellationToken ct = default);

    /// <summary>Leaves a group silently without broadcasting a leave message.</summary>
    Task LeaveGroupSilentlyAsync(ZaloSession session, string groupId, CancellationToken ct = default);

    /// <summary>Removes/Kicks a member from a group chat.</summary>
    Task KickGroupMemberAsync(ZaloSession session, string groupId, string memberUid, CancellationToken ct = default);

    /// <summary>Promotes a group member to co-admin / admin.</summary>
    Task PromoteGroupAdminAsync(ZaloSession session, string groupId, string memberUid, CancellationToken ct = default);

    /// <summary>Pins an important announcement message in a group chat.</summary>
    Task PinGroupMessageAsync(ZaloSession session, string groupId, string msgId, CancellationToken ct = default);

    /// <summary>Sends an image payload to a user or group thread.</summary>
    Task SendImageAsync(ZaloSession session, string threadId, ZaloThreadType threadType, byte[] imageBytes, string fileName, string? caption = null, CancellationToken ct = default);

    /// <summary>Gets or sets the client-side privacy guard options (block typing, delivered, seen).</summary>
    ZaloPrivacyOptions PrivacyOptions { get => new(); set { } }

    /// <summary>Authenticates using phone number and password via LoginByPasswv2.</summary>
    Task<ZaloSessionMaterial> LoginByPasswordAsync(string phone, string password, string isoCountryCode = "VN", string? imei = null, CancellationToken ct = default)
        => throw new NotSupportedException();

    /// <summary>Parses rich link metadata (title, description, thumbnail) for a URL.</summary>
    Task<ZaloLinkMetadata> ParseLinkAsync(ZaloSession session, string url, CancellationToken ct = default)
        => throw new NotSupportedException();

    /// <summary>Sends a rich link card message to a user or group thread.</summary>
    Task<ZaloSendResult> SendLinkAsync(ZaloSession session, string threadId, ZaloThreadType threadType, string url, string? message = null, ZaloLinkMetadata? metadata = null, CancellationToken ct = default)
        => throw new NotSupportedException();

    /// <summary>Deletes a message for the current user only (delete-for-me).</summary>
    Task DeleteMessageForMeAsync(ZaloSession session, string threadId, ZaloThreadType threadType, string msgId, string cliMsgId, string ownerId, CancellationToken ct = default)
        => Task.CompletedTask;

    /// <summary>Forwards a text message or sticker to a target thread.</summary>
    Task<ZaloSendResult> ForwardMessageAsync(ZaloSession session, string targetThreadId, ZaloThreadType targetThreadType, string text, int? stickerId = null, int? stickerCateId = null, int stickerType = 7, CancellationToken ct = default)
        => throw new NotSupportedException();

    /// <summary>Sends a real-time typing indicator to a user or group thread (respects PrivacyOptions.BlockTyping).</summary>
    Task SendTypingAsync(ZaloSession session, string threadId, ZaloThreadType threadType, CancellationToken ct = default)
        => Task.CompletedTask;

    /// <summary>Sends a seen/read receipt v2 to a user or group thread (respects PrivacyOptions.BlockSeen).</summary>
    Task SendSeenV2Async(ZaloSession session, string threadId, ZaloThreadType threadType, string lastMsgId, CancellationToken ct = default)
        => Task.CompletedTask;

    /// <summary>Fetches recent conversation previews and last messages from server.</summary>
    Task<System.Collections.Generic.IReadOnlyList<ZaloHistoryMessage>> GetLastMessagesAsync(ZaloSession session, string[]? threadIds = null, CancellationToken ct = default)
        => Task.FromResult<System.Collections.Generic.IReadOnlyList<ZaloHistoryMessage>>([]);

    /// <summary>Fetches group message history from server.</summary>
    Task<System.Collections.Generic.IReadOnlyList<ZaloHistoryMessage>> GetGroupHistoryAsync(ZaloSession session, string groupId, int count = 50, CancellationToken ct = default)
        => Task.FromResult<System.Collections.Generic.IReadOnlyList<ZaloHistoryMessage>>([]);

    /// <summary>Fetches cloud message history for a group or Cloud của tôi.</summary>
    Task<System.Collections.Generic.IReadOnlyList<ZaloHistoryMessage>> GetCloudMessagesAsync(ZaloSession session, string convId, string globalMsgId = "0", bool isOld = false, int count = 50, CancellationToken ct = default)
        => Task.FromResult<System.Collections.Generic.IReadOnlyList<ZaloHistoryMessage>>([]);

    /// <summary>Fetches official contextual sticker trigger keywords.</summary>
    Task<System.Collections.Generic.IReadOnlyList<string>> GetStickerSuggestKeywordsAsync(ZaloSession session, CancellationToken ct = default)
        => Task.FromResult<System.Collections.Generic.IReadOnlyList<string>>([]);

    /// <summary>Searches Zalo stickers by Vietnamese, English, or slang keyword across suggest and search endpoints.</summary>
    Task<System.Collections.Generic.IReadOnlyList<ZaloStickerItem>> SearchStickersAsync(ZaloSession session, string keyword, CancellationToken ct = default)
        => Task.FromResult<System.Collections.Generic.IReadOnlyList<ZaloStickerItem>>([]);

    /// <summary>Fetches the Zalo Sticker Store catalog packs.</summary>
    Task<System.Collections.Generic.IReadOnlyList<ZaloStickerPack>> GetStickerStorePacksAsync(ZaloSession session, CancellationToken ct = default)
        => Task.FromResult<System.Collections.Generic.IReadOnlyList<ZaloStickerPack>>([]);

    /// <summary>Fetches all sticker items in a specific sticker category/pack.</summary>
    Task<System.Collections.Generic.IReadOnlyList<ZaloStickerItem>> GetStickerPackItemsAsync(ZaloSession session, int cateId, string packName = "", CancellationToken ct = default)
        => Task.FromResult<System.Collections.Generic.IReadOnlyList<ZaloStickerItem>>([]);

    /// <summary>Gets the list of pinned conversation thread IDs.</summary>
    Task<System.Collections.Generic.IReadOnlyList<string>> GetPinnedConversationsAsync(ZaloSession session, CancellationToken ct = default)
        => Task.FromResult<System.Collections.Generic.IReadOnlyList<string>>([]);

    /// <summary>Pins or unpins a conversation thread.</summary>
    Task SetPinnedConversationAsync(ZaloSession session, string threadId, ZaloThreadType threadType, bool pin, CancellationToken ct = default)
        => Task.CompletedTask;

    /// <summary>Gets all currently muted conversations from the server.</summary>
    Task<System.Collections.Generic.IReadOnlyList<ZaloMutedConversation>> GetMutedConversationsAsync(ZaloSession session, CancellationToken ct = default)
        => Task.FromResult<System.Collections.Generic.IReadOnlyList<ZaloMutedConversation>>([]);

    /// <summary>Mutes or unmutes notifications for a conversation thread.</summary>
    Task SetMuteConversationAsync(ZaloSession session, string threadId, ZaloThreadType threadType, bool mute, long durationSeconds = -1, CancellationToken ct = default)
        => Task.CompletedTask;

    /// <summary>Gets manually marked unread conversations.</summary>
    Task<System.Collections.Generic.IReadOnlyList<ZaloUnreadMark>> GetUnreadMarksAsync(ZaloSession session, CancellationToken ct = default)
        => Task.FromResult<System.Collections.Generic.IReadOnlyList<ZaloUnreadMark>>([]);

    /// <summary>Marks a conversation as unread or removes the unread mark.</summary>
    Task SetUnreadMarkAsync(ZaloSession session, string threadId, ZaloThreadType threadType, bool unread, CancellationToken ct = default)
        => Task.CompletedTask;

    /// <summary>Hides or unhides a conversation thread.</summary>
    Task SetHiddenConversationAsync(ZaloSession session, string threadId, ZaloThreadType threadType, bool hide, CancellationToken ct = default)
        => Task.CompletedTask;

    /// <summary>Deletes conversation history for the current user.</summary>
    Task DeleteConversationHistoryAsync(ZaloSession session, string threadId, ZaloThreadType threadType, string? lastCliMsgId = null, CancellationToken ct = default)
        => Task.CompletedTask;

    /// <summary>Queries the online status and last active time of a user.</summary>
    Task<ZaloOnlineStatus> GetUserLastOnlineAsync(ZaloSession session, string userId, CancellationToken ct = default)
        => throw new NotSupportedException();

    /// <summary>Checks the friendship/request status with a target user.</summary>
    /// <exception cref="Exceptions.ZaloApiException">
    /// Zalo refused (<see cref="Exceptions.ZaloApiException.Code"/> is set), or its answer could not be read (no code).
    /// </exception>
    Task<ZaloFriendshipStatus> GetFriendRequestStatusAsync(ZaloSession session, string targetUserId, CancellationToken ct = default)
        => Task.FromResult(ZaloFriendshipStatus.Unknown);

    /// <summary>Rejects an incoming friend request. The request is sent at most once.</summary>
    /// <exception cref="Exceptions.ZaloApiException">
    /// Zalo refused (<see cref="Exceptions.ZaloApiException.Code"/> is set), or its answer could not be read (no code): the
    /// outcome is then unknown.
    /// </exception>
    Task RejectFriendRequestAsync(ZaloSession session, string targetUserId, CancellationToken ct = default)
        => Task.CompletedTask;

    /// <summary>Cancels/Undoes an outgoing friend request.</summary>
    /// <exception cref="Exceptions.ZaloApiException">
    /// Zalo refused (<see cref="Exceptions.ZaloApiException.Code"/> is set), or its answer could not be read (no code): the
    /// outcome is then unknown.
    /// </exception>
    Task UndoFriendRequestAsync(ZaloSession session, string targetUserId, CancellationToken ct = default)
        => Task.CompletedTask;

    /// <summary>Fetches mini profiles (display name, avatar) for a batch of user IDs.</summary>
    Task<System.Collections.Generic.IReadOnlyList<ZaloUserProfile>> GetMiniProfilesAsync(ZaloSession session, string[] userIds, CancellationToken ct = default)
        => Task.FromResult<System.Collections.Generic.IReadOnlyList<ZaloUserProfile>>([]);

    // ─── Group 1: Advanced Group Admin & Invite Links ────────────────────────

    /// <summary>Disbands/disperses a group owned by the authenticated user.</summary>
    Task DisperseGroupAsync(ZaloSession session, string groupId, CancellationToken ct = default)
        => Task.CompletedTask;

    /// <summary>Transfers group ownership (golden key) to another member.</summary>
    Task ChangeGroupOwnerAsync(ZaloSession session, string groupId, string newOwnerId, CancellationToken ct = default)
        => Task.CompletedTask;

    /// <summary>Gets the current invite link details for a group.</summary>
    Task<ZaloGroupLinkDetail> GetGroupLinkDetailAsync(ZaloSession session, string groupId, CancellationToken ct = default)
        => Task.FromResult(new ZaloGroupLinkDetail("", 0, false));

    /// <summary>Enables or regenerates a new invite link for a group.</summary>
    Task<ZaloGroupLinkDetail> EnableGroupLinkAsync(ZaloSession session, string groupId, CancellationToken ct = default)
        => Task.FromResult(new ZaloGroupLinkDetail("", 0, true));

    /// <summary>Disables the invite link for a group.</summary>
    Task DisableGroupLinkAsync(ZaloSession session, string groupId, CancellationToken ct = default)
        => Task.CompletedTask;

    /// <summary>Inspects group information from a public invite link URL without joining.</summary>
    Task<ZaloGroupInfo> GetGroupLinkInfoAsync(ZaloSession session, string groupLink, int memberPage = 1, CancellationToken ct = default)
        => Task.FromResult(new ZaloGroupInfo("", "", null, 0, ""));

    /// <summary>Updates group moderation and permission settings.</summary>
    Task UpdateGroupSettingsAsync(ZaloSession session, string groupId, ZaloGroupSettingsOptions options, CancellationToken ct = default)
        => Task.CompletedTask;

    /// <summary>Gets the list of user IDs waiting for join approval in a group.</summary>
    Task<System.Collections.Generic.IReadOnlyList<string>> GetPendingGroupMembersAsync(ZaloSession session, string groupId, CancellationToken ct = default)
        => Task.FromResult<System.Collections.Generic.IReadOnlyList<string>>([]);

    /// <summary>Gets the list of blocked member user IDs in a group.</summary>
    Task<System.Collections.Generic.IReadOnlyList<string>> GetGroupBlockedMembersAsync(ZaloSession session, string groupId, int page = 1, int count = 50, CancellationToken ct = default)
        => Task.FromResult<System.Collections.Generic.IReadOnlyList<string>>([]);

    /// <summary>Blocks one or more members from a group.</summary>
    Task AddGroupBlockedMemberAsync(ZaloSession session, string groupId, string[] memberIds, CancellationToken ct = default)
        => Task.CompletedTask;

    /// <summary>Unblocks one or more members from a group.</summary>
    Task RemoveGroupBlockedMemberAsync(ZaloSession session, string groupId, string[] memberIds, CancellationToken ct = default)
        => Task.CompletedTask;

    /// <summary>Removes deputy admin (silver key) privileges from one or more group members.</summary>
    Task RemoveGroupDeputyAsync(ZaloSession session, string groupId, string[] memberIds, CancellationToken ct = default)
        => Task.CompletedTask;

    // ─── Group 2: Group Polls, Board Notes & Official Zalo Reminders ─────────

    /// <summary>Creates a new poll in a group chat.</summary>
    Task<ZaloPollDetail> CreatePollAsync(ZaloSession session, string groupId, ZaloPollCreateOptions options, CancellationToken ct = default)
        => Task.FromResult(new ZaloPollDetail(0, "", options?.Question ?? "", false, true, true, false, false, 0, 0, 0, []));

    /// <summary>Gets detailed options and votes for a group poll.</summary>
    Task<ZaloPollDetail> GetPollDetailAsync(ZaloSession session, long pollId, CancellationToken ct = default)
        => Task.FromResult(new ZaloPollDetail(pollId, "", "", false, true, true, false, false, 0, 0, 0, []));

    /// <summary>Casts votes on one or more option IDs in a group poll.</summary>
    Task<ZaloPollDetail> VotePollAsync(ZaloSession session, long pollId, long[] optionIds, CancellationToken ct = default)
        => Task.FromResult(new ZaloPollDetail(pollId, "", "", false, true, true, false, false, 0, 0, 0, []));

    /// <summary>Locks/ends an active group poll.</summary>
    Task LockPollAsync(ZaloSession session, long pollId, CancellationToken ct = default)
        => Task.CompletedTask;

    /// <summary>Re-shares a group poll to the group chat stream.</summary>
    Task SharePollAsync(ZaloSession session, long pollId, CancellationToken ct = default)
        => Task.CompletedTask;

    /// <summary>Creates a group board note (optionally pinned to the top of the group).</summary>
    Task<ZaloBoardItem> CreateGroupNoteAsync(ZaloSession session, string groupId, string title, bool pinToTop = false, CancellationToken ct = default)
        => Task.FromResult(new ZaloBoardItem("", 1, title));

    /// <summary>Edits an existing group board note.</summary>
    Task<ZaloBoardItem> EditGroupNoteAsync(ZaloSession session, string groupId, string topicId, string title, bool pinToTop = false, CancellationToken ct = default)
        => Task.FromResult(new ZaloBoardItem(topicId, 1, title));

    /// <summary>Lists notes, pinned topics, and polls on a group board.</summary>
    Task<System.Collections.Generic.IReadOnlyList<ZaloBoardItem>> GetGroupBoardListAsync(ZaloSession session, string groupId, int page = 1, int count = 20, CancellationToken ct = default)
        => Task.FromResult<System.Collections.Generic.IReadOnlyList<ZaloBoardItem>>([]);

    /// <summary>Creates an official Zalo reminder in a 1-on-1 or group conversation.</summary>
    Task<ZaloReminderItem> CreateReminderAsync(ZaloSession session, string threadId, bool isGroup, ZaloReminderOptions options, CancellationToken ct = default)
        => Task.FromResult(new ZaloReminderItem("", threadId, isGroup, options?.Title ?? ""));

    /// <summary>Edits an existing official Zalo reminder in a 1-on-1 or group conversation.</summary>
    Task<ZaloReminderItem> EditReminderAsync(ZaloSession session, string threadId, bool isGroup, string reminderId, ZaloReminderOptions options, CancellationToken ct = default)
        => Task.FromResult(new ZaloReminderItem(reminderId, threadId, isGroup, options?.Title ?? ""));

    /// <summary>Removes an official Zalo reminder from a 1-on-1 or group conversation.</summary>
    Task RemoveReminderAsync(ZaloSession session, string threadId, bool isGroup, string reminderId, CancellationToken ct = default)
        => Task.CompletedTask;

    /// <summary>Gets details of a group reminder by its ID.</summary>
    Task<ZaloReminderItem> GetReminderAsync(ZaloSession session, string reminderId, CancellationToken ct = default)
        => Task.FromResult(new ZaloReminderItem(reminderId, "", true, ""));

    /// <summary>Lists official Zalo reminders in a 1-on-1 or group conversation.</summary>
    Task<System.Collections.Generic.IReadOnlyList<ZaloReminderItem>> GetListReminderAsync(ZaloSession session, string threadId, bool isGroup, int page = 1, int count = 20, CancellationToken ct = default)
        => Task.FromResult<System.Collections.Generic.IReadOnlyList<ZaloReminderItem>>([]);

    // ─── Group 3: Extended Friend & Alias Management ─────────────────────────

    /// <summary>Unfriends / removes a user from the authenticated user's friend list.</summary>
    /// <exception cref="Exceptions.ZaloApiException">
    /// Zalo refused (<see cref="Exceptions.ZaloApiException.Code"/> is set), or its answer could not be read (no code): the
    /// outcome is then unknown.
    /// </exception>
    Task RemoveFriendAsync(ZaloSession session, string friendId, CancellationToken ct = default)
        => Task.CompletedTask;

    /// <summary>Gets the list of outgoing friend requests sent by the authenticated user.</summary>
    Task<System.Collections.Generic.IReadOnlyList<ZaloFriendRequestItem>> GetSentFriendRequestsAsync(ZaloSession session, CancellationToken ct = default)
        => Task.FromResult<System.Collections.Generic.IReadOnlyList<ZaloFriendRequestItem>>([]);

    /// <summary>Gets the list of incoming friend requests and friend recommendations.</summary>
    /// <exception cref="Exceptions.ZaloApiException">
    /// Zalo refused (<see cref="Exceptions.ZaloApiException.Code"/> is set), or its answer could not be read (no code).
    /// </exception>
    Task<System.Collections.Generic.IReadOnlyList<ZaloFriendRequestItem>> GetFriendRecommendationsAsync(ZaloSession session, CancellationToken ct = default)
        => Task.FromResult<System.Collections.Generic.IReadOnlyList<ZaloFriendRequestItem>>([]);

    /// <summary>Gets all friend aliases configured on the account.</summary>
    Task<System.Collections.Generic.IReadOnlyList<ZaloAliasEntry>> GetAliasListAsync(ZaloSession session, int page = 1, int count = 100, CancellationToken ct = default)
        => Task.FromResult<System.Collections.Generic.IReadOnlyList<ZaloAliasEntry>>([]);

    /// <summary>Removes the custom alias assigned to a friend.</summary>
    Task RemoveFriendAliasAsync(ZaloSession session, string friendId, CancellationToken ct = default)
        => Task.CompletedTask;

    /// <summary>Blocks or unblocks a friend from viewing the authenticated user's timeline feed.</summary>
    Task BlockViewFeedAsync(ZaloSession session, string userId, bool isBlocked, CancellationToken ct = default)
        => Task.CompletedTask;

    // ─── Group 4: Conversation Labels, Quick Messages & Auto-Delete Chat ─────

    /// <summary>Gets all conversation CRM labels configured on the account.</summary>
    Task<System.Collections.Generic.IReadOnlyList<ZaloLabelItem>> GetLabelsAsync(ZaloSession session, CancellationToken ct = default)
        => Task.FromResult<System.Collections.Generic.IReadOnlyList<ZaloLabelItem>>([]);

    /// <summary>Updates conversation CRM labels and their assigned conversation IDs.</summary>
    Task<System.Collections.Generic.IReadOnlyList<ZaloLabelItem>> UpdateLabelsAsync(ZaloSession session, System.Collections.Generic.IReadOnlyList<ZaloLabelItem> labels, int version = 0, CancellationToken ct = default)
        => Task.FromResult<System.Collections.Generic.IReadOnlyList<ZaloLabelItem>>(labels);

    /// <summary>Gets all quick message templates configured on the account.</summary>
    Task<System.Collections.Generic.IReadOnlyList<ZaloQuickMessage>> GetQuickMessagesAsync(ZaloSession session, CancellationToken ct = default)
        => Task.FromResult<System.Collections.Generic.IReadOnlyList<ZaloQuickMessage>>([]);

    /// <summary>Adds a new quick message shortcut template.</summary>
    Task<ZaloQuickMessage> AddQuickMessageAsync(ZaloSession session, string keyword, string title, CancellationToken ct = default)
        => Task.FromResult(new ZaloQuickMessage(0, keyword, title));

    /// <summary>Updates an existing quick message shortcut template by ID.</summary>
    Task<ZaloQuickMessage> UpdateQuickMessageAsync(ZaloSession session, int itemId, string keyword, string title, CancellationToken ct = default)
        => Task.FromResult(new ZaloQuickMessage(itemId, keyword, title));

    /// <summary>Removes one or more quick message templates by ID.</summary>
    Task RemoveQuickMessageAsync(ZaloSession session, int[] itemIds, CancellationToken ct = default)
        => Task.CompletedTask;

    /// <summary>Configures disappearing messages (auto-delete TTL in milliseconds: 0, 86400000, 604800000, 1209600000) for a conversation.</summary>
    Task UpdateAutoDeleteChatAsync(ZaloSession session, string threadId, bool isGroup, long ttlMs, CancellationToken ct = default)
        => Task.CompletedTask;

    // ─── Group 5: Account Profile, Settings & Hidden Conversation PIN ────────

    /// <summary>Updates the authenticated account's display name, date of birth, gender, and optional business profile.</summary>
    Task UpdateProfileAsync(ZaloSession session, ZaloProfileUpdateOptions options, CancellationToken ct = default)
        => Task.CompletedTask;

    /// <summary>Updates an account privacy/feature setting key (e.g. show_online_status, display_seen_status, view_birthday, receive_message).</summary>
    Task UpdateSettingsAsync(ZaloSession session, string settingKey, int value, CancellationToken ct = default)
        => Task.CompletedTask;

    /// <summary>Pings active status or marks the account as inactive on Zalo Web.</summary>
    Task UpdateActiveStatusAsync(ZaloSession session, bool isActive, CancellationToken ct = default)
        => Task.CompletedTask;

    /// <summary>Updates the 4-digit PIN used to lock/unlock hidden conversations.</summary>
    Task UpdateHiddenConversPinAsync(ZaloSession session, string fourDigitPin, CancellationToken ct = default)
        => Task.CompletedTask;

    /// <summary>Resets the hidden conversations PIN.</summary>
    Task ResetHiddenConversPinAsync(ZaloSession session, CancellationToken ct = default)
        => Task.CompletedTask;

    // ─── Group 6: Group Members, Polls, Pins, Voice, Archive & ID Resolution ─

    /// <summary>Fetches detailed group metadata and member IDs (<c>POST /api/group/getmg-v2</c>).</summary>
    Task<ZaloGroupDetail?> GetGroupInfoAsync(ZaloSession session, string groupId, CancellationToken ct = default)
        => Task.FromResult<ZaloGroupDetail?>(null);

    /// <summary>Fetches detailed group metadata for multiple groups (<c>POST /api/group/getmg-v2</c>).</summary>
    Task<System.Collections.Generic.IReadOnlyList<ZaloGroupDetail>> GetGroupInfosAsync(ZaloSession session, System.Collections.Generic.IReadOnlyList<string> groupIds, CancellationToken ct = default)
        => Task.FromResult<System.Collections.Generic.IReadOnlyList<ZaloGroupDetail>>([]);

    /// <summary>Fetches all members of a group with display names, avatars, and roles (<c>getmg-v2</c> + <c>/api/social/group/members</c>).</summary>
    Task<System.Collections.Generic.IReadOnlyList<ZaloGroupMember>> GetGroupMembersAsync(ZaloSession session, string groupId, CancellationToken ct = default)
        => Task.FromResult<System.Collections.Generic.IReadOnlyList<ZaloGroupMember>>([]);

    /// <summary>Adds one or more new options to an existing group poll (<c>GET /api/poll/option/add</c>).</summary>
    Task<System.Collections.Generic.IReadOnlyList<ZaloPollOption>> AddPollOptionsAsync(ZaloSession session, long pollId, System.Collections.Generic.IReadOnlyList<string> newOptions, long[]? votedOptionIds = null, CancellationToken ct = default)
        => Task.FromResult<System.Collections.Generic.IReadOnlyList<ZaloPollOption>>([]);

    /// <summary>Pins a message in a 1-on-1 or group conversation and returns the created board topic ID.</summary>
    Task<string> PinMessageAsync(ZaloSession session, string threadId, ZaloThreadType threadType, ZaloPinMessageOptions message, CancellationToken ct = default)
        => Task.FromResult(string.Empty);

    /// <summary>Unpins a pinned message topic from a 1-on-1 or group conversation.</summary>
    Task UnpinMessageAsync(ZaloSession session, string threadId, ZaloThreadType threadType, string topicId, CancellationToken ct = default)
        => Task.CompletedTask;

    /// <summary>Lists pinned message topics in a 1-on-1 or group conversation.</summary>
    Task<System.Collections.Generic.IReadOnlyList<ZaloPinnedMessageTopic>> GetPinnedMessagesAsync(ZaloSession session, string threadId, ZaloThreadType threadType, CancellationToken ct = default)
        => Task.FromResult<System.Collections.Generic.IReadOnlyList<ZaloPinnedMessageTopic>>([]);

    /// <summary>Uploads and sends a voice message (AAC/M4A/AMR) to a user or group thread.</summary>
    Task<ZaloSendResult> SendVoiceAsync(ZaloSession session, string threadId, ZaloThreadType threadType, byte[] voiceBytes, string fileName = "voice.aac", long durationSeconds = 1, string? mimeType = null, CancellationToken ct = default)
        => throw new NotSupportedException();

    /// <summary>Fetches the archived ("Khác") conversation list (<c>GET /api/archivedchat/list</c>).</summary>
    Task<ZaloArchivedChatSnapshot> GetArchivedChatsAsync(ZaloSession session, long version = 0, CancellationToken ct = default)
        => Task.FromResult(new ZaloArchivedChatSnapshot(0, null));

    /// <summary>Moves a conversation between "Ưu tiên" and "Khác" (<c>POST /api/archivedchat/update</c>).</summary>
    Task<ZaloArchivedChatUpdateResult> SetArchivedChatAsync(ZaloSession session, string threadId, ZaloThreadType threadType, bool archive, long version = 0, CancellationToken ct = default)
        => Task.FromResult(new ZaloArchivedChatUpdateResult(0, false));

    /// <summary>Fetches account privacy and inbox settings (<c>GET /api/setting/me</c>).</summary>
    Task<System.Collections.Generic.IReadOnlyDictionary<string, int>> GetSettingsAsync(ZaloSession session, CancellationToken ct = default)
        => Task.FromResult<System.Collections.Generic.IReadOnlyDictionary<string, int>>(new System.Collections.Generic.Dictionary<string, int>());

    /// <summary>Fetches batch social profiles for multiple user IDs (<c>POST /api/social/friend/getprofiles/v2</c>).</summary>
    Task<System.Collections.Generic.IReadOnlyList<ZaloUserProfile>> GetFriendProfilesV2Async(ZaloSession session, System.Collections.Generic.IReadOnlyList<string> userIds, CancellationToken ct = default)
        => Task.FromResult<System.Collections.Generic.IReadOnlyList<ZaloUserProfile>>([]);

    /// <summary>Fetches the authenticated account's avatar history (<c>GET /api/social/avatar-list</c>).</summary>
    Task<System.Collections.Generic.IReadOnlyList<string>> GetAvatarListAsync(ZaloSession session, int page = 1, int count = 50, CancellationToken ct = default)
        => Task.FromResult<System.Collections.Generic.IReadOnlyList<string>>([]);

    /// <summary>Encrypts local noise UIDs into global noised IDs (<c>GET /api/gid/encrypt</c>).</summary>
    Task<System.Collections.Generic.IReadOnlyDictionary<string, string>> EncryptGlobalIdsAsync(ZaloSession session, System.Collections.Generic.IReadOnlyList<string> localUids, CancellationToken ct = default)
        => Task.FromResult<System.Collections.Generic.IReadOnlyDictionary<string, string>>(new System.Collections.Generic.Dictionary<string, string>());

    /// <summary>Decrypts global noised IDs into canonical numeric UIDs (<c>GET /api/gid/decrypt</c>).</summary>
    Task<System.Collections.Generic.IReadOnlyDictionary<string, string>> DecryptGlobalIdsAsync(ZaloSession session, System.Collections.Generic.IReadOnlyList<string> globalUids, CancellationToken ct = default)
        => Task.FromResult<System.Collections.Generic.IReadOnlyDictionary<string, string>>(new System.Collections.Generic.Dictionary<string, string>());

    /// <summary>Resolves friend and group IDs between local and global noised IDs (<c>GET /api/znoise</c>).</summary>
    Task<ZaloNoiseIdMap> ResolveZNoiseIdsAsync(ZaloSession session, System.Collections.Generic.IReadOnlyList<string>? friendIds = null, System.Collections.Generic.IReadOnlyList<string>? groupIds = null, CancellationToken ct = default)
        => Task.FromResult(new ZaloNoiseIdMap(new System.Collections.Generic.Dictionary<string, string>(), new System.Collections.Generic.Dictionary<string, string>()));

    /// <summary>Fetches the authenticated account's full profile (<c>GET /api/social/profile/me-v2</c>).</summary>
    Task<ZaloAccountInfo> FetchAccountInfoAsync(ZaloSession session, CancellationToken ct = default)
        => Task.FromResult(new ZaloAccountInfo(session?.Uid ?? "", ""));

    /// <summary>Finds a Zalo user by <c>@username</c> (<c>GET /api/friend/search/by-user-name</c>).</summary>
    Task<ZaloUserProfile> FindUserByUsernameAsync(ZaloSession session, string username, CancellationToken ct = default)
        => Task.FromResult(new ZaloUserProfile("", username, null));

    /// <summary>Gets friend QR code URLs for one or more user IDs (<c>POST /api/friend/mget-qr</c>).</summary>
    Task<System.Collections.Generic.IReadOnlyDictionary<string, string>> GetUserQrUrlsAsync(ZaloSession session, System.Collections.Generic.IReadOnlyList<string> userIds, CancellationToken ct = default)
        => Task.FromResult<System.Collections.Generic.IReadOnlyDictionary<string, string>>(new System.Collections.Generic.Dictionary<string, string>());

    /// <summary>Gets shared group IDs between the account and the specified friend(s) (<c>POST /api/friend/group/related</c>).</summary>
    Task<System.Collections.Generic.IReadOnlyDictionary<string, System.Collections.Generic.IReadOnlyList<string>>> GetRelatedFriendGroupsAsync(ZaloSession session, System.Collections.Generic.IReadOnlyList<string> friendIds, CancellationToken ct = default)
        => Task.FromResult<System.Collections.Generic.IReadOnlyDictionary<string, System.Collections.Generic.IReadOnlyList<string>>>(new System.Collections.Generic.Dictionary<string, System.Collections.Generic.IReadOnlyList<string>>());

    /// <summary>Gets currently online friends (<c>GET /api/social/friend/onlines</c>).</summary>
    Task<System.Collections.Generic.IReadOnlyList<ZaloFriendOnlineEntry>> GetFriendOnlinesAsync(ZaloSession session, CancellationToken ct = default)
        => Task.FromResult<System.Collections.Generic.IReadOnlyList<ZaloFriendOnlineEntry>>([]);

    /// <summary>Gets all hidden conversations (<c>GET /api/hiddenconvers/get-all</c>).</summary>
    Task<ZaloHiddenConversationsSnapshot> GetHiddenConversationsAsync(ZaloSession session, CancellationToken ct = default)
        => Task.FromResult(new ZaloHiddenConversationsSnapshot("", []));

    /// <summary>Gets conversations with auto-delete (disappearing messages) enabled (<c>GET /api/conv/autodelete/getConvers</c>).</summary>
    Task<System.Collections.Generic.IReadOnlyList<ZaloAutoDeleteConversation>> GetAutoDeleteConversationsAsync(ZaloSession session, CancellationToken ct = default)
        => Task.FromResult<System.Collections.Generic.IReadOnlyList<ZaloAutoDeleteConversation>>([]);

    /// <summary>Sends a video message to a 1-on-1 or group thread (<c>POST /api/*/forward</c> <c>msgType=5</c>).</summary>
    Task<ZaloSendResult> SendVideoAsync(ZaloSession session, string threadId, ZaloThreadType threadType, ZaloSendVideoOptions options, CancellationToken ct = default)
        => throw new NotSupportedException();

    /// <summary>Lists pending group invitations in the account's invite box (<c>GET /api/group/inv-box/list</c>).</summary>
    Task<System.Collections.Generic.IReadOnlyList<ZaloGroupInvitation>> GetGroupInviteBoxListAsync(ZaloSession session, int page = 0, int count = 12, CancellationToken ct = default)
        => Task.FromResult<System.Collections.Generic.IReadOnlyList<ZaloGroupInvitation>>([]);

    /// <summary>Accepts and joins a pending group invitation (<c>GET /api/group/inv-box/join</c>).</summary>
    Task JoinGroupInviteBoxAsync(ZaloSession session, string groupId, CancellationToken ct = default)
        => Task.CompletedTask;

    /// <summary>Deletes (and optionally blocks) one or more pending group invitations (<c>GET /api/group/inv-box/mdel-inv</c>).</summary>
    Task DeleteGroupInviteBoxAsync(ZaloSession session, System.Collections.Generic.IReadOnlyList<string> groupIds, bool blockFutureInvites = false, CancellationToken ct = default)
        => Task.CompletedTask;

    /// <summary>Uploads and sends an original uncompressed HD photo (<c>photo_original/upload</c> + <c>photo_original/send</c>).</summary>
    Task<ZaloSendResult> SendOriginalPhotoAsync(ZaloSession session, string threadId, ZaloThreadType threadType, byte[] imageBytes, string fileName, string? caption = null, ZaloMediaAlbumLayout? albumLayout = null, CancellationToken ct = default)
        => throw new NotSupportedException();

    /// <summary>Requests mobile-to-client message sync (<c>/api/message/pull_mobile_msg</c>).</summary>
    Task<string> RequestMessageSyncAsync(ZaloSession session, string publicKey = "", string tempKey = "", string deviceName = "Web", CancellationToken ct = default)
        => Task.FromResult("{}");

    /// <summary>Cancels an active mobile message sync (<c>/api/message/cancel_pull_mobile_msg</c>).</summary>
    Task CancelMessageSyncAsync(ZaloSession session, string publicKey = "", string deviceName = "Web", CancellationToken ct = default)
        => Task.CompletedTask;

    /// <summary>Deletes the mobile sync snapshot after download (<c>/api/message/delete_snapshot_mobile_msg</c>).</summary>
    Task DeleteMessageSyncSnapshotAsync(ZaloSession session, string publicKey = "", CancellationToken ct = default)
        => Task.CompletedTask;

    /// <summary>Confirms or declines a sync message session (<c>POST /api/syncmsg/confirm</c>).</summary>
    Task ConfirmMessageSyncAsync(ZaloSession session, string syncId, bool confirmed = true, CancellationToken ct = default)
        => Task.CompletedTask;

    /// <summary>Sends a Sync V2 request over the active WebSocket (<c>cmd 590</c>) and returns the raw JSON acknowledgement.</summary>
    Task<string> SendSyncV2RequestAsync(ZaloSyncV2RequestOptions options, TimeSpan? timeout = null, CancellationToken ct = default)
        => throw new NotSupportedException();

    /// <summary>Disposes a Sync V2 session over the active WebSocket (<c>cmd 591</c>).</summary>
    Task DisposeSyncV2SessionAsync(string syncId, int reason = 1, CancellationToken ct = default)
        => Task.CompletedTask;

    /// <summary>Wakes up the phone for an existing Sync V2 session over the active WebSocket (<c>cmd 592</c>).</summary>
    Task WakeSyncV2SessionAsync(string syncId, CancellationToken ct = default)
        => Task.CompletedTask;

    /// <summary>Gets conversations with auto-delete enabled (<c>GET /api/conv/autodelete/getConvers</c>).</summary>
    Task<System.Collections.Generic.IReadOnlyList<ZaloAutoDeleteConversation>> GetAutoDeleteChatAsync(ZaloSession session, CancellationToken ct = default)
        => this.GetAutoDeleteConversationsAsync(session, ct);

    /// <summary>Gets the friend QR code URL for a single user (<c>POST /api/friend/mget-qr</c>).</summary>
    Task<string?> GetUserQrAsync(ZaloSession session, string userId, CancellationToken ct = default)
        => Task.FromResult<string?>(null);

    /// <summary>Gets close friends (<c>GET /api/social/friend/getclosedfriends</c>).</summary>
    Task<System.Collections.Generic.IReadOnlyList<ZaloUserProfile>> GetCloseFriendsAsync(ZaloSession session, CancellationToken ct = default)
        => Task.FromResult<System.Collections.Generic.IReadOnlyList<ZaloUserProfile>>([]);

    /// <summary>Changes the authenticated account's avatar (<c>POST /api/profile/upavatar</c>).</summary>
    Task ChangeAccountAvatarAsync(ZaloSession session, byte[] imageBytes, string fileName = "avatar.jpg", int width = 0, int height = 0, CancellationToken ct = default)
        => Task.CompletedTask;

    /// <summary>Deletes one or more avatars from the account's avatar history (<c>GET /api/social/del-avatars</c>).</summary>
    Task DeleteAvatarAsync(ZaloSession session, System.Collections.Generic.IReadOnlyList<string> photoIds, CancellationToken ct = default)
        => Task.CompletedTask;

    /// <summary>Reuses a previously uploaded avatar by photo ID (<c>GET /api/social/reuse-avatar</c>).</summary>
    Task ReuseAvatarAsync(ZaloSession session, string photoId, CancellationToken ct = default)
        => Task.CompletedTask;

    /// <summary>Updates the authenticated account's bio/status text (<c>POST /api/social/profile/status</c>).</summary>
    Task UpdateProfileBioAsync(ZaloSession session, string bioText, CancellationToken ct = default)
        => Task.CompletedTask;

    /// <summary>Gets linked master/companion devices (<c>GET /api/devices/linked</c>).</summary>
    Task<ZaloLinkedDevicesSnapshot> GetListDeviceAsync(ZaloSession session, CancellationToken ct = default)
        => Task.FromResult(new ZaloLinkedDevicesSnapshot("", 0, 0));

    /// <summary>Sends a session keep-alive request (<c>GET /keepalive</c>) and returns the config version.</summary>
    Task<long> KeepAliveAsync(ZaloSession session, CancellationToken ct = default)
        => Task.FromResult(0L);

    /// <summary>Logs out the current web session on <c>id.zalo.me</c>.</summary>
    Task<bool> LogoutAsync(ZaloSession session, CancellationToken ct = default)
        => Task.FromResult(false);

    /// <summary>Gets details of a specific group invitation in the invite box (<c>GET /api/group/inv-box/inv-info</c>).</summary>
    Task<ZaloGroupInvitation?> GetGroupInviteBoxInfoAsync(ZaloSession session, string groupId, int mpage = 1, int mcount = 10, CancellationToken ct = default)
        => Task.FromResult<ZaloGroupInvitation?>(null);

    /// <summary>Changes a group's avatar (<c>POST /api/group/upavatar</c>).</summary>
    Task ChangeGroupAvatarAsync(ZaloSession session, string groupId, byte[] imageBytes, string fileName = "avatar.jpg", int width = 0, int height = 0, CancellationToken ct = default)
        => Task.CompletedTask;

    /// <summary>Invites a user to one or more groups (<c>GET /api/group/invite/multi</c>).</summary>
    Task InviteUserToGroupsAsync(ZaloSession session, string userId, System.Collections.Generic.IReadOnlyList<string> groupIds, CancellationToken ct = default)
        => Task.CompletedTask;

    /// <summary>Gets accepted and rejected member UIDs for a reminder (<c>GET /api/board/topic/listResponseEvent</c>).</summary>
    Task<ZaloReminderResponses> GetReminderResponsesAsync(ZaloSession session, string reminderId, CancellationToken ct = default)
        => Task.FromResult(new ZaloReminderResponses([], []));

    /// <summary>Gets Giphy GIF categories (<c>GET /api/message/giphy/cates</c>).</summary>
    Task<System.Collections.Generic.IReadOnlyList<ZaloGiphyCategory>> GetGiphyCategoriesAsync(ZaloSession session, int offset = 0, int limit = 10, CancellationToken ct = default)
        => Task.FromResult<System.Collections.Generic.IReadOnlyList<ZaloGiphyCategory>>([]);

    /// <summary>Gets Giphy GIF keyword dictionaries (<c>GET /api/message/giphy/dicts</c>).</summary>
    Task<System.Collections.Generic.IReadOnlyList<ZaloGiphyDictionaryEntry>> GetGiphyDictionariesAsync(ZaloSession session, int offset = 0, int limit = 10, CancellationToken ct = default)
        => Task.FromResult<System.Collections.Generic.IReadOnlyList<ZaloGiphyDictionaryEntry>>([]);

    /// <summary>Gets trending Giphy GIFs (<c>GET /api/message/giphy/trending</c>).</summary>
    Task<System.Collections.Generic.IReadOnlyList<ZaloGiphyGif>> GetGiphyTrendingAsync(ZaloSession session, int offset = 0, int limit = 10, CancellationToken ct = default)
        => Task.FromResult<System.Collections.Generic.IReadOnlyList<ZaloGiphyGif>>([]);

    /// <summary>Searches Giphy GIFs by keyword (<c>GET /api/message/giphy/search</c>).</summary>
    Task<System.Collections.Generic.IReadOnlyList<ZaloGiphyGif>> SearchGiphyGifsAsync(ZaloSession session, string keyword, int offset = 0, int limit = 10, CancellationToken ct = default)
        => Task.FromResult<System.Collections.Generic.IReadOnlyList<ZaloGiphyGif>>([]);

    /// <summary>Gets the legacy Tenor sticker mapping (<c>GET /api/message/sticker/tenor/mapping</c>).</summary>
    Task<System.Collections.Generic.IReadOnlyList<ZaloTenorSticker>> GetTenorStickerMappingAsync(ZaloSession session, CancellationToken ct = default)
        => Task.FromResult<System.Collections.Generic.IReadOnlyList<ZaloTenorSticker>>([]);

    /// <summary>Sends a raw VoIP signaling command to <c>/api/voicecall/*</c> and returns the normalized JSON object string.</summary>
    Task<string> SendVoipSignalAsync(ZaloSession session, ZaloVoipSignalCommand command, string payloadJson = "{}", CancellationToken ct = default)
        => throw new NotSupportedException();

    /// <summary>Initiates a 1-on-1 VoIP call (<c>/api/voicecall/requestcall</c>).</summary>
    Task<string> RequestVoipCallAsync(ZaloSession session, string calleeId, ZaloCallType callType = ZaloCallType.DirectAudio, long callId = 0, string codecJson = "[]", CancellationToken ct = default)
        => throw new NotSupportedException();

    /// <summary>Sends incoming ringing acknowledgement (<c>/api/voicecall/ringring</c>).</summary>
    Task<string> RingVoipCallAsync(ZaloSession session, string callerId, long callId, CancellationToken ct = default)
        => throw new NotSupportedException();

    /// <summary>Cancels an outgoing 1-on-1 VoIP call (<c>/api/voicecall/cancel</c>).</summary>
    Task<string> CancelVoipCallAsync(ZaloSession session, string targetUserId, long callId, ZaloCallType callType = ZaloCallType.DirectAudio, CancellationToken ct = default)
        => throw new NotSupportedException();

    /// <summary>Ends an active 1-on-1 VoIP call (<c>/api/voicecall/endcall</c>).</summary>
    Task<string> EndVoipCallAsync(ZaloSession session, string targetUserId, long callId, CancellationToken ct = default)
        => throw new NotSupportedException();
}
