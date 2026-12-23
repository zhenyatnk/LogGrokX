using System;

namespace LogGrokX.Data.Index;

internal sealed class AllLinesProvider(IndexerBase indexer) : IIndexedLinesProvider
{
    public int Count => indexer.LineCount;

    public void Fetch(int start, Span<int> values)
    {
        var count = Math.Min(values.Length, Count - start);
        for (var i = 0; i < count; i++)
            values[i] = start + i;
    }

    public int GetIndexByValue(int value) => Math.Min(Math.Max(value, 0), Count - 1);
}
