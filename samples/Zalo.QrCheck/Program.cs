// Copyright (c) 2026 PPN Corporation. All rights reserved.
// Licensed under the Apache License, Version 2.0.

using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Zalo.Net;
using Zalo.Net.Contracts;

// Two QR logins in one process, the first session still open during the second; each says where it ends.
// The sessions stay in memory only, and no name, id, cookie or key is printed.
System.Console.OutputEncoding = Encoding.UTF8;
ZaloSession? first = await LoginAsync(1);
ZaloSession? second = await LoginAsync(2);
System.Console.WriteLine($"Kết quả: lần 1 {(first is null ? "hỏng" : "được")}, lần 2 {(second is null ? "hỏng" : "được")}.");

static async Task<ZaloSession?> LoginAsync(int round)
{
    System.Console.WriteLine($"=== Lần {round} ===");
    using ZaloWebClient client = new();
    ZaloQrSession qr = await client.StartQrLoginAsync();
    System.Console.WriteLine(TerminalQr.Render(Convert.FromBase64String(qr.QrImageBase64)));
    System.Console.WriteLine("Quét mã bằng Zalo trên điện thoại rồi bấm xác nhận.");

    ZaloLoginStatus last = ZaloLoginStatus.Pending;
    while (true)
    {
        ZaloLoginState state = await client.PollQrStatusAsync(qr.SessionId);
        if (state.Status != last)
        {
            last = state.Status;
            System.Console.WriteLine($"Trạng thái: {state.Status}");
        }

        if (state.Status is ZaloLoginStatus.Pending or ZaloLoginStatus.Scanned)
        {
            await Task.Delay(500);
            continue;
        }

        if (state.Failure is { } failure)
        {
            System.Console.WriteLine($"Hỏng ở bước {failure.Step}, mã Zalo {failure.ErrorCode?.ToString() ?? "không có"}, HTTP {failure.HttpStatus?.ToString() ?? "không có"}, loại {failure.ErrorType ?? "không có"}");
        }

        if (state.Status != ZaloLoginStatus.Connected || client.ConsumePendingMaterial(qr.SessionId) is not { } material)
        {
            return null;
        }

        try
        {
            ZaloSession session = await ZaloWebClient.LoginWithSessionAsync(material, CancellationToken.None);
            System.Console.WriteLine("Đăng nhập được hoàn toàn.");
            return session;
        }
        catch (Exception ex)
        {
            System.Console.WriteLine($"Quét được nhưng mở phiên hỏng: {ex.GetType().Name}, mã Zalo {(ex as Zalo.Net.Contracts.Exceptions.ZaloApiException)?.Code?.ToString() ?? "không có"}");
            return null;
        }
    }
}

/// <summary>Draws the QR picture with half blocks, one character per module column and two modules per line.</summary>
internal static class TerminalQr
{
    public static string Render(byte[] png)
    {
        (bool[,] dark, int width, int height) = Read(png);
        int left = width, top = height, right = 0, bottom = 0;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                if (dark[y, x])
                {
                    left = Math.Min(left, x);
                    right = Math.Max(right, x);
                    top = Math.Min(top, y);
                    bottom = Math.Max(bottom, y);
                }
            }
        }

        // The finder pattern is seven modules wide; its left edge is straight at mid height.
        int middle = top;
        while (middle < bottom && !dark[middle, left])
        {
            middle++;
        }

        int end = middle;
        while (end <= bottom && dark[end, left])
        {
            end++;
        }

        double size = right - left + 1;
        double guess = (end - middle + (2 * (middle - top))) / 7.0;
        int modules = (int)(Math.Round(((size / guess) - 17) / 4) * 4) + 17;
        double step = size / modules;
        bool At(int row, int column) => row >= 0 && column >= 0 && row < modules && column < modules
            && (IsFinderCorner(row, column) || dark[top + (int)((row + 0.5) * step), left + (int)((column + 0.5) * step)]);

        // Zalo rounds the corners of the three finder patterns; a reader wants them square.
        bool IsFinderCorner(int row, int column)
            => ((row is 0 or 6) && (column is 0 or 6 || column == modules - 7 || column == modules - 1))
                || ((row == modules - 7 || row == modules - 1) && (column is 0 or 6));

        StringBuilder text = new();
        for (int row = -2; row < modules + 2; row += 2)
        {
            _ = text.Append("\u001b[30;107m");
            for (int column = -2; column < modules + 2; column++)
            {
                _ = text.Append((At(row, column), At(row + 1, column)) switch
                {
                    (true, true) => '█',
                    (true, false) => '▀',
                    (false, true) => '▄',
                    _ => ' ',
                });
            }

            _ = text.Append("\u001b[0m\n");
        }

        return text.ToString();
    }

    // Eight-bit, non-interlaced PNG of any color type: what Zalo sends.
    private static (bool[,] Dark, int Width, int Height) Read(byte[] png)
    {
        int width = 0, height = 0, type = 0, depth = 0;
        byte[] palette = [];
        using MemoryStream data = new();
        for (int at = 8; at + 8 <= png.Length;)
        {
            int length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(at));
            string name = Encoding.ASCII.GetString(png, at + 4, 4);
            ReadOnlySpan<byte> body = png.AsSpan(at + 8, length);
            switch (name)
            {
                case "IHDR":
                    width = BinaryPrimitives.ReadInt32BigEndian(body);
                    height = BinaryPrimitives.ReadInt32BigEndian(body[4..]);
                    depth = body[8];
                    type = body[9];
                    break;
                case "PLTE":
                    palette = body.ToArray();
                    break;
                case "IDAT":
                    data.Write(body);
                    break;
                default:
                    break;
            }

            at += length + 12;
        }

        int channels = type switch { 2 => 3, 4 => 2, 6 => 4, _ => 1 };
        int stride = ((width * channels * depth) + 7) / 8;
        int unit = Math.Max(1, channels * depth / 8);
        data.Position = 0;
        using ZLibStream pixels = new(data, CompressionMode.Decompress);
        byte[] before = new byte[stride], line = new byte[stride];
        bool[,] dark = new bool[height, width];
        for (int y = 0; y < height; y++)
        {
            int filter = pixels.ReadByte();
            pixels.ReadExactly(line);
            for (int i = 0; i < stride; i++)
            {
                int a = i >= unit ? line[i - unit] : 0, b = before[i], c = i >= unit ? before[i - unit] : 0;
                int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
                line[i] += (byte)(filter switch
                {
                    1 => a,
                    2 => b,
                    3 => (a + b) / 2,
                    4 => pa <= pb && pa <= pc ? a : pb <= pc ? b : c,
                    _ => 0,
                });
            }

            for (int x = 0; x < width; x++)
            {
                int sample = depth == 8 ? line[x * channels] : (line[x * depth / 8] >> (8 - depth - (x * depth % 8))) & ((1 << depth) - 1);
                dark[y, x] = type == 3 ? palette[sample * 3] < 128 : sample < (1 << depth) / 2;
            }

            (before, line) = (line, before);
        }

        return (dark, width, height);
    }
}
