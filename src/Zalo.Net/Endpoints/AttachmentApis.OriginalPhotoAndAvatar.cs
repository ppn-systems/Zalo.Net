// Copyright (c) 2026 PPN Corporation. All rights reserved.
// Licensed under the Apache License, Version 2.0.

using System;
using System.Globalization;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Zalo.Net.Auth;
using Zalo.Net.Contracts;
using Zalo.Net.Contracts.Exceptions;
using Zalo.Net.Cryptography;

namespace Zalo.Net.Endpoints;

public static partial class AttachmentApis
{
    /// <summary>
    /// Uploads an uncompressed HD photo in 512 KB chunks via <c>/api/*/photo_original/upload</c> and commits via <c>/api/*/photo_original/send</c>.
    /// </summary>
    public static async Task<ZaloSendResult> SendOriginalPhotoAsync(
        ZaloHttpClient http,
        ZaloSession session,
        string threadId,
        ZaloThreadType threadType,
        byte[] imageBytes,
        string fileName,
        string? caption = null,
        ZaloMediaAlbumLayout? albumLayout = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(threadId);
        ArgumentNullException.ThrowIfNull(imageBytes);
        if (imageBytes.Length == 0)
        {
            throw new ZaloApiException("Image payload cannot be empty");
        }

        string safeFileName = string.IsNullOrWhiteSpace(fileName) ? "photo.jpg" : fileName.Trim();
        bool isGroup = threadType == ZaloThreadType.Group;
        string cleanTarget = isGroup ? EndpointSupport.CleanGroupId(threadId) : threadId.Trim();

        string fileHost = EndpointSupport.GetHost(session, "file", DefaultFileHost);
        long clientId = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        string clientIdStr = clientId.ToString(CultureInfo.InvariantCulture);
        int targetType = isGroup ? 11 : 2;
        int totalSize = imageBytes.Length;
        int totalChunks = Math.Max(1, (totalSize + ChunkSize - 1) / ChunkSize);
        string mime = GetImageContentType(safeFileName);
        (int width, int height) = ImageDimensionProbe.Probe(imageBytes);

        string uploadEp = isGroup ? "/api/group/photo_original/upload" : "/api/message/photo_original/upload";
        JsonNode? lastData = null;

        for (int chunkIdx = 1; chunkIdx <= totalChunks; chunkIdx++)
        {
            int offset = (chunkIdx - 1) * ChunkSize;
            int len = Math.Min(ChunkSize, totalSize - offset);
            byte[] slice = new byte[len];
            Buffer.BlockCopy(imageBytes, offset, slice, 0, len);

            JsonObject chunkParams = new()
            {
                ["totalChunk"] = totalChunks,
                ["fileName"] = safeFileName,
                ["clientId"] = clientId,
                ["totalSize"] = totalSize,
                ["imei"] = session.Material.Imei,
                ["isE2EE"] = 0,
                ["jxl"] = 0,
                ["chunkId"] = chunkIdx,
            };
            if (isGroup)
            {
                chunkParams["grid"] = cleanTarget;
            }
            else
            {
                chunkParams["toid"] = cleanTarget;
            }

            string enc = Uri.EscapeDataString(ZaloCipher.EncodeAes(session.Material.SecretKey, chunkParams.ToJsonString()));
            string upPath = $"{EndpointSupport.MakePathAndQuery(uploadEp)}&params={enc}&type={targetType}";

            using HttpResponseMessage upResp = await http.RequestWithFailoverAsync(
                "file",
                fileHost,
                upPath,
                HttpMethod.Post,
                () =>
                {
                    MultipartFormDataContent form = new();
                    ByteArrayContent fileContent = new(slice);
                    fileContent.Headers.ContentType = new MediaTypeHeaderValue(mime);
                    form.Add(fileContent, "chunkContent", safeFileName);
                    return form;
                },
                ct: ct).ConfigureAwait(false);

            JsonNode? upJson = await ZaloHttpClient.ReadJsonAsync(upResp, ct).ConfigureAwait(false);
            JsonNode? unwrapped = EndpointSupport.UnwrapDecrypt(upJson, session.Material.SecretKey);
            lastData = unwrapped?["data"] ?? unwrapped ?? upJson?["data"] ?? upJson;
        }

        string? photoId = GetPropString(lastData, "photoId") ?? GetPropString(lastData, "clientFileId");
        string normalUrl = GetPropString(lastData, "normalUrl") ?? GetPropString(lastData, "hdUrl") ?? GetPropString(lastData, "oriUrl") ?? GetPropString(lastData, "url") ?? "";
        string hdUrl = GetPropString(lastData, "hdUrl") ?? normalUrl;
        string oriUrl = GetPropString(lastData, "oriUrl") ?? hdUrl;
        string thumbUrl = GetPropString(lastData, "thumbUrl") ?? normalUrl;

        if (!string.IsNullOrEmpty(photoId) && !string.IsNullOrEmpty(normalUrl))
        {
            string sendEp = isGroup ? "/api/group/photo_original/send" : "/api/message/photo_original/send";
            JsonObject sendObj = new()
            {
                ["photoId"] = long.TryParse(photoId, NumberStyles.Integer, CultureInfo.InvariantCulture, out long pidNum) ? pidNum : photoId,
                ["clientId"] = clientId,
                ["desc"] = caption ?? "",
                ["width"] = width,
                ["height"] = height,
                ["rawUrl"] = normalUrl,
                ["hdUrl"] = hdUrl,
                ["thumbUrl"] = thumbUrl,
                ["oriUrl"] = oriUrl,
                ["normalUrl"] = normalUrl,
                ["hdSize"] = totalSize,
                ["isHD"] = 1,
                ["hd"] = 1,
                ["isOriginal"] = 1,
                ["zsource"] = -1,
                ["jcp"] = "{\"convertible\":true}",
                ["imei"] = session.Material.Imei,
            };

            if (albumLayout is not null)
            {
                sendObj["groupLayoutId"] = albumLayout.LayoutId;
                sendObj["isGroupLayout"] = 1;
                sendObj["idInGroup"] = albumLayout.Index;
                sendObj["totalItemInGroup"] = albumLayout.Total;
                sendObj["extMsgProp"] = new JsonObject
                {
                    ["groupMediaMsg"] = new JsonObject { ["groupLayoutId"] = albumLayout.LayoutId },
                }.ToJsonString();
            }

            if (isGroup)
            {
                sendObj["grid"] = cleanTarget;
                sendObj["visibility"] = 0;
            }
            else
            {
                sendObj["toid"] = cleanTarget;
            }

            string encSend = ZaloCipher.EncodeAes(session.Material.SecretKey, sendObj.ToJsonString());
            string sendPath = EndpointSupport.MakePathAndQuery(sendEp);

            using HttpResponseMessage sendResp = await http.RequestWithFailoverAsync(
                "file",
                fileHost,
                sendPath,
                HttpMethod.Post,
                () => EndpointSupport.CreateParamsForm(encSend),
                ct: ct).ConfigureAwait(false);

            JsonNode? sendJson = await ZaloHttpClient.ReadJsonAsync(sendResp, ct).ConfigureAwait(false);
            JsonNode? sendRoot = EndpointSupport.UnwrapDecrypt(sendJson, session.Material.SecretKey);
            EndpointSupport.EnsureSuccess(sendRoot, sendJson, "SendOriginalPhoto");

            JsonNode? sendData = sendRoot?["data"] ?? sendRoot ?? sendJson?["data"] ?? sendJson;
            string msgId = GetPropString(sendData, "msgId") ?? GetPropString(sendData, "message_id") ?? clientIdStr;
            return new ZaloSendResult(msgId, clientIdStr);
        }

        // Fallback to single-shot photo upload if photo_original upload did not yield URLs.
        return await SendImageAttachmentAsync(http, session, threadId, threadType, imageBytes, safeFileName, caption, ct).ConfigureAwait(false);
    }

    /// <summary>Changes the authenticated account's avatar (<c>POST /api/profile/upavatar</c>).</summary>
    public static Task ChangeAccountAvatarAsync(
        ZaloHttpClient http,
        ZaloSession session,
        byte[] imageBytes,
        string fileName = "avatar.jpg",
        int width = 0,
        int height = 0,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(imageBytes);

        (int probedW, int probedH) = ImageDimensionProbe.Probe(imageBytes);
        int w = width > 0 ? width : probedW;
        int h = height > 0 ? height : probedH;
        string clientId = $"{session.Uid}{DateTimeOffset.Now:HH:mm dd/MM/yyyy}";

        JsonObject metaData = new()
        {
            ["origin"] = new JsonObject { ["width"] = w, ["height"] = h },
            ["processed"] = new JsonObject { ["width"] = w, ["height"] = h, ["size"] = imageBytes.Length },
        };
        JsonObject payload = new()
        {
            ["avatarSize"] = 120,
            ["clientId"] = clientId,
            ["language"] = session.Material.Language,
            ["metaData"] = metaData.ToJsonString(),
        };

        return UploadAvatarAsync(http, session, "/api/profile/upavatar", payload, imageBytes, fileName, "ChangeAccountAvatar", ct);
    }

    /// <summary>Changes a group's avatar (<c>POST /api/group/upavatar</c>).</summary>
    public static Task ChangeGroupAvatarAsync(
        ZaloHttpClient http,
        ZaloSession session,
        string groupId,
        byte[] imageBytes,
        string fileName = "avatar.jpg",
        int width = 0,
        int height = 0,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(groupId);
        ArgumentNullException.ThrowIfNull(imageBytes);

        (int probedW, int probedH) = ImageDimensionProbe.Probe(imageBytes);
        int w = width > 0 ? width : probedW;
        int h = height > 0 ? height : probedH;
        string cleanGid = groupId.Trim();
        string clientId = $"g{cleanGid}{DateTimeOffset.Now:HH:mm dd/MM/yyyy}";

        JsonObject payload = new()
        {
            ["grid"] = cleanGid,
            ["avatarSize"] = 120,
            ["clientId"] = clientId,
            ["imei"] = session.Material.Imei,
            ["originWidth"] = w,
            ["originHeight"] = h,
        };

        return UploadAvatarAsync(http, session, "/api/group/upavatar", payload, imageBytes, fileName, "ChangeGroupAvatar", ct);
    }

    private static async Task UploadAvatarAsync(
        ZaloHttpClient http,
        ZaloSession session,
        string endpointPath,
        JsonObject payload,
        byte[] imageBytes,
        string fileName,
        string operationName,
        CancellationToken ct)
    {
        string fileHost = EndpointSupport.GetHost(session, "file", DefaultFileHost);
        string path = EndpointSupport.MakeEncryptedGetPath(endpointPath, session.Material.SecretKey, payload.ToJsonString());
        string safeName = string.IsNullOrWhiteSpace(fileName) ? "blob" : fileName;

        using HttpResponseMessage resp = await http.RequestWithFailoverAsync(
            "file",
            fileHost,
            path,
            HttpMethod.Post,
            () =>
            {
                MultipartFormDataContent form = new();
                ByteArrayContent content = new(imageBytes);
                content.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
                form.Add(content, "fileContent", safeName);
                return form;
            },
            ct: ct).ConfigureAwait(false);

        JsonNode? json = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);
        JsonNode? root = EndpointSupport.UnwrapDecrypt(json, session.Material.SecretKey);
        EndpointSupport.EnsureSuccess(root, json, operationName);
    }
}
