using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using LogGrokX.Controls;
using LogGrokX.Controls.ListControls;
using LogGrokX.Data;
using LogGrokX.Data.Virtualization;
using LogGrokX.Search;
using LogGrokX.Localization;

namespace LogGrokX.MergedView
{
    public sealed class MergedSearchDocumentViewModel : SearchResultsViewModel<MergedLineViewModel>, ISearchDocument
    {
        protected override int MatchCount => _matchedIndices.Length;
        protected override int GetMatchLine(MergedLineViewModel line) => line.MergedIndex;

        private readonly MergedViewModel _merged;
        private readonly object _ctsLock = new();
        private readonly DecodedPartsState _decodedParts = new();

        private CancellationTokenSource? _cts;
        private SearchPattern _searchPattern;
        private int[] _matchedIndices = Array.Empty<int>();
        private MergedViewSnapshot _snapshot = MergedViewSnapshot.Empty;
        private SearchMatches? _cachedMatches;
        private bool[] _matchBuckets = Array.Empty<bool>();
        private int? _currentItemIndex;

        public MergedSearchDocumentViewModel(MergedViewModel merged, SearchPattern searchPattern)
        {
            _merged = merged;
            _searchPattern = searchPattern;

            Lines = new GrowingLogLinesCollection(Array.Empty<ItemViewModel>(), Array.Empty<ItemViewModel>());
            NavigateToLineRequest = new NavigateToLineRequest();
            ItemActivatedCommand = new DelegateCommand(param =>
            {
                if (param is MergedLineViewModel line && line.MergedIndex >= 0)
                    NavigateToIndexRequested?.Invoke(line.MergedIndex);
            });

            _merged.Rebuilt += OnMergedRebuilt;
            StartSearch();
        }

        public Action<int>? NavigateToIndexRequested { get; set; }

        public GrowingLogLinesCollection Lines { get; }

        internal MergedViewSnapshot Snapshot => _snapshot;

        private sealed record SearchMatches(MergedDataSnapshot Data, SearchPattern Pattern, int[][] BySource);

        public LogGridModel CustomView => _merged.GetSearchGrid();

        public ColumnSettings ColumnSettings => _merged.ColumnSettings;

        public NavigateToLineRequest NavigateToLineRequest { get; }

        public ICommand ItemActivatedCommand { get; }

        public string Title => $"{_searchPattern.Pattern} ({_matchedIndices.Length})";

        public SearchPattern SearchPattern
        {
            get => _searchPattern;
            set
            {
                if (_searchPattern.Equals(value) && SearchError == null)
                    return;

                _searchPattern = value;
                HighlightRegex = _searchPattern.IsEmpty ? null : _searchPattern.GetRegex(RegexOptions.None);
                StartSearch();
                InvokePropertyChanged();
            }
        }

        public bool[] MatchBuckets
        {
            get => _matchBuckets;
            private set => SetAndRaiseIfChanged(ref _matchBuckets, value);
        }

        public int CurrentMatchLine =>
            CurrentItemIndex is { } index && index >= 0 && index < _matchedIndices.Length
                ? MapToFull(_matchedIndices[index])
                : -1;

        public BulkOperationService BulkOperations => _merged.BulkOperations;

        public override int? CurrentItemIndex
        {
            get => _currentItemIndex;
            set
            {
                if (_currentItemIndex == value)
                    return;

                _currentItemIndex = value;
                InvokePropertyChanged();
                InvokePropertyChanged(nameof(MatchCounterText));
                InvokePropertyChanged(nameof(CurrentMatchLine));
            }
        }

        public void FindNext() => MoveMatch(1);

        public void FindPrevious() => MoveMatch(-1);

        public void FindNext(int anchorOriginalLine) => MoveMatch(1);

        public void FindPrevious(int anchorOriginalLine) => MoveMatch(-1);

        public void Dispose()
        {
            BulkOperations.Cancel(this);
            _merged.Rebuilt -= OnMergedRebuilt;

            lock (_ctsLock)
            {
                _cts?.Cancel();
                _cts?.Dispose();
                _cts = null;
            }
        }

        private void OnMergedRebuilt()
        {
            if (!_searchPattern.IsEmpty && SearchError == null)
                StartSearch();
        }

        private void StartSearch()
        {
            var newCts = new CancellationTokenSource();
            lock (_ctsLock)
            {
                _cts?.Cancel();
                _cts?.Dispose();
                _cts = newCts;
            }

            SearchError = null;
            HighlightRegex = _searchPattern.IsEmpty ? null : _searchPattern.GetRegex(RegexOptions.None);

            if (_searchPattern.IsEmpty)
            {
                _matchedIndices = Array.Empty<int>();
                _snapshot = MergedViewSnapshot.Empty;
                _cachedMatches = null;
                Lines.Reset(Array.Empty<ItemViewModel>(), Array.Empty<ItemViewModel>());
                MatchBuckets = Array.Empty<bool>();
                CurrentItemIndex = null;
                IsSearching = false;
                IsIndeterminateProgress = false;
                SearchProgress = 0;
                InvokePropertyChanged(nameof(Title));
                InvokePropertyChanged(nameof(MatchCounterText));
                InvokePropertyChanged(nameof(CurrentMatchLine));
                return;
            }

            var snapshot = _merged.GetSearchSnapshot();
            var regex = _searchPattern.GetRegex(RegexOptions.Compiled);
            var token = newCts.Token;

            if (!ReferenceEquals(snapshot, _snapshot))
            {
                _matchedIndices = Array.Empty<int>();
                Lines.Reset(Array.Empty<ItemViewModel>(), Array.Empty<ItemViewModel>());
                SelectedItems = null;
                MatchBuckets = Array.Empty<bool>();
            }
            _snapshot = snapshot;
            IsSearching = true;
            IsIndeterminateProgress = true;
            SearchProgress = 0;
            CurrentItemIndex = null;

            _ = RunSearchAsync(snapshot, _searchPattern, regex, token);
        }

        private async Task RunSearchAsync(MergedViewSnapshot snapshot, SearchPattern pattern, Regex regex,
            CancellationToken token)
        {
            var cached = _cachedMatches;
            try
            {
                var (matched, matches) = await Task.Run(async () =>
                {
                    var matches = cached;
                    if (matches == null || !ReferenceEquals(matches.Data, snapshot.Data) || !matches.Pattern.Equals(pattern))
                    {
                        var sourceMatches = new int[snapshot.Sources.Length][];
                        var regexPool = new Data.Search.RegexPool(regex);
                        for (var i = 0; i < snapshot.Sources.Length; i++)
                        {
                            token.ThrowIfCancellationRequested();
                            sourceMatches[i] = await snapshot.Sources[i].Document.FindMatchingLinesAsync(
                                regexPool, snapshot.Data.SourceLineCounts[i], token).ConfigureAwait(false);
                        }
                        matches = new SearchMatches(snapshot.Data, pattern, sourceMatches);
                    }

                    var positions = new int[matches.BySource.Length];
                    var result = new List<int>();
                    for (var i = 0; i < snapshot.Lines.Length; i++)
                    {
                        token.ThrowIfCancellationRequested();
                        var line = snapshot.Lines[i];
                        var source = matches.BySource[line.SourceIndex];
                        ref var position = ref positions[line.SourceIndex];
                        while (position < source.Length && source[position] < line.LineNumber)
                        {
                            if ((position & 1023) == 0)
                                token.ThrowIfCancellationRequested();
                            position++;
                        }
                        if (position < source.Length && source[position] == line.LineNumber)
                        {
                            result.Add(i);
                            position++;
                        }
                    }

                    return (result.ToArray(), matches);
                }, token);

                if (token.IsCancellationRequested)
                    return;

                _cachedMatches = matches;
                _matchedIndices = matched;
                CurrentItemIndex = null;
                RebuildResults();
                SearchProgress = 100;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
            catch (Exception exception)
            {
                Trace.TraceError($"Merged search failed: {exception}");
                if (token.IsCancellationRequested)
                    return;

                SearchError = Strings.Get(exception is RegexMatchTimeoutException ? "SearchTimedOut" : "SearchFailed");
                SearchProgress = 0;
                HighlightRegex = null;
                _cachedMatches = null;
                _matchedIndices = Array.Empty<int>();
                SelectedItems = null;
                CurrentItemIndex = null;
                RebuildResults();
            }
            finally
            {
                if (!token.IsCancellationRequested)
                {
                    IsSearching = false;
                    IsIndeterminateProgress = false;
                }
            }
        }

        private void RebuildResults()
        {
            var provider = new ListItemProvider<int>(_matchedIndices);
            var list = new VirtualList<int, ItemViewModel>(provider, CreateResult);
            Lines.Reset(Array.Empty<ItemViewModel>(), list);
            MatchBuckets = BuildBuckets();
            InvokePropertyChanged(nameof(Title));
            InvokePropertyChanged(nameof(MatchCounterText));
            InvokePropertyChanged(nameof(CurrentMatchLine));
        }

        private ItemViewModel CreateResult(int mergedIndex)
        {
            var line = _snapshot.Lines[mergedIndex];
            return new MergedLineViewModel(_snapshot.Sources[line.SourceIndex], line.LineNumber, line.Ticks,
                MapToFull(mergedIndex), _decodedParts);
        }

        private int MapToFull(int visibleIndex) =>
            _snapshot.FullIndexMap is { } map && visibleIndex >= 0 && visibleIndex < map.Length
                ? map[visibleIndex]
                : visibleIndex;

        private bool[] BuildBuckets()
        {
            var buckets = new bool[MatchBucketCount];
            var total = _merged.TotalLineCount;
            if (total <= 0)
                return buckets;

            foreach (var index in _matchedIndices)
            {
                buckets[Bucket(MapToFull(index), total)] = true;
            }

            return buckets;
        }

        private void MoveMatch(int direction)
        {
            var count = _matchedIndices.Length;
            if (count == 0)
                return;

            SelectMatch(NextIndex(direction));
        }

        private void SelectMatch(int resultIndex)
        {
            if (resultIndex < 0 || resultIndex >= _matchedIndices.Length)
                return;

            CurrentItemIndex = resultIndex;
            NavigateToLineRequest.Raise(resultIndex);
            NavigateToIndexRequested?.Invoke(MapToFull(_matchedIndices[resultIndex]));
        }
    }
}
