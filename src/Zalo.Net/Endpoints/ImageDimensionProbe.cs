// Copyright (c) 2026 PPN Corporation. All rights reserved.
// Licensed under the Apache License, Version 2.0.

using System;
using System.Buffers.Binary;

namespace Zalo.Net.Endpoints;

/// <summary>
/// Lightweight, zero-allocation image header dimension prober for PNG, GIF, BMP, WebP, and JPEG.
/// </summary>
internal static class ImageDimensionProbe
{
    public static (int Width, int Height) Probe(ReadOnlySpan<byte> bytes, int fallbackWidth = 1080, int fallbackHeight = 1080)
    {
        // PNG: 8-byte signature + IHDR width/height at offsets 16..24 (big-endian)
        if (bytes.Length >= 24 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47)
        {
            int w = BinaryPrimitives.ReadInt32BigEndian(bytes.Slice(16, 4));
            int h = BinaryPrimitives.ReadInt32BigEndian(bytes.Slice(20, 4));
            if (w > 0 && h > 0)
            {
                return (w, h);
            }
        }

        // GIF: GIF87a / GIF89a width/height at offsets 6..10 (little-endian)
        if (bytes.Length >= 10 && bytes[0] == (byte)'G' && bytes[1] == (byte)'I' && bytes[2] == (byte)'F')
        {
            int w = BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(6, 2));
            int h = BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(8, 2));
            if (w > 0 && h > 0)
            {
                return (w, h);
            }
        }

        // BMP: BM header with width/height at 18..26 (little-endian)
        if (bytes.Length >= 26 && bytes[0] == (byte)'B' && bytes[1] == (byte)'M')
        {
            int w = BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(18, 4));
            int h = Math.Abs(BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(22, 4)));
            if (w > 0 && h > 0)
            {
                return (w, h);
            }
        }

        // WebP: RIFF....WEBP (VP8, VP8L, VP8X)
        if (bytes.Length >= 30
            && bytes[0] == (byte)'R' && bytes[1] == (byte)'I' && bytes[2] == (byte)'F' && bytes[3] == (byte)'F'
            && bytes[8] == (byte)'W' && bytes[9] == (byte)'E' && bytes[10] == (byte)'B' && bytes[11] == (byte)'P')
        {
            if (bytes[12] == (byte)'V' && bytes[13] == (byte)'P' && bytes[14] == (byte)'8')
            {
                if (bytes[15] == (byte)' ')
                {
                    int w = BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(26, 2)) & 0x3FFF;
                    int h = BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(28, 2)) & 0x3FFF;
                    if (w > 0 && h > 0)
                    {
                        return (w, h);
                    }
                }
                else if (bytes[15] == (byte)'L' && bytes.Length >= 25)
                {
                    uint b = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(21, 4));
                    int w = (int)(b & 0x3FFF) + 1;
                    int h = (int)((b >> 14) & 0x3FFF) + 1;
                    if (w > 0 && h > 0)
                    {
                        return (w, h);
                    }
                }
                else if (bytes[15] == (byte)'X' && bytes.Length >= 30)
                {
                    int w = (bytes[24] | (bytes[25] << 8) | (bytes[26] << 16)) + 1;
                    int h = (bytes[27] | (bytes[28] << 8) | (bytes[29] << 16)) + 1;
                    if (w > 0 && h > 0)
                    {
                        return (w, h);
                    }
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
                int segLen = BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(i, 2));
                if (marker >= 0xC0 && marker <= 0xCF && marker is not (0xC4 or 0xC8 or 0xCC) && i + 6 < bytes.Length)
                {
                    int h = BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(i + 3, 2));
                    int w = BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(i + 5, 2));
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
