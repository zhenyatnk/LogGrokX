using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using LogGrokX.TestUtilities;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Data.Tests;

[TestClass]
public class SearchEdgeTests
{
    private const string Format = @"^(?'Level'[A-Z]+) (?'Message'.*)$";

    [TestMethod]
    public async Task FindsMatchInVeryLongLine()
    {
        var longMessage = new string('x', 5000) + " needle";
        var path = TestHelpers.WriteTempFile("INFO short\r\nWARN " + longMessage);
        try
        {
            var model = TestHelpers.LoadFile(path, TestHelpers.CreateMeta(Format, new[] { "Level" }));
            var (progress, _, lineIndex) = LogGrokX.Data.Search.Search.CreateSearchIndex(
                model, new Regex("needle"), CancellationToken.None);

            await progress.Completion;

            Assert.AreEqual(1, lineIndex.Count);
            Assert.AreEqual(1, lineIndex.GetLine(0).sourceIndex);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public async Task LineRangeOutsideDataCompletesEmpty()
    {
        var path = TestHelpers.WriteTempFile("INFO a\r\nERROR b");
        try
        {
            var model = TestHelpers.LoadFile(path, TestHelpers.CreateMeta(Format, new[] { "Level" }));
            var (progress, _, lineIndex) = LogGrokX.Data.Search.Search.CreateSearchIndex(
                model, new Regex("INFO"), CancellationToken.None, (100, 200));

            await progress.Completion;

            Assert.AreEqual(0, lineIndex.Count);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    [DataRow(false, typeof(FileNotFoundException))]
    [DataRow(true, typeof(EndOfStreamException))]
    public async Task SearchCompletesWithTheReadFailure(bool truncate, Type expectedError)
    {
        var path = TestHelpers.WriteTempFile("INFO first\r\nINFO second");
        try
        {
            var model = TestHelpers.LoadFile(path, TestHelpers.CreateMeta(Format, new[] { "Level" }));
            if (truncate)
                File.WriteAllText(path, string.Empty);
            else
                File.Delete(path);

            using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var (progress, _, lines) = LogGrokX.Data.Search.Search.CreateSearchIndex(
                model, new Regex("INFO"), cancellation.Token);

            await progress.Completion.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.AreEqual(expectedError, progress.Error?.GetType());
            Assert.AreEqual(0, lines.Count);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public async Task AlreadyCancelledSearchSignalsCompletion()
    {
        var path = TestHelpers.WriteTempFile("INFO sample");
        try
        {
            var model = TestHelpers.LoadFile(path, TestHelpers.CreateMeta(Format, new[] { "Level" }));
            var (progress, _, lines) = LogGrokX.Data.Search.Search.CreateSearchIndex(
                model, new Regex("INFO"), new CancellationToken(canceled: true));

            await progress.Completion.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.IsTrue(progress.IsFinished);
            Assert.IsNull(progress.Error);
            Assert.AreEqual(0, lines.Count);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public void WaitForSearchesReleasesTheFileAfterCancellation()
    {
        var path = TestHelpers.WriteTempFile(string.Concat(Enumerable.Repeat("INFO sample line\r\n", 200_000)));
        var model = TestHelpers.LoadFile(path, TestHelpers.CreateMeta(Format, new[] { "Level" }));
        using var cancellation = new CancellationTokenSource();
        var (progress, _, _) = LogGrokX.Data.Search.Search.CreateSearchIndex(
            model, new Regex("sample"), cancellation.Token);

        cancellation.Cancel();

        Assert.IsTrue(model.WaitForSearches(TimeSpan.FromSeconds(5)));
        Assert.IsTrue(progress.IsFinished);
        File.Delete(path);
        Assert.IsFalse(File.Exists(path));
        Assert.IsTrue(model.WaitForSearches(TimeSpan.Zero));
    }

    [TestMethod]
    public async Task RegexTimeoutStopsSearchAndCompletesWithTheError()
    {
        var path = TestHelpers.WriteTempFile("INFO first\r\nINFO second\r\nINFO third");
        try
        {
            var model = TestHelpers.LoadFile(path, TestHelpers.CreateMeta(Format, new[] { "Level" }));
            var regex = new SimulatedRegexTimeout();
            using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var (progress, _, lines) = LogGrokX.Data.Search.Search.CreateSearchIndex(model, regex, cancellation.Token);

            await progress.Completion.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.IsInstanceOfType<RegexMatchTimeoutException>(progress.Error);
            Assert.AreEqual(1, regex.Attempts);
            Assert.AreEqual(0, lines.Count);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public void ProgressValueIsReadable()
    {
        var progress = new LogGrokX.Data.Search.Search.Progress();
        progress.Value = 0.5;

        Assert.AreEqual(0.5, progress.Value);
    }

    [TestMethod]
    public async Task StartConsumersSwallowsCancellation()
    {
        var channel = Channel.CreateUnbounded<int>();
        var task = channel.StartConsumers(_ => Task.FromException(new OperationCanceledException()), 2);

        await task;
    }

    [TestMethod]
    public async Task StartConsumersPropagatesNonCancellationFailure()
    {
        var channel = Channel.CreateUnbounded<int>();
        var failure = new InvalidOperationException();
        var task = channel.StartConsumers(_ => Task.FromException(failure), 2);

        var error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.AreSame(failure, error);
    }
}
