using System;
using System.Buffers;
using System.Threading;
using LogGrokX.Data.Index;
using LogGrokX.Data.Search;

namespace LogGrokX.Search;

// Marks the parts of the timeline that contain search matches.
internal static class MatchBuckets
{
    public const int Count = 1000;
    private const int ChunkSize = 8192;

    public static int GetBucket(int line, int totalLines) =>
        Math.Clamp((int)((long)line * Count / totalLines), 0, Count - 1);

    // The matches are ordered by line, so after each marked bucket the search jumps to the next one.
    public static bool[] Build(SearchLineIndex matches, int totalLines)
    {
        var buckets = new bool[Count];
        var matchCount = matches.Count;
        if (totalLines <= 0)
            return buckets;

        Span<int> line = stackalloc int[1];
        for (var position = 0; position < matchCount;)
        {
            matches.Fetch(position, line);
            var bucket = GetBucket(line[0], totalLines);
            buckets[bucket] = true;
            if (bucket == Count - 1)
                break;

            var nextBucketLine = (int)(((bucket + 1L) * totalLines + Count - 1) / Count);
            position = matches.GetIndexByOriginalIndex(nextBucketLine);
        }

        return buckets;
    }

    // With many index keys finding a position among the filtered matches is slower than reading all of them.
    public static bool[] Build(IIndexedLinesProvider filteredMatches, SearchLineIndex matches, int totalLines,
        CancellationToken cancellationToken)
    {
        var buckets = new bool[Count];
        if (totalLines <= 0)
            return buckets;

        var lines = new ItemProviderMapper<int>(filteredMatches, matches);
        var matchCount = lines.Count;
        var buffer = ArrayPool<int>.Shared.Rent(ChunkSize);
        try
        {
            for (var start = 0; start < matchCount; start += ChunkSize)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var chunk = buffer.AsSpan(0, Math.Min(ChunkSize, matchCount - start));
                lines.Fetch(start, chunk);
                foreach (var line in chunk)
                    buckets[GetBucket(line, totalLines)] = true;
            }
        }
        finally
        {
            ArrayPool<int>.Shared.Return(buffer);
        }

        return buckets;
    }
}
