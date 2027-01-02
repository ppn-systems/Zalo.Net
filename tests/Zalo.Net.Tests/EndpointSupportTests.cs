// Copyright (c) 2026 PPN Corporation. All rights reserved.
// Licensed under the Apache License, Version 2.0.

using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Zalo.Net.Contracts;
using Zalo.Net.Contracts.Exceptions;
using Zalo.Net.Cryptography;
using Zalo.Net.Endpoints;

namespace Zalo.Net.Tests;

public sealed class EndpointSupportTests
{
    [Fact]
    public async Task SendOriginalPhotoAsync_ProbesPngGifBmpWebpAndJpegDimensions()
    {
        byte[] png =
        [
            0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
            0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52,
            0x00, 0x00, 0x01, 0x40, 0x00, 0x00, 0x00, 0xF0
        ];
        byte[] gif = [(byte)'G', (byte)'I', (byte)'F', (byte)'8', (byte)'9', (byte)'a', 0x80, 0x02, 0xE0, 0x01];

        byte[] bmp = new byte[26];
        bmp[0] = (byte)'B';
        bmp[1] = (byte)'M';
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(18, 4), 800);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(22, 4), -600);

        byte[] webpL = new byte[30];
        Encoding.ASCII.GetBytes("RIFF").CopyTo(webpL, 0);
        Encoding.ASCII.GetBytes("WEBP").CopyTo(webpL, 8);
        Encoding.ASCII.GetBytes("VP8L").CopyTo(webpL, 12);
        uint packed = 99u | (49u << 14);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(webpL.AsSpan(21, 4), packed);

        byte[] webpX = new byte[30];
        Encoding.ASCII.GetBytes("RIFF").CopyTo(webpX, 0);
        Encoding.ASCII.GetBytes("WEBP").CopyTo(webpX, 8);
        Encoding.ASCII.GetBytes("VP8X").CopyTo(webpX, 12);
        webpX[24] = 1919 & 0xFF;
        webpX[25] = (1919 >> 8) & 0xFF;
        webpX[26] = (1919 >> 16) & 0xFF;
        webpX[27] = 1079 & 0xFF;
        webpX[28] = (1079 >> 8) & 0xFF;
        webpX[29] = (1079 >> 16) & 0xFF;

        byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xC0, 0x00, 0x11, 0x08, 0x02, 0xD0, 0x05, 0x00];

        (byte[] Bytes, int ExpectedW, int ExpectedH)[] cases =
        [
            (png, 320, 240),
            (gif, 640, 480),
            (bmp, 800, 600),
            (webpL, 100, 50),
            (webpX, 1920, 1080),
            (jpeg, 1280, 720),
            ([1, 2, 3], 1080, 1080),
        ];

        string b64Key = Convert.ToBase64String(new byte[32]);
        ZaloSession session = new(
            new ZaloSessionMaterial("[]", b64Key, "imei", "1001", "ua"),
            "1001",
            ["wss://ws.test"],
            new Dictionary<string, string[]> { ["file"] = ["https://file.test"] },
            20_000);

        foreach ((byte[] bytes, int expW, int expH) in cases)
        {
            int? sentW = null;
            int? sentH = null;

            using StubHandler handler = new(req =>
            {
                string path = req.RequestUri?.AbsolutePath ?? "";
                if (path == "/api/message/photo_original/upload")
                {
                    return JsonOk("""{"error_code":0,"data":{"finished":1,"photoId":"123","normalUrl":"https://n.test/1.jpg"}}""");
                }
                if (path == "/api/message/photo_original/send")
                {
                    string formBody = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                    string encParams = Uri.UnescapeDataString(formBody.Replace("params=", "", StringComparison.Ordinal));
                    string dec = ZaloCipher.DecodeAes(b64Key, encParams)!;
                    JsonNode? node = JsonNode.Parse(dec);
                    sentW = node?["width"]?.GetValue<int>();
                    sentH = node?["height"]?.GetValue<int>();
                    return JsonOk("""{"error_code":0,"data":{"msgId":"m-ok"}}""");
                }
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            using Auth.ZaloHttpClient http = Auth.ZaloHttpClient.CreateWithHandler("ua", handler);
            ZaloSendResult res = await AttachmentApis.SendOriginalPhotoAsync(http, session, "2002", ZaloThreadType.User, bytes, "pic.bin");
            Assert.Equal("m-ok", res.MsgId);
            Assert.Equal(expW, sentW);
            Assert.Equal(expH, sentH);
        }
    }

    [Fact]
    public void CleanGroupId_StripsCaseInsensitivePrefixes()
    {
        Assert.Equal("12345", UndoApis.CleanGroupId("GROUP_12345"));
        Assert.Equal("12345", UndoApis.CleanGroupId("G12345"));
        Assert.Equal("12345", UndoApis.CleanGroupId("g12345"));
        Assert.Equal("gabc", UndoApis.CleanGroupId("gabc"));
    }

    [Fact]
    public async Task GiphyEndpoint_UnwrapsPlainJsonAndThrowsOnErrorCode()
    {
        string b64Key = Convert.ToBase64String(new byte[32]);
        ZaloSession session = new(
            new ZaloSessionMaterial("[]", b64Key, "imei", "1001", "ua"),
            "1001",
            ["wss://ws.test"],
            new Dictionary<string, string[]> { ["sticker"] = ["https://sticker.test"] },
            20_000);

        // Plain JSON string inside "data"
        using (StubHandler plainHandler = new(_ => JsonOk("""{"error_code":0,"data":"{\"data_list\":[{\"id\":7,\"name\":\"happy\",\"enName\":\"Happy\",\"icon\":\"\",\"type\":1,\"keywords\":[]}]}"}""")))
        using (Auth.ZaloHttpClient http = Auth.ZaloHttpClient.CreateWithHandler("ua", plainHandler))
        {
            IReadOnlyList<ZaloGiphyCategory> cats = await StickerApis.GetGiphyCategoriesAsync(http, session);
            Assert.Equal("happy", Assert.Single(cats).Name);
        }

        // Non-zero error_code must throw ZaloApiException
        using (StubHandler errHandler = new(_ => JsonOk("""{"error_code":108,"error_message":"denied"}""")))
        using (Auth.ZaloHttpClient http = Auth.ZaloHttpClient.CreateWithHandler("ua", errHandler))
        {
            ZaloApiException ex = await Assert.ThrowsAsync<ZaloApiException>(
                () => StickerApis.GetGiphyCategoriesAsync(http, session));
            Assert.Equal(108, ex.Code);
            Assert.Contains("denied", ex.Message, StringComparison.Ordinal);
        }
    }

    private static HttpResponseMessage JsonOk(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json"),
    };

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> fn) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(fn(request));
    }
}
