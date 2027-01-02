// Copyright (c) 2026 PPN Corporation. All rights reserved.
// Licensed under the Apache License, Version 2.0.

using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Zalo.Net.Auth;
using Zalo.Net.Contracts;
using Zalo.Net.Contracts.Exceptions;
using Zalo.Net.Cryptography;

namespace Zalo.Net.Endpoints;

/// <summary>
/// Endpoint helpers for mobile-to-Web/PC message history sync (<c>pull_mobile_msg</c>, <c>syncmsg/confirm</c>).
/// </summary>
internal static class SyncApis
{
    public static async Task<string> RequestMobileMessageSyncAsync(
        ZaloHttpClient http,
        ZaloSession session,
        string publicKey,
        string tempKey,
        string deviceName,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);

        string fileHost = session.GetServiceUrl("file") ?? ZaloConstants.Hosts.File;
        JsonObject payload = new()
        {
            ["pc_name"] = string.IsNullOrWhiteSpace(deviceName) ? "Web" : deviceName.Trim(),
            ["public_key"] = publicKey ?? "",
            ["from_seq_id"] = 0,
            ["is_retry"] = 0,
            ["min_seq_id"] = 0,
            ["temp_key"] = tempKey ?? "",
            ["imei"] = session.Material.Imei,
        };

        string enc = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
        string getPath = $"/api/message/pull_mobile_msg?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}&params={Uri.EscapeDataString(enc)}";

        using HttpResponseMessage getResp = await http.RequestWithFailoverAsync("file", fileHost, getPath, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? getJson = await ZaloHttpClient.ReadJsonAsync(getResp, ct).ConfigureAwait(false);
        JsonNode? getRoot = StickerApis.UnwrapDecrypt(getJson, session.Material.SecretKey);
        int getErr = getRoot?["error_code"]?.GetValue<int>() ?? getJson?["error_code"]?.GetValue<int>() ?? -1;
        if (getErr == 0)
        {
            return (getRoot ?? getJson)?.ToJsonString() ?? "{}";
        }

        string postPath = $"/api/message/pull_mobile_msg?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}";
        using HttpResponseMessage postResp = await http.RequestWithFailoverAsync(
            "file",
            fileHost,
            postPath,
            HttpMethod.Post,
            () => new FormUrlEncodedContent([new KeyValuePair<string, string>("params", enc)]),
            ct: ct).ConfigureAwait(false);

        JsonNode? postJson = await ZaloHttpClient.ReadJsonAsync(postResp, ct).ConfigureAwait(false);
        JsonNode? postRoot = StickerApis.UnwrapDecrypt(postJson, session.Material.SecretKey);
        int postErr = postRoot?["error_code"]?.GetValue<int>() ?? postJson?["error_code"]?.GetValue<int>() ?? 0;
        if (postErr != 0)
        {
            throw new ZaloApiException(
                postRoot?["error_message"]?.GetValue<string>() ?? postJson?["error_message"]?.GetValue<string>() ?? $"RequestMessageSync failed ({postErr})",
                postErr);
        }

        return (postRoot ?? postJson)?.ToJsonString() ?? "{}";
    }

    public static async Task CancelMobileMessageSyncAsync(
        ZaloHttpClient http,
        ZaloSession session,
        string publicKey,
        string deviceName,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);

        string fileHost = session.GetServiceUrl("file") ?? ZaloConstants.Hosts.File;
        JsonObject payload = new()
        {
            ["pc_name"] = string.IsNullOrWhiteSpace(deviceName) ? "Web" : deviceName.Trim(),
            ["public_key"] = publicKey ?? "",
            ["imei"] = session.Material.Imei,
        };

        string enc = Uri.EscapeDataString(ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString()));
        string path = $"/api/message/cancel_pull_mobile_msg?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}&params={enc}";

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync("file", fileHost, path, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? json = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? root = StickerApis.UnwrapDecrypt(json, session.Material.SecretKey);
        int err = root?["error_code"]?.GetValue<int>() ?? json?["error_code"]?.GetValue<int>() ?? 0;
        if (err != 0)
        {
            throw new ZaloApiException(root?["error_message"]?.GetValue<string>() ?? $"CancelMessageSync failed ({err})", err);
        }
    }

    public static async Task DeleteMobileSyncSnapshotAsync(
        ZaloHttpClient http,
        ZaloSession session,
        string publicKey,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);

        string fileHost = session.GetServiceUrl("file") ?? ZaloConstants.Hosts.File;
        JsonObject payload = new()
        {
            ["public_key"] = publicKey ?? "",
            ["imei"] = session.Material.Imei,
        };

        string enc = Uri.EscapeDataString(ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString()));
        string path = $"/api/message/delete_snapshot_mobile_msg?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}&params={enc}";

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync("file", fileHost, path, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? json = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? root = StickerApis.UnwrapDecrypt(json, session.Material.SecretKey);
        int err = root?["error_code"]?.GetValue<int>() ?? json?["error_code"]?.GetValue<int>() ?? 0;
        if (err != 0)
        {
            throw new ZaloApiException(root?["error_message"]?.GetValue<string>() ?? $"DeleteMessageSyncSnapshot failed ({err})", err);
        }
    }

    public static async Task ConfirmMessageSyncAsync(
        ZaloHttpClient http,
        ZaloSession session,
        string syncId,
        bool confirmed,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(syncId);

        string authHost = session.GetServiceUrl("auth") ?? ZaloConstants.Hosts.AuthLogin;
        JsonObject payload = new()
        {
            ["syncId"] = syncId.Trim(),
            ["confirmed"] = confirmed ? 1 : 0,
            ["imei"] = session.Material.Imei,
        };

        string enc = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
        string path = $"/api/syncmsg/confirm?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}";

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync(
            "auth",
            authHost,
            path,
            HttpMethod.Post,
            () => new FormUrlEncodedContent([new KeyValuePair<string, string>("params", enc)]),
            ct: ct).ConfigureAwait(false);

        JsonNode? json = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? root = StickerApis.UnwrapDecrypt(json, session.Material.SecretKey);
        int err = root?["error_code"]?.GetValue<int>() ?? json?["error_code"]?.GetValue<int>() ?? 0;
        if (err != 0)
        {
            throw new ZaloApiException(root?["error_message"]?.GetValue<string>() ?? $"ConfirmMessageSync failed ({err})", err);
        }
    }
}
