using System;
using System.IO;

namespace PdfEngine.Vector.Export;

/// <summary>
/// A baseline JPEG encoder (ITU T.81, JFIF 1.01): 8-bit YCbCr with the example quantisation and
/// Huffman tables of Annex K, scaled by a quality from 1 to 100 as libjpeg does. Chroma is
/// subsampled 2 × 2 below quality 90 and kept at full resolution from 90 on.
/// </summary>
internal static class JpegEncoder
{
    private static readonly byte[] ZigZag =
    [
        0, 1, 8, 16, 9, 2, 3, 10, 17, 24, 32, 25, 18, 11, 4, 5,
        12, 19, 26, 33, 40, 48, 41, 34, 27, 20, 13, 6, 7, 14, 21, 28,
        35, 42, 49, 56, 57, 50, 43, 36, 29, 22, 15, 23, 30, 37, 44, 51,
        58, 59, 52, 45, 38, 31, 39, 46, 53, 60, 61, 54, 47, 55, 62, 63,
    ];

    private static readonly byte[] LumaQuant =
    [
        16, 11, 10, 16, 24, 40, 51, 61,
        12, 12, 14, 19, 26, 58, 60, 55,
        14, 13, 16, 24, 40, 57, 69, 56,
        14, 17, 22, 29, 51, 87, 80, 62,
        18, 22, 37, 56, 68, 109, 103, 77,
        24, 35, 55, 64, 81, 104, 113, 92,
        49, 64, 78, 87, 103, 121, 120, 101,
        72, 92, 95, 98, 112, 100, 103, 99,
    ];

    private static readonly byte[] ChromaQuant =
    [
        17, 18, 24, 47, 99, 99, 99, 99,
        18, 21, 26, 66, 99, 99, 99, 99,
        24, 26, 56, 99, 99, 99, 99, 99,
        47, 66, 99, 99, 99, 99, 99, 99,
        99, 99, 99, 99, 99, 99, 99, 99,
        99, 99, 99, 99, 99, 99, 99, 99,
        99, 99, 99, 99, 99, 99, 99, 99,
        99, 99, 99, 99, 99, 99, 99, 99,
    ];

    private static readonly byte[] DcLumaBits = [0, 1, 5, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0];
    private static readonly byte[] DcChromaBits = [0, 3, 1, 1, 1, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0];
    private static readonly byte[] DcValues = [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11];

    private static readonly byte[] AcLumaBits = [0, 2, 1, 3, 3, 2, 4, 3, 5, 5, 4, 4, 0, 0, 1, 0x7d];
    private static readonly byte[] AcLumaValues =
    [
        0x01, 0x02, 0x03, 0x00, 0x04, 0x11, 0x05, 0x12, 0x21, 0x31, 0x41, 0x06, 0x13, 0x51, 0x61, 0x07,
        0x22, 0x71, 0x14, 0x32, 0x81, 0x91, 0xa1, 0x08, 0x23, 0x42, 0xb1, 0xc1, 0x15, 0x52, 0xd1, 0xf0,
        0x24, 0x33, 0x62, 0x72, 0x82, 0x09, 0x0a, 0x16, 0x17, 0x18, 0x19, 0x1a, 0x25, 0x26, 0x27, 0x28,
        0x29, 0x2a, 0x34, 0x35, 0x36, 0x37, 0x38, 0x39, 0x3a, 0x43, 0x44, 0x45, 0x46, 0x47, 0x48, 0x49,
        0x4a, 0x53, 0x54, 0x55, 0x56, 0x57, 0x58, 0x59, 0x5a, 0x63, 0x64, 0x65, 0x66, 0x67, 0x68, 0x69,
        0x6a, 0x73, 0x74, 0x75, 0x76, 0x77, 0x78, 0x79, 0x7a, 0x83, 0x84, 0x85, 0x86, 0x87, 0x88, 0x89,
        0x8a, 0x92, 0x93, 0x94, 0x95, 0x96, 0x97, 0x98, 0x99, 0x9a, 0xa2, 0xa3, 0xa4, 0xa5, 0xa6, 0xa7,
        0xa8, 0xa9, 0xaa, 0xb2, 0xb3, 0xb4, 0xb5, 0xb6, 0xb7, 0xb8, 0xb9, 0xba, 0xc2, 0xc3, 0xc4, 0xc5,
        0xc6, 0xc7, 0xc8, 0xc9, 0xca, 0xd2, 0xd3, 0xd4, 0xd5, 0xd6, 0xd7, 0xd8, 0xd9, 0xda, 0xe1, 0xe2,
        0xe3, 0xe4, 0xe5, 0xe6, 0xe7, 0xe8, 0xe9, 0xea, 0xf1, 0xf2, 0xf3, 0xf4, 0xf5, 0xf6, 0xf7, 0xf8,
        0xf9, 0xfa,
    ];

    private static readonly byte[] AcChromaBits = [0, 2, 1, 2, 4, 4, 3, 4, 7, 5, 4, 4, 0, 1, 2, 0x77];
    private static readonly byte[] AcChromaValues =
    [
        0x00, 0x01, 0x02, 0x03, 0x11, 0x04, 0x05, 0x21, 0x31, 0x06, 0x12, 0x41, 0x51, 0x07, 0x61, 0x71,
        0x13, 0x22, 0x32, 0x81, 0x08, 0x14, 0x42, 0x91, 0xa1, 0xb1, 0xc1, 0x09, 0x23, 0x33, 0x52, 0xf0,
        0x15, 0x62, 0x72, 0xd1, 0x0a, 0x16, 0x24, 0x34, 0xe1, 0x25, 0xf1, 0x17, 0x18, 0x19, 0x1a, 0x26,
        0x27, 0x28, 0x29, 0x2a, 0x35, 0x36, 0x37, 0x38, 0x39, 0x3a, 0x43, 0x44, 0x45, 0x46, 0x47, 0x48,
        0x49, 0x4a, 0x53, 0x54, 0x55, 0x56, 0x57, 0x58, 0x59, 0x5a, 0x63, 0x64, 0x65, 0x66, 0x67, 0x68,
        0x69, 0x6a, 0x73, 0x74, 0x75, 0x76, 0x77, 0x78, 0x79, 0x7a, 0x82, 0x83, 0x84, 0x85, 0x86, 0x87,
        0x88, 0x89, 0x8a, 0x92, 0x93, 0x94, 0x95, 0x96, 0x97, 0x98, 0x99, 0x9a, 0xa2, 0xa3, 0xa4, 0xa5,
        0xa6, 0xa7, 0xa8, 0xa9, 0xaa, 0xb2, 0xb3, 0xb4, 0xb5, 0xb6, 0xb7, 0xb8, 0xb9, 0xba, 0xc2, 0xc3,
        0xc4, 0xc5, 0xc6, 0xc7, 0xc8, 0xc9, 0xca, 0xd2, 0xd3, 0xd4, 0xd5, 0xd6, 0xd7, 0xd8, 0xd9, 0xda,
        0xe2, 0xe3, 0xe4, 0xe5, 0xe6, 0xe7, 0xe8, 0xe9, 0xea, 0xf2, 0xf3, 0xf4, 0xf5, 0xf6, 0xf7, 0xf8,
        0xf9, 0xfa,
    ];

    private static readonly HuffmanTable DcLuma = new(DcLumaBits, DcValues);
    private static readonly HuffmanTable DcChroma = new(DcChromaBits, DcValues);
    private static readonly HuffmanTable AcLuma = new(AcLumaBits, AcLumaValues);
    private static readonly HuffmanTable AcChroma = new(AcChromaBits, AcChromaValues);

    /// <summary>DCT basis: Cos[u * 8 + x] = C(u) / 2 × cos((2x + 1)uπ / 16).</summary>
    private static readonly float[] Cos = BuildCos();

    /// <summary>
    /// Encodes opaque BGRA pixels (<paramref name="stride"/> bytes per row) as a JPEG with the
    /// resolution in dots per inch. Alpha is ignored: pass pixels already composited over paper.
    /// </summary>
    public static byte[] Encode(ReadOnlySpan<byte> bgra, int width, int height, int stride, int quality, int dpi)
    {
        if (width > 65535 || height > 65535) throw new ArgumentOutOfRangeException(nameof(width), "A JPEG is at most 65535 pixels wide and high.");
        quality = Math.Clamp(quality, 1, 100);
        bool subsample = quality < 90;
        var lumaQ = Scale(LumaQuant, quality);
        var chromaQ = Scale(ChromaQuant, quality);

        var output = new MemoryStream();
        WriteHeaders(output, width, height, subsample, lumaQ, chromaQ, dpi);

        var bits = new BitWriter(output);
        int mcuSize = subsample ? 16 : 8;
        int mcusX = (width + mcuSize - 1) / mcuSize, mcusY = (height + mcuSize - 1) / mcuSize;
        int planeW = mcusX * mcuSize;

        // One band of MCU rows at a time, so a large page does not need three full planes.
        var y = new float[planeW * mcuSize];
        var cb = new float[planeW * mcuSize];
        var cr = new float[planeW * mcuSize];
        var block = new float[64];
        int prevY = 0, prevCb = 0, prevCr = 0;

        for (int my = 0; my < mcusY; my++)
        {
            for (int row = 0; row < mcuSize; row++)
            {
                int sy = Math.Min(my * mcuSize + row, height - 1);
                var src = bgra.Slice(sy * stride, width * 4);
                int o = row * planeW;
                for (int x = 0; x < planeW; x++)
                {
                    int s = Math.Min(x, width - 1) * 4;
                    float b = src[s], g = src[s + 1], r = src[s + 2];
                    y[o + x] = 0.299f * r + 0.587f * g + 0.114f * b - 128f;
                    cb[o + x] = -0.168736f * r - 0.331264f * g + 0.5f * b;
                    cr[o + x] = 0.5f * r - 0.418688f * g - 0.081312f * b;
                }
            }

            for (int mx = 0; mx < mcusX; mx++)
            {
                int x0 = mx * mcuSize;
                if (subsample)
                {
                    for (int by = 0; by < 2; by++)
                    for (int bx = 0; bx < 2; bx++)
                    {
                        Load(y, planeW, x0 + bx * 8, by * 8, block);
                        prevY = EncodeBlock(bits, block, lumaQ, prevY, DcLuma, AcLuma);
                    }
                    LoadHalf(cb, planeW, x0, block);
                    prevCb = EncodeBlock(bits, block, chromaQ, prevCb, DcChroma, AcChroma);
                    LoadHalf(cr, planeW, x0, block);
                    prevCr = EncodeBlock(bits, block, chromaQ, prevCr, DcChroma, AcChroma);
                }
                else
                {
                    Load(y, planeW, x0, 0, block);
                    prevY = EncodeBlock(bits, block, lumaQ, prevY, DcLuma, AcLuma);
                    Load(cb, planeW, x0, 0, block);
                    prevCb = EncodeBlock(bits, block, chromaQ, prevCb, DcChroma, AcChroma);
                    Load(cr, planeW, x0, 0, block);
                    prevCr = EncodeBlock(bits, block, chromaQ, prevCr, DcChroma, AcChroma);
                }
            }
        }
        bits.Flush();
        output.WriteByte(0xFF);
        output.WriteByte(0xD9); // EOI
        return output.ToArray();
    }

    private static void Load(float[] plane, int planeW, int x0, int y0, float[] block)
    {
        for (int r = 0; r < 8; r++)
            Array.Copy(plane, (y0 + r) * planeW + x0, block, r * 8, 8);
    }

    /// <summary>A 16 × 16 area averaged down to one 8 × 8 chroma block.</summary>
    private static void LoadHalf(float[] plane, int planeW, int x0, float[] block)
    {
        for (int r = 0; r < 8; r++)
        {
            int a = (2 * r) * planeW + x0, b = a + planeW;
            for (int c = 0; c < 8; c++)
                block[r * 8 + c] = (plane[a + 2 * c] + plane[a + 2 * c + 1] + plane[b + 2 * c] + plane[b + 2 * c + 1]) * 0.25f;
        }
    }

    private static int EncodeBlock(BitWriter bits, float[] block, int[] quant, int prevDc, HuffmanTable dc, HuffmanTable ac)
    {
        Span<float> tmp = stackalloc float[64];
        // Rows, then columns.
        for (int r = 0; r < 8; r++)
            for (int u = 0; u < 8; u++)
            {
                float sum = 0;
                for (int x = 0; x < 8; x++) sum += block[r * 8 + x] * Cos[u * 8 + x];
                tmp[r * 8 + u] = sum;
            }
        Span<int> coef = stackalloc int[64];
        for (int u = 0; u < 8; u++)
            for (int v = 0; v < 8; v++)
            {
                float sum = 0;
                for (int yy = 0; yy < 8; yy++) sum += tmp[yy * 8 + u] * Cos[v * 8 + yy];
                int natural = v * 8 + u;
                coef[natural] = (int)MathF.Round(sum / quant[natural]);
            }

        int diff = coef[0] - prevDc;
        int size = Magnitude(diff);
        bits.Write(dc.Codes[size], dc.Lengths[size]);
        if (size > 0) bits.Write(Amplitude(diff, size), size);

        int run = 0;
        for (int k = 1; k < 64; k++)
        {
            int value = coef[ZigZag[k]];
            if (value == 0) { run++; continue; }
            while (run > 15)
            {
                bits.Write(ac.Codes[0xF0], ac.Lengths[0xF0]); // ZRL
                run -= 16;
            }
            size = Magnitude(value);
            int symbol = (run << 4) | size;
            bits.Write(ac.Codes[symbol], ac.Lengths[symbol]);
            bits.Write(Amplitude(value, size), size);
            run = 0;
        }
        if (run > 0) bits.Write(ac.Codes[0x00], ac.Lengths[0x00]); // EOB
        return coef[0];
    }

    private static int Magnitude(int value)
    {
        int v = Math.Abs(value), n = 0;
        while (v > 0) { n++; v >>= 1; }
        return n;
    }

    private static int Amplitude(int value, int size) => value >= 0 ? value : (value - 1) & ((1 << size) - 1);

    private static int[] Scale(byte[] table, int quality)
    {
        int scale = quality < 50 ? 5000 / quality : 200 - quality * 2;
        var result = new int[64];
        for (int i = 0; i < 64; i++) result[i] = Math.Clamp((table[i] * scale + 50) / 100, 1, 255);
        return result;
    }

    private static float[] BuildCos()
    {
        var c = new float[64];
        for (int u = 0; u < 8; u++)
            for (int x = 0; x < 8; x++)
                c[u * 8 + x] = (float)((u == 0 ? Math.Sqrt(0.5) : 1.0) / 2.0 * Math.Cos((2 * x + 1) * u * Math.PI / 16));
        return c;
    }

    private static void WriteHeaders(Stream s, int width, int height, bool subsample, int[] lumaQ, int[] chromaQ, int dpi)
    {
        s.WriteByte(0xFF); s.WriteByte(0xD8); // SOI

        // APP0 JFIF 1.01 with the resolution in dots per inch.
        int density = Math.Clamp(dpi, 1, 65535);
        Marker(s, 0xE0, [(byte)'J', (byte)'F', (byte)'I', (byte)'F', 0, 1, 1, 1,
            (byte)(density >> 8), (byte)density, (byte)(density >> 8), (byte)density, 0, 0]);

        var dqt = new byte[2 * 65];
        dqt[0] = 0;
        dqt[65] = 1;
        for (int k = 0; k < 64; k++)
        {
            dqt[1 + k] = (byte)lumaQ[ZigZag[k]];
            dqt[66 + k] = (byte)chromaQ[ZigZag[k]];
        }
        Marker(s, 0xDB, dqt);

        byte sampling = subsample ? (byte)0x22 : (byte)0x11;
        Marker(s, 0xC0, [8, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, 3,
            1, sampling, 0, 2, 0x11, 1, 3, 0x11, 1]);

        var dht = new MemoryStream();
        Table(dht, 0x00, DcLumaBits, DcValues);
        Table(dht, 0x10, AcLumaBits, AcLumaValues);
        Table(dht, 0x01, DcChromaBits, DcValues);
        Table(dht, 0x11, AcChromaBits, AcChromaValues);
        Marker(s, 0xC4, dht.ToArray());

        Marker(s, 0xDA, [3, 1, 0x00, 2, 0x11, 3, 0x11, 0, 63, 0]);
    }

    private static void Table(Stream s, byte classAndId, byte[] bits, byte[] values)
    {
        s.WriteByte(classAndId);
        s.Write(bits);
        s.Write(values);
    }

    private static void Marker(Stream s, byte marker, byte[] payload)
    {
        s.WriteByte(0xFF);
        s.WriteByte(marker);
        int length = payload.Length + 2;
        s.WriteByte((byte)(length >> 8));
        s.WriteByte((byte)length);
        s.Write(payload);
    }

    private sealed class HuffmanTable
    {
        public readonly int[] Codes = new int[256];
        public readonly int[] Lengths = new int[256];

        public HuffmanTable(byte[] bits, byte[] values)
        {
            int code = 0, k = 0;
            for (int length = 1; length <= 16; length++)
            {
                for (int i = 0; i < bits[length - 1]; i++)
                {
                    Codes[values[k]] = code;
                    Lengths[values[k]] = length;
                    code++;
                    k++;
                }
                code <<= 1;
            }
        }
    }

    private sealed class BitWriter(Stream output)
    {
        private int _buffer;
        private int _count;

        public void Write(int value, int length)
        {
            for (int i = length - 1; i >= 0; i--)
            {
                _buffer = (_buffer << 1) | ((value >> i) & 1);
                if (++_count == 8) Emit();
            }
        }

        public void Flush()
        {
            if (_count == 0) return;
            _buffer = (_buffer << (8 - _count)) | ((1 << (8 - _count)) - 1); // pad with ones
            Emit();
        }

        private void Emit()
        {
            output.WriteByte((byte)_buffer);
            if (_buffer == 0xFF) output.WriteByte(0); // byte stuffing
            _buffer = 0;
            _count = 0;
        }
    }
}
