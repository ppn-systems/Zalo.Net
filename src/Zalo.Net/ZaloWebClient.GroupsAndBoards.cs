// Copyright (c) 2026 PPN Corporation. All rights reserved.
// Licensed under the Apache License, Version 2.0.

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Zalo.Net.Auth;
using Zalo.Net.Contracts;
using Zalo.Net.Endpoints;

namespace Zalo.Net;

public sealed partial class ZaloWebClient
{
    /// <inheritdoc/>
    public event EventHandler<ZaloGroupEvent>? GroupEventReceived;

    /// <summary>Polls QR login status.</summary>
    public Task<ZaloLoginState> PollQrStatusAsync(Guid sessionId, CancellationToken ct = default)
    {
        if (ct.IsCancellationRequested)
        {
            return Task.FromCanceled<ZaloLoginState>(ct);
        }

        return this.PollLoginAsync(sessionId);
    }

    /// <summary>Polls QR login status.</summary>
    public Task<ZaloLoginState> PollLoginAsync(Guid sessionId)
    {
        lock (_lock)
        {
            if (!_qrSessions.TryGetValue(sessionId, out QrSession? session))
            {
                return Task.FromResult(new ZaloLoginState(sessionId, ZaloLoginStatus.NotFound));
            }

            bool isTerminal = session.CurrentState.Status is ZaloLoginStatus.Connected
                or ZaloLoginStatus.Failed or ZaloLoginStatus.Declined or ZaloLoginStatus.Expired;

            if (!isTerminal && DateTimeOffset.UtcNow >= session.ConfirmExpiresAt)
            {
                session.CurrentState = new ZaloLoginState(sessionId, ZaloLoginStatus.Expired);
            }

            return Task.FromResult(session.CurrentState);
        }
    }


    /// <summary>Fetches all group chats the user belongs to.</summary>
    public static async Task<IReadOnlyList<ZaloGroupInfo>> GetAllGroupsAsync(ZaloSession session, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);

        using ZaloHttpClient http = CreateHttpForSession(session);
        return await GroupApis.GetAllGroupsAsync(http, session, ct).ConfigureAwait(false);
    }

    /// <summary>Creates a new Zalo group chat.</summary>
    public static async Task<ZaloGroupCreateResult> CreateGroupAsync(
        ZaloSession session, string groupName, IEnumerable<string> memberIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(session);

        using ZaloHttpClient http = CreateHttpForSession(session);
        return await GroupApis.CreateGroupAsync(http, session, groupName, memberIds, ct).ConfigureAwait(false);
    }

    /// <summary>Leaves a Zalo group chat.</summary>
    public static async Task LeaveGroupAsync(
        ZaloSession session, string groupId, bool silent = false, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);

        using ZaloHttpClient http = CreateHttpForSession(session);
        await GroupApis.LeaveGroupAsync(http, session, groupId, silent, ct).ConfigureAwait(false);
    }

    /// <summary>Adds user(s) to an existing Zalo group chat.</summary>
    public static async Task AddUserToGroupAsync(
        ZaloSession session, string groupId, IEnumerable<string> memberIds, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);

        using ZaloHttpClient http = CreateHttpForSession(session);
        await GroupApis.AddUserToGroupAsync(http, session, groupId, memberIds, ct).ConfigureAwait(false);
    }

    /// <summary>Removes user(s) from a Zalo group chat.</summary>
    public static async Task RemoveUserFromGroupAsync(
        ZaloSession session, string groupId, IEnumerable<string> memberIds, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);

        using ZaloHttpClient http = CreateHttpForSession(session);
        await GroupApis.RemoveUserFromGroupAsync(http, session, groupId, memberIds, ct).ConfigureAwait(false);
    }

    /// <summary>Changes the display name of a Zalo group chat.</summary>
    public static async Task ChangeGroupNameAsync(
        ZaloSession session, string groupId, string newName, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);

        using ZaloHttpClient http = CreateHttpForSession(session);
        await GroupApis.ChangeGroupNameAsync(http, session, groupId, newName, ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public Task JoinGroupViaLinkAsync(ZaloSession session, string inviteUrl, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => http.JoinGroupViaLinkAsync(session, inviteUrl, token), ct);

    /// <inheritdoc/>
    public Task ReviewJoinRequestsAsync(ZaloSession session, string groupId, string[] memberUids, bool approve, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => http.ReviewJoinRequestsAsync(session, groupId, memberUids, approve, token), ct);

    /// <inheritdoc/>
    public Task LeaveGroupSilentlyAsync(ZaloSession session, string groupId, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => http.LeaveGroupSilentlyAsync(session, groupId, token), ct);

    /// <inheritdoc/>
    public Task KickGroupMemberAsync(ZaloSession session, string groupId, string memberUid, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => GroupApis.RemoveUserFromGroupAsync(http, session, groupId, [memberUid], token), ct);

    /// <inheritdoc/>
    public Task PromoteGroupAdminAsync(ZaloSession session, string groupId, string memberUid, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => GroupApis.PromoteGroupAdminAsync(http, session, groupId, memberUid, token), ct);

    /// <inheritdoc/>
    public Task PinGroupMessageAsync(ZaloSession session, string groupId, string msgId, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => GroupApis.PinGroupMessageAsync(http, session, groupId, msgId, token), ct);

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ZaloHistoryMessage>> GetGroupHistoryAsync(ZaloSession session, string groupId, int count = 50, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        using ZaloHttpClient http = CreateHttpForSession(session, this.PrivacyOptions);
        return await MessageApis.GetGroupHistoryAsync(http, session, groupId, count, ct).ConfigureAwait(false);
    }

    // ─── Group 1: Advanced Group Admin & Invite Links ────────────────────────

    /// <inheritdoc/>
    public Task DisperseGroupAsync(ZaloSession session, string groupId, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => GroupApis.DisperseGroupAsync(http, session, groupId, token), ct);

    /// <inheritdoc/>
    public Task ChangeGroupOwnerAsync(ZaloSession session, string groupId, string newOwnerId, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => GroupApis.ChangeGroupOwnerAsync(http, session, groupId, newOwnerId, token), ct);

    /// <inheritdoc/>
    public Task<ZaloGroupLinkDetail> GetGroupLinkDetailAsync(ZaloSession session, string groupId, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => GroupApis.GetGroupLinkDetailAsync(http, session, groupId, token), ct);

    /// <inheritdoc/>
    public Task<ZaloGroupLinkDetail> EnableGroupLinkAsync(ZaloSession session, string groupId, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => GroupApis.EnableGroupLinkAsync(http, session, groupId, token), ct);

    /// <inheritdoc/>
    public Task DisableGroupLinkAsync(ZaloSession session, string groupId, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => GroupApis.DisableGroupLinkAsync(http, session, groupId, token), ct);

    /// <inheritdoc/>
    public Task<ZaloGroupInfo> GetGroupLinkInfoAsync(ZaloSession session, string groupLink, int memberPage = 1, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => GroupApis.GetGroupLinkInfoAsync(http, session, groupLink, memberPage, token), ct);

    /// <inheritdoc/>
    public Task UpdateGroupSettingsAsync(ZaloSession session, string groupId, ZaloGroupSettingsOptions options, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => GroupApis.UpdateGroupSettingsAsync(http, session, groupId, options, token), ct);

    /// <inheritdoc/>
    public async Task<IReadOnlyList<string>> GetPendingGroupMembersAsync(ZaloSession session, string groupId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        using ZaloHttpClient http = CreateHttpForSession(session, this.PrivacyOptions);
        return await GroupApis.GetPendingGroupMembersAsync(http, session, groupId, ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<string>> GetGroupBlockedMembersAsync(ZaloSession session, string groupId, int page = 1, int count = 50, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        using ZaloHttpClient http = CreateHttpForSession(session, this.PrivacyOptions);
        return await GroupApis.GetGroupBlockedMembersAsync(http, session, groupId, page, count, ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public Task AddGroupBlockedMemberAsync(ZaloSession session, string groupId, string[] memberIds, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => GroupApis.AddGroupBlockedMemberAsync(http, session, groupId, memberIds, token), ct);

    /// <inheritdoc/>
    public Task RemoveGroupBlockedMemberAsync(ZaloSession session, string groupId, string[] memberIds, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => GroupApis.RemoveGroupBlockedMemberAsync(http, session, groupId, memberIds, token), ct);

    /// <inheritdoc/>
    public Task RemoveGroupDeputyAsync(ZaloSession session, string groupId, string[] memberIds, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => GroupApis.RemoveGroupDeputyAsync(http, session, groupId, memberIds, token), ct);

    // ─── Group 2: Group Polls, Board Notes & Official Zalo Reminders ─────────

    /// <inheritdoc/>
    public Task<ZaloPollDetail> CreatePollAsync(ZaloSession session, string groupId, ZaloPollCreateOptions options, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => BoardApis.CreatePollAsync(http, session, groupId, options, token), ct);

    /// <inheritdoc/>
    public Task<ZaloPollDetail> GetPollDetailAsync(ZaloSession session, long pollId, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => BoardApis.GetPollDetailAsync(http, session, pollId, token), ct);

    /// <inheritdoc/>
    public Task<ZaloPollDetail> VotePollAsync(ZaloSession session, long pollId, long[] optionIds, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => BoardApis.VotePollAsync(http, session, pollId, optionIds, token), ct);

    /// <inheritdoc/>
    public Task LockPollAsync(ZaloSession session, long pollId, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => BoardApis.LockPollAsync(http, session, pollId, token), ct);

    /// <inheritdoc/>
    public Task SharePollAsync(ZaloSession session, long pollId, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => BoardApis.SharePollAsync(http, session, pollId, token), ct);

    /// <inheritdoc/>
    public Task<ZaloBoardItem> CreateGroupNoteAsync(ZaloSession session, string groupId, string title, bool pinToTop = false, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => BoardApis.CreateGroupNoteAsync(http, session, groupId, title, pinToTop, token), ct);

    /// <inheritdoc/>
    public Task<ZaloBoardItem> EditGroupNoteAsync(ZaloSession session, string groupId, string topicId, string title, bool pinToTop = false, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => BoardApis.EditGroupNoteAsync(http, session, groupId, topicId, title, pinToTop, token), ct);

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ZaloBoardItem>> GetGroupBoardListAsync(ZaloSession session, string groupId, int page = 1, int count = 20, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        using ZaloHttpClient http = CreateHttpForSession(session, this.PrivacyOptions);
        return await BoardApis.GetGroupBoardListAsync(http, session, groupId, page, count, ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public Task<ZaloReminderItem> CreateReminderAsync(ZaloSession session, string threadId, bool isGroup, ZaloReminderOptions options, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => BoardApis.CreateReminderAsync(http, session, threadId, isGroup, options, token), ct);

    /// <inheritdoc/>
    public Task<ZaloReminderItem> EditReminderAsync(ZaloSession session, string threadId, bool isGroup, string reminderId, ZaloReminderOptions options, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => BoardApis.EditReminderAsync(http, session, threadId, isGroup, reminderId, options, token), ct);

    /// <inheritdoc/>
    public Task RemoveReminderAsync(ZaloSession session, string threadId, bool isGroup, string reminderId, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => BoardApis.RemoveReminderAsync(http, session, threadId, isGroup, reminderId, token), ct);

    /// <inheritdoc/>
    public Task<ZaloReminderItem> GetReminderAsync(ZaloSession session, string reminderId, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => BoardApis.GetReminderAsync(http, session, reminderId, token), ct);

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ZaloReminderItem>> GetListReminderAsync(ZaloSession session, string threadId, bool isGroup, int page = 1, int count = 20, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        using ZaloHttpClient http = CreateHttpForSession(session, this.PrivacyOptions);
        return await BoardApis.GetListReminderAsync(http, session, threadId, isGroup, page, count, ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public Task UpdateAutoDeleteChatAsync(ZaloSession session, string threadId, bool isGroup, long ttlMs, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => ConversationApis.UpdateAutoDeleteChatAsync(http, session, threadId, isGroup, ttlMs, token), ct);

    // ─── Group 6: Group Members, Polls, Pins, Voice, Archive & ID Resolution ─

    /// <inheritdoc/>
    public Task<ZaloGroupDetail?> GetGroupInfoAsync(ZaloSession session, string groupId, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => GroupApis.GetGroupInfoAsync(http, session, groupId, token), ct);

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ZaloGroupDetail>> GetGroupInfosAsync(ZaloSession session, IReadOnlyList<string> groupIds, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        using ZaloHttpClient http = CreateHttpForSession(session, this.PrivacyOptions);
        return await GroupApis.GetGroupInfosAsync(http, session, groupIds, ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ZaloGroupMember>> GetGroupMembersAsync(ZaloSession session, string groupId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        using ZaloHttpClient http = CreateHttpForSession(session, this.PrivacyOptions);
        return await GroupApis.GetGroupMembersAsync(http, session, groupId, ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ZaloPollOption>> AddPollOptionsAsync(ZaloSession session, long pollId, IReadOnlyList<string> newOptions, long[]? votedOptionIds = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        using ZaloHttpClient http = CreateHttpForSession(session, this.PrivacyOptions);
        return await BoardApis.AddPollOptionsAsync(http, session, pollId, newOptions, votedOptionIds, ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public Task<string> PinMessageAsync(ZaloSession session, string threadId, ZaloThreadType threadType, ZaloPinMessageOptions message, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => BoardApis.PinMessageAsync(http, session, threadId, threadType, message, token), ct);

    /// <inheritdoc/>
    public Task UnpinMessageAsync(ZaloSession session, string threadId, ZaloThreadType threadType, string topicId, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => BoardApis.UnpinMessageAsync(http, session, threadId, threadType, topicId, token), ct);

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ZaloPinnedMessageTopic>> GetPinnedMessagesAsync(ZaloSession session, string threadId, ZaloThreadType threadType, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        using ZaloHttpClient http = CreateHttpForSession(session, this.PrivacyOptions);
        return await BoardApis.GetPinnedMessagesAsync(http, session, threadId, threadType, ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public Task<ZaloNoiseIdMap> ResolveZNoiseIdsAsync(ZaloSession session, IReadOnlyList<string>? friendIds = null, IReadOnlyList<string>? groupIds = null, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => FriendApis.ResolveZNoiseIdsAsync(http, session, friendIds, groupIds, token), ct);

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ZaloGroupInvitation>> GetGroupInviteBoxListAsync(ZaloSession session, int page = 0, int count = 12, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        using ZaloHttpClient http = CreateHttpForSession(session, this.PrivacyOptions);
        return await GroupApis.GetGroupInviteBoxListAsync(http, session, page, count, ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public Task JoinGroupInviteBoxAsync(ZaloSession session, string groupId, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => GroupApis.JoinGroupInviteBoxAsync(http, session, groupId, token), ct);

    /// <inheritdoc/>
    public Task DeleteGroupInviteBoxAsync(ZaloSession session, IReadOnlyList<string> groupIds, bool blockFutureInvites = false, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => GroupApis.DeleteGroupInviteBoxAsync(http, session, groupIds, blockFutureInvites, token), ct);

    /// <inheritdoc/>
    public Task<ZaloGroupInvitation?> GetGroupInviteBoxInfoAsync(ZaloSession session, string groupId, int mpage = 1, int mcount = 10, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => GroupApis.GetGroupInviteBoxInfoAsync(http, session, groupId, mpage, mcount, token), ct);

    /// <inheritdoc/>
    public Task ChangeGroupAvatarAsync(ZaloSession session, string groupId, byte[] imageBytes, string fileName = "avatar.jpg", int width = 0, int height = 0, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => AttachmentApis.ChangeGroupAvatarAsync(http, session, groupId, imageBytes, fileName, width, height, token), ct);

    /// <inheritdoc/>
    public Task InviteUserToGroupsAsync(ZaloSession session, string userId, IReadOnlyList<string> groupIds, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => GroupApis.InviteUserToGroupsAsync(http, session, userId, groupIds, token), ct);

    /// <inheritdoc/>
    public Task<ZaloReminderResponses> GetReminderResponsesAsync(ZaloSession session, string reminderId, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => BoardApis.GetReminderResponsesAsync(http, session, reminderId, token), ct);
}
