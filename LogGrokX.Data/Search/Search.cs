using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using LogGrokX.Data.Index;

namespace LogGrokX.Data.Search;

public static class Search
{
    private const double Throttle = 0.01;

    public class Progress
    {
        private readonly TaskCompletionSource<Exception?> _progressCompletionSource =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public double Value
        {
            get => _value;
            set
            {
                _value = value;
                if (value - _lastReportedValue > Throttle)
                    ReportNewValue(value);
            }
        }

        public bool IsFinished
        {
            get => Completion.IsCompleted;
            set
            {
                if (value)
                    Complete(null);
            }
        }

        public Exception? Error => IsFinished ? _progressCompletionSource.Task.Result : null;

        private void ReportNewValue(double value)
        {
            _lastReportedValue = value;
        }

        public Task Completion => _progressCompletionSource.Task;

        internal void Complete(Exception? error) => _progressCompletionSource.TrySetResult(error);

        private double _value;
        private double _lastReportedValue;
    }

    public static Task<int[]> FindMatchingLinesAsync(LogModelFacade model, RegexPool regexPool, int snapshotCount,
        CancellationToken cancellationToken)
    {
        var search = CollectAsync();
        model.TrackSearch(WaitForCompletionAsync(search));
        return search;

        async Task<int[]> CollectAsync()
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (snapshotCount == 0)
                return [];

            var matches = new List<int>();
            var pipeline = new Pipeline(regexPool, model, snapshotCount: snapshotCount);
            await pipeline.StartSearch(matches.AddRange, null, cancellationToken).ConfigureAwait(false);
            return matches.ToArray();
        }

        // Closing the file only waits for completion. The caller observes errors and cancellation.
        static async Task WaitForCompletionAsync(Task task) =>
            await task.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    public static (Progress, SubIndexer, SearchLineIndex) CreateSearchIndex(
        LogModelFacade logModelFacade,
        Regex regex,
        CancellationToken cancellationToken,
        (int StartLine, int EndLine)? lineRange = null)
    {
        var sourceLineIndex = logModelFacade.LineIndex;
        SearchLineIndex lineIndex = new(sourceLineIndex); // searchResultLineNumber -> originalLogLineNumber mapping
        var searchIndexer = logModelFacade.Indexer.CreateSubIndexer(); // components -> searchResultLineNumber
        var progress = new Progress();

        var pipeline = new Pipeline(new RegexPool(regex), logModelFacade, lineRange);
        var search = Task.Run(async () =>
        {
            Exception? error = null;
            try
            {
                await pipeline.StartSearch(searchIndexer, lineIndex, progress,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
            catch (Exception exception)
            {
                error = exception;
            }

            progress.Complete(error);
            if (error != null)
                Trace.TraceError($"Search failed: {error}");
            else
                Trace.TraceInformation(cancellationToken.IsCancellationRequested ? "Search cancelled" : "Search finished");
        });
        logModelFacade.TrackSearch(search);

        return (progress, searchIndexer, lineIndex);
    }
}
