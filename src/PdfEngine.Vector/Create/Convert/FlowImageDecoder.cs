using System.Buffers.Binary;
using System.IO.Compression;

namespace PdfEngine.Vector.Create;

/// <summary>
/// Turns JPEG and PNG files into <see cref="PdfCreateImage"/>s without platform codecs: a JPEG is
/// carried as it is; a PNG is decoded (all colour types and bit depths, not interlaced) to 8-bit
/// samples with its alpha kept apart. Anything else, or anything over the limits, gives null.
/// </summary>
internal static class FlowImageDecoder
{
    /// <summary>The most pixels a decoded image may have.</summary>
    public const long MaxPixels = 40_000_000;

    public static PdfCreateImage? Decode(byte[] data)
    {
        if (data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF)
        {
            if (JpegHeader.TryRead(data) is not { CanPassThrough: true } header) return null;
            return new PdfCreateImage
            {
                Width = header.Width, Height = header.Height, Kind = PdfImageData.Jpeg, Data = data,
                Color = header.Components switch { 1 => PdfImageColor.Gray, 3 => PdfImageColor.Rgb, _ => PdfImageColor.Cmyk },
                IccProfile = header.IccProfile, InvertedCmyk = header.Adobe && header.Components == 4,
                DpiX = header.DpiX, DpiY = header.DpiY, Orientation = header.Orientation, Unchanged = true,
            };
        }
        try { return Png(data); }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or IndexOutOfRangeException or OverflowException) { return null; }
    }

    private static readonly byte[] Signature = [137, 80, 78, 71, 13, 10, 26, 10];

    private static PdfCreateImage? Png(byte[] data)
    {
        if (data.Length < 8 || !data.AsSpan(0, 8).SequenceEqual(Signature)) return null;
        int width = 0, height = 0, depth = 0, colorType = 0;
        byte[]? palette = null, transparency = null;
        double dpiX = 0, dpiY = 0;
        using var idat = new MemoryStream();
        int pos = 8;
        while (pos + 8 <= data.Length)
        {
            int length = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(pos));
            if (length < 0 || pos + 12L + length > data.Length) return null;
            string type = System.Text.Encoding.ASCII.GetString(data, pos + 4, 4);
            var chunk = data.AsSpan(pos + 8, length);
            switch (type)
            {
                case "IHDR":
                    if (length < 13) return null;
                    width = BinaryPrimitives.ReadInt32BigEndian(chunk);
                    height = BinaryPrimitives.ReadInt32BigEndian(chunk[4..]);
                    depth = chunk[8];
                    colorType = chunk[9];
                    if (chunk[12] != 0) return null; // interlaced
                    break;
                case "PLTE": palette = chunk.ToArray(); break;
                case "tRNS": transparency = chunk.ToArray(); break;
                case "pHYs" when length >= 9 && chunk[8] == 1:
                    dpiX = BinaryPrimitives.ReadUInt32BigEndian(chunk) * 0.0254;
                    dpiY = BinaryPrimitives.ReadUInt32BigEndian(chunk[4..]) * 0.0254;
                    break;
                case "IDAT": idat.Write(chunk); break;
                case "IEND": pos = data.Length; continue;
            }
            pos += 12 + length;
        }
        if (width <= 0 || height <= 0 || (long)width * height > MaxPixels) return null;
        int channels = colorType switch { 0 => 1, 2 => 3, 3 => 1, 4 => 2, 6 => 4, _ => 0 };
        if (channels == 0 || depth is not (1 or 2 or 4 or 8 or 16)) return null;
        if (colorType == 3 && palette == null) return null;

        int bitsPerPixel = channels * depth;
        int stride = (int)(((long)width * bitsPerPixel + 7) / 8);
        int bpp = Math.Max(1, bitsPerPixel / 8);
        long expected = (long)(stride + 1) * height;
        if (expected > int.MaxValue) return null;
        var raw = new byte[expected];
        idat.Position = 0;
        using (var z = new ZLibStream(idat, CompressionMode.Decompress))
        {
            int read = 0;
            while (read < raw.Length)
            {
                int n = z.Read(raw, read, raw.Length - read);
                if (n == 0) break;
                read += n;
            }
            if (read < raw.Length) return null;
        }

        // Unfilter in place (PNG 9.2).
        var prior = new byte[stride];
        var line = new byte[stride];
        var samples = new byte[(long)stride * height];
        for (int y = 0; y < height; y++)
        {
            int filter = raw[(long)y * (stride + 1)];
            Array.Copy(raw, (long)y * (stride + 1) + 1, line, 0, stride);
            for (int i = 0; i < stride; i++)
            {
                int a = i >= bpp ? line[i - bpp] : 0, b = prior[i], c = i >= bpp ? prior[i - bpp] : 0;
                line[i] = (byte)(filter switch
                {
                    0 => line[i],
                    1 => line[i] + a,
                    2 => line[i] + b,
                    3 => line[i] + ((a + b) >> 1),
                    4 => line[i] + Paeth(a, b, c),
                    _ => throw new InvalidDataException("Unknown PNG filter."),
                });
            }
            Array.Copy(line, 0, samples, (long)y * stride, stride);
            (prior, line) = (line, prior);
        }

        // To 8-bit gray or RGB, with alpha apart.
        int outChannels = colorType is 0 or 4 ? 1 : 3;
        var pixels = new byte[(long)width * height * outChannels];
        byte[]? alpha = colorType is 4 or 6 || transparency != null ? new byte[(long)width * height] : null;
        bool anyAlpha = false;
        for (int y = 0; y < height; y++)
        {
            long rowStart = (long)y * stride;
            for (int x = 0; x < width; x++)
            {
                long o = ((long)y * width + x);
                int Sample(int channel)
                {
                    long bitIndex = ((long)x * channels + channel) * depth;
                    if (depth == 16)
                        return samples[rowStart + bitIndex / 8];
                    if (depth == 8) return samples[rowStart + bitIndex / 8];
                    int b = samples[rowStart + bitIndex / 8];
                    int shift = 8 - depth - (int)(bitIndex % 8);
                    return (b >> shift) & ((1 << depth) - 1);
                }
                int Raw16(int channel)
                {
                    long at = rowStart + ((long)x * channels + channel) * 2;
                    return (samples[at] << 8) | samples[at + 1];
                }
                int Scale(int v) => depth switch { 1 => v * 255, 2 => v * 85, 4 => v * 17, _ => v };
                byte a = 255;
                switch (colorType)
                {
                    case 0:
                    {
                        int v = Sample(0);
                        pixels[o] = (byte)Scale(v);
                        if (transparency is { Length: >= 2 } && (depth == 16 ? Raw16(0) : v) == BinaryPrimitives.ReadUInt16BigEndian(transparency)) a = 0;
                        break;
                    }
                    case 4:
                        pixels[o] = (byte)Sample(0);
                        a = (byte)Sample(1);
                        break;
                    case 2:
                    case 6:
                        for (int k = 0; k < 3; k++) pixels[o * 3 + k] = (byte)Sample(k);
                        if (colorType == 6) a = (byte)Sample(3);
                        else if (transparency is { Length: >= 6 } && depth != 16 &&
                                 Sample(0) == BinaryPrimitives.ReadUInt16BigEndian(transparency) && Sample(1) == BinaryPrimitives.ReadUInt16BigEndian(transparency.AsSpan(2)) &&
                                 Sample(2) == BinaryPrimitives.ReadUInt16BigEndian(transparency.AsSpan(4))) a = 0;
                        break;
                    case 3:
                    {
                        int index = Sample(0);
                        if (index * 3 + 2 >= palette!.Length) return null;
                        for (int k = 0; k < 3; k++) pixels[o * 3 + k] = palette[index * 3 + k];
                        if (transparency != null && index < transparency.Length) a = transparency[index];
                        break;
                    }
                }
                if (alpha != null) alpha[o] = a;
                if (a != 255) anyAlpha = true;
            }
        }
        return new PdfCreateImage
        {
            Width = width,
            Height = height,
            Color = outChannels == 1 ? PdfImageColor.Gray : PdfImageColor.Rgb,
            Kind = PdfImageData.Samples,
            Data = pixels,
            Alpha = anyAlpha ? alpha : null,
            DpiX = dpiX,
            DpiY = dpiY,
        };
    }

    private static int Paeth(int a, int b, int c)
    {
        int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }
}
