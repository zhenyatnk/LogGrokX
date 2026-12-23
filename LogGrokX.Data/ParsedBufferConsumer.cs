using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using LogGrokX.Data.Index;
using LogGrokX.Data.Monikers;

namespace LogGrokX.Data
{
    public sealed class ParsedBufferConsumer : IDisposable
    {
        private readonly BlockingCollection<(long startOffset, int lineCount, string buffer)> _queue
            = new(4);

        private readonly LineIndex _lineIndex;
        private readonly Indexer _indexer;
        private readonly LogMetaInformation _logMetaInformation;
        private readonly StringPool _stringPool;
        private readonly TimeIndex _timeIndex;
        private readonly Task _consumingTask;
        private long? _totalBytesRead;
        private Exception? _loadError;
        private int _disposed;

        public ParsedBufferConsumer(
            LineIndex lineIndex,
            Indexer indexer,
            LogMetaInformation logMetaInformation,
            StringPool stringPool,
            TimeIndex timeIndex)
        {
            _lineIndex = lineIndex;
            _indexer = indexer;
            _logMetaInformation = logMetaInformation;
            _stringPool = stringPool;
            _timeIndex = timeIndex;
            _consumingTask = Task.Factory.StartNew(ConsumeBuffers);
        }

        public void AddParsedBuffer(long bufferStartOffset, int lineCount, string parsedBuffer)
        {
            try
            {
                _queue.Add((bufferStartOffset, lineCount, parsedBuffer));
            }
            catch
            {
                _stringPool.Return(parsedBuffer);
                throw;
            }
        }

        public void CompleteAdding(long totalBytesRead, Exception? error = null)
        {
            _loadError = error;
            _totalBytesRead = totalBytesRead;
            _queue.CompleteAdding();
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            _queue.CompleteAdding();
            try
            {
                _consumingTask.GetAwaiter().GetResult();
            }
            catch (Exception exception)
            {
                Trace.TraceError($"Indexing failed: {exception}");
            }
            finally
            {
                while (_queue.TryTake(out var pending))
                    _stringPool.Return(pending.buffer);
                _queue.Dispose();
            }
        }

        private void ConsumeBuffers()
        {
            try
            {
                ConsumeBuffersCore();
            }
            catch (Exception exception)
            {
                _timeIndex.Truncate(_lineIndex.Count);
                _lineIndex.Abort(exception);
                _indexer.Finish();
                throw;
            }
            finally
            {
                _queue.CompleteAdding();
                while (_queue.TryTake(out var pending))
                    _stringPool.Return(pending.buffer);
            }
        }

        private unsafe void ConsumeBuffersCore()
        {
            long lineOffsetFromBufferStart = 0;

            var componentsCount = _logMetaInformation.IndexedFieldNumbers.Length;
            
#pragma warning disable CS8619
            foreach (var (bufferStartOffset, lineCount, buffer) in _queue.GetConsumingEnumerable())
#pragma warning restore CS8619
            {
                try
                {
                    var metaOffset = 0;
                    fixed (char* start = buffer)
                    {
                        for (int idx = 0; idx < lineCount; idx++)
                        {
                            var lineMetaInformation = LineMetaInformation.Get(start + metaOffset, componentsCount);
                            lineOffsetFromBufferStart = bufferStartOffset +
                                                            lineMetaInformation.LineOffsetFromBufferStart;
                            var lineNum = _lineIndex.Add(lineOffsetFromBufferStart);

                            var indexKey = new IndexKey(buffer, metaOffset, componentsCount);
                            _indexer.Add(indexKey, lineNum);
                            metaOffset += lineMetaInformation.TotalSizeWithPayloadCharsAligned;
                        }
                    }
                }
                finally
                {
                    _stringPool.Return(buffer);
                }
            }

            if (_totalBytesRead is { } fileSize)
            {
                _lineIndex.Finish((int) (fileSize - lineOffsetFromBufferStart), _loadError);
                _indexer.Finish();
            }
        }
    }
}
