using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Threading.Tasks.Dataflow;
using LogGrokX.Data.Index;
using LogGrokX.Data.Monikers;

namespace LogGrokX.Data;

public sealed class ParsedBufferConsumer : IDisposable
{
    private readonly LineIndex _lineIndex;
    private readonly Indexer _indexer;
    private readonly TimeIndex _timeIndex;
    private readonly StringPool _pool;
    private readonly Func<ILineParser> _createParser;
    private readonly ConcurrentBag<ILineParser> _parsers = new();
    private readonly TransformBlock<LineBatch, LineBatch> _queue;
    private readonly CancellationTokenSource _stop = new();
    // Buffers for very long lines are too big for the pool. Such batches are processed one at a time in one buffer.
    private readonly SemaphoreSlim _largeBatchSlot = new(1);
    private string? _largeBuffer;
    private readonly Task _consumingTask;
    private long? _totalBytesRead;
    private Exception? _loadError;
    private int _disposed;

    public ParsedBufferConsumer(LineIndex lineIndex, Indexer indexer, LogMetaInformation meta, StringPool pool,
        TimeIndex timeIndex)
        : this(lineIndex, indexer, meta, pool, timeIndex, () => new RegexBasedLineParser(meta, true),
            Math.Clamp(Environment.ProcessorCount - 2, 1, 4))
    {
    }

    internal ParsedBufferConsumer(LineIndex lineIndex, Indexer indexer, LogMetaInformation meta, StringPool pool,
        TimeIndex timeIndex, Func<ILineParser> createParser, int workers)
    {
        _lineIndex = lineIndex;
        _indexer = indexer;
        _timeIndex = timeIndex;
        _pool = pool;
        _createParser = createParser;
        _queue = new TransformBlock<LineBatch, LineBatch>(Parse, new ExecutionDataflowBlockOptions
        {
            MaxDegreeOfParallelism = workers,
            BoundedCapacity = workers + 2,
            EnsureOrdered = true
        });
        try
        {
            ComponentCount = meta.IndexedFieldNumbers.Length;
        }
        catch (Exception error)
        {
            Abort(error);
            _consumingTask = Task.CompletedTask;
            return;
        }

        _consumingTask = ConsumeAsync();
    }

    internal int ComponentCount { get; }

    internal void Add(LineBatch batch)
    {
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            if (batch.IsLarge)
            {
                _largeBatchSlot.Wait(_stop.Token);
                batch.LargeBatchSlot = _largeBatchSlot;
            }

            if (!_queue.SendAsync(batch).GetAwaiter().GetResult())
                throw new InvalidOperationException("The indexing queue is closed.");
        }
        catch (Exception error)
        {
            batch.Dispose();
            if (error is OperationCanceledException)
                throw new InvalidOperationException("The indexing queue is closed.", error);
            throw;
        }
    }

    public void CompleteAdding(long totalBytesRead, Exception? error = null)
    {
        _loadError = error;
        _totalBytesRead = totalBytesRead;
        _queue.Complete();
    }

    internal void Cancel()
    {
        _stop.Cancel();
        _queue.Complete();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        // The loader may have read the whole file already, so the queued batches are cancelled here.
        Cancel();
        try
        {
            _consumingTask.GetAwaiter().GetResult();
        }
        finally
        {
            _stop.Dispose();
        }
    }

    private LineBatch Parse(LineBatch batch)
    {
        // Faulting the block would discard queued pooled buffers. Return failures in order instead.
        try
        {
            _stop.Token.ThrowIfCancellationRequested();
            if (!_parsers.TryTake(out var parser))
                parser = _createParser();

            batch.Parse(parser, _pool, _stop.Token, batch.IsLarge ? _largeBuffer : null);
            if (batch.IsLarge)
                _largeBuffer = batch.Buffer;
            _parsers.Add(parser);
        }
        catch (Exception error)
        {
            batch.Error = error;
        }

        return batch;
    }

    private async Task ConsumeAsync()
    {
        long lastOffset = 0;
        long parsedEnd = 0;
        try
        {
            await foreach (var batch in _queue.ReceiveAllAsync().ConfigureAwait(false))
            {
                using (batch)
                {
                    if (_stop.IsCancellationRequested)
                        break;

                    Publish(batch, ref lastOffset);
                    parsedEnd = batch.ParsedEnd;
                    if (batch.Error is { } error)
                    {
                        Cancel();
                        _lineIndex.Finish(parsedEnd - lastOffset, error);
                        Trace.TraceError($"Parsing failed: {error}");
                        return;
                    }
                }
            }

            if (!_stop.IsCancellationRequested && _totalBytesRead is { } size)
                _lineIndex.Finish(size - lastOffset, _loadError);
            else
                _lineIndex.Finish(parsedEnd - lastOffset, new OperationCanceledException());
        }
        catch (Exception error)
        {
            Abort(error);
        }
        finally
        {
            _largeBuffer = null;
            if (_stop.IsCancellationRequested)
            {
                await foreach (var pending in _queue.ReceiveAllAsync().ConfigureAwait(false))
                    pending.Dispose();
            }
        }
    }

    private unsafe void Publish(LineBatch batch, ref long lastOffset)
    {
        var offset = 0;
        fixed (char* buffer = batch.Buffer)
        {
            for (var i = 0; i < batch.ParsedCount; i++)
            {
                var meta = LineMetaInformation.Get(buffer + offset, ComponentCount);
                lastOffset = batch.StartOffset + meta.LineOffsetFromBufferStart;
                var lineNumber = _lineIndex.Add(lastOffset);
                _timeIndex.Add(batch.GetTicks(i));
                _indexer.Add(new IndexKey(batch.Buffer, offset, ComponentCount), lineNumber);
                offset += meta.TotalSizeWithPayloadCharsAligned;
            }
        }
    }

    private void Abort(Exception error)
    {
        Cancel();
        _timeIndex.Truncate(_lineIndex.Count);
        _lineIndex.Abort(error);
        if (error is not OperationCanceledException)
            Trace.TraceError($"Indexing failed: {error}");
    }
}
