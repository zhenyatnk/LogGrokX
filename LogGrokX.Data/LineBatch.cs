using System;
using System.Buffers;
using System.Text;
using System.Threading;
using LogGrokX.Data.Monikers;

namespace LogGrokX.Data;

internal sealed class LineBatch(Encoding encoding, long startOffset, int firstLineSize, int components) : IDisposable
{
    private const int BatchSize = 256 * 1024;
    private readonly int _metaSize = LineMetaInformation.GetSizeChars(components);
    private readonly byte[] _bytes = ArrayPool<byte>.Shared.Rent(Math.Max(BatchSize, firstLineSize));
    private readonly PooledList<(int Offset, int End)> _lines = new(2048);
    private int _length;
    private int _charCount;
    private StringPool? _pool;
    private long[]? _ticks;

    public long StartOffset { get; } = startOffset;
    public long ParsedEnd { get; private set; } = startOffset;
    public string Buffer { get; private set; } = string.Empty;
    public int ParsedCount { get; private set; }
    public bool IsDisposed { get; private set; }
    public Exception? Error { get; set; }
    public bool IsLarge => _charCount > StringPool.MaxPooledStringSize;
    public SemaphoreSlim? LargeBatchSlot { get; set; }
    public long GetTicks(int index) => _ticks![index];

    public bool TryAppend(long offset, ReadOnlySpan<byte> data)
    {
        // Leave one character for alignment and keep both rentals in the 256K pool buckets.
        var required = checked(encoding.GetMaxCharCount(data.Length) + _metaSize + 1);
        if (_lines.Count > 0 && (data.Length > BatchSize - _length || required > BatchSize - _charCount ||
            offset - StartOffset > int.MaxValue))
            return false;

        data.CopyTo(_bytes.AsSpan(_length));
        _length += data.Length;
        _lines.Add((checked((int)(offset - StartOffset)), _length));
        _charCount += required;
        return true;
    }

    public unsafe void Parse(ILineParser parser, StringPool pool, CancellationToken token, string? largeBuffer = null)
    {
        _ticks = ArrayPool<long>.Shared.Rent(_lines.Count);
        Buffer = largeBuffer?.Length >= _charCount ? largeBuffer : pool.Rent(_charCount);
        _pool = pool;

        var byteStart = 0;
        var charStart = 0;
        fixed (char* buffer = Buffer)
        {
            for (var i = 0; i < _lines.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                var (offset, end) = _lines[i];
                var textStart = charStart + _metaSize;
                var chars = new Span<char>(buffer + textStart, Buffer.Length - textStart);
                var length = encoding.GetChars(_bytes.AsSpan(byteStart, end - byteStart), chars);
                var meta = LineMetaInformation.Get(buffer + charStart, components);
                if (parser.TryParse(Buffer, textStart, length, meta.ParsedLineComponents, out var ticks))
                {
                    meta.LineOffsetFromBufferStart = offset;
                    _ticks[ParsedCount++] = ticks;
                    charStart += meta.TotalSizeWithPayloadCharsAligned;
                }

                ParsedEnd = StartOffset + offset + (end - byteStart);
                byteStart = end;
            }
        }
    }

    public void Dispose()
    {
        if (IsDisposed)
            return;

        IsDisposed = true;
        ArrayPool<byte>.Shared.Return(_bytes);
        _lines.Dispose();
        if (_ticks != null)
            ArrayPool<long>.Shared.Return(_ticks);
        _pool?.Return(Buffer);
        LargeBatchSlot?.Release();
    }
}
