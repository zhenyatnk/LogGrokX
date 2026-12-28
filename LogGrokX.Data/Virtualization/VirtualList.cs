using System;
using System.Buffers;
using System.Collections;
using System.Collections.Generic;
using System.Linq;

namespace LogGrokX.Data.Virtualization
{
    public class VirtualList<TSource, T> : IList<T>, IReadOnlyList<T>, IList where T : class
    {
        private readonly IItemProvider<TSource> _itemProvider;

        public int Count => _itemProvider.Count;

        public bool IsReadOnly => true;

        public bool IsFixedSize => false;

        public bool IsSynchronized => false;

        public object SyncRoot => throw new NotSupportedException();

        object? IList.this[int index]
        {
            get => this[index];
            set => throw new NotSupportedException();
        }

        public T this[int index]
        {
            get => GetValue(index);
            set => throw new NotSupportedException();
        }

        public VirtualList(IItemProvider<TSource> itemProvider, Func<TSource, T> converter)
        {
            _itemProvider = itemProvider;
            _converter = converter;
        }

        public IEnumerator<T> GetEnumerator()
        {
            for (var index = 0; index < Count; index++)
            {
                yield return this[index];
            }
        }

        IEnumerator IEnumerable.GetEnumerator()
        {
            return GetEnumerator();
        }

        public bool Remove(T item) => throw new NotSupportedException();

        public int IndexOf(T item) => throw new NotSupportedException();

        public void Insert(int index, T item) => throw new NotSupportedException();

        public void RemoveAt(int index) => throw new NotSupportedException();

        public void Add(T item) => throw new NotSupportedException();

        public void Clear() => throw new NotSupportedException();

        public bool Contains(T item) => throw new NotSupportedException();

        public void CopyTo(T[] array, int arrayIndex) => throw new NotSupportedException();

        public int Add(object? value) => throw new NotSupportedException();

        public bool Contains(object? value) => false;

        public int IndexOf(object? value) => -1;

        public void Insert(int index, object? value) => throw new NotSupportedException();

        public void Remove(object? value) => throw new NotSupportedException();

        public void CopyTo(Array array, int index) => throw new NotSupportedException();

        private T GetValue(int index)
        {
            var pageIndex = index / PageSize;
            var pageStart = pageIndex * PageSize;

            if (_pageCache.TryGetValue(pageIndex, out var pageWithGeneration))
            {
                var (page, _) = pageWithGeneration;
                if (index - pageStart < page.Count)
                {
                    _pageCache[pageIndex] = (page, ++_pageCounter);
                    return page[index - pageStart];
                }

                var count = Math.Min(PageSize, Count - pageStart) - page.Count;
                if (IsLarge(pageStart + page.Count, count))
                    return GetLargeItem(index);

                // Waiting for the data may pump messages that read this list again. Such a nested call must not
                // evict or extend the page, so it is not in the cache while it is being extended.
                _pageCache.Remove(pageIndex);
                try
                {
                    FetchAndConvert(pageStart + page.Count, count, page);
                }
                finally
                {
                    AddToCache(pageIndex, page);
                }
                return page[index - pageStart];
            }

            var pageCount = Math.Min(PageSize, Count - pageStart);
            if (IsLarge(pageStart, pageCount))
                return GetLargeItem(index);

            var tempPage = new PooledList<T>(PageSize);

            FetchAndConvert(pageStart, pageCount, tempPage);
            AddToCache(pageIndex, tempPage);
            return tempPage[index - pageStart];

            void FetchAndConvert(int start, int count, PooledList<T> pageToAdd)
            {
                var arrayPool = ArrayPool<TSource>.Shared;
                var newLines = arrayPool.Rent(count);
                try
                {
                    _itemProvider.Fetch(start, newLines.AsSpan(0, count));
                    for (var idx = 0; idx < count; idx++)
                    {
                        var sourceString = newLines[idx];
                        pageToAdd.Add(_converter(sourceString));
                    }
                }
                finally
                {
                    arrayPool.Return(newLines, true);
                }
            }
        }

        private bool IsLarge(int start, int count) => _itemProvider.GetSize(start, count) > MaxPageBytes;

        // Items of a large page are loaded one by one. The recent ones are kept within a size limit,
        // the others can be reused while the view still holds them.
        private T GetLargeItem(int index)
        {
            if (_largeItems.TryGetValue(index, out var reference) && reference.TryGetTarget(out var item))
                return item;

            var source = new TSource[1];
            _itemProvider.Fetch(index, source);
            item = _converter(source[0]);

            if (_largeItems.Count >= _largeItemsCleanupThreshold)
            {
                foreach (var (key, oldReference) in _largeItems)
                {
                    if (!oldReference.TryGetTarget(out _))
                        _largeItems.Remove(key);
                }
                _largeItemsCleanupThreshold = Math.Max(MinLargeItemsCleanupThreshold, _largeItems.Count * 2);
            }
            _largeItems[index] = new WeakReference<T>(item);

            var size = _itemProvider.GetSize(index, 1);
            _recentLargeItems.Enqueue((item, size));
            _recentLargeItemsSize += size;
            while (_recentLargeItems.Count > 1 &&
                   (_recentLargeItemsSize > MaxRecentLargeItemsBytes || _recentLargeItems.Count > PageSize))
                _recentLargeItemsSize -= _recentLargeItems.Dequeue().size;

            return item;
        }

        private void AddToCache(int pageIndex, PooledList<T> page)
        {
            // A nested call may have loaded the same page.
            if (_pageCache.TryGetValue(pageIndex, out var replaced))
                replaced.Item1.Dispose();
            _pageCache[pageIndex] = (page, ++_pageCounter);
            CleanupCache();
        }

        private void CleanupCache()
        {
            while (_pageCache.Count > MaxCacheSize)
            {
                var oldestKey = 0;
                var oldestGeneration = long.MaxValue;
                foreach (var (key, (_, generation)) in _pageCache)
                {
                    if (generation < oldestGeneration)
                    {
                        oldestGeneration = generation;
                        oldestKey = key;
                    }
                }

                var (pageToReturn, _) = _pageCache[oldestKey];
                _ = _pageCache.Remove(oldestKey);
                pageToReturn.Dispose();
            }
        }

        private const int PageSize = 128;
        private const int MaxCacheSize = 24;
        private const long MaxPageBytes = 8 * 1024 * 1024;
        private const long MaxRecentLargeItemsBytes = 32 * 1024 * 1024;
        private const int MinLargeItemsCleanupThreshold = 1024;
        private readonly Func<TSource, T> _converter;
        private readonly Dictionary<int, (PooledList<T>, long generation)> _pageCache = new();
        private long _pageCounter;
        private readonly Dictionary<int, WeakReference<T>> _largeItems = new();
        private readonly Queue<(T item, long size)> _recentLargeItems = new();
        private long _recentLargeItemsSize;
        private int _largeItemsCleanupThreshold = MinLargeItemsCleanupThreshold;
    }
}
