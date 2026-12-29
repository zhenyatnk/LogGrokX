using LogGrokX.Data.Virtualization;
using System;
using System.Buffers;
using System.IO;
using System.Text;
using System.Threading;

namespace LogGrokX.Data
{
    public class LineProvider : IItemProvider<(int, string)>, IDisposable
    {
        private readonly Func<Stream> _streamFactory;
        private readonly ILineIndex _lineIndex;
        private readonly Encoding _encoding;
        private readonly object _sync = new();
        private Stream? _stream;
        private IOException? _readError;
        private volatile bool _disposed;

        public LineProvider(ILineIndex lineIndex, LogFile logFile)
        {
            _streamFactory = logFile.Open;
            _encoding = logFile.Encoding;
            _lineIndex = lineIndex;
            DisplayLines = new DisplayLineProvider(this);
        }

        // A longer record is cut, so that it can still be decoded into a string.
        public const int MaxLineLength = 64 * 1024 * 1024;

        internal int MaxReadSize { get; init; } = MaxLineLength;

        public int Count => _lineIndex.Count;
        public IItemProvider<(int, string)> DisplayLines { get; }
        public bool HasReadError => Volatile.Read(ref _readError) != null;
        public event Action<IOException>? ReadFailed;

        public bool TryFetchForDisplay(int start, Span<(int, string)> values)
        {
            if (HasReadError)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                return false;
            }

            try
            {
                Fetch(start, values);
                return true;
            }
            catch (IOException error)
            {
                ReportReadError(error);
                return false;
            }
        }

        public void ReportReadError(IOException error)
        {
            if (Interlocked.CompareExchange(ref _readError, error, null) == null)
                ReadFailed?.Invoke(error);
        }

        public long GetSize(int start, int count)
        {
            if (count <= 0)
                return 0;

            var (startOffset, _) = _lineIndex.GetLine(start);
            var (lastLineOffset, lastLineLength) = _lineIndex.GetLine(start + count - 1);
            return lastLineOffset + lastLineLength - startOffset;
        }

        public void Fetch(int start, Span<(int, string)> values)
        {
            var (startOffset, _) = _lineIndex.GetLine(start);
            var count = values.Length;
            var (lastLineOffset, lastLineLength) = _lineIndex.GetLine(start + count - 1);

            var sizeLong = lastLineOffset + Math.Min(lastLineLength, MaxLineLength) - startOffset;
            if (sizeLong > MaxReadSize && count > 1)
            {
                var half = count / 2;
                Fetch(start, values[..half]);
                Fetch(start + half, values[half..]);
                return;
            }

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
                var lineSpan = span.Slice((int)(offset - startOffset), Math.Min(len, MaxLineLength));
                values[i] = (start + i, _encoding.GetString(lineSpan));
            }
        }

        private sealed class DisplayLineProvider(LineProvider source) : IItemProvider<(int, string)>
        {
            public int Count => source.Count;

            public long GetSize(int start, int count) => source.GetSize(start, count);

            public void Fetch(int start, Span<(int, string)> values)
            {
                if (source.TryFetchForDisplay(start, values))
                    return;

                // Virtual pages need every slot filled while the view displays the read error.
                for (var i = 0; i < values.Length; i++)
                    values[i] = (start + i, string.Empty);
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
