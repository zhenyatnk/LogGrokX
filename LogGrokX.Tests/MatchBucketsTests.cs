using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using LogGrokX.Data;
using LogGrokX.Data.Index;
using LogGrokX.Data.Search;
using LogGrokX.Data.Tests;
using LogGrokX.Search;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Tests;

[TestClass]
public class MatchBucketsTests
{
    [TestMethod]
    [DataRow(1, 1)]
    [DataRow(5, 1)]
    [DataRow(999, 2)]
    [DataRow(1000, 1)]
    [DataRow(1001, 1)]
    [DataRow(12_345, 1)]
    [DataRow(12_345, 7)]
    [DataRow(300_000, 3)]
    [DataRow(300_000, 40_000)]
    public void JumpingBetweenBucketsMarksTheSameOnesAsReadingEveryMatch(int totalLines, int maxStep)
    {
        var random = new Random(totalLines + maxStep);
        var lines = new List<int>();
        for (var line = random.Next(maxStep); line < totalLines; line += random.Next(1, maxStep + 1))
            lines.Add(line);

        CollectionAssert.AreEqual(GetExpected(lines, totalLines), MatchBuckets.Build(CreateMatches(lines), totalLines));
    }

    [TestMethod]
    public void NoMatchesOrLinesGiveNoMarks()
    {
        CollectionAssert.AreEqual(new bool[MatchBuckets.Count], MatchBuckets.Build(CreateMatches([]), 10));
        CollectionAssert.AreEqual(new bool[MatchBuckets.Count], MatchBuckets.Build(CreateMatches([1]), 0));
    }

    [TestMethod]
    public void MatchesNearTheLineLimitDoNotOverflow()
    {
        int[] lines = [0, int.MaxValue / 2, int.MaxValue - 1];
        CollectionAssert.AreEqual(GetExpected(lines, int.MaxValue), MatchBuckets.Build(CreateMatches(lines), int.MaxValue));
    }

    [TestMethod]
    public void FilteredBucketsContainOnlyIncludedMatchesAndCanBeCancelled()
    {
        const int matchCount = 20_000;
        const int totalLines = matchCount * 3;
        var meta = TestHelpers.CreateMeta("^(?<Level>[A-Z]+) (?<Message>.*)$", ["Level"]);
        using var indexer = new Indexer();
        // The first half is INFO only, WARN lines are in the second half.
        for (var i = 0; i < matchCount; i++)
            indexer.Add(TestHelpers.CreateIndexKey(meta, i < matchCount / 2 ? "INFO a" : "WARN a", out _), i);
        var lines = Enumerable.Range(0, matchCount).Select(i => i * 3).ToArray();
        var matches = CreateMatches(lines);
        var filtered = indexer.GetIndexedLinesProvider(new Dictionary<int, IEnumerable<string>> { [0] = ["INFO"] });

        CollectionAssert.AreEqual(GetExpected(lines[(matchCount / 2)..], totalLines),
            MatchBuckets.Build(filtered, matches, totalLines, CancellationToken.None));
        Assert.ThrowsExactly<OperationCanceledException>(() =>
            MatchBuckets.Build(filtered, matches, totalLines, new CancellationToken(true)));
    }

    private static bool[] GetExpected(IEnumerable<int> lines, int totalLines)
    {
        var buckets = new bool[MatchBuckets.Count];
        foreach (var line in lines)
            buckets[(int)((long)line * MatchBuckets.Count / totalLines)] = true;
        return buckets;
    }

    private static SearchLineIndex CreateMatches(IEnumerable<int> lines)
    {
        var matches = new SearchLineIndex(new LineIndex());
        foreach (var line in lines)
            matches.Add(line);
        return matches;
    }
}
