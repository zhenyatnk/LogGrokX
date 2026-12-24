using System;
using System.Collections.Generic;
using System.Linq;
using LogGrokX.Data.IndexTree;

namespace LogGrokX.Data.Index
{
    internal sealed class IndexedLinesProvider : IIndexedLinesProvider
    {
        private const int MaxChunkSize = 16384;

        private readonly IndexerBase _indexer;
        private readonly IReadOnlyDictionary<int, IEnumerable<string>> _excludedComponents;
        private readonly IReadOnlyDictionary<IndexKeyNum, IndexKey> _numbersToKeys;
        private readonly object _sync = new();
        private readonly HashSet<IndexKeyNum> _knownKeys = new();
        private readonly List<IndexTree<int, SimpleLeaf<int>>> _includedIndices = new();
        private int _keyVersion = -1;
        private int _lineCount;
        private int _count;
        private int[] _chunk = Array.Empty<int>();
        private int _chunkStart;

        private readonly record struct KeyRange(IndexTree<int, SimpleLeaf<int>> Index, int Start, int End);

        public IndexedLinesProvider(
            IndexerBase indexer,
            IReadOnlyDictionary<int, IEnumerable<string>> excludedComponents,
            IReadOnlyDictionary<IndexKeyNum, IndexKey> numbersToKeys)
        {
            _indexer = indexer;
            _excludedComponents = excludedComponents;
            _numbersToKeys = numbersToKeys;
        }

        public int Count
        {
            get
            {
                lock (_sync)
                {
                    Refresh();
                    return _count;
                }
            }
        }

        public void Fetch(int start, Span<int> values)
        {
            lock (_sync)
            {
                if (start + values.Length > _count)
                    Refresh();

                var end = Math.Min(start + values.Length, _count);
                for (var position = start; position < end;)
                {
                    if (position < _chunkStart || position >= _chunkStart + _chunk.Length)
                        LoadChunk(position);

                    var source = _chunk.AsSpan(position - _chunkStart);
                    source = source[..Math.Min(source.Length, end - position)];
                    source.CopyTo(values[(position - start)..]);
                    position += source.Length;
                }
            }
        }

        public int GetIndexByValue(int value)
        {
            lock (_sync)
            {
                Refresh();
                return Math.Min(CountLinesBefore(value), _count - 1);
            }
        }

        private void Refresh()
        {
            // The line count is published after the key and the line, so it must be read first.
            var lineCount = _indexer.LineCount;
            if (lineCount == _lineCount)
                return;

            var keyVersion = _indexer.KeyVersion;
            if (keyVersion != _keyVersion)
            {
                foreach (var (key, index) in _indexer.GetIndices())
                {
                    if (_knownKeys.Add(key) && !IsKeyExcluded(key))
                        _includedIndices.Add(index);
                }

                _keyVersion = keyVersion;
            }

            _lineCount = lineCount;
            _count = CountLinesBefore(lineCount);
        }

        private int CountLinesBefore(int line)
        {
            var count = 0;
            foreach (var index in _includedIndices)
                count += index.FindIndexByValue(line);
            return count;
        }

        private void LoadChunk(int position)
        {
            var ranges = _includedIndices
                .Select(index => new KeyRange(index, 0, index.FindIndexByValue(_lineCount)))
                .ToArray();
            var middles = new int[ranges.Length];
            var rangeCount = ranges.Length;
            var firstLine = 0;
            var endLine = _lineCount;
            var chunkStart = 0;
            var chunkSize = _count;

            while (chunkSize > MaxChunkSize)
            {
                var middleLine = firstLine + (endLine - firstLine) / 2;
                var countBeforeMiddle = 0;
                for (var i = 0; i < rangeCount; i++)
                {
                    middles[i] = ranges[i].Index.FindIndexByValue(middleLine);
                    countBeforeMiddle += middles[i] - ranges[i].Start;
                }

                var isBeforeMiddle = position < chunkStart + countBeforeMiddle;
                if (isBeforeMiddle)
                {
                    endLine = middleLine;
                    chunkSize = countBeforeMiddle;
                }
                else
                {
                    firstLine = middleLine;
                    chunkStart += countBeforeMiddle;
                    chunkSize -= countBeforeMiddle;
                }

                var nonEmptyCount = 0;
                for (var i = 0; i < rangeCount; i++)
                {
                    var range = isBeforeMiddle
                        ? ranges[i] with { End = middles[i] }
                        : ranges[i] with { Start = middles[i] };
                    if (range.Start < range.End)
                        ranges[nonEmptyCount++] = range;
                }
                rangeCount = nonEmptyCount;
            }

            var lines = new int[chunkSize];
            var lineIndex = 0;
            foreach (var (index, start, end) in ranges.AsSpan(0, rangeCount))
            {
                if (end - start == 1)
                {
                    lines[lineIndex++] = index[start];
                    continue;
                }

                foreach (var line in index.GetEnumerableFromIndex(start).Take(end - start))
                    lines[lineIndex++] = line;
            }

            Array.Sort(lines);
            _chunk = lines;
            _chunkStart = chunkStart;
        }

        private bool IsKeyExcluded(IndexKeyNum keyNum)
        {
            var key = _numbersToKeys[keyNum];
            foreach (var (componentIndex, componentValues) in _excludedComponents)
            {
                var keyComponent = key.GetComponent(componentIndex);
                foreach (var componentValue in componentValues)
                {
                    if (keyComponent.SequenceEqual(componentValue))
                        return true;
                }
            }

            return false;
        }
    }
}
