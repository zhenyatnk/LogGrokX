using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using LogGrokX.Data.Index;
using LogGrokX.Data.Search;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Data.Tests;

[TestClass]
public class SnapshotSearchTests
{
    [TestMethod]
    public async Task UnfinishedIndexDoesNotWaitForAnotherRangeOrSearchNewerLines()
    {
        var path = TestHelpers.WriteTempFile("hit\nhit\nhit\n");
        try
        {
            var file = new LogFile(path, 0);
            var meta = LogMetaInformation.CreateTextFileMetaInformation();
            var index = new LineIndex();
            index.Add(0);
            index.Add(4);
            index.Add(8);
            using var provider = new LineProvider(index, file);
            var model = new LogModelFacade(file, index, provider, new RegexBasedLineParser(meta), new Indexer(), meta);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var regex = new Regex("hit");
            Assert.IsEmpty(await Data.Search.Search.FindMatchingLinesAsync(model, new RegexPool(regex), 0, timeout.Token));
            CollectionAssert.AreEqual(new[] { 0 }, await Data.Search.Search.FindMatchingLinesAsync(model, new RegexPool(regex), 1, timeout.Token));
            CollectionAssert.AreEqual(new[] { 0, 1 }, await Data.Search.Search.FindMatchingLinesAsync(model, new RegexPool(regex), 2, timeout.Token));
            Assert.IsFalse(index.IsFinished);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public void PoolReusesReturnedCopiesAndNeverCopiesCustomRegexes()
    {
        var original = new Regex("hit", RegexOptions.IgnoreCase | RegexOptions.Compiled, UserRegex.MatchTimeout);
        var pool = new RegexPool(original);
        Assert.AreSame(original, pool.Rent());
        var copy = pool.Rent();
        Assert.AreNotSame(original, copy);
        Assert.AreEqual(original.ToString(), copy.ToString());
        Assert.AreEqual(original.Options, copy.Options);
        Assert.AreEqual(original.MatchTimeout, copy.MatchTimeout);
        pool.Return(copy);
        Assert.AreSame(copy, pool.Rent());

        var custom = new CallbackRegex(_ => true);
        var customPool = new RegexPool(custom);
        Assert.AreSame(custom, customPool.Rent());
        Assert.AreSame(custom, customPool.Rent());
    }

    [TestMethod]
    [DataRow(200, 1)]
    [DataRow(1024, 1)]
    [DataRow(1025, 2)]
    [DataRow(3000, 3)]
    public async Task SearchOverManyFilesUsesNoMoreScannersAndRegexesThanBlocksInAFile(int lineCount, int maxRegexes)
    {
        var path = TestHelpers.WriteTempFile(string.Concat(Enumerable.Repeat("INFO hit\n", lineCount)));
        try
        {
            var model = TestHelpers.LoadFile(path, TestHelpers.CreateMeta("^(?<Level>INFO) (?<Message>.*)", ["Level"]));
            using var provider = (LineProvider)model.LineProvider;
            var pool = new RegexPool(new Regex("hit"));

            for (var file = 0; file < 20; file++)
                Assert.AreEqual(lineCount, (await Data.Search.Search.FindMatchingLinesAsync(model, pool, lineCount,
                    CancellationToken.None)).Length);

            Assert.AreEqual(Math.Min(maxRegexes, Environment.ProcessorCount),
                new Pipeline(pool, model, snapshotCount: lineCount).ScannerCount);
            Assert.AreEqual(Environment.ProcessorCount, new Pipeline(pool, model).ScannerCount);
            Assert.IsTrue(pool.IdleCount <= maxRegexes, $"{pool.IdleCount} regexes were created.");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public async Task SearchAllocatesNoStringsAndNoRegexRunnersPerLine()
    {
        const int lineCount = 200_000;
        const int maxBytesPerLine = 60;
        var path = TestHelpers.WriteTempFile(string.Concat(Enumerable.Range(0, lineCount).Select(i => $"INFO line {i} hit\n")));
        try
        {
            var model = TestHelpers.LoadFile(path, TestHelpers.CreateMeta("^(?<Level>INFO) (?<Message>.*)", ["Level"]));
            using var provider = (LineProvider)model.LineProvider;
            var pool = new RegexPool(new Regex(@"line \d+ hit", RegexOptions.IgnoreCase));
            var before = GC.GetTotalAllocatedBytes(true);

            var matches = await Data.Search.Search.FindMatchingLinesAsync(model, pool, lineCount, CancellationToken.None);

            var allocated = GC.GetTotalAllocatedBytes(true) - before;
            Assert.AreEqual(lineCount, matches.Length);
            Assert.IsTrue(allocated < (long)lineCount * maxBytesPerLine, $"Allocated {allocated / lineCount} bytes per line.");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    [DataRow(65001)]
    [DataRow(1200)]
    [DataRow(1201)]
    [DataRow(12000)]
    public async Task SnapshotMatchesPerRecordSearchAcrossBlocks(int codePage)
    {
        var records = Enumerable.Range(0, 3100).Select(i => $"INFO №{i}\r\n  {(i % 7 == 1 ? "HiT" : "skip")}\r\n").ToArray();
        var path = TestHelpers.WriteTempFile(string.Concat(records), Encoding.GetEncoding(codePage));
        try
        {
            var model = TestHelpers.LoadFile(path, TestHelpers.CreateMeta(@"^\uFEFF?(?<Level>INFO) (?<Message>.*)", ["Level"]));
            using var provider = (LineProvider)model.LineProvider;
            Assert.AreEqual(records.Length, model.LineCount);
            var regex = new Regex("HiT$", RegexOptions.IgnoreCase);
            const int count = 3077;
            var rows = new (int, string)[count];
            provider.Fetch(0, rows);
            var expected = rows.Where(row => regex.IsMatch(row.Item2.TrimEnd('\r', '\n'))).Select(row => row.Item1).ToArray();
            CollectionAssert.AreEqual(expected, await Data.Search.Search.FindMatchingLinesAsync(model, new RegexPool(regex), count,
                CancellationToken.None));

            using var cancel = new CancellationTokenSource();
            cancel.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() =>
                Data.Search.Search.FindMatchingLinesAsync(model, new RegexPool(regex), count, cancel.Token));
            Assert.IsTrue(model.WaitForSearches(TimeSpan.FromSeconds(5)));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
