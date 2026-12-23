using System;
using System.Buffers;
using System.IO;
using System.Threading;

namespace LogGrokX.Data
{
    public class LoaderImpl
    {
        private const int MaxPooledBufferSize = 8 * 1024 * 1024;
        private readonly int _bufferSize;
        private readonly ILineDataConsumer _lineDataConsumer;

        public LoaderImpl(int bufferSize, ILineDataConsumer lineDataConsumer)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bufferSize);
            _bufferSize = bufferSize;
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
                        if (inSeparator && !isSeparator)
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

                    var tail = data[lineStart..];
                    var nextCapacity = capacity;
                    if (lineStart == 0)
                        nextCapacity = checked(capacity * 2);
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
    }
}
