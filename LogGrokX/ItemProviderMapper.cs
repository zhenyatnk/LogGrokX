using System;
using System.Buffers;
using LogGrokX.Data.Virtualization;

namespace LogGrokX
{
    internal class ItemProviderMapper<T> : IItemProvider<T>
    {
        private readonly IItemProvider<int> _itemNumbersProvider;
        private readonly IItemProvider<T> _itemProvider;

        public ItemProviderMapper(
            IItemProvider<int> itemNumbersProvider, // collection of indices, int -> int
            IItemProvider<T> itemProvider)          // collection of items, int -> T
        {
            _itemNumbersProvider = itemNumbersProvider;
            _itemProvider = itemProvider;
        }

        public int Count => _itemNumbersProvider.Count;

        public long GetSize(int start, int count)
        {
            using var owner = MemoryPool<int>.Shared.Rent(count);
            var itemNumbers = owner.Memory.Span[..count];
            _itemNumbersProvider.Fetch(start, itemNumbers);

            var size = 0L;
            for (var rangeStart = 0; rangeStart < count;)
            {
                var rangeEnd = rangeStart + 1;
                while (rangeEnd < count && itemNumbers[rangeEnd] == itemNumbers[rangeEnd - 1] + 1)
                    rangeEnd++;
                size += _itemProvider.GetSize(itemNumbers[rangeStart], rangeEnd - rangeStart);
                rangeStart = rangeEnd;
            }
            return size;
        }

        public void Fetch(int start, Span<T> values)
        {
            using var owner = MemoryPool<int>.Shared.Rent(values.Length);
            var itemNumbers = owner.Memory.Span.Slice(0, values.Length);
            _itemNumbersProvider.Fetch(start, itemNumbers);
            FetchRanges(itemNumbers, values);
        }

        private void FetchRanges(Span<int> itemNumbers, Span<T> values)
        {
            var sourceRangeStart = -1;
            var sourceRangeEnd = 0;
            var targetRangeStart = 0;
            foreach (var lineNumber in itemNumbers)
            {
                if (sourceRangeStart < 0)
                {
                    sourceRangeStart = lineNumber;
                    sourceRangeEnd = sourceRangeStart;
                }
                else if (lineNumber == sourceRangeEnd + 1)
                {
                    sourceRangeEnd = lineNumber;
                }
                else
                {
                    var rangeLength = sourceRangeEnd - sourceRangeStart + 1;
                    _itemProvider.Fetch(sourceRangeStart,
                        values.Slice(targetRangeStart, rangeLength));
                    targetRangeStart += rangeLength;
                    sourceRangeStart = lineNumber;
                    sourceRangeEnd = sourceRangeStart;
                }
            }

            if (sourceRangeStart >= 0)
            {
                _itemProvider.Fetch(sourceRangeStart, values.Slice(targetRangeStart, sourceRangeEnd - sourceRangeStart + 1));
            }
        }
    }
}