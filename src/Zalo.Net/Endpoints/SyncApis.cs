// Copyright (c) 2026 PPN Corporation. All rights reserved.
// Licensed under the Apache License, Version 2.0.

using System;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Zalo.Net.Auth;
using Zalo.Net.Contracts;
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

        string fileHost = EndpointSupport.GetHost(session, "file", ZaloConstants.Hosts.File);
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
        string getPath = $"{EndpointSupport.MakePathAndQuery("/api/message/pull_mobile_msg")}&params={Uri.EscapeDataString(enc)}";

        using HttpResponseMessage getResp = await http.RequestWithFailoverAsync("file", fileHost, getPath, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? getJson = await ZaloHttpClient.ReadJsonAsync(getResp, ct).ConfigureAwait(false);
        JsonNode? getRoot = EndpointSupport.UnwrapDecrypt(getJson, session.Material.SecretKey);
        int getErr = EndpointSupport.ReadInt(getRoot?["error_code"], EndpointSupport.ReadInt(getJson?["error_code"], -1));
        if (getErr == 0)
        {
            return (getRoot ?? getJson)?.ToJsonString() ?? "{}";
        }

        string postPath = EndpointSupport.MakePathAndQuery("/api/message/pull_mobile_msg");
        using HttpResponseMessage postResp = await http.RequestWithFailoverAsync(
            "file",
            fileHost,
            postPath,
            HttpMethod.Post,
            () => EndpointSupport.CreateParamsForm(enc),
            ct: ct).ConfigureAwait(false);

        JsonNode? postJson = await ZaloHttpClient.ReadJsonAsync(postResp, ct).ConfigureAwait(false);
        JsonNode? postRoot = EndpointSupport.UnwrapDecrypt(postJson, session.Material.SecretKey);
        EndpointSupport.EnsureSuccess(postRoot, postJson, "RequestMessageSync");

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

        string fileHost = EndpointSupport.GetHost(session, "file", ZaloConstants.Hosts.File);
        JsonObject payload = new()
        {
            ["pc_name"] = string.IsNullOrWhiteSpace(deviceName) ? "Web" : deviceName.Trim(),
            ["public_key"] = publicKey ?? "",
            ["imei"] = session.Material.Imei,
        };

        string path = EndpointSupport.MakeEncryptedGetPath("/api/message/cancel_pull_mobile_msg", session.Material.SecretKey, payload.ToJsonString());

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync("file", fileHost, path, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? json = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? root = EndpointSupport.UnwrapDecrypt(json, session.Material.SecretKey);
        EndpointSupport.EnsureSuccess(root, json, "CancelMessageSync");
    }

    public static async Task DeleteMobileSyncSnapshotAsync(
        ZaloHttpClient http,
        ZaloSession session,
        string publicKey,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);

        string fileHost = EndpointSupport.GetHost(session, "file", ZaloConstants.Hosts.File);
        JsonObject payload = new()
        {
            ["public_key"] = publicKey ?? "",
            ["imei"] = session.Material.Imei,
        };

        string path = EndpointSupport.MakeEncryptedGetPath("/api/message/delete_snapshot_mobile_msg", session.Material.SecretKey, payload.ToJsonString());

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync("file", fileHost, path, HttpMethod.Get, ct: ct).ConfigureAwait(false);
        JsonNode? json = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? root = EndpointSupport.UnwrapDecrypt(json, session.Material.SecretKey);
        EndpointSupport.EnsureSuccess(root, json, "DeleteMessageSyncSnapshot");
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

        string authHost = EndpointSupport.GetHost(session, "auth", ZaloConstants.Hosts.AuthLogin);
        JsonObject payload = new()
        {
            ["syncId"] = syncId.Trim(),
            ["confirmed"] = confirmed ? 1 : 0,
            ["imei"] = session.Material.Imei,
        };

        string enc = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
        string path = EndpointSupport.MakePathAndQuery("/api/syncmsg/confirm");

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync(
            "auth",
            authHost,
            path,
            HttpMethod.Post,
            () => EndpointSupport.CreateParamsForm(enc),
            ct: ct).ConfigureAwait(false);

        JsonNode? json = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? root = EndpointSupport.UnwrapDecrypt(json, session.Material.SecretKey);
        EndpointSupport.EnsureSuccess(root, json, "ConfirmMessageSync");
    }
}
