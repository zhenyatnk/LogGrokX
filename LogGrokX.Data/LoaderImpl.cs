using System;
using System.Buffers;
using System.IO;
using System.Threading;

namespace LogGrokX.Data
{
    public class LoaderImpl
    {
        private const int MaxPooledBufferSize = 8 * 1024 * 1024;
        private const int DefaultMaxLineSize = MaxPooledBufferSize;
        internal const int MinSplitLineSize = DefaultMaxLineSize - sizeof(int);
        private readonly int _bufferSize;
        private readonly int _maxLineSize;
        private readonly ILineDataConsumer _lineDataConsumer;

        public LoaderImpl(int bufferSize, ILineDataConsumer lineDataConsumer, int maxLineSize = DefaultMaxLineSize)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bufferSize);
            _bufferSize = bufferSize;
            _maxLineSize = Math.Max(bufferSize, maxLineSize);
            _lineDataConsumer = lineDataConsumer;
        }

        private static void ReturnBuffer(byte[] buffer)
        {
            if (buffer.Length <= MaxPooledBufferSize)
                ArrayPool<byte>.Shared.Return(buffer);
        }

        public void Load(Stream stream, ReadOnlySpan<byte> cr, ReadOnlySpan<byte> lf, CancellationToken cancellationToken)
        {
            long bytesProcessed = 0;
            ReadLines(stream, cr, lf, cancellationToken, ref bytesProcessed);
            _lineDataConsumer.CompleteAdding(bytesProcessed);
        }

        internal void ReadLines(Stream stream, ReadOnlySpan<byte> cr, ReadOnlySpan<byte> lf,
            CancellationToken cancellationToken, ref long bytesProcessed)
        {
            if (cr.IsEmpty || cr.Length != lf.Length)
                throw new ArgumentException("The line separators must have the same nonzero byte length.");

            var unitSize = cr.Length;
            var inSeparator = false;
            var capacity = _bufferSize;
            var length = 0;
            var lineStart = 0;
            var scanOffset = 0;
            var bufferOffset = bytesProcessed;
            var buffer = ArrayPool<byte>.Shared.Rent(capacity);

            try
            {
                while (!cancellationToken.IsCancellationRequested)
                {
                    var bytesRead = stream.Read(buffer.AsSpan(length, capacity - length));
                    if (bytesRead == 0)
                    {
                        if (lineStart < length)
                            _lineDataConsumer.AddLineData(bufferOffset + lineStart, buffer.AsSpan(lineStart, length - lineStart));
                        bytesProcessed = bufferOffset + length;
                        return;
                    }

                    length += bytesRead;
                    var data = buffer.AsSpan(0, length);
                    while (scanOffset <= length - unitSize)
                    {
                        if (unitSize == 1 && !inSeparator)
                        {
                            var next = data[scanOffset..].IndexOfAny(cr[0], lf[0]);
                            if (next < 0)
                            {
                                scanOffset = length;
                                break;
                            }

                            scanOffset += next + 1;
                            inSeparator = true;
                            continue;
                        }

                        var unit = data.Slice(scanOffset, unitSize);
                        var isSeparator = unit.SequenceEqual(cr) || unit.SequenceEqual(lf);
                        if (inSeparator && !isSeparator && scanOffset > lineStart)
                        {
                            _lineDataConsumer.AddLineData(bufferOffset + lineStart, data[lineStart..scanOffset]);
                            lineStart = scanOffset;
                            bytesProcessed = bufferOffset + lineStart;
                        }

                        inSeparator = isSeparator;
                        scanOffset += unitSize;
                    }

                    if (length < capacity)
                        continue;

                    if (lineStart == 0 && capacity >= _maxLineSize && scanOffset > 0)
                    {
                        lineStart = FindSplitOffset(data[..scanOffset], lf);
                        _lineDataConsumer.AddLineData(bufferOffset, data[..lineStart]);
                        bytesProcessed = bufferOffset + lineStart;
                    }

                    var tail = data[lineStart..];
                    var nextCapacity = capacity;
                    if (lineStart == 0)
                        nextCapacity = (int)Math.Min(capacity * 2L, Math.Max(_maxLineSize, unitSize));
                    else if (capacity > _bufferSize && tail.Length < _bufferSize)
                        nextCapacity = _bufferSize;

                    if (nextCapacity == capacity)
                    {
                        tail.CopyTo(buffer);
                    }
                    else
                    {
                        var nextBuffer = ArrayPool<byte>.Shared.Rent(nextCapacity);
                        tail.CopyTo(nextBuffer);
                        ReturnBuffer(buffer);
                        buffer = nextBuffer;
                        capacity = nextCapacity;
                    }

                    length = tail.Length;
                    bufferOffset += lineStart;
                    scanOffset -= lineStart;
                    lineStart = 0;
                }
            }
            finally
            {
                ReturnBuffer(buffer);
            }
        }

        // Moves the split back so that a UTF-8 sequence or a UTF-16 surrogate pair stays in one piece.
        private static int FindSplitOffset(ReadOnlySpan<byte> line, ReadOnlySpan<byte> lf)
        {
            var offset = line.Length;
            if (lf.Length == sizeof(char))
            {
                var highByte = line[offset - (lf[0] == 0 ? 2 : 1)];
                if ((highByte & 0xFC) == 0xD8)
                    offset -= sizeof(char);
            }
            else if (lf.Length == 1)
            {
                const int maxUtf8SequenceLength = 4;
                for (var length = 1; length < maxUtf8SequenceLength && length < line.Length; length++)
                {
                    var value = line[^length];
                    if (value < 0x80)
                        break;
                    if (value < 0xC0)
                        continue;

                    var sequenceLength = value >= 0xF0 ? 4 : value >= 0xE0 ? 3 : 2;
                    if (length < sequenceLength)
                        offset -= length;
                    break;
                }
            }

            return offset > 0 ? offset : line.Length;
        }
    }
}
