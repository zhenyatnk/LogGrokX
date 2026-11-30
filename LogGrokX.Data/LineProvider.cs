using LogGrokX.Data.Virtualization;
using System;
using System.Buffers;
using System.IO;
using System.Text;

namespace LogGrokX.Data
{
    public class LineProvider : IItemProvider<(int, string)>, IDisposable
    {
        private readonly Func<Stream> _streamFactory;
        private readonly ILineIndex _lineIndex;
        private readonly Encoding _encoding;
        private readonly object _sync = new();
        private Stream? _stream;
        private bool _disposed;

        public LineProvider(ILineIndex lineIndex, LogFile logFile)
        {
            _streamFactory = logFile.Open;
            _encoding = logFile.Encoding;
            _lineIndex = lineIndex;
        }

        public int Count => _lineIndex.Count;

        public void Fetch(int start, Span<(int, string)> values)
        {
            var (startOffset, _) = _lineIndex.GetLine(start);
            var count = values.Length;
            var (lastLineOffset, lastLineLength) = _lineIndex.GetLine(start + count - 1);

            var sizeLong = lastLineOffset + lastLineLength - startOffset;
            if (sizeLong is < 0 or > int.MaxValue)
                throw new InvalidOperationException(
                    $"Cannot fetch lines [{start}..{start + count - 1}]: byte range {sizeLong} is out of Int32 range.");
            var size = (int)sizeLong;

            using var owner = MemoryPool<byte>.Shared.Rent(size);

            var span = owner.Memory.Span.Slice(0, size);

            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                _stream ??= _streamFactory();
                _stream.Seek(startOffset, SeekOrigin.Begin);
                _stream.ReadExactly(span);
            }

            using var poolOwner = MemoryPool<(long, int)>.Shared.Rent(count);
            var lineIndices = poolOwner.Memory.Span.Slice(0, count);
            _lineIndex.Fetch(start, lineIndices);
            
            for (var i = 0; i < count; i++)
            {
                var (offset, len) = lineIndices[i];
                var lineSpan = span.Slice((int)(offset - startOffset), len);
                values[i] = (start+i, _encoding.GetString(lineSpan));
            }
        }

        public void Dispose()
        {
            lock (_sync)
            {
                _disposed = true;
                _stream?.Dispose();
                _stream = null;
            }
        }
    }
}
