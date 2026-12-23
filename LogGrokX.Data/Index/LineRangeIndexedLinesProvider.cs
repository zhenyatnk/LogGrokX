using System;

namespace LogGrokX.Data.Index
{
    public sealed class LineRangeIndexedLinesProvider : IIndexedLinesProvider
    {
        private readonly IIndexedLinesProvider _source;
        private readonly int _startPosition;
        private readonly int _endPosition;

        public LineRangeIndexedLinesProvider(IIndexedLinesProvider source, int startLine, int endLine)
        {
            _source = source;
            _startPosition = FindLowerBound(startLine);
            _endPosition = Math.Max(_startPosition, FindLowerBound(endLine));
        }

        public int Count => _endPosition - _startPosition;

        public void Fetch(int start, Span<int> values)
        {
            _source.Fetch(_startPosition + start, values);
        }

        public int GetIndexByValue(int value)
        {
            var position = FindLowerBound(value);
            return Math.Clamp(position - _startPosition, 0, Count);
        }

        private int FindLowerBound(int line)
        {
            var count = _source.Count;
            var position = _source.GetIndexByValue(line);
            if (position < 0 || position < count - 1)
                return Math.Max(position, 0);

            Span<int> found = stackalloc int[1];
            _source.Fetch(position, found);
            return found[0] < line ? position + 1 : position;
        }
    }
}
