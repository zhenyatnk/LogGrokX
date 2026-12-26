using System;
using System.Text.RegularExpressions;

namespace LogGrokX.Data.Search;

// The loader splits an overlong line into parts. A part is searched together with the beginning
// of the next one, and a match belongs to the part where it starts.
public static class SplitLineSearch
{
    public const int OverlapSize = 64 * 1024;

    public static bool IsTerminated(ReadOnlySpan<char> line) => line is [.., '\r' or '\n'];

    public static ReadOnlySpan<char> GetOverlap(ReadOnlySpan<char> nextLine)
    {
        var overlap = nextLine[..Math.Min(nextLine.Length, OverlapSize)];
        var end = overlap.IndexOfAny('\r', '\n');
        return end < 0 ? overlap : overlap[..end];
    }

    public static bool IsMatch(Regex regex, ReadOnlySpan<char> lineWithOverlap, int lineLength)
    {
        foreach (var match in regex.EnumerateMatches(lineWithOverlap))
            return match.Index < lineLength;
        return false;
    }
}
