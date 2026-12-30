using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using LogGrokX.Localization;
using LogGrokX.Controls;
using LogGrokX.Controls.ListControls;
using LogGrokX.Controls.TextRender;
using LogGrokX.Data;
using LogGrokX.Data.Index;
using LogGrokX.Data.Search;
using LogGrokX.Data.Virtualization;
using LogGrokX.Filter;

namespace LogGrokX.Search
{
    public class SearchDocumentViewModel : SearchResultsViewModel<LineViewModel>, ISearchDocument
    {
        protected override int MatchCount => Lines.Count;
        protected override int GetMatchLine(LineViewModel line) => line.Index;

        private readonly LogGridModel _gridModel;
        private SearchPattern _searchPattern;
        private bool[] _matchBuckets = Array.Empty<bool>();

        public Action<int>? NavigateToIndexRequested { get; set; }

        private readonly object _cancellationTokenSourceLock = new();
        private CancellationTokenSource? _currentSearchCancellationTokenSource;
        private CancellationTokenSource? _bucketsCancellation;
        private readonly FilterSettings _filterSettings;

        private SubIndexer? _currentSearchIndexer;
        private IIndexedLinesProvider? _currentFilteredResults;
        private int? _currentItemIndex;
        private readonly LogModelFacade _logModelFacade;
        private readonly TimeIndex _timeIndex;
        private SearchLineIndex? _currentSearchLineIndex;
        private readonly Selection _markedLines;
        private readonly TransformationPerformer _transformationPerformer;
        private readonly DisplaySettingsMonitor _displaySettings;
        private readonly DecodedPartsState _decodedParts = new();

        public SearchDocumentViewModel(LogModelFacade logModelFacade,
            FilterSettings filterSettings,
            LogGridModel gridModel,
            SearchPattern searchPattern,
            Selection markedLines,
            ColumnSettings columnSettings,
            TransformationPerformer transformationPerformer,
            TimeIndex timeIndex,
            TextViewSharedFoldingState foldingState,
            DisplaySettingsMonitor displaySettings, BulkOperationService bulkOperations)
        {

            _displaySettings = displaySettings;
            BulkOperations = bulkOperations ?? throw new ArgumentNullException(nameof(bulkOperations));
            _gridModel = gridModel;
            FoldingState = foldingState;

            _logModelFacade = logModelFacade;
            _timeIndex = timeIndex;

            _filterSettings = filterSettings;
            _filterSettings.ExclusionsChanged += UpdateLines;
            _filterSettings.TimeRangeChanged += StartSearch;
            _filterSettings.LineRangeChanged += StartSearch;

            _markedLines = markedLines;
            _transformationPerformer = transformationPerformer;

            ColumnSettings = columnSettings;

            SearchPattern = searchPattern;
            ItemActivatedCommand = new DelegateCommand(
                param =>
                {
                    if (param is not BaseLogLineViewModel itemViewModel)
                        return;

                    var resultIndex = GetResultIndexByOriginalLine(itemViewModel.Index);
                    if (resultIndex >= 0 && resultIndex < Lines.Count
                        && ReferenceEquals(Lines[resultIndex], itemViewModel))
                        CurrentItemIndex = resultIndex;

                    NavigateToIndexRequested?.Invoke(itemViewModel.Index);
                });
        }

        public event Action? MatchPositionChanged;

        public bool[] MatchBuckets
        {
            get => _matchBuckets;
            private set
            {
                _matchBuckets = value;
                InvokePropertyChanged();
            }
        }

        public void FindNext() => MoveMatch(1, -1);

        public void FindPrevious() => MoveMatch(-1, -1);

        public void FindNext(int anchorOriginalLine) => MoveMatch(1, anchorOriginalLine);

        public void FindPrevious(int anchorOriginalLine) => MoveMatch(-1, anchorOriginalLine);

        private void MoveMatch(int direction, int anchorOriginalLine)
        {
            var count = Lines.Count;
            if (count == 0)
                return;

            if (anchorOriginalLine >= 0 && _currentSearchLineIndex != null)
            {
                var index = direction > 0
                    ? GetResultIndexByOriginalLine(anchorOriginalLine + 1)
                    : GetResultIndexByOriginalLine(anchorOriginalLine) - 1;

                if (index < 0) index = count - 1;
                if (index >= count) index = 0;

                SelectMatch(index);
                return;
            }

            SelectMatch(NextIndex(direction));
        }

        private void SelectMatch(int resultIndex)
        {
            if (resultIndex < 0 || resultIndex >= Lines.Count)
                return;

            CurrentItemIndex = resultIndex;
            NavigateToLineRequest.Raise(resultIndex);

            if (Lines[resultIndex] is LineViewModel lineViewModel)
                NavigateToIndexRequested?.Invoke(lineViewModel.Index);
        }

        public ColumnSettings ColumnSettings { get; }

        public TextViewSharedFoldingState FoldingState { get; }

        public string Title => $"{SearchPattern.Pattern} ({Lines.Count})";

        public NavigateToLineRequest NavigateToLineRequest { get; } = new();

        public GrowingLogLinesCollection Lines { get; } =
            new(new List<ItemViewModel>(), new List<ItemViewModel>());

        public LogGridModel CustomView => _gridModel;

        public SearchPattern SearchPattern
        {
            get => _searchPattern;
            set
            {
                if (_searchPattern.Equals(value) && SearchError == null) return;
                _searchPattern = value;
                HighlightRegex = _searchPattern.GetRegex(RegexOptions.None);
                StartSearch();
            }
        }

        public override int? CurrentItemIndex
        {
            get => _currentItemIndex;
            set
            {
                var normalized = value < 0 ? null : value;
                if (_currentItemIndex == normalized) return;

                _currentItemIndex = normalized;
                InvokePropertyChanged();
                InvokePropertyChanged(nameof(MatchCounterText));
                InvokePropertyChanged(nameof(CurrentMatchLine));
                MatchPositionChanged?.Invoke();
            }
        }

        public BulkOperationService BulkOperations { get; }

        internal Task SearchUpdateTask { get; private set; } = Task.CompletedTask;
        internal Task BucketsUpdateTask { get; private set; } = Task.CompletedTask;

        public int CurrentMatchLine
        {
            get
            {
                if (CurrentItemIndex is not { } index || index < 0 || index >= Lines.Count)
                    return -1;

                return Lines[index] is LineViewModel line ? line.Index : -1;
            }
        }

        public ICommand ItemActivatedCommand
        {
            get;
            private set;
        }

        public void Dispose()
        {
            BulkOperations.Cancel(this);
            CancelBuckets();
            _filterSettings.ExclusionsChanged -= UpdateLines;
            _filterSettings.TimeRangeChanged -= StartSearch;
            _filterSettings.LineRangeChanged -= StartSearch;

            lock (_cancellationTokenSourceLock)
            {
                _currentSearchCancellationTokenSource?.Cancel();
                _currentSearchCancellationTokenSource?.Dispose();
                _currentSearchCancellationTokenSource = null;
            }
        }

        private void StartSearch()
        {
            lock (_cancellationTokenSourceLock)
            {
                if (_currentSearchCancellationTokenSource != null &&
                    _currentSearchCancellationTokenSource.IsCancellationRequested)
                    return;

                _currentSearchCancellationTokenSource?.Cancel();
                _currentSearchCancellationTokenSource?.Dispose();
            }

            var newCancellationTokenSource = new CancellationTokenSource();

            SearchError = null;
            SearchProgress = 0;
            IsIndeterminateProgress = true;
            CurrentItemIndex = null;

            (int StartLine, int EndLine)? lineRange = null;
            if (_filterSettings.TimeRange is { } timeRange)
                lineRange = _timeIndex.FindLineRange(timeRange.From, timeRange.To);
            else if (_filterSettings.LineRange is { } fallbackLineRange)
                lineRange = fallbackLineRange;

            var (progress, searchIndexer, searchLineIndex) = Data.Search.Search.CreateSearchIndex(
                _logModelFacade,
                _searchPattern.GetRegex(RegexOptions.Compiled),
                newCancellationTokenSource.Token,
                lineRange);

            _currentSearchIndexer = searchIndexer;
            _currentSearchLineIndex = searchLineIndex;

            lock (_cancellationTokenSourceLock)
            {
                _currentSearchCancellationTokenSource = newCancellationTokenSource;
            }

            // The buckets of the previous search must not stay while the filtered ones are being built.
            MatchBuckets = Array.Empty<bool>();
            UpdateLines();
            SearchUpdateTask = UpdateDocumentWhileLoadingAsync(progress, newCancellationTokenSource.Token);
            InvokePropertyChanged(nameof(Title));
        }

        private int GetResultIndexByOriginalLine(int originalLine)
        {
            if (_currentSearchLineIndex == null)
                return -1;

            var searchResultIndex = _currentSearchLineIndex.GetIndexByOriginalIndex(originalLine);
            if (_currentFilteredResults is not { } filtered)
                return searchResultIndex;

            var count = filtered.Count;
            if (count == 0)
                return 0;

            var index = filtered.GetIndexByValue(searchResultIndex);
            if (index != count - 1)
                return index;

            Span<int> last = stackalloc int[1];
            filtered.Fetch(index, last);
            return last[0] < searchResultIndex ? count : index;
        }

        private IReadOnlyList<ItemViewModel> GetLineCollection(
            SubIndexer searchIndexer,          // components -> searchResultLineNumber
            SearchLineIndex searchLineIndex, // searchResultLineNumber -> originalLogLineNumber mapping

            IReadOnlyDictionary<int, IEnumerable<string>> exclusions)
        {
            var lineProvider = _logModelFacade.DisplayLines;
            var lineParser = _logModelFacade.LineParser;
            var fieldNames = _logModelFacade.MetaInformation.FieldNames;

            var filteredSearchResultLineNumbersProvider = searchIndexer.GetIndexedLinesProvider(exclusions); // collection of filtered searchResultLineNumbers
            _currentFilteredResults = filteredSearchResultLineNumbersProvider;
            // to map from search result line numbers to original line numbers
            var filteredOriginalLineNumbersProvider =
                new ItemProviderMapper<int>(filteredSearchResultLineNumbersProvider, searchLineIndex);

            var filteredLineWithOriginalLineNumber =
                new ItemProviderMapper<(int originalLogLineNumber, string str)>(
                    filteredOriginalLineNumbersProvider, lineProvider);

            return new VirtualList<(int originalLogLineNumber, string str), ItemViewModel>(
                    filteredLineWithOriginalLineNumber, indexAndString =>
                        new LineViewModel(indexAndString.originalLogLineNumber, indexAndString.str, lineParser,
                            _markedLines, _transformationPerformer, _displaySettings,
                            valueMappersResolver: mapper => mapper.ForFields(fieldNames),
                            decodedParts: _decodedParts, isReadUnavailable: _logModelFacade.HasReadError));
        }

        private static readonly TimeSpan ProgressDelay = TimeSpan.FromMilliseconds(500);
        private long _progressShownAt;

        private async Task UpdateDocumentWhileLoadingAsync(Data.Search.Search.Progress progress,
            CancellationToken cancellationToken)
        {
            try
            {
                try
                {
                    var startedAt = Stopwatch.GetTimestamp();
                    var delay = 10;
                    while (!progress.IsFinished)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (!IsSearching && Stopwatch.GetElapsedTime(startedAt) >= ProgressDelay)
                        {
                            _progressShownAt = Stopwatch.GetTimestamp();
                            IsSearching = true;
                        }

                        var count = Lines.Count;
                        Lines.UpdateCount();
                        if (count != Lines.Count)
                        {
                            InvokePropertyChanged(nameof(Title));
                            InvokePropertyChanged(nameof(MatchCounterText));
                        }

                        IsIndeterminateProgress = false;
                        SearchProgress = progress.Value * 100.0;
                        await Task.WhenAny(Task.Delay(delay, cancellationToken), progress.Completion);
                        delay = Math.Min(delay * 2, 150);
                    }

                    cancellationToken.ThrowIfCancellationRequested();
                    if (progress.Error is { } error)
                    {
                        ShowSearchFailure(error);
                        return;
                    }

                    Lines.UpdateCount();
                    SearchProgress = progress.Value * 100.0;
                    UpdateBuckets();
                    InvokePropertyChanged(nameof(Title));
                    InvokePropertyChanged(nameof(MatchCounterText));
                }
                finally
                {
                    if (!cancellationToken.IsCancellationRequested)
                    {
                        var remaining = ProgressDelay - Stopwatch.GetElapsedTime(_progressShownAt);
                        if (IsSearching && remaining > TimeSpan.Zero)
                            await Task.Delay(remaining, cancellationToken);

                        cancellationToken.ThrowIfCancellationRequested();
                        IsIndeterminateProgress = false;
                        IsSearching = false;
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
            catch (Exception exception)
            {
                Trace.TraceError($"Search progress update failed: {exception}");
            }
        }

        private void ShowSearchFailure(Exception error)
        {
            SearchError = Strings.Get(error is RegexMatchTimeoutException ? "SearchTimedOut" : "SearchFailed");
            CancelBuckets();
            _currentSearchIndexer = null;
            _currentSearchLineIndex = null;
            _currentFilteredResults = null;
            HighlightRegex = null;
            CurrentItemIndex = null;
            SelectedItems = null;
            Lines.Reset(Array.Empty<ItemViewModel>(), Array.Empty<ItemViewModel>());
            MatchBuckets = Array.Empty<bool>();
            SearchProgress = 0;
            InvokePropertyChanged(nameof(Title));
            InvokePropertyChanged(nameof(MatchCounterText));
            InvokePropertyChanged(nameof(CurrentMatchLine));
        }

        private void UpdateLines()
        {
            if (_currentSearchIndexer == null || _currentSearchLineIndex == null)
                return;

            var currentItemIndex = CurrentItemIndex;
            var originalLineIndex = currentItemIndex switch
            {
                { } ind => (Lines[ind] as LineViewModel)?.Index,
                _ => null
            };

            var foundLines = GetLineCollection(
                _currentSearchIndexer, _currentSearchLineIndex, _filterSettings.Exclusions);

            Lines.Reset(new List<ItemViewModel>(), foundLines);
            UpdateBuckets();
            InvokePropertyChanged(nameof(MatchCounterText));
            InvokePropertyChanged(nameof(CurrentMatchLine));

            if (originalLineIndex is not { } index) return;

            var nearestIndex = GetResultIndexByOriginalLine(index);
            if (nearestIndex < 0 || nearestIndex >= Lines.Count)
                CurrentItemIndex = null;
            else
                NavigateToLineRequest.Raise(nearestIndex);
        }

        private void UpdateBuckets()
        {
            CancelBuckets();
            if (_currentSearchIndexer == null || _currentSearchLineIndex == null)
                return;

            if (!_filterSettings.HaveExclusions || _currentSearchLineIndex.Count == 0)
            {
                MatchBuckets = Search.MatchBuckets.Build(_currentSearchLineIndex, _logModelFacade.LineCount);
                return;
            }

            _bucketsCancellation = new CancellationTokenSource();
            BucketsUpdateTask = UpdateFilteredBucketsAsync(
                _currentSearchIndexer.GetIndexedLinesProvider(_filterSettings.Exclusions),
                _currentSearchLineIndex, _logModelFacade.LineCount, _bucketsCancellation.Token);
        }

        private async Task UpdateFilteredBucketsAsync(IIndexedLinesProvider filteredMatches, SearchLineIndex matches,
            int totalLines, CancellationToken cancellationToken)
        {
            try
            {
                var buckets = await Task.Run(
                    () => Search.MatchBuckets.Build(filteredMatches, matches, totalLines, cancellationToken), cancellationToken);
                if (!cancellationToken.IsCancellationRequested)
                    MatchBuckets = buckets;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
            catch (Exception exception)
            {
                Trace.TraceError($"Search timeline update failed: {exception}");
                if (!cancellationToken.IsCancellationRequested)
                    MatchBuckets = Array.Empty<bool>();
            }
        }

        private void CancelBuckets()
        {
            _bucketsCancellation?.Cancel();
            _bucketsCancellation?.Dispose();
            _bucketsCancellation = null;
        }
    }
}
