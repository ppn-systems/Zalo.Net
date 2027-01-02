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
    /// <summary>Sends a text message.</summary>
    public static async Task<ZaloSendResult> SendTextAsync(
        ZaloSession session, string threadId, ZaloThreadType threadType, string text, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(session);

        using ZaloHttpClient http = CreateHttpForSession(session);
        (string msgId, string cliMsgId) = await MessageApis.SendTextAsync(http, session, threadId, threadType, text, ct).ConfigureAwait(false);
        return new ZaloSendResult(msgId, cliMsgId);
    }

    /// <summary>Sends an image attachment message.</summary>
    public static async Task<ZaloSendResult> SendAttachmentAsync(
        ZaloSession session, string threadId, ZaloThreadType threadType, byte[] fileBytes, string fileName, string? caption,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(session);

        using ZaloHttpClient http = CreateHttpForSession(session);
        return await AttachmentApis.SendImageAttachmentAsync(http, session, threadId, threadType, fileBytes, fileName, caption, ct).ConfigureAwait(false);
    }

    /// <summary>Sends a quote/reply message.</summary>
    public static async Task<string> SendQuoteMessageAsync(
        ZaloSession session, string threadId, ZaloThreadType threadType, string text,
        string quoteMsgId, string quoteCliMsgId, string quoteSenderUid, string quoteContent,
        long quoteTs = 0,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);

        using ZaloHttpClient http = CreateHttpForSession(session);
        return await MessageApis.SendQuoteAsync(http, session, threadId, threadType, text, quoteMsgId, quoteCliMsgId, quoteSenderUid, quoteContent, quoteTs, ct).ConfigureAwait(false);
    }

    /// <summary>Recalls/undos a previously sent message.</summary>
    public static async Task UndoMessageAsync(
        ZaloSession session, string threadId, string msgId, string cliMsgId, ZaloThreadType type,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);

        using ZaloHttpClient http = CreateHttpForSession(session);
        await UndoApis.UndoMessageAsync(http, session, threadId, msgId, cliMsgId, type, ct).ConfigureAwait(false);
    }

    /// <summary>Adds a reaction (emoji) to a message.</summary>
    public static async Task AddReactionAsync(
        ZaloSession session, string threadId, string msgId, string cliMsgId, ZaloThreadType type,
        ZaloReactionType reaction, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);

        using ZaloHttpClient http = CreateHttpForSession(session);
        await ReactionApis.AddReactionAsync(http, session, threadId, msgId, cliMsgId, type, reaction, ct).ConfigureAwait(false);
    }

    /// <summary>Sends a Zalo sticker message.</summary>
    public static async Task<ZaloSendResult> SendStickerAsync(
        ZaloSession session, string threadId, int stickerId, int cateId, int stickerType, ZaloThreadType type,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);

        using ZaloHttpClient http = CreateHttpForSession(session);
        return await StickerApis.SendStickerAsync(http, session, threadId, stickerId, cateId, stickerType, type, ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public Task SendBankCardAsync(ZaloSession session, string threadId, ZaloThreadType threadType, ZaloBankCard bankCard, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(bankCard);
        return this.SendBankCardAsync(session, threadId, threadType, bankCard.BinBank, bankCard.AccountNumber, bankCard.AccountName, ct);
    }

    /// <inheritdoc/>
    public Task SendBankCardAsync(ZaloSession session, string threadId, ZaloThreadType threadType, string binBank, string accountNumber, string accountName, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => http.SendBankCardAsync(session, threadId, threadType, binBank, accountNumber, accountName, token), ct);

    /// <inheritdoc/>
    public Task SendContactCardAsync(ZaloSession session, string threadId, ZaloThreadType threadType, ZaloContactCard contactCard, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(contactCard);
        return this.SendContactCardAsync(session, threadId, threadType, contactCard.UserId, contactCard.PhoneNumber, contactCard.QrCodeUrl, ct);
    }

    /// <inheritdoc/>
    public Task SendContactCardAsync(ZaloSession session, string threadId, ZaloThreadType threadType, string userId, string? phoneNumber = null, string? qrCodeUrl = null, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => http.SendContactCardAsync(session, threadId, threadType, userId, phoneNumber, qrCodeUrl, token), ct);

    /// <inheritdoc/>
    public async Task SendImageAsync(ZaloSession session, string threadId, ZaloThreadType threadType, byte[] imageBytes, string fileName, string? caption = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        using ZaloHttpClient http = CreateHttpForSession(session, this.PrivacyOptions);
        _ = await MessageApis.SendPhotoAsync(http, session, threadId, threadType, imageBytes, fileName, caption, ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public Task<ZaloLinkMetadata> ParseLinkAsync(ZaloSession session, string url, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => MessageApis.ParseLinkAsync(http, session, url, token), ct);

    /// <inheritdoc/>
    public Task<ZaloSendResult> SendLinkAsync(ZaloSession session, string threadId, ZaloThreadType threadType, string url, string? message = null, ZaloLinkMetadata? metadata = null, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => MessageApis.SendLinkAsync(http, session, threadId, threadType, url, message, metadata, token), ct);

    /// <inheritdoc/>
    public Task DeleteMessageForMeAsync(ZaloSession session, string threadId, ZaloThreadType threadType, string msgId, string cliMsgId, string ownerId, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => UndoApis.DeleteMessageForMeAsync(http, session, threadId, threadType, msgId, cliMsgId, ownerId, token), ct);

    /// <inheritdoc/>
    public Task<ZaloSendResult> ForwardMessageAsync(ZaloSession session, string targetThreadId, ZaloThreadType targetThreadType, string text, int? stickerId = null, int? stickerCateId = null, int stickerType = 7, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => MessageApis.ForwardMessageAsync(http, session, targetThreadId, targetThreadType, text, stickerId, stickerCateId, stickerType, token), ct);

    /// <inheritdoc/>
    public async Task<IReadOnlyList<string>> GetStickerSuggestKeywordsAsync(ZaloSession session, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        using ZaloHttpClient http = CreateHttpForSession(session, this.PrivacyOptions);
        return await StickerApis.GetStickerSuggestKeywordsAsync(http, session, ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ZaloStickerItem>> SearchStickersAsync(ZaloSession session, string keyword, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        using ZaloHttpClient http = CreateHttpForSession(session, this.PrivacyOptions);
        return await StickerApis.SearchStickersAsync(http, session, keyword, ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ZaloStickerPack>> GetStickerStorePacksAsync(ZaloSession session, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        using ZaloHttpClient http = CreateHttpForSession(session, this.PrivacyOptions);
        return await StickerApis.GetStickerStorePacksAsync(http, session, ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ZaloStickerItem>> GetStickerPackItemsAsync(ZaloSession session, int cateId, string packName = "", CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        using ZaloHttpClient http = CreateHttpForSession(session, this.PrivacyOptions);
        return await StickerApis.GetStickerPackItemsAsync(http, session, cateId, packName, ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public Task<ZaloSendResult> SendVoiceAsync(ZaloSession session, string threadId, ZaloThreadType threadType, byte[] voiceBytes, string fileName = "voice.aac", long durationSeconds = 1, string? mimeType = null, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => AttachmentApis.SendVoiceAsync(http, session, threadId, threadType, voiceBytes, fileName, durationSeconds, mimeType, token), ct);

    /// <inheritdoc/>
    public Task<ZaloSendResult> SendVideoAsync(ZaloSession session, string threadId, ZaloThreadType threadType, ZaloSendVideoOptions options, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => AttachmentApis.SendVideoAsync(http, session, threadId, threadType, options, token), ct);

    /// <inheritdoc/>
    public Task<ZaloSendResult> SendOriginalPhotoAsync(
        ZaloSession session, string threadId, ZaloThreadType threadType, byte[] imageBytes, string fileName, string? caption = null, ZaloMediaAlbumLayout? albumLayout = null, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => AttachmentApis.SendOriginalPhotoAsync(http, session, threadId, threadType, imageBytes, fileName, caption, albumLayout, token), ct);

    /// <inheritdoc/>
    public Task<string> RequestMessageSyncAsync(ZaloSession session, string publicKey = "", string tempKey = "", string deviceName = "Web", CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => SyncApis.RequestMobileMessageSyncAsync(http, session, publicKey, tempKey, deviceName, token), ct);

    /// <inheritdoc/>
    public Task CancelMessageSyncAsync(ZaloSession session, string publicKey = "", string deviceName = "Web", CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => SyncApis.CancelMobileMessageSyncAsync(http, session, publicKey, deviceName, token), ct);

    /// <inheritdoc/>
    public Task DeleteMessageSyncSnapshotAsync(ZaloSession session, string publicKey = "", CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => SyncApis.DeleteMobileSyncSnapshotAsync(http, session, publicKey, token), ct);

    /// <inheritdoc/>
    public Task ConfirmMessageSyncAsync(ZaloSession session, string syncId, bool confirmed = true, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => SyncApis.ConfirmMessageSyncAsync(http, session, syncId, confirmed, token), ct);

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ZaloGiphyCategory>> GetGiphyCategoriesAsync(ZaloSession session, int offset = 0, int limit = 10, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        using ZaloHttpClient http = CreateHttpForSession(session, this.PrivacyOptions);
        return await StickerApis.GetGiphyCategoriesAsync(http, session, offset, limit, ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ZaloGiphyDictionaryEntry>> GetGiphyDictionariesAsync(ZaloSession session, int offset = 0, int limit = 10, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        using ZaloHttpClient http = CreateHttpForSession(session, this.PrivacyOptions);
        return await StickerApis.GetGiphyDictionariesAsync(http, session, offset, limit, ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ZaloGiphyGif>> GetGiphyTrendingAsync(ZaloSession session, int offset = 0, int limit = 10, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        using ZaloHttpClient http = CreateHttpForSession(session, this.PrivacyOptions);
        return await StickerApis.GetGiphyTrendingAsync(http, session, offset, limit, ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ZaloGiphyGif>> SearchGiphyGifsAsync(ZaloSession session, string keyword, int offset = 0, int limit = 10, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        using ZaloHttpClient http = CreateHttpForSession(session, this.PrivacyOptions);
        return await StickerApis.SearchGiphyGifsAsync(http, session, keyword, offset, limit, ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ZaloTenorSticker>> GetTenorStickerMappingAsync(ZaloSession session, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        using ZaloHttpClient http = CreateHttpForSession(session, this.PrivacyOptions);
        return await StickerApis.GetTenorStickerMappingAsync(http, session, ct).ConfigureAwait(false);
    }
}
