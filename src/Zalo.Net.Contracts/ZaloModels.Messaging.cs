// Copyright (c) 2026 PPN Corporation. All rights reserved.
// Licensed under the Apache License, Version 2.0.

namespace Zalo.Net.Contracts;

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
/// Result returned after sending a message.
/// </summary>
/// <param name="MsgId">Server-assigned message id.</param>
/// <param name="CliMsgId">Client-generated message id sent in the request, echoed back so callers can de-duplicate.</param>
public sealed record ZaloSendResult(string MsgId, string CliMsgId = "");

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
