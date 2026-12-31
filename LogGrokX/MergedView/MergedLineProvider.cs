using System;
using LogGrokX.Data;
using LogGrokX.Data.Virtualization;

namespace LogGrokX.MergedView;

// Text is null when the line cannot be read.
internal readonly record struct MergedLine(int VisibleIndex, MergedLineRef Line, string? Text);

// Reads the rows of a page from every source in ranges of adjacent lines instead of one by one.
internal sealed class MergedLineProvider(MergedViewSnapshot snapshot, int[]? visibleIndices = null)
    : IItemProvider<MergedLine>
{
    public int Count => visibleIndices?.Length ?? snapshot.Lines.Length;

    public long GetSize(int start, int count)
    {
        var (keys, _) = GetSortedRows(start, count);
        var size = 0L;
        for (var rangeStart = 0; rangeStart < count;)
        {
            var rangeEnd = GetRangeEnd(keys, rangeStart);
            var (source, line) = Split(keys[rangeStart]);
            size += snapshot.Sources[source].Document.GetLinesSize(line, rangeEnd - rangeStart);
            rangeStart = rangeEnd;
        }

        return size;
    }

    public void Fetch(int start, Span<MergedLine> values)
    {
        var (keys, rows) = GetSortedRows(start, values.Length);
        var buffer = new (int, string)[values.Length];
        for (var rangeStart = 0; rangeStart < keys.Length;)
        {
            var rangeEnd = GetRangeEnd(keys, rangeStart);
            var (source, line) = Split(keys[rangeStart]);
            var texts = buffer.AsSpan(rangeStart, rangeEnd - rangeStart);
            var isRead = snapshot.Sources[source].Document.TryGetTransformedLines(line, texts);
            for (var i = 0; i < texts.Length; i++)
            {
                var row = rows[rangeStart + i];
                var visibleIndex = GetVisibleIndex(start + row);
                values[row] = new MergedLine(visibleIndex, snapshot.Lines[visibleIndex], isRead ? texts[i].Item2 : null);
            }

            rangeStart = rangeEnd;
        }
    }

    private int GetVisibleIndex(int index) => visibleIndices?[index] ?? index;

    // Rows of one source are not adjacent and may even go back when the time in its file does.
    private (long[] keys, int[] rows) GetSortedRows(int start, int count)
    {
        var keys = new long[count];
        var rows = new int[count];
        for (var i = 0; i < count; i++)
        {
            var line = snapshot.Lines[GetVisibleIndex(start + i)];
            keys[i] = ((long)line.SourceIndex << 32) | (uint)line.LineNumber;
            rows[i] = i;
        }

        Array.Sort(keys, rows);
        return (keys, rows);
    }

    private static int GetRangeEnd(long[] keys, int start)
    {
        var end = start + 1;
        while (end < keys.Length && keys[end] == keys[end - 1] + 1)
            end++;
        return end;
    }

    private static (int source, int line) Split(long key) => ((int)(key >> 32), (int)key);
}
