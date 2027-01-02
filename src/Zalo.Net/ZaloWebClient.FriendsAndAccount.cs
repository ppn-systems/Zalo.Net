// Copyright (c) 2026 PPN Corporation. All rights reserved.
// Licensed under the Apache License, Version 2.0.

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Zalo.Net.Auth;
using Zalo.Net.Contracts;
using Zalo.Net.Contracts.Exceptions;
using Zalo.Net.Endpoints;

namespace Zalo.Net;

public sealed partial class ZaloWebClient
{
    /// <inheritdoc/>
    public event EventHandler<ZaloFriendEvent>? FriendEventReceived;

    /// <summary>Fetches profile information for a user.</summary>
    public static async Task<ZaloUserProfile> GetUserInfoAsync(ZaloSession session, string userId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(session);

        using ZaloHttpClient http = CreateHttpForSession(session);
        (string uid, string name, string? avatar) = await MessageApis.GetUserInfoAsync(http, session, userId, ct).ConfigureAwait(false);
        return new ZaloUserProfile(uid, name, avatar);
    }

    /// <summary>Finds a Zalo user profile by phone number.</summary>
    public static async Task<ZaloUserProfile> FindUserByPhoneAsync(
        ZaloSession session, string phoneNumber, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);

        using ZaloHttpClient http = CreateHttpForSession(session);
        return await FriendApis.FindUserByPhoneAsync(http, session, phoneNumber, ct).ConfigureAwait(false);
    }

    /// <summary>Sends a friend request to a user.</summary>
    /// <exception cref="ZaloApiException">
    /// Zalo refused (<see cref="ZaloApiException.Code"/> is set), or its answer could not be read (no code): the outcome is
    /// then unknown.
    /// </exception>
    public static async Task SendFriendRequestAsync(
        ZaloSession session, string userId, string? message = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);

        using ZaloHttpClient http = CreateHttpForSession(session);
        await FriendApis.SendFriendRequestAsync(http, session, userId, message, ct).ConfigureAwait(false);
    }

    /// <summary>Accepts an incoming friend request from a user. The request is sent at most once.</summary>
    /// <exception cref="ZaloApiException">
    /// Zalo refused (<see cref="ZaloApiException.Code"/> is set), or its answer could not be read (no code): the outcome is
    /// then unknown.
    /// </exception>
    public static async Task AcceptFriendRequestAsync(
        ZaloSession session, string userId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);

        using ZaloHttpClient http = CreateHttpForSession(session);
        await FriendApis.AcceptFriendRequestAsync(http, session, userId, ct).ConfigureAwait(false);
    }

    /// <summary>Blocks a user.</summary>
    public static async Task BlockUserAsync(
        ZaloSession session, string userId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);

        using ZaloHttpClient http = CreateHttpForSession(session);
        await FriendApis.BlockUserAsync(http, session, userId, ct).ConfigureAwait(false);
    }

    /// <summary>Unblocks a user.</summary>
    public static async Task UnblockUserAsync(
        ZaloSession session, string userId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);

        using ZaloHttpClient http = CreateHttpForSession(session);
        await FriendApis.UnblockUserAsync(http, session, userId, ct).ConfigureAwait(false);
    }

    /// <summary>Changes the display alias (nickname) of a friend for CRM contact tracking.</summary>
    public static async Task ChangeFriendAliasAsync(
        ZaloSession session, string userId, string alias, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);

        using ZaloHttpClient http = CreateHttpForSession(session);
        await FriendApis.ChangeFriendAliasAsync(http, session, userId, alias, ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public Task<ZaloOnlineStatus> GetUserLastOnlineAsync(ZaloSession session, string userId, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => FriendApis.GetUserLastOnlineAsync(http, session, userId, token), ct);

    /// <inheritdoc/>
    public Task<ZaloFriendshipStatus> GetFriendRequestStatusAsync(ZaloSession session, string targetUserId, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => FriendApis.GetFriendRequestStatusAsync(http, session, targetUserId, token), ct);

    /// <inheritdoc/>
    public Task RejectFriendRequestAsync(ZaloSession session, string targetUserId, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => FriendApis.RejectFriendRequestAsync(http, session, targetUserId, token), ct);

    /// <inheritdoc/>
    public Task UndoFriendRequestAsync(ZaloSession session, string targetUserId, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => FriendApis.UndoFriendRequestAsync(http, session, targetUserId, token), ct);

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ZaloUserProfile>> GetMiniProfilesAsync(ZaloSession session, string[] userIds, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        using ZaloHttpClient http = CreateHttpForSession(session, this.PrivacyOptions);
        return await FriendApis.GetMiniProfilesAsync(http, session, userIds, ct).ConfigureAwait(false);
    }

    // ─── Group 3: Extended Friend & Alias Management ─────────────────────────

    /// <inheritdoc/>
    public Task RemoveFriendAsync(ZaloSession session, string friendId, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => FriendApis.RemoveFriendAsync(http, session, friendId, token), ct);

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ZaloFriendRequestItem>> GetSentFriendRequestsAsync(ZaloSession session, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        using ZaloHttpClient http = CreateHttpForSession(session, this.PrivacyOptions);
        return await FriendApis.GetSentFriendRequestsAsync(http, session, ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ZaloFriendRequestItem>> GetFriendRecommendationsAsync(ZaloSession session, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        using ZaloHttpClient http = CreateHttpForSession(session, this.PrivacyOptions);
        return await FriendApis.GetFriendRecommendationsAsync(http, session, ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ZaloAliasEntry>> GetAliasListAsync(ZaloSession session, int page = 1, int count = 100, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        using ZaloHttpClient http = CreateHttpForSession(session, this.PrivacyOptions);
        return await FriendApis.GetAliasListAsync(http, session, page, count, ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public Task RemoveFriendAliasAsync(ZaloSession session, string friendId, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => FriendApis.RemoveFriendAliasAsync(http, session, friendId, token), ct);

    /// <inheritdoc/>
    public Task BlockViewFeedAsync(ZaloSession session, string userId, bool isBlocked, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => FriendApis.BlockViewFeedAsync(http, session, userId, isBlocked, token), ct);

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ZaloUserProfile>> GetFriendProfilesV2Async(ZaloSession session, IReadOnlyList<string> userIds, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        using ZaloHttpClient http = CreateHttpForSession(session, this.PrivacyOptions);
        return await FriendApis.GetFriendProfilesV2Async(http, session, userIds, ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<string>> GetAvatarListAsync(ZaloSession session, int page = 1, int count = 50, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        using ZaloHttpClient http = CreateHttpForSession(session, this.PrivacyOptions);
        return await FriendApis.GetAvatarListAsync(http, session, page, count, ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyDictionary<string, string>> EncryptGlobalIdsAsync(ZaloSession session, IReadOnlyList<string> localUids, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        using ZaloHttpClient http = CreateHttpForSession(session, this.PrivacyOptions);
        return await FriendApis.EncryptGlobalIdsAsync(http, session, localUids, ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyDictionary<string, string>> DecryptGlobalIdsAsync(ZaloSession session, IReadOnlyList<string> globalUids, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        using ZaloHttpClient http = CreateHttpForSession(session, this.PrivacyOptions);
        return await FriendApis.DecryptGlobalIdsAsync(http, session, globalUids, ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public Task<ZaloAccountInfo> FetchAccountInfoAsync(ZaloSession session, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => AccountApis.FetchAccountInfoAsync(http, session, token), ct);

    /// <inheritdoc/>
    public Task<ZaloUserProfile> FindUserByUsernameAsync(ZaloSession session, string username, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => FriendApis.FindUserByUsernameAsync(http, session, username, token), ct);

    /// <inheritdoc/>
    public async Task<IReadOnlyDictionary<string, string>> GetUserQrUrlsAsync(ZaloSession session, IReadOnlyList<string> userIds, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        using ZaloHttpClient http = CreateHttpForSession(session, this.PrivacyOptions);
        return await FriendApis.GetUserQrUrlsAsync(http, session, userIds, ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> GetRelatedFriendGroupsAsync(ZaloSession session, IReadOnlyList<string> friendIds, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        using ZaloHttpClient http = CreateHttpForSession(session, this.PrivacyOptions);
        return await FriendApis.GetRelatedFriendGroupsAsync(http, session, friendIds, ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ZaloFriendOnlineEntry>> GetFriendOnlinesAsync(ZaloSession session, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        using ZaloHttpClient http = CreateHttpForSession(session, this.PrivacyOptions);
        return await FriendApis.GetFriendOnlinesAsync(http, session, ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ZaloUserProfile>> GetCloseFriendsAsync(ZaloSession session, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        using ZaloHttpClient http = CreateHttpForSession(session, this.PrivacyOptions);
        return await FriendApis.GetCloseFriendsAsync(http, session, ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public Task ChangeAccountAvatarAsync(ZaloSession session, byte[] imageBytes, string fileName = "avatar.jpg", int width = 0, int height = 0, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => AttachmentApis.ChangeAccountAvatarAsync(http, session, imageBytes, fileName, width, height, token), ct);

    /// <inheritdoc/>
    public Task DeleteAvatarAsync(ZaloSession session, IReadOnlyList<string> photoIds, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => AccountApis.DeleteAvatarAsync(http, session, photoIds, token), ct);

    /// <inheritdoc/>
    public Task ReuseAvatarAsync(ZaloSession session, string photoId, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => AccountApis.ReuseAvatarAsync(http, session, photoId, token), ct);

    /// <inheritdoc/>
    public Task UpdateProfileBioAsync(ZaloSession session, string bioText, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => AccountApis.UpdateProfileBioAsync(http, session, bioText, token), ct);

    /// <inheritdoc/>
    public Task<ZaloLinkedDevicesSnapshot> GetListDeviceAsync(ZaloSession session, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => AccountApis.GetListDeviceAsync(http, session, token), ct);

    /// <inheritdoc/>
    public Task<long> KeepAliveAsync(ZaloSession session, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => AccountApis.KeepAliveAsync(http, session, token), ct);

    /// <inheritdoc/>
    public async Task<bool> LogoutAsync(ZaloSession session, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        using ZaloHttpClient http = _handler is null
            ? CreateHttpForSession(session, this.PrivacyOptions)
            : ZaloHttpClient.CreateWithHandler(session.Material.UserAgent, _handler);
        return await AccountApis.LogoutAsync(http, ct).ConfigureAwait(false);
    }
}
