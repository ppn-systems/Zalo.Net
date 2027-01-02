// Copyright (c) 2026 PPN Corporation. All rights reserved.
// Licensed under the Apache License, Version 2.0.

using System;
using System.Collections.Generic;
using System.IO;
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

/// <summary>
/// Endpoint helpers for image attachment and document file upload and sending.
/// </summary>
public static class AttachmentApis
{
    private const int ChunkSize = 512 * 1024; // 512 KB limit per Zalo Server Protocol
    private const string DefaultFileHost = ZaloConstants.Hosts.File;

    private sealed record UploadResult(
        string PhotoId,
        string NormalUrl,
        string HdUrl,
        string ThumbUrl,
        string Checksum,
        int TotalSize);

    private static string GetHost(ZaloSession session, string serviceKey, string defaultHost)
    {
        if (session.ServiceMap.TryGetValue(serviceKey, out string[]? hosts) && hosts.Length > 0)
        {
            return hosts[0].StartsWith("http", StringComparison.OrdinalIgnoreCase) ? hosts[0] : $"https://{hosts[0]}";
        }
        return defaultHost;
    }

    private static string MakeUrl(string baseUrl, string path)
    {
        string baseClean = baseUrl.EndsWith('/') ? baseUrl[..^1] : baseUrl;
        string sep = path.Contains('?', StringComparison.Ordinal) ? "&" : "?";
        return $"{baseClean}{path}{sep}zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}";
    }

    private static string GetImageContentType(string fileName)
    {
        return Path.GetExtension(fileName).TrimStart('.').ToLowerInvariant() switch
        {
            "jpg" or "jpeg" => "image/jpeg",
            "webp" => "image/webp",
            "gif" => "image/gif",
            "bmp" => "image/bmp",
            _ => "image/png",
        };
    }

    private static bool IsImageExtension(string fileName)
    {
        string ext = Path.GetExtension(fileName).TrimStart('.').ToLowerInvariant();
        return ext is "jpg" or "jpeg" or "png" or "webp" or "gif" or "bmp";
    }

    private static string ComputeMd5Hex(byte[] bytes) => Hashing.Md5Hex(bytes);

    private static string? GetNodeString(JsonNode? node)
    {
        if (node is null)
        {
            return null;
        }
        if (node is JsonValue val)
        {
            return val.ToString();
        }
        return node.GetValue<string>();
    }

    private static string? GetPropString(JsonNode? node, string propName)
    {
        if (node is JsonObject obj && obj.TryGetPropertyValue(propName, out JsonNode? child))
        {
            return GetNodeString(child);
        }
        return null;
    }

    private static string? FindIdInJsonNode(JsonNode? node)
    {
        if (node is null)
        {
            return null;
        }
        if (node is JsonObject obj)
        {
            string[] preferredKeys = ["fileId", "photoId", "file_id", "photo_id", "clientFileId", "fId", "id"];
            foreach (string pk in preferredKeys)
            {
                if (obj.TryGetPropertyValue(pk, out JsonNode? child))
                {
                    string? s = GetNodeString(child);
                    if (!string.IsNullOrWhiteSpace(s) && s != "-1")
                    {
                        return s;
                    }
                }
            }

            foreach (KeyValuePair<string, JsonNode?> kvp in obj)
            {
                if (kvp.Key.EndsWith("id", StringComparison.OrdinalIgnoreCase))
                {
                    string? s = GetNodeString(kvp.Value);
                    if (!string.IsNullOrWhiteSpace(s) && s != "-1")
                    {
                        return s;
                    }
                }
            }
        }
        return null;
    }

    private static JsonNode? DecryptDataNode(ZaloSession session, JsonNode? node)
    {
        if (node is not JsonObject root)
        {
            return null;
        }

        if (!root.TryGetPropertyValue("data", out JsonNode? dataNode) || dataNode is null)
        {
            return root;
        }

        if (dataNode is JsonValue val)
        {
            string encStr = val.ToString();
            if (!string.IsNullOrWhiteSpace(encStr))
            {
                string? decrypted = ZaloCipher.DecodeAes(session.Material.SecretKey, encStr)
                                 ?? ZaloCipher.DecodeAesUtf8Key(session.Material.SecretKey, encStr);
                if (!string.IsNullOrWhiteSpace(decrypted))
                {
                    try
                    {
                        JsonNode? decodedJson = JsonNode.Parse(decrypted);
                        if (decodedJson is JsonObject obj)
                        {
                            if (obj.TryGetPropertyValue("data", out JsonNode? innerData) && innerData is JsonObject)
                            {
                                return innerData;
                            }
                            return obj;
                        }
                    }
                    catch
                    {
                        return root;
                    }
                }
            }
            return root;
        }

        return dataNode;
    }

    /// <summary>Uploads an image or document file attachment and sends an attachment message.</summary>
    public static async Task<ZaloSendResult> SendImageAttachmentAsync(
        ZaloHttpClient http, ZaloSession session,
        string threadId, ZaloThreadType threadType, byte[] fileBytes, string fileName, string? caption,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(fileBytes);

        bool isImage = IsImageExtension(fileName);
        if (!isImage && !string.IsNullOrWhiteSpace(caption))
        {
            _ = await MessageApis.SendTextAsync(http, session, threadId, threadType, caption, ct).ConfigureAwait(false);
        }

        UploadResult upload = await UploadFileAsync(http, session, threadId, threadType, fileBytes, fileName, ct).ConfigureAwait(false);
        return await SendFileMessageAsync(http, session, threadId, threadType, upload, fileName, caption ?? "", ct).ConfigureAwait(false);
    }

    private static async Task<UploadResult> UploadFileAsync(
        ZaloHttpClient http, ZaloSession session,
        string threadId, ZaloThreadType threadType, byte[] fileBytes, string fileName,
        CancellationToken ct)
    {
        string fileBaseUrl = GetHost(session, "file", DefaultFileHost);
        bool isGroup = threadType == ZaloThreadType.Group;
        bool isImage = IsImageExtension(fileName);

        string urlPath = isImage
            ? (isGroup ? "/api/group/photo_original/upload" : "/api/message/photo_original/upload")
            : (isGroup ? "/api/group/asyncfile/upload" : "/api/message/asyncfile/upload");
        string typeParam = isGroup ? "11" : "2";

        int totalSize = fileBytes.Length;
        string checksum = ComputeMd5Hex(fileBytes);

        int totalChunk = (int)Math.Ceiling((double)totalSize / ChunkSize);
        if (totalChunk == 0)
        {
            totalChunk = 1;
        }
        long clientId = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        string baseUrl = MakeUrl(fileBaseUrl, urlPath);
        string? photoId = null;
        string? normalUrl = null;
        string? hdUrl = null;
        string? thumbUrl = null;

        if (ZaloDiagnosticsEvents.Source.IsEnabled(ZaloDiagnosticsEvents.Internal.Debug))
        {
            ZaloDiagnosticsEvents.Write(ZaloDiagnosticsEvents.Internal.Debug, $"Uploading file '{fileName}' ({totalSize} bytes, {totalChunk} chunks of 512KB) -> Host: {fileBaseUrl}, Path: {urlPath}");
        }

        for (int i = 0; i < totalChunk; i++)
        {
            JsonObject dataParams = new()
            {
                ["totalChunk"] = totalChunk,
                ["fileName"] = fileName,
                ["clientId"] = clientId,
                ["totalSize"] = totalSize,
                ["imei"] = session.Material.Imei,
                ["isE2EE"] = 0,
                ["jxl"] = 0,
                ["chunkId"] = i + 1
            };

            if (isGroup)
            {
                dataParams["grid"] = UndoApis.CleanGroupId(threadId);
            }
            else
            {
                dataParams["toid"] = threadId;
            }

            string? encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, dataParams.ToJsonString());
            if (string.IsNullOrEmpty(encryptedParams))
            {
                throw new ZaloApiException("Failed to encrypt upload file payload");
            }

            int chunkLen = Math.Min(ChunkSize, totalSize - (i * ChunkSize));

            using MultipartFormDataContent content = new();
            using ByteArrayContent byteContent = new(fileBytes, i * ChunkSize, chunkLen);
            byteContent.Headers.ContentType = MediaTypeHeaderValue.Parse(isImage ? GetImageContentType(fileName) : "application/octet-stream");
            content.Add(byteContent, "chunkContent", fileName);

            string requestUrl = $"{baseUrl}&type={typeParam}&params={Uri.EscapeDataString(encryptedParams)}";
            using HttpResponseMessage resp = await http.RequestAsync(requestUrl, HttpMethod.Post, body: content, ct: ct).ConfigureAwait(false);
            JsonNode? json = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);

            int errorCode = -1;
            if (json is JsonObject jObj && jObj.TryGetPropertyValue("error_code", out JsonNode? errNode) && errNode is JsonValue errVal)
            {
                if (!errVal.TryGetValue(out errorCode))
                {
                    errorCode = -1;
                }
            }

            if (errorCode != 0)
            {
                string errMsg = GetPropString(json, "error_message") ?? "upload file failed";
                throw new ZaloApiException(errMsg, errorCode);
            }

            JsonNode? dataNode = DecryptDataNode(session, json);
            if (dataNode is JsonObject innerObj && innerObj.TryGetPropertyValue("error_code", out JsonNode? innerErrNode) && innerErrNode is JsonValue innerErrVal)
            {
                if (innerErrVal.TryGetValue(out int innerErr) && innerErr != 0)
                {
                    string errMsg = GetPropString(innerObj, "error_message") ?? "upload chunk failed";
                    throw new ZaloApiException(errMsg, innerErr);
                }
            }

            photoId = FindIdInJsonNode(dataNode)
                   ?? FindIdInJsonNode(json);

            normalUrl = GetPropString(dataNode, "normalUrl")
                     ?? GetPropString(dataNode, "fileUrl")
                     ?? GetPropString(dataNode, "url")
                     ?? GetPropString(dataNode, "downloadUrl")
                     ?? GetPropString(json, "normalUrl")
                     ?? GetPropString(json, "fileUrl")
                     ?? GetPropString(json, "url")
                     ?? "";

            hdUrl = GetPropString(dataNode, "hdUrl") ?? normalUrl;
            thumbUrl = GetPropString(dataNode, "thumbUrl") ?? normalUrl;
        }

        string finalId = photoId ?? clientId.ToString(System.Globalization.CultureInfo.InvariantCulture);

        if (!isImage && string.IsNullOrEmpty(normalUrl))
        {
            if (ZaloFileDoneRegistry.TryGet(finalId, out string? regUrl) && !string.IsNullOrEmpty(regUrl))
            {
                normalUrl = regUrl;
            }
            else
            {
                for (int wait = 0; wait < 150; wait++)
                {
                    await Task.Delay(100, ct).ConfigureAwait(false);
                    if (ZaloFileDoneRegistry.TryGet(finalId, out string? wUrl) && !string.IsNullOrEmpty(wUrl))
                    {
                        normalUrl = wUrl;
                        break;
                    }
                }

                if (string.IsNullOrEmpty(normalUrl))
                {
                    throw new ZaloApiException($"Timed out waiting for file_done event for fileId '{finalId}'; file was not sent.");
                }
            }
        }

        if (ZaloDiagnosticsEvents.Source.IsEnabled(ZaloDiagnosticsEvents.Internal.Debug))
        {
            ZaloDiagnosticsEvents.Write(ZaloDiagnosticsEvents.Internal.Debug, $"Upload result: fileId='{finalId}', hasUrl={!string.IsNullOrEmpty(normalUrl)}");
        }
        return new UploadResult(finalId, normalUrl ?? "", hdUrl ?? "", thumbUrl ?? "", checksum, totalSize);
    }

    private static async Task<ZaloSendResult> SendFileMessageAsync(
        ZaloHttpClient http, ZaloSession session,
        string threadId, ZaloThreadType threadType, UploadResult upload, string fileName, string text,
        CancellationToken ct)
    {
        bool isGroup = threadType == ZaloThreadType.Group;
        bool isImage = IsImageExtension(fileName);
        string fileHost = GetHost(session, "file", DefaultFileHost);

        string path = isImage
            ? (isGroup ? "/api/group/photo_original/send" : "/api/message/photo_original/send")
            : (isGroup ? "/api/group/asyncfile/msg" : "/api/message/asyncfile/msg");
        string url = MakeUrl(fileHost, path);

        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        JsonObject payload;

        if (isImage)
        {
            string cleanTarget = isGroup ? UndoApis.CleanGroupId(threadId) : threadId;
            payload = isGroup
                ? new JsonObject
                {
                    ["photoId"] = upload.PhotoId,
                    ["clientId"] = now.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["desc"] = text,
                    ["grid"] = cleanTarget,
                    ["visibility"] = 0,
                    ["imei"] = session.Material.Imei,
                    ["rawUrl"] = upload.NormalUrl,
                    ["hdUrl"] = upload.HdUrl,
                    ["thumbUrl"] = upload.ThumbUrl,
                    ["oriUrl"] = upload.NormalUrl,
                    ["hdSize"] = upload.TotalSize.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["zsource"] = -1,
                    ["ttl"] = 0,
                    ["jcp"] = /*lang=json,strict*/ "{\"convertible\":true}"
                }
                : new JsonObject
                {
                    ["photoId"] = upload.PhotoId,
                    ["clientId"] = now.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["desc"] = text,
                    ["toid"] = cleanTarget,
                    ["imei"] = session.Material.Imei,
                    ["rawUrl"] = upload.NormalUrl,
                    ["hdUrl"] = upload.HdUrl,
                    ["thumbUrl"] = upload.ThumbUrl,
                    ["normalUrl"] = upload.NormalUrl,
                    ["hdSize"] = upload.TotalSize.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["zsource"] = -1,
                    ["ttl"] = 0,
                    ["jcp"] = /*lang=json,strict*/ "{\"convertible\":true}"
                };
        }
        else
        {
            string fileExt = Path.GetExtension(fileName).TrimStart('.').ToLowerInvariant();
            string cleanTarget = isGroup ? UndoApis.CleanGroupId(threadId) : threadId;
            payload = isGroup
                ? new JsonObject
                {
                    ["fileId"] = upload.PhotoId,
                    ["checksum"] = upload.Checksum,
                    ["checksumSha"] = "",
                    ["extention"] = fileExt,
                    ["totalSize"] = upload.TotalSize,
                    ["fileName"] = fileName,
                    ["clientId"] = now.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["fType"] = 1,
                    ["fileCount"] = 0,
                    ["fdata"] = "{}",
                    ["grid"] = cleanTarget,
                    ["imei"] = session.Material.Imei,
                    ["fileUrl"] = upload.NormalUrl,
                    ["zsource"] = -1,
                    ["ttl"] = 0
                }
                : new JsonObject
                {
                    ["fileId"] = upload.PhotoId,
                    ["checksum"] = upload.Checksum,
                    ["checksumSha"] = "",
                    ["extention"] = fileExt,
                    ["totalSize"] = upload.TotalSize,
                    ["fileName"] = fileName,
                    ["clientId"] = now.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["fType"] = 1,
                    ["fileCount"] = 0,
                    ["fdata"] = "{}",
                    ["toid"] = cleanTarget,
                    ["imei"] = session.Material.Imei,
                    ["fileUrl"] = upload.NormalUrl,
                    ["zsource"] = -1,
                    ["ttl"] = 0
                };
        }

        string? encryptedParams = ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString());
        if (string.IsNullOrEmpty(encryptedParams))
        {
            throw new ZaloApiException("Failed to encrypt sendFileMessage payload");
        }

        using FormUrlEncodedContent body = new([new KeyValuePair<string, string>("params", encryptedParams)]);
        using HttpResponseMessage resp = await http.RequestAsync(url, HttpMethod.Post, body: body, ct: ct).ConfigureAwait(false);
        JsonNode? json = await ZaloHttpClient.ReadJsonAsync(resp, ct).ConfigureAwait(false);

        int errorCode = -1;
        if (json is JsonObject jObj && jObj.TryGetPropertyValue("error_code", out JsonNode? errNode) && errNode is JsonValue errVal)
        {
            if (!errVal.TryGetValue(out errorCode))
            {
                errorCode = -1;
            }
        }

        if (errorCode != 0)
        {
            string errMsg = GetPropString(json, "error_message") ?? "sendFileMessage failed";
            throw new ZaloApiException(errMsg, errorCode);
        }

        JsonNode? dataNode = DecryptDataNode(session, json) ?? json;
        string msgId = GetPropString(dataNode, "msgId")
                    ?? GetPropString(dataNode, "message_id")
                    ?? GetPropString(json, "msgId")
                    ?? GetPropString(json, "message_id")
                    ?? now.ToString(System.Globalization.CultureInfo.InvariantCulture);

        return new ZaloSendResult(msgId, now.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// Uploads and sends a voice message (AAC/M4A/AMR) via <c>/api/*/voice/upload</c> and <c>/api/*/forward</c> (<c>msgType = 3</c>).
    /// </summary>
    public static async Task<ZaloSendResult> SendVoiceAsync(
        ZaloHttpClient http,
        ZaloSession session,
        string threadId,
        ZaloThreadType threadType,
        byte[] voiceBytes,
        string fileName = "voice.aac",
        long durationSeconds = 1,
        string? mimeType = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(threadId);
        ArgumentNullException.ThrowIfNull(voiceBytes);
        if (voiceBytes.Length == 0)
        {
            throw new ArgumentException("Voice payload cannot be empty.", nameof(voiceBytes));
        }

        bool isGroup = threadType == ZaloThreadType.Group;
        string cleanTarget = isGroup ? UndoApis.CleanGroupId(threadId) : threadId.Trim();
        string fileHost = GetHost(session, "file", DefaultFileHost);
        string uploadPath = isGroup ? "/api/group/voice/upload" : "/api/message/voice/upload";
        string typeParam = isGroup ? "11" : "2";
        string effectiveFileName = string.IsNullOrWhiteSpace(fileName) ? "voice.aac" : fileName.Trim();
        string fileType = effectiveFileName.EndsWith(".amr", StringComparison.OrdinalIgnoreCase) ? "amr" : "aac";
        string effectiveMime = string.IsNullOrWhiteSpace(mimeType)
            ? (fileType == "amr" ? "audio/amr" : "audio/aac")
            : mimeType.Trim();

        long clientId = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        string clientIdStr = clientId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        long totalSize = voiceBytes.Length;

        JsonObject uploadPayload = new()
        {
            [isGroup ? "grid" : "toid"] = cleanTarget,
            ["clientId"] = clientIdStr,
            ["fileName"] = effectiveFileName,
            ["fileSize"] = totalSize,
            ["totalSize"] = totalSize,
            ["totalChunk"] = 1,
            ["chunkId"] = 1,
            ["duration"] = Math.Max(1, durationSeconds),
            ["fileType"] = fileType,
            ["imei"] = session.Material.Imei,
            ["isE2EE"] = 0,
        };

        string encryptedUpload = ZaloCipher.EncodeAes(session.Material.SecretKey, uploadPayload.ToJsonString());
        if (string.IsNullOrEmpty(encryptedUpload))
        {
            throw new ZaloApiException("Failed to encrypt voice upload payload");
        }

        string uploadPathAndQuery = $"{uploadPath}?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}&params={Uri.EscapeDataString(encryptedUpload)}&type={typeParam}";
        using HttpResponseMessage upResp = await http.RequestWithFailoverAsync(
            "file",
            fileHost,
            uploadPathAndQuery,
            HttpMethod.Post,
            () =>
            {
                MultipartFormDataContent form = new();
                ByteArrayContent part = new(voiceBytes);
                part.Headers.ContentType = MediaTypeHeaderValue.Parse(effectiveMime);
                form.Add(part, "chunkContent", effectiveFileName);
                return form;
            },
            ct: ct).ConfigureAwait(false);

        JsonNode? upJson = await ZaloHttpClient.ReadJsonAsync(upResp, ct).ConfigureAwait(false);
        int upErr = upJson?["error_code"]?.GetValue<int>() ?? 0;
        if (upErr != 0)
        {
            throw new ZaloApiException(GetPropString(upJson, "error_message") ?? $"Voice upload failed ({upErr})", upErr);
        }

        JsonNode? dataNode = DecryptDataNode(session, upJson) ?? upJson?["data"] ?? upJson;
        string? directMsgId = GetPropString(dataNode, "msgId");
        string? amrUrl = GetPropString(dataNode, "5") ?? GetPropString(dataNode, "amr") ?? GetPropString(dataNode, "voiceUrl") ?? GetPropString(dataNode, "fileUrl") ?? GetPropString(dataNode, "url");
        string? aacUrl = GetPropString(dataNode, "6") ?? GetPropString(dataNode, "aac") ?? GetPropString(dataNode, "m4a") ?? GetPropString(dataNode, "m4aUrl");

        if (string.IsNullOrWhiteSpace(amrUrl) && string.IsNullOrWhiteSpace(aacUrl))
        {
            string? fileId = FindIdInJsonNode(dataNode) ?? FindIdInJsonNode(upJson);
            if (!string.IsNullOrWhiteSpace(fileId))
            {
                if (ZaloFileDoneRegistry.TryGet(fileId, out string? regUrl) && !string.IsNullOrEmpty(regUrl))
                {
                    aacUrl = regUrl;
                }
                else
                {
                    for (int wait = 0; wait < 150; wait++)
                    {
                        await Task.Delay(100, ct).ConfigureAwait(false);
                        if (ZaloFileDoneRegistry.TryGet(fileId, out string? wUrl) && !string.IsNullOrEmpty(wUrl))
                        {
                            aacUrl = wUrl;
                            break;
                        }
                    }
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(directMsgId) && directMsgId != "0" && (!string.IsNullOrWhiteSpace(amrUrl) || !string.IsNullOrWhiteSpace(aacUrl)))
        {
            return new ZaloSendResult(directMsgId, clientIdStr);
        }

        string voiceUrl = !string.IsNullOrWhiteSpace(amrUrl) ? amrUrl : (aacUrl ?? string.Empty);
        string m4aUrl = !string.IsNullOrWhiteSpace(aacUrl) ? aacUrl : voiceUrl;
        if (string.IsNullOrWhiteSpace(voiceUrl))
        {
            throw new ZaloApiException("Voice upload completed without returning a voice URL.");
        }

        JsonObject msgInfo = new()
        {
            ["voiceUrl"] = voiceUrl,
            ["m4aUrl"] = m4aUrl,
            ["fileSize"] = totalSize,
            ["duration"] = Math.Max(1, durationSeconds) * 1000L,
        };

        JsonObject fwdPayload = new()
        {
            ["clientId"] = clientIdStr,
            ["ttl"] = 0,
            ["zsource"] = 704,
            ["msgType"] = 3,
            ["msgInfo"] = msgInfo.ToJsonString(),
            ["imei"] = session.Material.Imei,
        };

        if (isGroup)
        {
            fwdPayload["grid"] = cleanTarget;
            fwdPayload["visibility"] = 0;
        }
        else
        {
            fwdPayload["toId"] = cleanTarget;
        }

        string encryptedFwd = ZaloCipher.EncodeAes(session.Material.SecretKey, fwdPayload.ToJsonString());
        string fwdPath = $"{(isGroup ? "/api/group/forward" : "/api/message/forward")}?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}";

        using HttpResponseMessage fwdResp = await http.RequestWithFailoverAsync(
            "file",
            fileHost,
            fwdPath,
            HttpMethod.Post,
            () => new FormUrlEncodedContent([new KeyValuePair<string, string>("params", encryptedFwd)]),
            ct: ct).ConfigureAwait(false);

        JsonNode? fwdJson = await ZaloHttpClient.ReadJsonAsync(fwdResp, ct).ConfigureAwait(false);
        JsonNode? fwdRoot = StickerApis.UnwrapDecrypt(fwdJson, session.Material.SecretKey);
        int fwdErr = fwdRoot?["error_code"]?.GetValue<int>() ?? fwdJson?["error_code"]?.GetValue<int>() ?? 0;
        if (fwdErr != 0)
        {
            throw new ZaloApiException(GetPropString(fwdRoot, "error_message") ?? GetPropString(fwdJson, "error_message") ?? $"SendVoice forward failed ({fwdErr})", fwdErr);
        }

        JsonNode? fwdData = fwdRoot?["data"] ?? fwdRoot ?? fwdJson?["data"] ?? fwdJson;
        string msgId = GetPropString(fwdData, "msgId")
                    ?? GetPropString(fwdData, "message_id")
                    ?? clientIdStr;

        return new ZaloSendResult(msgId, clientIdStr);
    }

    /// <summary>
    /// Sends a video message (<c>msgType = 5</c>) to a 1-on-1 or group conversation via <c>/api/*/forward</c>.
    /// </summary>
    public static async Task<ZaloSendResult> SendVideoAsync(
        ZaloHttpClient http,
        ZaloSession session,
        string threadId,
        ZaloThreadType threadType,
        ZaloSendVideoOptions options,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(threadId);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.VideoUrl);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.ThumbnailUrl);

        bool isGroup = threadType == ZaloThreadType.Group;
        string cleanTarget = threadId.Trim();
        if (isGroup && cleanTarget.StartsWith("group_", StringComparison.OrdinalIgnoreCase))
        {
            cleanTarget = cleanTarget["group_".Length..];
        }

        long fileSize = options.FileSize;
        if (fileSize <= 0)
        {
            try
            {
                using HttpResponseMessage headResp = await http.RequestAsync(options.VideoUrl, HttpMethod.Head, origin: "", ct: ct).ConfigureAwait(false);
                if (headResp.IsSuccessStatusCode && headResp.Content.Headers.ContentLength is { } contentLen)
                {
                    fileSize = contentLen;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                fileSize = 0;
            }
        }

        long clientId = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        string clientIdStr = clientId.ToString(System.Globalization.CultureInfo.InvariantCulture);

        JsonObject msgInfo = new()
        {
            ["videoUrl"] = options.VideoUrl,
            ["thumbUrl"] = options.ThumbnailUrl,
            ["duration"] = options.DurationMs,
            ["width"] = options.Width > 0 ? options.Width : 1280,
            ["height"] = options.Height > 0 ? options.Height : 720,
            ["fileSize"] = fileSize,
            ["properties"] = new JsonObject
            {
                ["color"] = -1,
                ["size"] = -1,
                ["type"] = 1003,
                ["subType"] = 0,
                ["ext"] = new JsonObject
                {
                    ["sSrcType"] = -1,
                    ["sSrcStr"] = "",
                    ["msg_warning_type"] = 0,
                },
            },
            ["title"] = options.Caption ?? "",
        };

        JsonObject fwdPayload = new()
        {
            ["clientId"] = clientIdStr,
            ["ttl"] = options.TtlMs,
            ["zsource"] = 704,
            ["msgType"] = 5,
            ["msgInfo"] = msgInfo.ToJsonString(),
            ["imei"] = session.Material.Imei,
        };

        if (isGroup)
        {
            fwdPayload["grid"] = cleanTarget;
            fwdPayload["visibility"] = 0;
        }
        else
        {
            fwdPayload["toId"] = cleanTarget;
        }

        string fileHost = GetHost(session, "file", DefaultFileHost);
        string encryptedFwd = ZaloCipher.EncodeAes(session.Material.SecretKey, fwdPayload.ToJsonString());
        string fwdPath = $"{(isGroup ? "/api/group/forward" : "/api/message/forward")}?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}";

        using HttpResponseMessage fwdResp = await http.RequestWithFailoverAsync(
            "file",
            fileHost,
            fwdPath,
            HttpMethod.Post,
            () => new FormUrlEncodedContent([new KeyValuePair<string, string>("params", encryptedFwd)]),
            ct: ct).ConfigureAwait(false);

        JsonNode? fwdJson = await ZaloHttpClient.ReadJsonAsync(fwdResp, ct).ConfigureAwait(false);
        JsonNode? fwdRoot = StickerApis.UnwrapDecrypt(fwdJson, session.Material.SecretKey);
        int fwdErr = fwdRoot?["error_code"]?.GetValue<int>() ?? fwdJson?["error_code"]?.GetValue<int>() ?? 0;
        if (fwdErr != 0)
        {
            throw new ZaloApiException(GetPropString(fwdRoot, "error_message") ?? GetPropString(fwdJson, "error_message") ?? $"SendVideo failed ({fwdErr})", fwdErr);
        }

        JsonNode? fwdData = fwdRoot?["data"] ?? fwdRoot ?? fwdJson?["data"] ?? fwdJson;
        string msgId = GetPropString(fwdData, "msgId")
                    ?? GetPropString(fwdData, "message_id")
                    ?? clientIdStr;

        return new ZaloSendResult(msgId, clientIdStr);
    }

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
        string cleanTarget = threadId.Trim();
        if (isGroup && cleanTarget.StartsWith("group_", StringComparison.OrdinalIgnoreCase))
        {
            cleanTarget = cleanTarget["group_".Length..];
        }

        string fileHost = GetHost(session, "file", DefaultFileHost);
        long clientId = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        string clientIdStr = clientId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        int targetType = isGroup ? 11 : 2;
        int totalSize = imageBytes.Length;
        int totalChunks = Math.Max(1, (totalSize + ChunkSize - 1) / ChunkSize);
        string mime = GetImageContentType(safeFileName);
        (int width, int height) = ProbeImageDimensions(imageBytes);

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
            string upPath = $"{uploadEp}?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}&params={enc}&type={targetType}";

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
            JsonNode? unwrapped = StickerApis.UnwrapDecrypt(upJson, session.Material.SecretKey);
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
                ["photoId"] = long.TryParse(photoId, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out long pidNum) ? pidNum : photoId,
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
            string sendPath = $"{sendEp}?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}";

            using HttpResponseMessage sendResp = await http.RequestWithFailoverAsync(
                "file",
                fileHost,
                sendPath,
                HttpMethod.Post,
                () => new FormUrlEncodedContent([new KeyValuePair<string, string>("params", encSend)]),
                ct: ct).ConfigureAwait(false);

            JsonNode? sendJson = await ZaloHttpClient.ReadJsonAsync(sendResp, ct).ConfigureAwait(false);
            JsonNode? sendRoot = StickerApis.UnwrapDecrypt(sendJson, session.Material.SecretKey);
            int err = sendRoot?["error_code"]?.GetValue<int>() ?? sendJson?["error_code"]?.GetValue<int>() ?? 0;
            if (err != 0)
            {
                throw new ZaloApiException(GetPropString(sendRoot, "error_message") ?? GetPropString(sendJson, "error_message") ?? $"SendOriginalPhoto failed ({err})", err);
            }

            JsonNode? sendData = sendRoot?["data"] ?? sendRoot ?? sendJson?["data"] ?? sendJson;
            string msgId = GetPropString(sendData, "msgId") ?? GetPropString(sendData, "message_id") ?? clientIdStr;
            return new ZaloSendResult(msgId, clientIdStr);
        }

        // Fallback to single-shot photo upload if photo_original upload did not yield URLs.
        return await SendImageAttachmentAsync(http, session, threadId, threadType, imageBytes, safeFileName, caption, ct).ConfigureAwait(false);
    }

    /// <summary>Changes the authenticated account's avatar (<c>POST /api/profile/upavatar</c>).</summary>
    public static async Task ChangeAccountAvatarAsync(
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

        (int probedW, int probedH) = ProbeImageDimensions(imageBytes);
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

        string fileHost = GetHost(session, "file", DefaultFileHost);
        string enc = Uri.EscapeDataString(ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString()));
        string path = $"/api/profile/upavatar?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}&params={enc}";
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
        JsonNode? root = StickerApis.UnwrapDecrypt(json, session.Material.SecretKey);
        int err = root?["error_code"]?.GetValue<int>() ?? json?["error_code"]?.GetValue<int>() ?? 0;
        if (err != 0)
        {
            throw new ZaloApiException(GetPropString(root, "error_message") ?? GetPropString(json, "error_message") ?? $"ChangeAccountAvatar failed ({err})", err);
        }
    }

    /// <summary>Changes a group's avatar (<c>POST /api/group/upavatar</c>).</summary>
    public static async Task ChangeGroupAvatarAsync(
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

        (int probedW, int probedH) = ProbeImageDimensions(imageBytes);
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

        string fileHost = GetHost(session, "file", DefaultFileHost);
        string enc = Uri.EscapeDataString(ZaloCipher.EncodeAes(session.Material.SecretKey, payload.ToJsonString()));
        string path = $"/api/group/upavatar?zpw_ver={ZaloConstants.Protocol.ApiVersion}&zpw_type={ZaloConstants.Protocol.ApiType}&params={enc}";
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
        JsonNode? root = StickerApis.UnwrapDecrypt(json, session.Material.SecretKey);
        int err = root?["error_code"]?.GetValue<int>() ?? json?["error_code"]?.GetValue<int>() ?? 0;
        if (err != 0)
        {
            throw new ZaloApiException(GetPropString(root, "error_message") ?? GetPropString(json, "error_message") ?? $"ChangeGroupAvatar failed ({err})", err);
        }
    }

    internal static (int Width, int Height) ProbeImageDimensions(ReadOnlySpan<byte> bytes, int fallbackWidth = 1080, int fallbackHeight = 1080)
    {
        // PNG: 8-byte signature + IHDR width/height at offsets 16..24 (big-endian)
        if (bytes.Length >= 24 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47)
        {
            int w = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(bytes.Slice(16, 4));
            int h = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(bytes.Slice(20, 4));
            if (w > 0 && h > 0)
            {
                return (w, h);
            }
        }

        // GIF: GIF87a / GIF89a width/height at offsets 6..10 (little-endian)
        if (bytes.Length >= 10 && bytes[0] == (byte)'G' && bytes[1] == (byte)'I' && bytes[2] == (byte)'F')
        {
            int w = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(6, 2));
            int h = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(8, 2));
            if (w > 0 && h > 0)
            {
                return (w, h);
            }
        }

        // BMP: BM header with width/height at 18..26 (little-endian)
        if (bytes.Length >= 26 && bytes[0] == (byte)'B' && bytes[1] == (byte)'M')
        {
            int w = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(18, 4));
            int h = Math.Abs(System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(22, 4)));
            if (w > 0 && h > 0)
            {
                return (w, h);
            }
        }

        // WebP: RIFF....WEBP
        if (bytes.Length >= 30
            && bytes[0] == (byte)'R' && bytes[1] == (byte)'I' && bytes[2] == (byte)'F' && bytes[3] == (byte)'F'
            && bytes[8] == (byte)'W' && bytes[9] == (byte)'E' && bytes[10] == (byte)'B' && bytes[11] == (byte)'P')
        {
            if (bytes[12] == (byte)'V' && bytes[13] == (byte)'P' && bytes[14] == (byte)'8' && bytes[15] == (byte)' ')
            {
                int w = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(26, 2)) & 0x3FFF;
                int h = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(28, 2)) & 0x3FFF;
                if (w > 0 && h > 0)
                {
                    return (w, h);
                }
            }
        }

        // JPEG: FF D8 ... SOF0..SOF15 (except C4, C8, CC)
        if (bytes.Length >= 4 && bytes[0] == 0xFF && bytes[1] == 0xD8)
        {
            int i = 2;
            while (i + 3 < bytes.Length)
            {
                if (bytes[i] != 0xFF)
                {
                    i++;
                    continue;
                }
                while (i < bytes.Length && bytes[i] == 0xFF)
                {
                    i++;
                }
                if (i >= bytes.Length)
                {
                    break;
                }
                byte marker = bytes[i++];
                if (marker is 0xD8 or 0xD9 or 0x00 || (marker >= 0xD0 && marker <= 0xD7))
                {
                    continue;
                }
                if (i + 1 >= bytes.Length)
                {
                    break;
                }
                int segLen = System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(i, 2));
                if (marker >= 0xC0 && marker <= 0xCF && marker is not (0xC4 or 0xC8 or 0xCC) && i + 6 < bytes.Length)
                {
                    int h = System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(i + 3, 2));
                    int w = System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(i + 5, 2));
                    if (w > 0 && h > 0)
                    {
                        return (w, h);
                    }
                    break;
                }
                if (segLen < 2)
                {
                    break;
                }
                i += segLen;
            }
        }

        return (fallbackWidth, fallbackHeight);
    }
}
