using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using LogGrokX.Localization;

namespace LogGrokX.Search
{
    public abstract class SearchResultsViewModel<TLine> : ViewModelBase where TLine : BaseLogLineViewModel
    {
        public const int MatchBucketCount = 1000;
        private const int MaxSelectedMatchLines = 4096;
        private IEnumerable<object>? _selectedItems;
        private IReadOnlyList<int> _selectedMatchLines = Array.Empty<int>();
        private Regex? _highlightRegex;
        private bool _isSearching;
        private bool _isIndeterminateProgress;
        private double _searchProgress;
        private string? _searchError;

        protected abstract int MatchCount { get; }
        protected abstract int GetMatchLine(TLine line);
        public abstract int? CurrentItemIndex { get; set; }

        public string MatchCounterText => MatchCount == 0
            ? string.Empty
            : CurrentItemIndex is { } current
                ? Strings.Format("MatchPosition", current + 1, MatchCount)
                : Strings.Format("MatchCount", MatchCount);

        protected int NextIndex(int direction)
        {
            var next = (CurrentItemIndex ?? (direction > 0 ? -1 : 0)) + direction;
            return next >= MatchCount ? 0 : next < 0 ? MatchCount - 1 : next;
        }

        protected static int Bucket(int line, int total) =>
            Math.Clamp((int)((long)line * MatchBucketCount / total), 0, MatchBucketCount - 1);

        public IEnumerable<object>? SelectedItems
        {
            get => _selectedItems;
            set
            {
                _selectedItems = value;
                SelectedMatchLines = value?.OfType<TLine>().Select(GetMatchLine)
                    .Take(MaxSelectedMatchLines).ToArray() ?? Array.Empty<int>();
            }
        }

        public IReadOnlyList<int> SelectedMatchLines
        {
            get => _selectedMatchLines;
            private set
            {
                if (_selectedMatchLines.SequenceEqual(value)) return;
                _selectedMatchLines = value;
                InvokePropertyChanged();
            }
        }

        public Regex? HighlightRegex
        {
            get => _highlightRegex;
            protected set => SetAndRaiseIfChanged(ref _highlightRegex, value);
        }

        public bool IsSearching
        {
            get => _isSearching;
            protected set => SetAndRaiseIfChanged(ref _isSearching, value);
        }

        public bool IsIndeterminateProgress
        {
            get => _isIndeterminateProgress;
            protected set => SetAndRaiseIfChanged(ref _isIndeterminateProgress, value);
        }

        public double SearchProgress
        {
            get => _searchProgress;
            protected set => SetAndRaiseIfChanged(ref _searchProgress, value);
        }

        public string? SearchError
        {
            get => _searchError;
            protected set => SetAndRaiseIfChanged(ref _searchError, value);
        }
    }
}
