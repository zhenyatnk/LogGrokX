using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Data.Tests;

[TestClass]
public class MergedLineOrderTests
{
    [TestMethod]
    public void CancelledBuildLeavesExistingResultUntouched()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var result = new List<MergedLineRef> { new(0, 0, At(1)) };

        Assert.Throws<OperationCanceledException>(() =>
            MergedLineOrder.Build(new[] { new MergeSource(1, Timed(1)) }, result, cancellation.Token));

        Assert.AreEqual(1, result.Count);
        Assert.AreEqual(At(1), result[0].Ticks);
    }

    [TestMethod]
    public void BuildObservesCancellationDuringMerge()
    {
        using var cancellation = new CancellationTokenSource();
        var sources = new ObservedList<MergeSource>(new[] { new MergeSource(5000, new TimeIndex()) },
            reads => { if (reads == 50) cancellation.Cancel(); });
        var result = new List<MergedLineRef>();

        Assert.Throws<OperationCanceledException>(() => MergedLineOrder.Build(sources, result, cancellation.Token));

        Assert.IsGreaterThan(0, result.Count);
        Assert.IsLessThan(5000, result.Count);
    }

    [TestMethod]
    public void BuildTimeIndexObservesCancellationDuringTraversal()
    {
        using var cancellation = new CancellationTokenSource();
        var lines = new ObservedList<MergedLineRef>(Enumerable.Range(0, 5000)
                .Select(line => new MergedLineRef(0, line, At(line))).ToArray(),
            reads => { if (reads == 50) cancellation.Cancel(); });
        var target = new TimeIndex();

        Assert.Throws<OperationCanceledException>(() => MergedLineOrder.BuildTimeIndex(lines, target, cancellation.Token));

        Assert.IsGreaterThan(0, target.Count);
        Assert.IsLessThan(5000, target.Count);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void BuildTimeIndexMatchesSingleAddsAcrossPageBoundaries(bool useList)
    {
        const int pageSize = 4096;
        const long step = TimeSpan.TicksPerMillisecond;
        const long start = TimeSpan.TicksPerDay - (2 * pageSize + 512) * step;
        var lines = new MergedLineRef[7 * pageSize + 17];
        var expected = new TimeIndex();
        for (var i = 0; i < lines.Length; i++)
        {
            var ticks = i switch
            {
                3 * pageSize + 3000 => -1,
                4 * pageSize + 2048 => start + i * step + 1,
                5 * pageSize + 128 => start + (i - 2) * step,
                >= 6 * pageSize and < 7 * pageSize => start + 6 * pageSize * step,
                _ => start + i * step
            };
            lines[i] = new MergedLineRef(0, i, ticks);
            expected.Add(ticks);
        }

        IReadOnlyList<MergedLineRef> input = useList ? new List<MergedLineRef>(lines) : lines;
        var actual = MergedLineOrder.BuildTimeIndex(input);

        Assert.AreEqual(expected.Count, actual.Count);
        Assert.AreEqual(expected.HasTime, actual.HasTime);
        Assert.AreEqual(expected.IsMonotonic, actual.IsMonotonic);
        Assert.AreEqual(expected.MinTicks, actual.MinTicks);
        Assert.AreEqual(expected.MaxTicks, actual.MaxTicks);
        CollectionAssert.AreEqual(expected.DayBoundaries.ToArray(), actual.DayBoundaries.ToArray());
        for (var i = 0; i < lines.Length; i++)
            Assert.AreEqual(expected.GetTicksAt(i), actual.GetTicksAt(i), $"Line {i}");

        var prefix = actual.CapturePrefix(actual.Count);
        MergedLineOrder.BuildTimeIndex(new[] { new MergedLineRef(0, 0, start + 1) }, actual);

        Assert.AreEqual(1, actual.Count);
        Assert.AreEqual(start + 1, actual.GetTicksAt(0));
        Assert.AreEqual(expected.GetTicksAt(0), prefix.GetTicksAt(0));
        Assert.AreEqual(expected.GetTicksAt(pageSize), prefix.GetTicksAt(pageSize));
        Assert.AreEqual(expected.GetTicksAt(lines.Length - 1), prefix.GetTicksAt(lines.Length - 1));
    }

    [TestMethod]
    public void CapturedSourceKeepsPublishedPrefixWhileTimeIndexGrows()
    {
        var timeIndex = Timed(10, 20);
        var source = new MergeSource(2, timeIndex);
        timeIndex.Add(At(5));

        var result = MergedLineOrder.Build(new[] { source });

        CollectionAssert.AreEqual(new[] { At(10), At(20) }, result.Select(line => line.Ticks).ToArray());
    }

    private sealed class ObservedList<T>(T[] items, Action<int> onRead) : IReadOnlyList<T>
    {
        private int _reads;
        public int Count => items.Length;
        public T this[int index]
        {
            get
            {
                onRead(++_reads);
                return items[index];
            }
        }
        public IEnumerator<T> GetEnumerator() => ((IEnumerable<T>)items).GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    public static IEnumerable<object[]> BuildArraySources()
    {
        yield return new object[] { "empty", Array.Empty<MergeSource>() };
        yield return new object[] { "single timed", new[] { new MergeSource(3, Timed(1, 5, 9)) } };
        yield return new object[] { "single untimed", new[] { new MergeSource(4, new TimeIndex()) } };
        yield return new object[] { "single empty", new[] { new MergeSource(0, new TimeIndex()) } };
        yield return new object[]
        {
            "mixed", new[]
            {
                new MergeSource(4, Timed(1, 3, 3, 7)),
                new MergeSource(0, new TimeIndex()),
                new MergeSource(2, new TimeIndex()),
                new MergeSource(3, Timed(2, 3, 8))
            }
        };
    }

    [TestMethod]
    [DynamicData(nameof(BuildArraySources))]
    public void BuildArrayMatchesBuild(string name, MergeSource[] sources)
    {
        var expected = MergedLineOrder.Build(sources);
        var actual = MergedLineOrder.BuildArray(sources);

        Assert.AreEqual(expected.Count, actual.Length, name);
        for (var i = 0; i < expected.Count; i++)
        {
            Assert.AreEqual(expected[i].SourceIndex, actual[i].SourceIndex, $"{name}[{i}]");
            Assert.AreEqual(expected[i].LineNumber, actual[i].LineNumber, $"{name}[{i}]");
            Assert.AreEqual(expected[i].Ticks, actual[i].Ticks, $"{name}[{i}]");
        }
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    public void BuildArrayObservesCancellation(int sourceCount)
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var sources = Enumerable.Range(0, sourceCount).Select(_ => new MergeSource(5000, new TimeIndex())).ToArray();

        Assert.Throws<OperationCanceledException>(() => MergedLineOrder.BuildArray(sources, cancellation.Token));
    }

    private static long At(int seconds) => new DateTime(2024, 1, 1).AddSeconds(seconds).Ticks;

    private static TimeIndex Timed(params int[] seconds)
    {
        var index = new TimeIndex();
        foreach (var second in seconds)
            index.Add(At(second));
        return index;
    }

    [TestMethod]
    public void MergesTimedSourcesByTicks()
    {
        var sources = new List<MergeSource>
        {
            new(2, Timed(10, 30)),
            new(2, Timed(20, 40))
        };

        var result = MergedLineOrder.Build(sources);

        CollectionAssert.AreEqual(
            new[] { (0, 0), (1, 0), (0, 1), (1, 1) },
            result.Select(r => (r.SourceIndex, r.LineNumber)).ToArray());
    }

    [TestMethod]
    public void InterleavesThreeSourcesInOrder()
    {
        var sources = new List<MergeSource>
        {
            new(3, Timed(1, 4, 7)),
            new(3, Timed(2, 5, 8)),
            new(3, Timed(3, 6, 9))
        };

        var result = MergedLineOrder.Build(sources);

        CollectionAssert.AreEqual(
            new[] { (0, 0), (1, 0), (2, 0), (0, 1), (1, 1), (2, 1), (0, 2), (1, 2), (2, 2) },
            result.Select(r => (r.SourceIndex, r.LineNumber)).ToArray());
    }

    [TestMethod]
    public void UntimedSourceIsPlacedAfterTimedSources()
    {
        var sources = new List<MergeSource>
        {
            new(2, new TimeIndex()),
            new(2, Timed(5, 6))
        };

        var result = MergedLineOrder.Build(sources);

        CollectionAssert.AreEqual(
            new[] { (1, 0), (1, 1), (0, 0), (0, 1) },
            result.Select(r => (r.SourceIndex, r.LineNumber)).ToArray());
        Assert.AreEqual(-1, result[2].Ticks);
        Assert.AreEqual(-1, result[3].Ticks);
    }

    [TestMethod]
    public void NonMonotonicSourceFallsBackToSequentialOrder()
    {
        var nonMonotonic = new TimeIndex();
        nonMonotonic.Add(At(10));
        nonMonotonic.Add(At(5));

        var sources = new List<MergeSource>
        {
            new(2, nonMonotonic),
            new(1, Timed(1))
        };

        var result = MergedLineOrder.Build(sources);

        CollectionAssert.AreEqual(
            new[] { (1, 0), (0, 0), (0, 1) },
            result.Select(r => (r.SourceIndex, r.LineNumber)).ToArray());
    }

    [TestMethod]
    public void EmptyAndMissingSourcesAreSkipped()
    {
        var sources = new List<MergeSource>
        {
            new(0, new TimeIndex()),
            new(1, Timed(3))
        };

        var result = MergedLineOrder.Build(sources);

        Assert.AreEqual(1, result.Count);
        Assert.AreEqual(1, result[0].SourceIndex);
    }

    [TestMethod]
    public void BuildTimeIndexAlignsWithMergedLines()
    {
        var sources = new List<MergeSource>
        {
            new(2, Timed(10, 30)),
            new(2, Timed(20, 40))
        };

        var lines = MergedLineOrder.Build(sources);
        var index = MergedLineOrder.BuildTimeIndex(lines);

        Assert.AreEqual(4, index.Count);
        Assert.IsTrue(index.HasTime);
        Assert.IsTrue(index.IsMonotonic);
        CollectionAssert.AreEqual(
            new[] { At(10), At(20), At(30), At(40) },
            Enumerable.Range(0, index.Count).Select(index.GetTicksAt).ToArray());
    }

    [TestMethod]
    public void BuildTimeIndexStaysUntimedWhenNoSourceHasTime()
    {
        var sources = new List<MergeSource>
        {
            new(2, new TimeIndex()),
            new(1, new TimeIndex())
        };

        var lines = MergedLineOrder.Build(sources);
        var index = MergedLineOrder.BuildTimeIndex(lines);

        Assert.AreEqual(3, index.Count);
        Assert.IsFalse(index.HasTime);
    }
}
