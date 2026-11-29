using System;
using System.Collections.Generic;
using System.Linq;

namespace LogGrokX.Data.Index
{
    internal class CountIndexItem<T> where T : notnull
    {
        public CountIndexItem(IReadOnlyList<(T, int)> counts)
        {
            Counts = counts;
            _totalCount = new Lazy<int>(() => Counts.Sum(item => item.Item2));
            _startIndices = new Lazy<IReadOnlyDictionary<T, int>>(
                () => Counts.ToDictionary(item => item.key, item => item.count));
        }

        public IReadOnlyList<(T key, int count)> Counts { get; }

        public int TotalCount => _totalCount.Value;

        public IReadOnlyDictionary<T, int> StartIndices => _startIndices.Value;

        public static CountIndexItem<T> Empty { get; } = new(new List<(T, int)>(0));

        private readonly Lazy<int> _totalCount;
        private readonly Lazy<IReadOnlyDictionary<T, int>> _startIndices;
    }
}