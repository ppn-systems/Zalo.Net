// Copyright (c) 2026 PPN Corporation. All rights reserved.
// Licensed under the Apache License, Version 2.0.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Zalo.Net.Auth;
using Zalo.Net.Contracts;
using Zalo.Net.Contracts.Exceptions;
using Zalo.Net.Cryptography;
using Zalo.Net.Endpoints;
using Zalo.Net.WebSocket;

namespace Zalo.Net;

public sealed partial class ZaloWebClient : IZaloClient
{
    private readonly System.Net.IWebProxy? _proxy;

    private readonly System.Net.Http.HttpMessageHandler? _handler;

    private readonly Dictionary<Guid, QrSession> _qrSessions = [];

    private readonly Lock _lock = new();

    private volatile ZaloWsListener? _activeListener;

    /// <summary>
    /// Gets the configured proxy instance for this client, if assigned.
    /// </summary>
    public System.Net.IWebProxy? Proxy => _proxy;

    /// <summary>
    /// Initializes a new instance of the <see cref="ZaloWebClient"/> class with an optional Proxy handler.
    /// </summary>
    public ZaloWebClient(System.Net.IWebProxy? proxy = null) => _proxy = proxy;

    private ZaloWebClient(System.Net.Http.HttpMessageHandler handler) => _handler = handler;

    /// <summary>
    /// Creates a client whose QR login sends through <paramref name="handler"/>; see
    /// <see cref="ZaloHttpClient.CreateWithHandler"/>. The caller keeps ownership of the handler.
    /// </summary>
    public static ZaloWebClient CreateWithHandler(System.Net.Http.HttpMessageHandler handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        return new ZaloWebClient(handler);
    }

#pragma warning disable CS0067
    /// <summary>Occurs when an inbound WebSocket message is received.</summary>
    public event EventHandler<ZaloMessageEvent>? MessageReceived;

    /// <inheritdoc/>
    public event EventHandler<ZaloUndoEvent>? MessageUndone;

    /// <inheritdoc/>
    public event EventHandler<ZaloReactionEvent>? ReactionReceived;

    /// <inheritdoc/>
    public event EventHandler<ZaloTypingEvent>? TypingReceived;

    /// <inheritdoc/>
    public event EventHandler<ZaloReceiptEvent>? ReceiptReceived;

    /// <inheritdoc/>
    public event EventHandler<ZaloConversationSyncEvent>? ConversationSyncReceived;

    /// <inheritdoc/>
    public event EventHandler<ZaloSyncControlEvent>? SyncEventReceived;

    /// <summary>Occurs when the session connection status changes.</summary>
    public event EventHandler<ZaloSessionStatusChanged>? StatusChanged;

#pragma warning restore CS0067

    /// <summary>Starts QR login flow.</summary>
    public async Task<ZaloQrSession> StartQrLoginAsync(CancellationToken ct = default)
    {
        string ua = ZaloConstants.Protocol.DefaultUserAgent;
        ZaloHttpClient http = _handler is null ? new(ua, proxy: _proxy) : ZaloHttpClient.CreateWithHandler(ua, _handler);
        string imei = Hashing.GenerateImei(ua);

        string loginVersion;
        JsonNode qrData;
        try
        {
            loginVersion = await LoginQrApis.LoadLoginPageAsync(http, ct).ConfigureAwait(false);
            try
            {
                await LoginQrApis.GetLoginInfoAsync(http, loginVersion, ct).ConfigureAwait(false);
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                // Pre-QR logininfo warm-up is optional.
            }
            qrData = await LoginQrApis.GenerateQrAsync(http, loginVersion, ct).ConfigureAwait(false);
        }
        catch
        {
            http.Dispose();
            throw;
        }

        string code = ReadNodeString(qrData["code"]) ?? throw new ZaloApiException("QR response missing 'code'");
        string image = StripDataUriPrefix(ReadNodeString(qrData["image"]) ?? string.Empty);

        Guid sessionId = Guid.NewGuid();
        DateTimeOffset expiresAt = DateTimeOffset.UtcNow.AddSeconds(100);

        QrSession qrSession = new(http, loginVersion, code, image, imei, ua, expiresAt, sessionId);
        lock (_lock)
        {
            _qrSessions[sessionId] = qrSession;
        }

        _ = Task.Run(() => this.RunQrLoginFlowAsync(sessionId, qrSession.Cts.Token), CancellationToken.None);

        return new ZaloQrSession(sessionId, image, code, expiresAt);
    }

    private async Task RunQrLoginFlowAsync(Guid sessionId, CancellationToken sessionCt)
    {
        QrSession session;
        lock (_lock)
        {
            if (!_qrSessions.TryGetValue(sessionId, out session!))
            {
                return;
            }
        }

        string? displayName = null;
        string? avatar = null;
        string currentCode = session.Code;
        ZaloLoginStep step = ZaloLoginStep.Scan;

        try
        {
            while (!sessionCt.IsCancellationRequested && DateTimeOffset.UtcNow < session.ExpiresAt)
            {
                JsonNode? scanResult;
                try
                {
                    scanResult = await LoginQrApis.WaitingScanOnceAsync(session.Http, session.LoginVersion, currentCode, sessionCt).ConfigureAwait(false);
                }
                catch (ZaloApiException ex) when (ex.HttpStatus == 429 || ex.Message.Contains("429", StringComparison.Ordinal))
                {
                    await Task.Delay(4000, sessionCt).ConfigureAwait(false);
                    continue;
                }
                catch (Exception ex) when (IsPassingFault(ex))
                {
                    // One lost poll must not end the login: the same question is asked again until the window closes.
                    await Task.Delay(1000, sessionCt).ConfigureAwait(false);
                    continue;
                }

                if (scanResult is null)
                {
                    continue;
                }

                int errorCode = TryReadInt(scanResult["error_code"]) ?? -1;
                if (errorCode == -13)
                {
                    lock (_lock) { session.CurrentState = new ZaloLoginState(sessionId, ZaloLoginStatus.Declined); }
                    return;
                }
                if (errorCode == -14)
                {
                    lock (_lock) { session.CurrentState = new ZaloLoginState(sessionId, ZaloLoginStatus.Expired); }
                    return;
                }
                if (errorCode == 8 || (errorCode == 0 && scanResult["data"] is null))
                {
                    await Task.Delay(800, sessionCt).ConfigureAwait(false);
                    continue;
                }
                if (errorCode != 0)
                {
                    lock (_lock)
                    {
                        session.CurrentState = new ZaloLoginState(
                            sessionId, ZaloLoginStatus.Failed, displayName, avatar,
                            $"QR scan failed with error_code {errorCode}",
                            new ZaloLoginFailure(ZaloLoginStep.Scan, errorCode));
                    }
                    return;
                }

                JsonNode? scanData = scanResult["data"];
                int? scanStatus = TryReadInt(scanData?["status"]);
                if (scanStatus == 5)
                {
                    lock (_lock)
                    {
                        session.CurrentState = new ZaloLoginState(
                            sessionId, ZaloLoginStatus.Failed, displayName, avatar,
                            "QR scan rejected (status 5)",
                            new ZaloLoginFailure(ZaloLoginStep.Scan, 5));
                    }
                    return;
                }
                if (scanStatus == 4)
                {
                    string? nextCode = ReadNodeString(scanData?["code"]);
                    string nextImage = StripDataUriPrefix(ReadNodeString(scanData?["image"]) ?? string.Empty);
                    if (string.IsNullOrWhiteSpace(nextCode))
                    {
                        lock (_lock)
                        {
                            session.CurrentState = new ZaloLoginState(
                                sessionId, ZaloLoginStatus.Failed, displayName, avatar,
                                "Second QR scan requested without a new code",
                                new ZaloLoginFailure(ZaloLoginStep.Scan, 4));
                        }
                        return;
                    }

                    currentCode = nextCode;
                    DateTimeOffset nextExpiry = DateTimeOffset.UtcNow.AddSeconds(100);
                    lock (_lock)
                    {
                        session.ExpiresAt = nextExpiry;
                        session.ConfirmExpiresAt = nextExpiry;
                        session.CurrentState = new ZaloLoginState(
                            sessionId, ZaloLoginStatus.Pending, QrImageBase64: nextImage, QrCode: nextCode);
                    }
                    continue;
                }

                displayName = ReadNodeString(scanData?["display_name"]) ?? ReadNodeString(scanData?["displayName"]);
                avatar = ReadNodeString(scanData?["avatar"]);
                lock (_lock)
                {
                    session.CurrentState = new ZaloLoginState(sessionId, ZaloLoginStatus.Scanned, displayName, avatar);
                    // Confirming on the phone can happen well after the QR image itself would
                    // expire; give the user a fresh window to confirm once the scan is seen.
                    session.ConfirmExpiresAt = DateTimeOffset.UtcNow.AddSeconds(100);
                }

                break;
            }

            if (sessionCt.IsCancellationRequested || DateTimeOffset.UtcNow >= session.ExpiresAt)
            {
                lock (_lock) { session.CurrentState = new ZaloLoginState(sessionId, ZaloLoginStatus.Expired); }
                return;
            }

            step = ZaloLoginStep.Confirm;
            while (!sessionCt.IsCancellationRequested && DateTimeOffset.UtcNow < session.ConfirmExpiresAt)
            {
                JsonNode? confirmResult;
                try
                {
                    confirmResult = await LoginQrApis.WaitingConfirmOnceAsync(session.Http, session.LoginVersion, currentCode, sessionCt).ConfigureAwait(false);
                }
                catch (ZaloApiException ex) when (ex.HttpStatus == 429 || ex.Message.Contains("429", StringComparison.Ordinal))
                {
                    await Task.Delay(4000, sessionCt).ConfigureAwait(false);
                    continue;
                }
                catch (Exception ex) when (IsPassingFault(ex))
                {
                    // One lost poll must not end the login: the same question is asked again until the window closes.
                    await Task.Delay(1000, sessionCt).ConfigureAwait(false);
                    continue;
                }

                if (confirmResult is null)
                {
                    continue;
                }

                int errorCode = TryReadInt(confirmResult["error_code"]) ?? -1;
                if (errorCode == -13)
                {
                    lock (_lock) { session.CurrentState = new ZaloLoginState(sessionId, ZaloLoginStatus.Declined); }
                    return;
                }
                if (errorCode == -14)
                {
                    lock (_lock) { session.CurrentState = new ZaloLoginState(sessionId, ZaloLoginStatus.Expired); }
                    return;
                }
                if (errorCode == 8)
                {
                    await Task.Delay(800, sessionCt).ConfigureAwait(false);
                    continue;
                }
                if (errorCode != 0)
                {
                    lock (_lock)
                    {
                        session.CurrentState = new ZaloLoginState(sessionId, ZaloLoginStatus.Failed, displayName, avatar,
                            $"Unexpected confirm error_code {errorCode}",
                            new ZaloLoginFailure(ZaloLoginStep.Confirm, errorCode));
                    }
                    return;
                }

                step = ZaloLoginStep.CheckSession;
                string? checkSessionUrl = ReadNodeString(confirmResult["data"]?["url"]);
                await LoginQrApis.CheckSessionAsync(session.Http, checkSessionUrl, sessionCt).ConfigureAwait(false);

                JsonNode? jrUser = await TryOptionalAsync(LoginQrApis.GetUserInfoAsync(session.Http, sessionCt), sessionCt).ConfigureAwait(false);
                if (jrUser?["data"]?["info"] is JsonObject jrInfo)
                {
                    displayName ??= ReadNodeString(jrInfo["name"]);
                    avatar ??= ReadNodeString(jrInfo["avatar"]);
                }

                if (LoginQrApis.ExtractZpwSek(confirmResult) is { } sek)
                {
                    session.Http.Cookies.SeedZpwSek(sek);
                }
                else if (session.Http.Cookies.GetEffectiveZpwSek() is { } existingSek)
                {
                    session.Http.Cookies.SeedZpwSek(existingSek);
                }

                step = ZaloLoginStep.LoginInfo;
                (int ApiType, int ApiVersion)? detected = await TryOptionalValueAsync(
                    LoginApis.DetectWebApiVersionAsync(session.Http, sessionCt), sessionCt).ConfigureAwait(false);
                int apiType = detected?.ApiType ?? ZaloConstants.Protocol.ApiType;
                int apiVer = detected?.ApiVersion ?? ZaloConstants.Protocol.ApiVersion;

                int spMtn = -1;
                int bkt = -1;
                JsonNode? preSrv = await TryOptionalAsync(
                    LoginApis.GetServerInfoAsync(session.Http, session.Imei, -1, -1, null, null, apiType, apiVer, sessionCt),
                    sessionCt).ConfigureAwait(false);
                JsonNode? drConfig = (preSrv?["setttings"] ?? preSrv?["settings"])?["features"]?["dr_config"];
                if (drConfig is not null)
                {
                    spMtn = TryReadInt(drConfig["supportMaintenance"]) ?? -1;
                    bkt = TryReadInt(drConfig["bucketId"]) ?? -1;
                }

                ParamsEncryptor encryptor = new(apiType, session.Imei, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                string enk = encryptor.GetEncryptKey();

                JsonNode? loginData = await LoginApis.GetLoginInfoAsync(
                    session.Http, session.Imei, "vi", enk, apiType, apiVer, sessionCt).ConfigureAwait(false);
                _ = await TryOptionalAsync(
                    LoginApis.GetServerInfoAsync(session.Http, session.Imei, spMtn, bkt, "null", null, apiType, apiVer, sessionCt),
                    sessionCt).ConfigureAwait(false);

                string uid = ReadUid(loginData)
                          ?? ReadUid(confirmResult["data"])
                          ?? "";

                string secretKey = ReadNodeString(loginData?["zpw_enk"])
                                 ?? throw new ZaloApiException("Missing zpw_enk in login response");

                displayName ??= ReadNodeString(loginData?["account"]?["display_name"])
                             ?? ReadNodeString(loginData?["display_name"])
                             ?? ReadNodeString(loginData?["settings"]?["profile"]?["name"])
                             ?? "";
                avatar ??= ReadNodeString(loginData?["account"]?["avatar"])
                        ?? ReadNodeString(loginData?["avatar"]);

                string cookiesJson = session.Http.Cookies.ToJson();
                ZaloSessionMaterial material = new(cookiesJson, secretKey, session.Imei, uid, session.UserAgent);

                if ((string.IsNullOrWhiteSpace(displayName) || string.IsNullOrWhiteSpace(avatar)) && !string.IsNullOrWhiteSpace(uid))
                {
                    try
                    {
                        ZaloSession tempSession = new(material, uid, ExtractWsUrls(loginData), ExtractServiceMap(loginData), 20_000, _proxy);
                        (_, string pName, string? pAvatar) = await MessageApis.GetUserInfoAsync(session.Http, tempSession, uid, sessionCt).ConfigureAwait(false);
                        if (string.IsNullOrWhiteSpace(displayName) && !string.IsNullOrWhiteSpace(pName))
                        {
                            displayName = pName;
                        }
                        if (string.IsNullOrWhiteSpace(avatar) && !string.IsNullOrWhiteSpace(pAvatar))
                        {
                            avatar = pAvatar;
                        }
                    }
                    catch (Exception) when (!sessionCt.IsCancellationRequested)
                    {
                        // Optional profile enrichment must never fail a confirmed login.
                    }
                }

                lock (_lock)
                {
                    session.Material = material;
                    session.CurrentState = new ZaloLoginState(sessionId, ZaloLoginStatus.Connected, displayName, avatar);
                }
                return;
            }

            if (sessionCt.IsCancellationRequested || DateTimeOffset.UtcNow >= session.ConfirmExpiresAt)
            {
                lock (_lock) { session.CurrentState = new ZaloLoginState(sessionId, ZaloLoginStatus.Expired); }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            // Don't surface raw exception text publicly: it can include proxy URIs, credentials,
            // or other internal details. Full detail still goes to diagnostics for local debugging.
            if (ZaloDiagnosticsEvents.Source.IsEnabled(ZaloDiagnosticsEvents.Auth.SessionExpired))
            {
                ZaloDiagnosticsEvents.Write(ZaloDiagnosticsEvents.Auth.SessionExpired, new { QrLoginError = ex.Message });
            }
            const string safeMessage = "QR login failed due to an internal error.";
            lock (_lock) { session.CurrentState = new ZaloLoginState(sessionId, ZaloLoginStatus.Failed, displayName, avatar, safeMessage, FailureOf(step, ex)); }
            this.StatusChanged?.Invoke(this, new ZaloSessionStatusChanged("", ZaloConnectionStatus.SessionExpired, safeMessage));
        }
    }

    private static string StripDataUriPrefix(string image)
    {
        const string prefix = "data:image/png;base64,";
        return image.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? image[prefix.Length..].Trim()
            : image.Trim();
    }

    private static int? TryReadInt(JsonNode? node)
    {
        if (node is not JsonValue val)
        {
            return null;
        }
        if (val.TryGetValue(out int i))
        {
            return i;
        }
        if (val.TryGetValue(out long l) && l is >= int.MinValue and <= int.MaxValue)
        {
            return (int)l;
        }
        if (val.TryGetValue(out string? s) && int.TryParse(s, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int parsed))
        {
            return parsed;
        }
        return null;
    }

    private static async Task<T?> TryOptionalValueAsync<T>(Task<T?> read, CancellationToken ct) where T : struct
    {
        try
        {
            return await read.ConfigureAwait(false);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return null;
        }
    }

    // Codes and type names only: the text of an exception may hold a proxy address or what Zalo wrote.
    private static ZaloLoginFailure FailureOf(ZaloLoginStep step, Exception exception)
        => exception is ZaloApiException api
            ? new ZaloLoginFailure(step, api.Code, api.HttpStatus, nameof(ZaloApiException))
            : new ZaloLoginFailure(step, null, null, exception.GetType().Name);

    // A dropped connection or a server error of one poll says nothing about the login itself. A proxy that refuses the
    // tunnel is not passing.
    private static bool IsPassingFault(Exception exception)
        => exception is System.Net.Http.HttpRequestException { HttpRequestError: not System.Net.Http.HttpRequestError.ProxyTunnelError }
            or System.IO.IOException
            or ZaloApiException { HttpStatus: >= 500 };

    // An answer the login can do without: its failure is not the login's.
    private static async Task<JsonNode?> TryOptionalAsync(Task<JsonNode?> read, CancellationToken ct)
    {
        try
        {
            return await read.ConfigureAwait(false);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return null;
        }
    }

    /// <summary>Consumes pending session material after successful login.</summary>
    public ZaloSessionMaterial? ConsumePendingMaterial(Guid sessionId)
    {
        lock (_lock)
        {
            if (_qrSessions.TryGetValue(sessionId, out QrSession? session) && session.Material != null)
            {
                ZaloSessionMaterial material = session.Material;
                this.RemoveQrSession(sessionId);
                return material;
            }
            return null;
        }
    }

    /// <summary>Logs in from session material with optional proxy routing.</summary>
    public static async Task<ZaloSession> LoginWithSessionAsync(
        ZaloSessionMaterial material,
        CancellationToken ct,
        System.Net.IWebProxy? proxy = null)
    {
        ArgumentNullException.ThrowIfNull(material);

        CookieStore cookies = CookieStore.ForMaterial(material);
        if (cookies.GetEffectiveZpwSek() is { } existingSek)
        {
            cookies.SeedZpwSek(existingSek);
        }
        using ZaloHttpClient http = new(material.UserAgent, cookies, proxy);

        JsonNode? loginData = await LoginApis.GetLoginInfoAsync(http, material.Imei, material.Language, material.SecretKey, ct).ConfigureAwait(false);
        _ = await TryOptionalAsync(LoginApis.GetServerInfoAsync(http, material.Imei, ct), ct).ConfigureAwait(false);

        string uid = ReadUid(loginData) ?? material.Uid;
        string secretKey = ReadNodeString(loginData?["zpw_enk"]) ?? material.SecretKey;
        string[] wsUrls = ExtractWsUrls(loginData);
        IReadOnlyDictionary<string, string[]> svcMap = ExtractServiceMap(loginData);
        string updatedCookiesJson = cookies.ToJson();

        ZaloSessionMaterial updatedMaterial = material with
        {
            SecretKey = secretKey,
            Uid = uid,
            CookiesJson = updatedCookiesJson,
        };
        CookieStore.BindMaterial(updatedMaterial, cookies);

        if (ZaloDiagnosticsEvents.Source.IsEnabled(ZaloDiagnosticsEvents.Auth.SessionLoaded))
        {
            ZaloDiagnosticsEvents.Write(ZaloDiagnosticsEvents.Auth.SessionLoaded, new { AuthenticatedUid = uid, HasProxy = proxy != null });
        }

        return new ZaloSession(
            updatedMaterial,
            uid, wsUrls, svcMap,
            PingIntervalMs: 20_000,
            Proxy: proxy);
    }

    internal static string BuildWsUrl(string baseUrl)
    {
        string normalized = baseUrl;
        if (!baseUrl.Contains('?', StringComparison.Ordinal) && Uri.TryCreate(baseUrl, UriKind.Absolute, out Uri? uri) && uri.AbsolutePath == "/")
        {
            normalized = baseUrl.EndsWith('/') ? baseUrl : baseUrl + "/";
        }
        string sep = normalized.Contains('?', StringComparison.Ordinal) ? "&" : "?";
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        return $"{normalized}{sep}zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}&t={now}";
    }

    /// <summary>
    /// Gets or sets how long the server may send nothing before a listener started afterwards counts its connection as
    /// lost and ends as disconnected; see <see cref="ZaloWsListener.SilenceTimeout"/>. <see cref="TimeSpan.Zero"/>
    /// disables it.
    /// </summary>
    public TimeSpan SilenceTimeout { get; set; } = TimeSpan.FromMinutes(3);

    /// <summary>Starts WebSocket listener.</summary>
    public Task StartListenerAsync(ZaloSession session, CancellationToken ct)
        => this.StartListenerAsync(session, 0, ct);

    internal Task StartListenerAsync(ZaloSession session, int endpointIndex, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(session);

        if (session.WsUrls is not { Length: > 0 })
        {
            throw new ZaloApiException("No WebSocket URLs in session");
        }
        ZaloWsListener listener = new(
            session,
            msg => this.MessageReceived?.Invoke(this, msg),
            status => this.StatusChanged?.Invoke(this, status))
        {
            SilenceTimeout = this.SilenceTimeout,
            OnFriendEvent = friendEvent => this.FriendEventReceived?.Invoke(this, friendEvent),
            OnGroupEvent = groupEvent => this.GroupEventReceived?.Invoke(this, groupEvent),
            OnMessageUndone = undoEvent => this.MessageUndone?.Invoke(this, undoEvent),
            OnReactionEvent = reactionEvent => this.ReactionReceived?.Invoke(this, reactionEvent),
            OnTypingEvent = typingEvent => this.TypingReceived?.Invoke(this, typingEvent),
            OnReceiptEvent = receiptEvent => this.ReceiptReceived?.Invoke(this, receiptEvent),
            OnConversationSyncEvent = syncEvent => this.ConversationSyncReceived?.Invoke(this, syncEvent),
            OnSyncEvent = syncCtrl => this.SyncEventReceived?.Invoke(this, syncCtrl),
            OnVoipEvent = voipEvt => this.VoipEventReceived?.Invoke(this, voipEvt),
        };

        _activeListener = listener;
        string rawWsUrl = session.WsUrls[Math.Abs(endpointIndex) % session.WsUrls.Length];
        string wsUrl = BuildWsUrl(rawWsUrl);
        return listener.RunAsync(wsUrl, ct).ContinueWith(
            t =>
            {
                _ = System.Threading.Interlocked.CompareExchange(ref _activeListener, null, listener);
                return t.GetAwaiter().GetResult();
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }



    /// <summary>Retrieves one page of the user's Zalo friend list. Call again with an increasing <paramref name="page"/> to fetch more.</summary>
    public static async Task<IReadOnlyList<ZaloFriendInfo>> GetAllFriendsAsync(
        ZaloSession session, int count = 200, int page = 1, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentOutOfRangeException.ThrowIfLessThan(page, 1);

        using ZaloHttpClient http = CreateHttpForSession(session);
        return await FriendApis.GetAllFriendsAsync(http, session, count, page, ct).ConfigureAwait(false);
    }


    /// <summary>Runs WebSocket listener with automatic exponential backoff reconnects and optional proxy routing.</summary>
    public async Task RunWithReconnectAsync(
        ZaloSessionMaterial material,
        System.Net.IWebProxy? proxy = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(material);

        TimeSpan backoff = TimeSpan.FromSeconds(2);
        const int maxBackoffSec = 60;
        int endpointIndex = 0;

        while (!ct.IsCancellationRequested)
        {
            ZaloSession session;
            try
            {
                session = await LoginWithSessionAsync(material, ct, proxy ?? _proxy).ConfigureAwait(false);
            }
            catch (ZaloApiException ex) when (IsAuthError(ex))
            {
                if (ZaloDiagnosticsEvents.Source.IsEnabled(ZaloDiagnosticsEvents.Auth.SessionExpired))
                {
                    ZaloDiagnosticsEvents.Write(ZaloDiagnosticsEvents.Auth.SessionExpired, new { ReconnectAuthError = ex.Message });
                }
                this.StatusChanged?.Invoke(this, new ZaloSessionStatusChanged(material.Uid, ZaloConnectionStatus.SessionExpired, "Session authentication failed."));
                return;
            }
            catch (OperationCanceledException) { return; }

            this.StatusChanged?.Invoke(this, new ZaloSessionStatusChanged(session.Uid, ZaloConnectionStatus.Reconnecting));

            bool disconnected = false;
            bool isDuplicate = false;
            bool isExpired = false;

            void OnStatus(object? _, ZaloSessionStatusChanged e)
            {
                if (e.Status == ZaloConnectionStatus.DuplicateConnection)
                {
                    isDuplicate = true;
                }
                if (e.Status == ZaloConnectionStatus.SessionExpired)
                {
                    isExpired = true;
                }
                if (e.Status == ZaloConnectionStatus.Disconnected)
                {
                    disconnected = true;
                }
            }
            this.StatusChanged += OnStatus;
            try
            {
                await this.StartListenerAsync(session, endpointIndex++, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { return; }
            finally { this.StatusChanged -= OnStatus; }

            if (isDuplicate || isExpired || ct.IsCancellationRequested)
            {
                return;
            }
            if (!disconnected)
            {
                return;
            }

            this.StatusChanged?.Invoke(this, new ZaloSessionStatusChanged(material.Uid, ZaloConnectionStatus.Reconnecting));
            try
            {
                TimeSpan jitter = TimeSpan.FromMilliseconds(Random.Shared.Next(100, 1500));
                await Task.Delay(backoff + jitter, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { return; }

            backoff = TimeSpan.FromSeconds(Math.Min(backoff.TotalSeconds * 2, maxBackoffSec));
        }
    }

    private static bool IsAuthError(ZaloApiException ex)
        => ex.Code is 4 or 2 or 102 or 600 or -101 or -102;

    private static string? ReadNodeString(JsonNode? node)
    {
        if (node is not JsonValue val)
        {
            return null;
        }
        if (val.TryGetValue(out string? s))
        {
            return s;
        }
        if (val.GetValueKind() == System.Text.Json.JsonValueKind.Number)
        {
            return val.ToString();
        }
        return null;
    }

    private static string? ReadUid(JsonNode? node)
    {
        if (node is null)
        {
            return null;
        }
        string? candidate = ReadNodeString(node["uid"])
                         ?? ReadNodeString(node["userId"])
                         ?? ReadNodeString(node["account"]?["userId"])
                         ?? ReadNodeString(node["account"]?["uid"])
                         ?? ReadNodeString(node["dkey"])
                         ?? ReadNodeString(node["send2me_id"]);
        return string.IsNullOrWhiteSpace(candidate) ? null : candidate.Trim();
    }

    private static string[] ExtractWsUrls(JsonNode? loginData)
    {
        JsonNode? wsNode = loginData?["zpw_ws"];
        return wsNode is JsonArray arr
            ? [.. arr.Select(n => n?.GetValue<string>() ?? "").Where(s => s.Length > 0)]
            : wsNode?.GetValue<string>() is { Length: > 0 } single ? [single] : [];
    }

    private static IReadOnlyDictionary<string, string[]> ExtractServiceMap(JsonNode? loginData)
    {
        JsonNode? mapNode = loginData?["zpw_service_map_v3"] ?? loginData?["zpw_service_map_new"];
        if (mapNode is not JsonObject obj)
        {
            return new Dictionary<string, string[]>();
        }
        Dictionary<string, string[]> result = [];
        foreach (KeyValuePair<string, JsonNode?> kvp in obj)
        {
            if (kvp.Value is JsonArray arr)
            {
                string[] hosts = [.. arr.Select(ReadNodeString).Where(static s => !string.IsNullOrWhiteSpace(s)).Select(static s => s!)];
                if (hosts.Length > 0)
                {
                    result[kvp.Key] = hosts;
                }
            }
            else if (ReadNodeString(kvp.Value) is { Length: > 0 } singleHost)
            {
                result[kvp.Key] = [singleHost];
            }
        }
        return result;
    }

    private static ZaloHttpClient CreateHttpForSession(ZaloSession session, ZaloPrivacyOptions? privacy = null)
        => new(session.Material.UserAgent, CookieStore.ForMaterial(session.Material), session.Proxy)
        {
            PrivacyOptions = privacy ?? new ZaloPrivacyOptions()
        };

    private void RemoveQrSession(Guid sessionId)
    {
        lock (_lock)
        {
            if (_qrSessions.TryGetValue(sessionId, out QrSession? s))
            {
                s.Dispose();
                _ = _qrSessions.Remove(sessionId);
            }
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        lock (_lock)
        {
            foreach (QrSession s in _qrSessions.Values)
            {
                s.Dispose();
            }
            _qrSessions.Clear();
        }
    }

    /// <inheritdoc/>
    public ZaloPrivacyOptions PrivacyOptions { get; set; } = new();

    /// <inheritdoc/>
    public async Task<ZaloSessionMaterial> LoginByPasswordAsync(
        string phone, string password, string isoCountryCode = "VN", string? imei = null, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(phone);
        ArgumentException.ThrowIfNullOrWhiteSpace(password);

        string effectiveImei = string.IsNullOrWhiteSpace(imei) ? $"{Guid.NewGuid():N}-8668" : imei.Trim();
        string ua = ZaloConstants.Protocol.DefaultUserAgent;
        using ZaloHttpClient http = new(ua, proxy: _proxy);
        JsonNode? loginData = await LoginApis.LoginByPasswordAsync(http, phone, password, effectiveImei, isoCountryCode, "vi", ct).ConfigureAwait(false);

        string uid = loginData?["uid"]?.ToString()
                  ?? loginData?["userId"]?.ToString()
                  ?? loginData?["account"]?["uid"]?.ToString()
                  ?? loginData?["account"]?["userId"]?.ToString()
                  ?? string.Empty;
        string secretKey = loginData?["zpw_enk"]?.ToString() ?? string.Empty;
        string? zpwSek = loginData?["zpw_sek"]?.ToString() ?? loginData?["account"]?["zpw_sek"]?.ToString();

        if (!string.IsNullOrEmpty(zpwSek))
        {
            http.Cookies.AddCookies("https://chat.zalo.me", [$"zpw_sek={zpwSek}; Domain=.zalo.me; Path=/"]);
        }

        if (string.IsNullOrEmpty(secretKey) || string.IsNullOrEmpty(uid))
        {
            JsonNode? info = await LoginApis.GetLoginInfoAsync(http, effectiveImei, "vi", string.Empty, ct).ConfigureAwait(false);
            if (string.IsNullOrEmpty(uid))
            {
                uid = info?["uid"]?.ToString() ?? info?["userId"]?.ToString() ?? string.Empty;
            }
            if (string.IsNullOrEmpty(secretKey))
            {
                secretKey = info?["zpw_enk"]?.ToString() ?? string.Empty;
            }
        }

        return new ZaloSessionMaterial(
            CookiesJson: http.Cookies.ToJson(),
            SecretKey: secretKey,
            Imei: effectiveImei,
            Uid: uid,
            UserAgent: ua,
            Language: "vi");
    }

    /// <inheritdoc/>
    public Task SendTypingAsync(ZaloSession session, string threadId, ZaloThreadType threadType, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => MessageApis.SendTypingAsync(http, session, threadId, threadType, token), ct);

    /// <inheritdoc/>
    public Task SendSeenV2Async(ZaloSession session, string threadId, ZaloThreadType threadType, string lastMsgId, CancellationToken ct = default)
        => this.ExecuteWithHttpAsync(session, (http, token) => MessageApis.SendSeenV2Async(http, session, threadId, threadType, lastMsgId, token), ct);

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ZaloHistoryMessage>> GetLastMessagesAsync(ZaloSession session, string[]? threadIds = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        using ZaloHttpClient http = CreateHttpForSession(session, this.PrivacyOptions);
        return await MessageApis.GetLastMessagesAsync(http, session, threadIds, ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ZaloHistoryMessage>> GetCloudMessagesAsync(ZaloSession session, string convId, string globalMsgId = "0", bool isOld = false, int count = 50, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        using ZaloHttpClient http = CreateHttpForSession(session, this.PrivacyOptions);
        return await MessageApis.GetCloudMessagesAsync(http, session, convId, globalMsgId, isOld, count, ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<string> SendSyncV2RequestAsync(ZaloSyncV2RequestOptions options, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.SyncId);

        ZaloWsListener listener = _activeListener ?? throw new ZaloApiException("WebSocket listener is not active.");
        JsonArray queriesArr = new();
        if (options.Queries is { Count: > 0 })
        {
            if (options.Queries.Count >= 30)
            {
                throw new ZaloApiException("Sync V2 request cannot exceed 29 queries per request.");
            }
            foreach (ZaloSyncQuerySpec q in options.Queries)
            {
                queriesArr.Add((JsonNode?)new JsonObject
                {
                    ["partition"] = q.Partition,
                    ["from"] = q.FromTimestampMs,
                    ["to"] = q.ToTimestampMs,
                    ["limit"] = q.Limit,
                });
            }
        }
        else
        {
            queriesArr.Add((JsonNode?)new JsonObject
            {
                ["partition"] = "",
                ["from"] = 0L,
                ["to"] = 9_007_199_254_740_991L,
                ["limit"] = 2_147_483_647L,
            });
        }

        JsonObject payload = new()
        {
            ["syncId"] = options.SyncId,
            ["syncType"] = 0,
            ["ek"] = options.EphemeralPublicKeyBase64,
            ["ik"] = options.IdentityPublicKeyBase64,
            ["toDevice"] = 0,
            ["tempKey"] = options.TempKey ?? "",
            ["deviceName"] = string.IsNullOrWhiteSpace(options.DeviceName) ? "Chrome - Windows" : options.DeviceName,
            ["req"] = new JsonObject
            {
                ["type"] = string.IsNullOrWhiteSpace(options.RequestType) ? "conversation" : options.RequestType,
                ["priority"] = options.Priority,
                ["queries"] = queriesArr,
                ["batchSize"] = options.BatchSize > 0 ? options.BatchSize : 2000,
            },
            ["ver"] = 1,
            ["ussidx"] = options.SequenceIndex,
        };

        JsonNode? ack = await listener.SendRequestAsync(590, 0, payload, timeout, ct).ConfigureAwait(false);
        int ackCode = ack?["error_code"]?.GetValue<int>() ?? ack?["data"]?["err"]?.GetValue<int>() ?? 0;
        if (ackCode != 0)
        {
            throw new ZaloApiException(ack?["error_message"]?.ToString() ?? $"Sync V2 request rejected ({ackCode})", ackCode);
        }
        return ack?.ToJsonString() ?? "{}";
    }

    /// <inheritdoc/>
    public async Task DisposeSyncV2SessionAsync(string syncId, int reason = 1, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(syncId);
        ZaloWsListener listener = _activeListener ?? throw new ZaloApiException("WebSocket listener is not active.");
        JsonObject payload = new()
        {
            ["syncId"] = syncId,
            ["toDevice"] = 0,
            ["reason"] = reason,
        };
        _ = await listener.SendRequestAsync(591, 0, payload, TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task WakeSyncV2SessionAsync(string syncId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(syncId);
        ZaloWsListener listener = _activeListener ?? throw new ZaloApiException("WebSocket listener is not active.");
        JsonObject payload = new()
        {
            ["syncId"] = syncId,
            ["toDevice"] = 0,
        };
        _ = await listener.SendRequestAsync(592, 0, payload, TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
    }

    private sealed class QrSession : IDisposable
    {
        public ZaloHttpClient Http { get; }
        public string LoginVersion { get; }
        public string Code { get; }
        public string Imei { get; }
        public string UserAgent { get; }
        public DateTimeOffset ExpiresAt { get; set; }

        public ZaloLoginState CurrentState { get; set; }
        public ZaloSessionMaterial? Material { get; set; }
        public CancellationTokenSource Cts { get; }

        /// <summary>Deadline for the confirm step, extended past <see cref="ExpiresAt"/> once the QR is scanned.</summary>
        public DateTimeOffset ConfirmExpiresAt { get; set; }

        public QrSession(ZaloHttpClient http, string loginVersion, string code, string imageBase64, string imei, string userAgent, DateTimeOffset expiresAt, Guid sessionId)
        {
            this.Http = http;
            this.LoginVersion = loginVersion;
            this.Code = code;
            this.Imei = imei;
            this.UserAgent = userAgent;
            this.ExpiresAt = expiresAt;
            this.ConfirmExpiresAt = expiresAt;
            this.CurrentState = new ZaloLoginState(sessionId, ZaloLoginStatus.Pending, QrImageBase64: imageBase64, QrCode: code);
            this.Cts = new CancellationTokenSource();
        }

        public void Dispose()
        {
            this.Cts.Cancel();
            this.Cts.Dispose();
            this.Http.Dispose();
        }
    }

    private async Task ExecuteWithHttpAsync(
        ZaloSession session,
        Func<ZaloHttpClient, CancellationToken, Task> action,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(session);
        using ZaloHttpClient http = CreateHttpForSession(session, this.PrivacyOptions);
        await action(http, ct).ConfigureAwait(false);
    }

    private async Task<T> ExecuteWithHttpAsync<T>(
        ZaloSession session,
        Func<ZaloHttpClient, CancellationToken, Task<T>> action,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(session);
        using ZaloHttpClient http = CreateHttpForSession(session, this.PrivacyOptions);
        return await action(http, ct).ConfigureAwait(false);
    }
}
