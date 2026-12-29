using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using LogGrokX.Data.Index;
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
            Assert.IsEmpty(await Data.Search.Search.FindMatchingLinesAsync(model, regex, 0, timeout.Token));
            CollectionAssert.AreEqual(new[] { 0 }, await Data.Search.Search.FindMatchingLinesAsync(model, regex, 1, timeout.Token));
            CollectionAssert.AreEqual(new[] { 0, 1 }, await Data.Search.Search.FindMatchingLinesAsync(model, regex, 2, timeout.Token));
            Assert.IsFalse(index.IsFinished);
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
            CollectionAssert.AreEqual(expected, await Data.Search.Search.FindMatchingLinesAsync(model, regex, count,
                CancellationToken.None));

            using var cancel = new CancellationTokenSource();
            cancel.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() =>
                Data.Search.Search.FindMatchingLinesAsync(model, regex, count, cancel.Token));
            Assert.IsTrue(model.WaitForSearches(TimeSpan.FromSeconds(5)));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
