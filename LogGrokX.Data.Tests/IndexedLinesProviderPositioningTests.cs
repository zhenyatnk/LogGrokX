using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LogGrokX.Data.Index;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Data.Tests;

[TestClass]
public class IndexedLinesProviderPositioningTests
{
    private const int LineCount = 50_000;

    private static readonly LogMetaInformation Meta =
        TestHelpers.CreateMeta(@"^(?'Level'\w+) (?'Thread'\w+)$", ["Level", "Thread"]);

    private static readonly RegexBasedLineParser Parser = new(Meta, true);

    private static readonly IReadOnlyDictionary<int, IEnumerable<string>> NoExclusions =
        new Dictionary<int, IEnumerable<string>>();

    private static readonly IReadOnlyDictionary<int, IEnumerable<string>> ExcludeInfo =
        new Dictionary<int, IEnumerable<string>> { [0] = ["info"] };

    private static IndexKey Key(string level, int thread) =>
        TestHelpers.CreateIndexKey(Meta, $"{level} {thread}", true, out _, Parser);

    private static Indexer CreateIndexer(int lineCount, int threadCount, Func<int, bool> isInfo)
    {
        var infoKeys = Enumerable.Range(0, threadCount).Select(thread => Key("info", thread)).ToArray();
        var errorKeys = Enumerable.Range(0, threadCount).Select(thread => Key("error", thread)).ToArray();
        var indexer = new Indexer();
        for (var line = 0; line < lineCount; line++)
            indexer.Add((isInfo(line) ? infoKeys : errorKeys)[line * 7 % threadCount], line);

        return indexer;
    }

    private static int[] Fetch(IIndexedLinesProvider provider, int start, int count)
    {
        var values = new int[count];
        provider.Fetch(start, values);
        return values;
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void GetIndexByValueIsExactAroundEveryBlockBoundary(bool exclude)
    {
        using var indexer = CreateIndexer(LineCount, 5, line => line % 3 == 0);
        indexer.Finish();
        var provider = indexer.GetIndexedLinesProvider(exclude ? ExcludeInfo : NoExclusions);
        var expected = Enumerable.Range(0, LineCount).Where(line => !exclude || line % 3 != 0).ToList();

        foreach (var line in new[] { 0, 1, 16382, 16383, 16384, 16385, 32766, 32767, 32768, 32769, 49_998 })
            Assert.AreEqual(expected.FindIndex(value => value >= line), provider.GetIndexByValue(line), $"line {line}");

        Assert.AreEqual(expected.Count - 1, provider.GetIndexByValue(LineCount + 1));
    }

    [TestMethod]
    [DataRow(1, 2)]
    [DataRow(700, 2)]
    [DataRow(700, 900)]
    [DataRow(3000, 5000)]
    public void FilteredFetchMatchesPlainEnumeration(int threadCount, int errorPeriod)
    {
        bool IsInfo(int line) => line % errorPeriod != 1;
        using var indexer = CreateIndexer(LineCount, threadCount, IsInfo);
        indexer.Finish();
        var provider = indexer.GetIndexedLinesProvider(ExcludeInfo);
        var expected = Enumerable.Range(0, LineCount).Where(line => !IsInfo(line)).ToArray();

        Assert.AreEqual(expected.Length, provider.Count);
        CollectionAssert.AreEqual(expected, Fetch(provider, 0, expected.Length));

        var random = new Random(1);
        for (var i = 0; i < 100; i++)
        {
            var start = random.Next(expected.Length);
            var count = Math.Min(random.Next(1, 300), expected.Length - start);
            CollectionAssert.AreEqual(expected.AsSpan(start, count).ToArray(), Fetch(provider, start, count));
            Assert.AreEqual(start, provider.GetIndexByValue(expected[start]));
        }
    }

    [TestMethod]
    public void UnfilteredFetchDoesNotDependOnKeyCount()
    {
        using var indexer = CreateIndexer(LineCount, 3000, line => line % 2 == 0);
        indexer.Finish();
        var provider = indexer.GetIndexedLinesProvider(NoExclusions);
        Assert.AreEqual(LineCount, provider.Count);

        var page = new int[128];
        provider.Fetch(0, page);
        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        provider.Fetch(40_000, page);
        var index = provider.GetIndexByValue(33_333);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;

        CollectionAssert.AreEqual(Enumerable.Range(40_000, 128).ToArray(), page);
        Assert.AreEqual(33_333, index);
        Assert.IsLessThan(1024L, allocated);
    }

    [TestMethod]
    public void NextFilteredPagesDoNotVisitEveryKeyAgain()
    {
        using var indexer = CreateIndexer(LineCount, 3000, line => line % 2 == 0);
        indexer.Finish();
        var provider = indexer.GetIndexedLinesProvider(ExcludeInfo);

        var page = new int[128];
        provider.Fetch(0, page);
        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        provider.Fetch(128, page);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;

        CollectionAssert.AreEqual(Enumerable.Range(128, 128).Select(i => i * 2 + 1).ToArray(), page);
        Assert.IsLessThan(1024L, allocated);
    }

    [TestMethod]
    public void ExclusionsWithoutValuesKeepEveryLine()
    {
        using var indexer = CreateIndexer(100, 3, line => line % 2 == 0);
        indexer.Finish();
        var provider = indexer.GetIndexedLinesProvider(new Dictionary<int, IEnumerable<string>> { [0] = [] });

        Assert.AreEqual(100, provider.Count);
        CollectionAssert.AreEqual(Enumerable.Range(0, 100).ToArray(), Fetch(provider, 0, 100));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void EmptyIndexerHasNoLines(bool exclude)
    {
        using var indexer = new Indexer();
        var provider = indexer.GetIndexedLinesProvider(exclude ? ExcludeInfo : NoExclusions);

        Assert.AreEqual(0, provider.Count);
        Assert.AreEqual(-1, provider.GetIndexByValue(0));
        CollectionAssert.AreEqual(new[] { 7 }, FetchInto(provider, [7]));

        static int[] FetchInto(IIndexedLinesProvider provider, int[] values)
        {
            provider.Fetch(0, values);
            return values;
        }
    }

    [TestMethod]
    public void ProviderSeesKeysAddedAfterItWasCreated()
    {
        using var indexer = new Indexer();
        indexer.Add(Key("info", 1), 0);
        var filtered = indexer.GetIndexedLinesProvider(ExcludeInfo);
        var all = indexer.GetIndexedLinesProvider(NoExclusions);
        Assert.AreEqual(0, filtered.Count);
        Assert.AreEqual(1, all.Count);

        indexer.Add(Key("error", 1), 1);
        indexer.Add(Key("info", 2), 2);
        indexer.Add(Key("error", 2), 3);

        Assert.AreEqual(2, filtered.Count);
        CollectionAssert.AreEqual(new[] { 1, 3 }, Fetch(filtered, 0, 2));
        Assert.AreEqual(4, all.Count);
        CollectionAssert.AreEqual(new[] { 0, 1, 2, 3 }, Fetch(all, 0, 4));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void EveryCountedLineCanBeFetchedWhileLoading(bool exclude)
    {
        const int total = 200_000;
        var keys = Enumerable.Range(0, 400).Select(i => Key(i % 2 == 0 ? "info" : "error", i)).ToArray();
        using var indexer = new Indexer();
        var provider = indexer.GetIndexedLinesProvider(exclude ? ExcludeInfo : NoExclusions);
        using var started = new ManualResetEventSlim();
        var writer = Task.Factory.StartNew(() =>
        {
            started.Wait();
            for (var line = 0; line < total; line++)
                indexer.Add(keys[line % keys.Length], line);
            indexer.Finish();
        }, TaskCreationOptions.LongRunning);

        int ExpectedLine(int position) => exclude ? position * 2 + 1 : position;
        started.Set();
        bool isCompleted;
        do
        {
            isCompleted = writer.IsCompleted;
            var count = provider.Count;
            var start = Math.Max(0, count - 128);
            CollectionAssert.AreEqual(Enumerable.Range(start, count - start).Select(ExpectedLine).ToArray(),
                Fetch(provider, start, count - start));
        } while (!isCompleted);

        writer.GetAwaiter().GetResult();
        Assert.AreEqual(exclude ? total / 2 : total, provider.Count);
    }

    [TestMethod]
    public void LineRangeOverFilteredLinesUsesExactBounds()
    {
        using var indexer = CreateIndexer(LineCount, 50, line => line % 2 == 0);
        indexer.Finish();
        var source = indexer.GetIndexedLinesProvider(ExcludeInfo);

        var range = new LineRangeIndexedLinesProvider(source, 16_384, 32_768);
        Assert.AreEqual(8192, range.Count);
        CollectionAssert.AreEqual(new[] { 16_385, 16_387 }, Fetch(range, 0, 2));
        Assert.AreEqual(1, range.GetIndexByValue(16_386));

        var tail = new LineRangeIndexedLinesProvider(source, 49_990, LineCount);
        Assert.AreEqual(5, tail.Count);
        Assert.AreEqual(0, new LineRangeIndexedLinesProvider(source, LineCount, LineCount + 10).Count);
    }
}
