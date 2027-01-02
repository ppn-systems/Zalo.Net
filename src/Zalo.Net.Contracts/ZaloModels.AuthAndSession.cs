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
/// Event payload emitted when the WebSocket connection status changes.
/// </summary>
public sealed record ZaloSessionStatusChanged(
    string Uid,
    ZaloConnectionStatus Status,
    string? Reason = null);

/// <summary>
/// Client-side privacy guard options to suppress outbound typing, delivered, and seen receipts.
/// </summary>
public sealed record ZaloPrivacyOptions(
    bool BlockTyping = false,
    bool BlockDelivered = false,
    bool BlockSeen = false);

/// <summary>
/// Snapshot of linked companion/master devices returned by <c>GET /api/devices/linked</c>.
/// </summary>
public sealed record ZaloLinkedDevicesSnapshot(
    string MasterId,
    long LastUpdateTs,
    int CompanionCount,
    string RawJson = "");
