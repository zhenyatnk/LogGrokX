using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using LogGrokX.Data.Index;
using LogGrokX.Data.Search;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Data.Tests;

[TestClass]
public class SearchFailureTests
{
    private const int BatchSize = 1024;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private string _path = null!;
    private LogModelFacade _model = null!;
    private int _batchCount;

    [TestInitialize]
    public void Load()
    {
        // More batches than both bounded channels and all scanners can hold.
        _batchCount = Environment.ProcessorCount * 4 + 1;
        _path = TestHelpers.WriteTempFile(string.Concat(Enumerable.Range(0, _batchCount * BatchSize)
            .Select(i => $"INFO line {i}\n")));
        _model = TestHelpers.LoadFile(_path, TestHelpers.CreateMeta(@"^(?'Level'[A-Z]+) (?'Message'.*)$", ["Level"]));
    }

    [TestCleanup]
    public void Delete() => File.Delete(_path);

    [TestMethod]
    public async Task ScannerFailureStopsTheProducerAndReleasesTheFile()
    {
        var failure = new InvalidOperationException("scanner");
        var regex = new CallbackRegex(call => call == BatchSize * 2 + BatchSize / 2 ? throw failure : true);

        var (progress, _, lines) = Search.Search.CreateSearchIndex(_model, regex, CancellationToken.None);
        await progress.Completion.WaitAsync(Timeout);

        Assert.AreSame(failure, progress.Error);
        Assert.IsTrue(regex.Calls < _batchCount * BatchSize, "The search went on after the failure.");
        AssertIsPrefix(lines);
        AssertFileIsReleased();
    }

    [TestMethod]
    public async Task CancellationInTheMiddleOfABatchDropsTheBatch()
    {
        using var cancellation = new CancellationTokenSource();
        var regex = new CallbackRegex(call =>
        {
            if (call == BatchSize / 2)
                cancellation.Cancel();
            // Other scanners must not finish a batch before the cancellation.
            else if (call > BatchSize / 2)
                cancellation.Token.WaitHandle.WaitOne(Timeout);
            return true;
        });

        var (progress, _, lines) = Search.Search.CreateSearchIndex(_model, regex, cancellation.Token,
            (0, BatchSize));
        await progress.Completion.WaitAsync(Timeout);

        Assert.IsNull(progress.Error);
        Assert.AreEqual(BatchSize / 2, regex.Calls);
        Assert.AreEqual(0, lines.Count);
        AssertFileIsReleased();
    }

    [TestMethod]
    public async Task CancellationWithFullQueuesKeepsOnlyWholeBatches()
    {
        using var cancellation = new CancellationTokenSource();
        var cancelAt = BatchSize * (Environment.ProcessorCount + 1) + 10;
        var regex = new CallbackRegex(call =>
        {
            if (call == cancelAt)
                cancellation.Cancel();
            return true;
        });

        var (progress, _, lines) = Search.Search.CreateSearchIndex(_model, regex, cancellation.Token);
        await progress.Completion.WaitAsync(Timeout);

        Assert.IsNull(progress.Error);
        Assert.IsTrue(regex.Calls < _batchCount * BatchSize, "The search went on after the cancellation.");
        AssertIsPrefix(lines);
        AssertFileIsReleased();
    }

    [TestMethod]
    public async Task FailureOfTheResultStageIsReported()
    {
        // The key of the lines is unknown to the indexer, so the last stage fails.
        var broken = new LogModelFacade(_model.LogFile, _model.LineIndex, new LineProvider(_model.LineIndex, _model.LogFile),
            _model.LineParser, new Indexer(), _model.MetaInformation);

        var (progress, _, lines) = Search.Search.CreateSearchIndex(broken, new Regex("INFO"), CancellationToken.None);
        await progress.Completion.WaitAsync(Timeout);

        Assert.IsNotNull(progress.Error);
        Assert.AreEqual(0, lines.Count);
        AssertFileIsReleased();
    }

    private static void AssertIsPrefix(SearchLineIndex lines)
    {
        var values = new int[lines.Count];
        if (values.Length > 0)
            lines.Fetch(0, values);
        CollectionAssert.AreEqual(Enumerable.Range(0, values.Length).ToArray(), values);
    }

    private void AssertFileIsReleased()
    {
        using var stream = new FileStream(_path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.IsTrue(stream.CanWrite);
    }
}
