using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LogGrokX.Data.Virtualization;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Data.Tests;

[TestClass]
public class VirtualListCacheTests
{
    private const int PageSize = 128;
    private const int MaxCachedPages = 24;

    [TestMethod]
    public void LeastRecentlyUsedPageIsEvictedFirst()
    {
        var provider = new RecordingProvider(PageSize * (MaxCachedPages + 2));
        var list = CreateList(provider);
        for (var page = 0; page < MaxCachedPages; page++)
            _ = list[page * PageSize];
        _ = list[0];
        provider.Fetches.Clear();

        _ = list[MaxCachedPages * PageSize];
        _ = list[0];
        for (var page = 2; page < MaxCachedPages; page++)
            _ = list[page * PageSize + 1];
        CollectionAssert.AreEqual(new[] { (MaxCachedPages * PageSize, PageSize) }, provider.Fetches);

        _ = list[PageSize];
        CollectionAssert.AreEqual(new[] { (MaxCachedPages * PageSize, PageSize), (PageSize, PageSize) },
            provider.Fetches);
    }

    [TestMethod]
    public void CachedPageReturnsTheSameItemsAndEvictedPageCreatesNewOnes()
    {
        var list = CreateList(new RecordingProvider(PageSize * (MaxCachedPages + 1)));
        var first = list[5];
        Assert.AreSame(first, list[5]);

        for (var page = 1; page <= MaxCachedPages; page++)
            _ = list[page * PageSize];

        Assert.AreNotSame(first, list[5]);
        Assert.AreEqual("5", list[5]);
        Assert.AreEqual("5", first);
    }

    [TestMethod]
    public void ReadingBeyondTheCacheSizeFetchesEveryPageOnce()
    {
        const int count = PageSize * (MaxCachedPages * 2) + 17;
        var provider = new RecordingProvider(count);

        CollectionAssert.AreEqual(Enumerable.Range(0, count).Select(i => i.ToString()).ToArray(),
            ReadAll(CreateList(provider)));
        Assert.AreEqual(MaxCachedPages * 2 + 1, provider.Fetches.Count);
        Assert.AreEqual((PageSize * MaxCachedPages * 2, 17), provider.Fetches[^1]);
    }

    [TestMethod]
    public void IncompletePageLoadsOnlyTheMissingItemsUntilItIsEvicted()
    {
        var provider = new RecordingProvider(10);
        var list = CreateList(provider);
        var first = list[0];

        provider.Count = PageSize * (MaxCachedPages + 1);
        Assert.AreEqual("100", list[100]);
        Assert.AreSame(first, list[0]);
        CollectionAssert.AreEqual(new[] { (0, 10), (10, PageSize - 10) }, provider.Fetches);

        for (var page = 1; page <= MaxCachedPages; page++)
            _ = list[page * PageSize];
        provider.Fetches.Clear();
        Assert.AreEqual("100", list[100]);
        CollectionAssert.AreEqual(new[] { (0, PageSize) }, provider.Fetches);
    }

    [TestMethod]
    public void FailedFetchIsNotCached()
    {
        var provider = new RecordingProvider(PageSize) { Failure = new IOException() };
        var list = CreateList(provider);

        Assert.ThrowsExactly<IOException>(() => _ = list[3]);
        provider.Failure = null;

        Assert.AreEqual("3", list[3]);
        Assert.AreEqual(1, provider.Fetches.Count);
    }

    [TestMethod]
    public void FailedExtensionKeepsTheLoadedItems()
    {
        var provider = new RecordingProvider(10);
        var list = CreateList(provider);
        var first = list[0];

        provider.Count = 20;
        provider.Failure = new IOException();
        Assert.ThrowsExactly<IOException>(() => _ = list[15]);
        Assert.AreSame(first, list[0]);

        provider.Failure = null;
        CollectionAssert.AreEqual(Enumerable.Range(0, 20).Select(i => i.ToString()).ToArray(), ReadAll(list));
    }

    [TestMethod]
    public void ConverterFailureInTheMiddleOfAnExtensionDoesNotDuplicateItems()
    {
        var provider = new RecordingProvider(10);
        var failingItem = 15;
        var list = new VirtualList<int, string>(provider, item =>
            item == failingItem ? throw new InvalidOperationException() : item.ToString());
        _ = list[0];

        provider.Count = 20;
        Assert.ThrowsExactly<InvalidOperationException>(() => _ = list[19]);
        failingItem = -1;

        CollectionAssert.AreEqual(Enumerable.Range(0, 20).Select(i => i.ToString()).ToArray(), ReadAll(list));
    }

    private static VirtualList<int, string> CreateList(RecordingProvider provider) =>
        new(provider, item => new string(item.ToString().AsSpan()));

    private static string[] ReadAll(VirtualList<int, string> list) =>
        Enumerable.Range(0, list.Count).Select(i => list[i]).ToArray();

    private sealed class RecordingProvider(int count) : IItemProvider<int>
    {
        public int Count { get; set; } = count;
        public Exception? Failure { get; set; }
        public List<(int start, int count)> Fetches { get; } = new();

        public void Fetch(int start, Span<int> values)
        {
            if (Failure != null)
                throw Failure;

            Fetches.Add((start, values.Length));
            for (var i = 0; i < values.Length; i++)
                values[i] = start + i;
        }
    }
}
