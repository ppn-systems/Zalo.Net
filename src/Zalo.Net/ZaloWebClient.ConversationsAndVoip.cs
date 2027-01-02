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
    public event EventHandler<ZaloVoipEvent>? VoipEventReceived;

    /// <inheritdoc/>
    public async Task<IReadOnlyList<string>> GetPinnedConversationsAsync(ZaloSession session, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        using ZaloHttpClient http = CreateHttpForSession(session, this.PrivacyOptions);
        return await ConversationApis.GetPinnedConversationsAsync(http, session, ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public Task SetPinnedConversationAsync(ZaloSession session, string threadId, ZaloThreadType threadType, bool pin, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => ConversationApis.SetPinnedConversationAsync(http, session, threadId, threadType, pin, token), ct);

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ZaloMutedConversation>> GetMutedConversationsAsync(ZaloSession session, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        using ZaloHttpClient http = CreateHttpForSession(session, this.PrivacyOptions);
        return await ConversationApis.GetMutedConversationsAsync(http, session, ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public Task SetMuteConversationAsync(ZaloSession session, string threadId, ZaloThreadType threadType, bool mute, long durationSeconds = -1, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => ConversationApis.SetMuteConversationAsync(http, session, threadId, threadType, mute, durationSeconds, token), ct);

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ZaloUnreadMark>> GetUnreadMarksAsync(ZaloSession session, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        using ZaloHttpClient http = CreateHttpForSession(session, this.PrivacyOptions);
        return await ConversationApis.GetUnreadMarksAsync(http, session, ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public Task SetUnreadMarkAsync(ZaloSession session, string threadId, ZaloThreadType threadType, bool unread, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => ConversationApis.SetUnreadMarkAsync(http, session, threadId, threadType, unread, token), ct);

    /// <inheritdoc/>
    public Task SetHiddenConversationAsync(ZaloSession session, string threadId, ZaloThreadType threadType, bool hide, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => ConversationApis.SetHiddenConversationAsync(http, session, threadId, threadType, hide, token), ct);

    /// <inheritdoc/>
    public Task DeleteConversationHistoryAsync(ZaloSession session, string threadId, ZaloThreadType threadType, string? lastCliMsgId = null, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => ConversationApis.DeleteConversationHistoryAsync(http, session, threadId, threadType, lastCliMsgId, token), ct);

    // ─── Group 4: Conversation Labels, Quick Messages & Auto-Delete Chat ─────

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ZaloLabelItem>> GetLabelsAsync(ZaloSession session, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        using ZaloHttpClient http = CreateHttpForSession(session, this.PrivacyOptions);
        return await ConversationApis.GetLabelsAsync(http, session, ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ZaloLabelItem>> UpdateLabelsAsync(ZaloSession session, IReadOnlyList<ZaloLabelItem> labels, int version = 0, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        using ZaloHttpClient http = CreateHttpForSession(session, this.PrivacyOptions);
        return await ConversationApis.UpdateLabelsAsync(http, session, labels, version, ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ZaloQuickMessage>> GetQuickMessagesAsync(ZaloSession session, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        using ZaloHttpClient http = CreateHttpForSession(session, this.PrivacyOptions);
        return await ConversationApis.GetQuickMessagesAsync(http, session, ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public Task<ZaloQuickMessage> AddQuickMessageAsync(ZaloSession session, string keyword, string title, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => ConversationApis.AddQuickMessageAsync(http, session, keyword, title, token), ct);

    /// <inheritdoc/>
    public Task<ZaloQuickMessage> UpdateQuickMessageAsync(ZaloSession session, int itemId, string keyword, string title, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => ConversationApis.UpdateQuickMessageAsync(http, session, itemId, keyword, title, token), ct);

    /// <inheritdoc/>
    public Task RemoveQuickMessageAsync(ZaloSession session, int[] itemIds, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => ConversationApis.RemoveQuickMessageAsync(http, session, itemIds, token), ct);

    // ─── Group 5: Account Profile, Settings & Hidden Conversation PIN ────────

    /// <inheritdoc/>
    public Task UpdateProfileAsync(ZaloSession session, ZaloProfileUpdateOptions options, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => ConversationApis.UpdateProfileAsync(http, session, options, token), ct);

    /// <inheritdoc/>
    public Task UpdateSettingsAsync(ZaloSession session, string settingKey, int value, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => ConversationApis.UpdateSettingsAsync(http, session, settingKey, value, token), ct);

    /// <inheritdoc/>
    public Task UpdateActiveStatusAsync(ZaloSession session, bool isActive, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => ConversationApis.UpdateActiveStatusAsync(http, session, isActive, token), ct);

    /// <inheritdoc/>
    public Task UpdateHiddenConversPinAsync(ZaloSession session, string fourDigitPin, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => ConversationApis.UpdateHiddenConversPinAsync(http, session, fourDigitPin, token), ct);

    /// <inheritdoc/>
    public Task ResetHiddenConversPinAsync(ZaloSession session, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => ConversationApis.ResetHiddenConversPinAsync(http, session, token), ct);

    /// <inheritdoc/>
    public Task<ZaloArchivedChatSnapshot> GetArchivedChatsAsync(ZaloSession session, long version = 0, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => ConversationApis.GetArchivedChatsAsync(http, session, version, token), ct);

    /// <inheritdoc/>
    public Task<ZaloArchivedChatUpdateResult> SetArchivedChatAsync(ZaloSession session, string threadId, ZaloThreadType threadType, bool archive, long version = 0, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => ConversationApis.SetArchivedChatAsync(http, session, threadId, threadType, archive, version, token), ct);

    /// <inheritdoc/>
    public async Task<IReadOnlyDictionary<string, int>> GetSettingsAsync(ZaloSession session, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        using ZaloHttpClient http = CreateHttpForSession(session, this.PrivacyOptions);
        return await ConversationApis.GetSettingsAsync(http, session, ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public Task<ZaloHiddenConversationsSnapshot> GetHiddenConversationsAsync(ZaloSession session, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => ConversationApis.GetHiddenConversationsAsync(http, session, token), ct);

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ZaloAutoDeleteConversation>> GetAutoDeleteConversationsAsync(ZaloSession session, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        using ZaloHttpClient http = CreateHttpForSession(session, this.PrivacyOptions);
        return await ConversationApis.GetAutoDeleteConversationsAsync(http, session, ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<ZaloAutoDeleteConversation>> GetAutoDeleteChatAsync(ZaloSession session, CancellationToken ct = default)
        => this.GetAutoDeleteConversationsAsync(session, ct);

    /// <inheritdoc/>
    public async Task<string?> GetUserQrAsync(ZaloSession session, string userId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        IReadOnlyDictionary<string, string> map = await this.GetUserQrUrlsAsync(session, [userId], ct).ConfigureAwait(false);
        return map.TryGetValue(userId.Trim(), out string? url) ? url : null;
    }

    /// <inheritdoc/>
    public Task<string> SendVoipSignalAsync(ZaloSession session, ZaloVoipSignalCommand command, string payloadJson = "{}", CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => VoipApis.SendVoipSignalAsync(http, session, command, payloadJson, token), ct);

    /// <inheritdoc/>
    public Task<string> RequestVoipCallAsync(ZaloSession session, string calleeId, ZaloCallType callType = ZaloCallType.DirectAudio, long callId = 0, string codecJson = "[]", CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => VoipApis.RequestVoipCallAsync(http, session, calleeId, callType, callId, codecJson, token), ct);

    /// <inheritdoc/>
    public Task<string> RingVoipCallAsync(ZaloSession session, string callerId, long callId, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => VoipApis.RingVoipCallAsync(http, session, callerId, callId, token), ct);

    /// <inheritdoc/>
    public Task<string> CancelVoipCallAsync(ZaloSession session, string targetUserId, long callId, ZaloCallType callType = ZaloCallType.DirectAudio, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => VoipApis.CancelVoipCallAsync(http, session, targetUserId, callId, callType, token), ct);

    /// <inheritdoc/>
    public Task<string> EndVoipCallAsync(ZaloSession session, string targetUserId, long callId, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => VoipApis.EndVoipCallAsync(http, session, targetUserId, callId, token), ct);
}
