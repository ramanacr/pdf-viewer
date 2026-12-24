using System;
using System.IO;
using System.IO.Compression;

namespace PdfEngine.Vector.Streams;

/// <summary>
/// Reads the decoded bytes of a Flate stream (its predictor undone) piece by piece, for an image
/// whose samples together are more than <see cref="Limits.PdfSecurityLimits.MaxDecodedStreamBytes"/>.
/// It holds one predictor row and the inflater's window, never the decoded stream; the caller
/// bounds the work by the bytes it asks for.
/// </summary>
/// <remarks>
/// Damaged data is read as <see cref="PdfStreamDecoder"/> reads it: raw deflate when there is no
/// usable zlib header, and what came before the damage when some of it could be inflated.
/// </remarks>
internal sealed class FlateSampleReader : IDisposable
{
    /// <summary>The longest predictor row read this way (hostile /Columns would size the row buffers).</summary>
    private const long MaxPredictorRowBytes = 16 * 1024 * 1024;

    private readonly byte[] _input;
    private readonly int _predictor, _colors, _bitsPerComponent, _bytesPerPixel;
    private Stream _inflater;
    private bool _zlib = true, _any, _ended;

    // One predictor row: [tag] data as inflated, the row before it (PNG only), and what is left to hand out.
    private readonly byte[] _encoded = [];
    private byte[] _row = [], _prior = [];
    private int _rowPosition, _rowLength;

    private FlateSampleReader(byte[] input, int predictor, int colors, int bitsPerComponent, int rowBytes)
    {
        _input = input;
        (_predictor, _colors, _bitsPerComponent) = (predictor, colors, bitsPerComponent);
        _bytesPerPixel = (int)Math.Max(1, ((long)colors * bitsPerComponent + 7) / 8);
        if (predictor > 1)
        {
            _encoded = new byte[rowBytes + (predictor >= 10 ? 1 : 0)];
            _row = new byte[rowBytes];
            _prior = new byte[rowBytes];
        }
        _inflater = new ZLibStream(new MemoryStream(input, writable: false), CompressionMode.Decompress);
    }

    /// <summary>A reader with /DecodeParms values as they stand in the file, or null when a predictor row is too long to hold.</summary>
    public static FlateSampleReader? TryCreate(byte[] input, int predictor, int columns, int colors, int bitsPerComponent)
    {
        // Out-of-range values fall back as in PredictorDecoder.
        if (predictor is not (2 or (>= 10 and <= 15))) predictor = 1;
        columns = Math.Max(1, columns);
        colors = Math.Max(1, colors);
        if (bitsPerComponent is not (1 or 2 or 4 or 8 or 16)) bitsPerComponent = 8;
        long rowBytes = 0;
        if (predictor > 1)
        {
            // columns × colors fits a long; the bits per component could take the product past it.
            long samples = (long)columns * colors;
            if (samples > MaxPredictorRowBytes * 8) return null;
            rowBytes = (samples * bitsPerComponent + 7) / 8;
            if (rowBytes > MaxPredictorRowBytes) return null;
        }
        return new FlateSampleReader(input, predictor, colors, bitsPerComponent, (int)rowBytes);
    }

    /// <summary>Fills <paramref name="buffer"/>; returns fewer bytes only at the end of the data.</summary>
    public int Read(Span<byte> buffer)
    {
        if (_predictor <= 1) return Inflate(buffer);
        int done = 0;
        while (done < buffer.Length)
        {
            if (_rowPosition == _rowLength && !NextRow()) break;
            int count = Math.Min(buffer.Length - done, _rowLength - _rowPosition);
            _row.AsSpan(_rowPosition, count).CopyTo(buffer[done..]);
            _rowPosition += count;
            done += count;
        }
        return done;
    }

    private bool NextRow()
    {
        int read = Inflate(_encoded);
        _rowPosition = _rowLength = 0;
        if (_predictor == 2)
        {
            if (read == 0) return false;
            _encoded.AsSpan(0, read).CopyTo(_row);
            PredictorDecoder.UndoTiffRow(_row.AsSpan(0, read), _colors, _bitsPerComponent);
            _rowLength = read;
            return true;
        }
        if (read <= 1) return false; // nothing, or a tag without data
        (_row, _prior) = (_prior, _row);
        PredictorDecoder.UnfilterPngRow(_encoded[0], _encoded.AsSpan(1, read - 1), _row, _prior, _bytesPerPixel);
        _rowLength = read - 1;
        return true;
    }

    private int Inflate(Span<byte> buffer)
    {
        int done = 0;
        while (done < buffer.Length && !_ended)
        {
            int read;
            try
            {
                read = _inflater.Read(buffer[done..]);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException)
            {
                if (!_any && _zlib)
                {
                    // No usable zlib header: raw deflate, after a plausible header.
                    _zlib = false;
                    _inflater.Dispose();
                    int offset = _input.Length > 2 && (_input[0] & 0x0F) == 8 ? 2 : 0;
                    _inflater = new DeflateStream(new MemoryStream(_input, offset, _input.Length - offset, writable: false), CompressionMode.Decompress);
                    continue;
                }
                if (!_any) throw new Diagnostics.PdfSyntaxException("FlateDecode stream data is corrupt.");
                read = 0;
            }
            if (read == 0) _ended = true;
            else _any = true;
            done += read;
        }
        return done;
    }

    public void Dispose() => _inflater.Dispose();
}
