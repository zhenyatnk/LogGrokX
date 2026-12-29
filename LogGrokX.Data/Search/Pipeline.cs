using System;
using System.Buffers;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using LogGrokX.Data.Index;

namespace LogGrokX.Data.Search;

public class Pipeline
{
    private readonly Regex _regex;
    private readonly BlockSearchFilter? _blockFilter;
    private readonly LogModelFacade _logModelFacade;
    private readonly (int StartLine, int EndLine)? _lineRange;
    private const int MaxSearchSizeLines = 1024;
    private readonly StringPool _stringPool = new();
    private readonly int _maxOverlapBytes;
    private readonly int? _snapshotCount;
    private readonly RegexPool _regexPool;

    private uint? _id;

    public Pipeline(RegexPool regexPool,
        LogModelFacade logModelFacade,
        (int StartLine, int EndLine)? lineRange = null, int? snapshotCount = null)
    {
        var regex = regexPool.Regex;
        _regex = regex;
        _blockFilter = BlockSearchFilter.Create(regex, logModelFacade.LogFile.Encoding);
        _logModelFacade = logModelFacade;
        _lineRange = lineRange;
        _snapshotCount = snapshotCount;
        _maxOverlapBytes = snapshotCount.HasValue
            ? logModelFacade.LogFile.Encoding.GetMaxByteCount(SplitLineSearch.OverlapSize)
            : SplitLineSearch.OverlapSize;
        _regexPool = regexPool;
    }

    // The merged view searches many files in turn, and idle scanners cost more than searching a small file.
    internal int ScannerCount => _snapshotCount is { } count
        ? Math.Clamp((count - 1) / MaxSearchSizeLines + 1, 1, Environment.ProcessorCount)
        : Environment.ProcessorCount;

    private void Trace(string message)
    {
        // A merged search runs a pipeline for every file.
        if (_snapshotCount.HasValue)
            return;

        unchecked
        {
            _id ??= (uint)GetHashCode();
        }

        System.Diagnostics.Trace.TraceInformation($"Search({_regex}, {_id}): {message}");
    }

    public Task StartSearch(SubIndexer searchIndexer, SearchLineIndex lineIndex, Search.Progress progress,
        CancellationToken cancellationToken)
    {
        return StartSearch(Publish, progress, cancellationToken);

        void Publish(PooledList<int> matches)
        {
            for (var i = 0; i < matches.Count; i++)
            {
                var index = matches[i];
                var key = _logModelFacade.Indexer.GetIndexKeyNum(index);
                searchIndexer.Add(key, lineIndex.Add(index));
            }
        }
    }

    internal async Task StartSearch(Action<PooledList<int>> publish, Search.Progress? progress,
        CancellationToken cancellationToken)
    {
        var timestamp = DateTime.Now;

        Trace($"Search started.");

        var encoding = _logModelFacade.LogFile.Encoding;
        var sourceLineIndex = _logModelFacade.LineIndex;

        using var workersCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var token = workersCancellation.Token;
        var searchResultsChannel = Channel.CreateBounded<ValueTask<PooledList<int>?>>(
            new BoundedChannelOptions(Environment.ProcessorCount)
            {
                FullMode = BoundedChannelFullMode.Wait,
                AllowSynchronousContinuations = true,
                SingleWriter = true,
                SingleReader = true
            });

        var searchTasksChannel = Channel.CreateBounded<(IMemoryOwner<byte> memory, int size, int startLine, int endLine,
            ValueTaskSource<PooledList<int>?> result)>(
            new BoundedChannelOptions(Environment.ProcessorCount)
            {
                FullMode = BoundedChannelFullMode.Wait,
                // Keep the snapshot reader free to queue the next block while the current one is scanned.
                AllowSynchronousContinuations = !_snapshotCount.HasValue,
                SingleWriter = true,
                SingleReader = false
            });


        // The workers check the token themselves: they must run even after cancellation to complete the channels.
        var producer = Task.Run(() => RunWorkerAsync(async () =>
        {
            try
            {
                token.ThrowIfCancellationRequested();
                await LoadBuffersWorker(_logModelFacade, progress, searchResultsChannel.Writer, searchTasksChannel.Writer, token);
            }
            finally
            {
                searchTasksChannel.Writer.TryComplete();
                searchResultsChannel.Writer.TryComplete();
            }
        }), CancellationToken.None);
        var scanners = searchTasksChannel.StartConsumers(reader => RunWorkerAsync(
            () => SearchInBufferWorker(sourceLineIndex, encoding, reader, token)), ScannerCount);
        var resultsProcessor = Task.Run(() => RunWorkerAsync(() =>
            ProcessSearchResultsWorker(publish, searchResultsChannel.Reader, token)), CancellationToken.None);

        try
        {
            await Task.WhenAll(FinishScanningAsync(), resultsProcessor).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
        }
        finally
        {
            while (searchResultsChannel.Reader.TryRead(out var pendingResult))
                (await pendingResult.ConfigureAwait(false))?.Dispose();
        }

        Trace($"Search finished, spent: {DateTime.Now - timestamp}");

        async Task RunWorkerAsync(Func<Task> worker)
        {
            try
            {
                await worker().ConfigureAwait(false);
            }
            catch
            {
                workersCancellation.Cancel();
                throw;
            }
        }

        async Task FinishScanningAsync()
        {
            try
            {
                await Task.WhenAll(producer, scanners).ConfigureAwait(false);
            }
            finally
            {
                while (searchTasksChannel.Reader.TryRead(out var pending))
                {
                    pending.memory.Dispose();
                    pending.result.SetResult(null);
                }
            }
        }
    }

    private async Task LoadBuffersWorker(LogModelFacade logModelFacade, Search.Progress? progress,
        ChannelWriter<ValueTask<PooledList<int>?>> resultChannelWriter,
        ChannelWriter<(IMemoryOwner<byte> memory, int size, int startLine, int endLine, ValueTaskSource<PooledList<int>?> result)> searchTasksChannelWriter,
        CancellationToken cancellationToken)
    {
        Trace("LoadBuffersWorker started");
        var sourceLineIndex = logModelFacade.LineIndex;
        await using var stream = logModelFacade.LogFile.OpenForSequentialRead();
        await foreach (var (start, count) in
                       sourceLineIndex.FetchRanges(cancellationToken, _snapshotCount))
        {
            var segmentStart = start;
            var segmentEnd = start + count;
            if (_lineRange is { } lineRange)
            {
                segmentStart = Math.Max(segmentStart, lineRange.StartLine);
                segmentEnd = Math.Min(segmentEnd, lineRange.EndLine);
                if (segmentStart >= segmentEnd)
                    continue;
            }

            var current = segmentStart;
            while (current < segmentEnd && !cancellationToken.IsCancellationRequested)
            {
                var end = Math.Min(current + MaxSearchSizeLines, segmentEnd) - 1;

                var (firstLineOffset, _) = sourceLineIndex.GetLine(current);
                var (lastLineOffset, lastLineLength) = sourceLineIndex.GetLine(end);
                while (end > current && lastLineOffset + lastLineLength - firstLineOffset > LineProvider.MaxLineLength)
                {
                    end = current + (end - current) / 2;
                    (lastLineOffset, lastLineLength) = sourceLineIndex.GetLine(end);
                }

                var size = checked((int)(lastLineOffset + Math.Min(lastLineLength, LineProvider.MaxLineLength) -
                    firstLineOffset));
                var source = new ValueTaskSource<PooledList<int>?>();
                var overlapSize = lastLineLength >= LoaderImpl.MinSplitLineSize ? SplitLineSearch.OverlapSize : 0;
                if (overlapSize > 0 && _snapshotCount is { } limit)
                {
                    overlapSize = end + 1 < limit && lastLineLength <= LineProvider.MaxLineLength
                        ? Math.Min(_maxOverlapBytes, sourceLineIndex.GetLine(end + 1).length)
                        : 0;
                }
                var memoryOwner = MemoryPool<byte>.Shared.Rent(size + overlapSize);
                try
                {
                    stream.Seek(firstLineOffset, SeekOrigin.Begin);
                    stream.ReadExactly(memoryOwner.Memory.Span[..size]);
                    if (overlapSize > 0)
                        size += stream.ReadAtLeast(memoryOwner.Memory.Span.Slice(size, overlapSize), overlapSize, false);
                    await resultChannelWriter.WriteAsync(new ValueTask<PooledList<int>?>(source, 0), cancellationToken);
                    await searchTasksChannelWriter.WriteAsync((memoryOwner, size, current, end, source), cancellationToken);
                }
                catch
                {
                    memoryOwner.Dispose();
                    source.SetResult(null);
                    throw;
                }

                if (progress != null)
                {
                    var totalCountEstimate = sourceLineIndex.Count / logModelFacade.LoadProgress * 100.0;
                    progress.Value = current / totalCountEstimate;
                }
                current = end + 1;
            }
        }

        Trace("LoadBuffersWorker finished");
    }

    private async Task SearchInBufferWorker(LineIndex lineIndex, Encoding encoding,
        ChannelReader<(IMemoryOwner<byte> memory, int size, int startLine, int endLine, ValueTaskSource<PooledList<int>?> result)>
            searchTasksChannelReader,
        CancellationToken cancellationToken)
    {
        Trace("SearchInBufferWorker started");
        var counter = 0;
        var stringBuffer = _stringPool.Rent(2048);

        try
        {
            await foreach (var (memory, size, startLine, endLine, resultTaskSource) in searchTasksChannelReader.ReadAllAsync(
                               cancellationToken))
            {
                var result = new PooledList<int>();
                try
                {
                    using (memory)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var regex = _regexPool.Rent();
                        SearchInBufferRegex(regex, memory.Memory[..size], startLine, endLine, lineIndex, encoding,
                            ref stringBuffer, result, cancellationToken);
                        _regexPool.Return(regex);
                    }
                }
                catch
                {
                    result.Dispose();
                    resultTaskSource.SetResult(null);
                    throw;
                }

                counter++;
                resultTaskSource.SetResult(result);
            }
        }
        finally
        {
            _stringPool.Return(stringBuffer);
        }
        Trace($"SearchInBufferWorker finished, processed {counter} chunks of data");
    }

    private void SearchInBufferRegex(Regex regex, Memory<byte> memory, int start, int end,
        LineIndex lineIndex, Encoding encoding, ref string stringBuffer, PooledList<int> result,
        CancellationToken cancellationToken)
    {
        if (_blockFilter?.CanSkip(memory.Span) == true)
            return;

        var lineCount = end - start + 1;
        using var offsets = new PooledList<(long offset, int length)>(lineCount);
        lineIndex.Fetch(start, offsets.AllocateSpan(lineCount));

        var (firstLineOffset, firstLineLength) = offsets[0];

        var currentLineOffset = firstLineOffset;
        var currentLineLength = Math.Min(firstLineLength, LineProvider.MaxLineLength);
        var index = start;
        var memorySpan = memory.Span;
        do
        {
            var lineStart = (int)(currentLineOffset - firstLineOffset);
            var overlapSize = currentLineLength >= LoaderImpl.MinSplitLineSize
                ? Math.Min(_maxOverlapBytes, memorySpan.Length - lineStart - currentLineLength)
                : 0;
            var charCount = encoding.GetMaxCharCount(currentLineLength) + encoding.GetMaxCharCount(overlapSize);

            if (stringBuffer.Length < charCount)
            {
                _stringPool.Return(stringBuffer);
                stringBuffer = _stringPool.Rent(charCount);
            }

            var bytes = memorySpan.Slice(lineStart, currentLineLength);
            var overlapLength = 0;
            int stringLength;
            unsafe
            {
                fixed (char* stringPointer = stringBuffer.AsSpan())
                {
                    var chars = new Span<char>(stringPointer, charCount);
                    stringLength = encoding.GetChars(bytes, chars);
                    if (overlapSize > 0 && !SplitLineSearch.IsTerminated(chars[..stringLength]))
                    {
                        var overlap = chars[stringLength..];
                        overlapLength = encoding.GetChars(
                            memorySpan.Slice(lineStart + currentLineLength, overlapSize), overlap);
                        overlapLength = SplitLineSearch.GetOverlap(overlap[..overlapLength]).Length;
                    }
                }
            }

            var isMatch = overlapLength > 0
                ? SplitLineSearch.IsMatch(regex, stringBuffer.AsSpan(0, stringLength + overlapLength), stringLength)
                : regex.IsMatch(stringBuffer.AsSpan(0, stringLength).TrimEnd("\r\n"));
            if (isMatch)
            {
                result.Add(index);
            }

            index++;

            if (index > end)
                break;

            (currentLineOffset, currentLineLength) = offsets[index - start];

        } while (!cancellationToken.IsCancellationRequested);
    }

    private async Task ProcessSearchResultsWorker(Action<PooledList<int>> publish,
        ChannelReader<ValueTask<PooledList<int>?>> searchResultsChannelReader,
        CancellationToken cancellationToken)
    {
        Trace("ProcessSearchResultsWorker started");

        await foreach (var searchResult in searchResultsChannelReader.ReadAllAsync(CancellationToken.None))
        {
            using var result = await searchResult;
            if (result == null || cancellationToken.IsCancellationRequested)
                continue;

            publish(result);
        }

        Trace("ProcessSearchResultsWorker finished");
    }
}
