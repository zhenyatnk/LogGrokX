#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using LogGrokX.Data.Index;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Data.Tests;

[TestClass]
public class LoaderCompletionTests
{
    private const string LevelRegex = "^(?<Level>INFO|WARN) (?<Message>.*)$";

    public static IEnumerable<object[]> BomEncodings =>
    [
        [new UTF8Encoding(true), (byte)0],
        [new UTF8Encoding(true), (byte)0x33],
        [new UnicodeEncoding(false, true), (byte)0],
        [new UnicodeEncoding(true, true), (byte)0],
        [new UTF32Encoding(false, true), (byte)0]
    ];

    [TestMethod]
    [DynamicData(nameof(BomEncodings))]
    public void FirstLineAfterBomIsParsed(Encoding encoding, byte xorMask)
    {
        byte[] content = [.. encoding.GetPreamble(), .. encoding.GetBytes("INFO first\r\nWARN second\r\n")];
        using var log = new LoadedLog(content.Select(b => (byte)(b ^ xorMask)).ToArray(), xorMask: xorMask);

        log.WaitUntilFinished();

        Assert.AreEqual(2, log.LineIndex.Count);
        Assert.AreEqual((long)encoding.GetPreamble().Length, log.LineIndex.GetLine(0).offset);
        CollectionAssert.AreEqual(new[] { "INFO first\r\n", "WARN second\r\n" }, log.ReadLines());
    }

    [TestMethod]
    public void FileWithoutBomIsLoadedFromTheBeginning()
    {
        using var log = new LoadedLog(Encoding.UTF8.GetBytes("INFO first\nWARN second"));

        log.WaitUntilFinished();

        Assert.IsNull(log.LineIndex.Error);
        Assert.AreEqual(0L, log.LineIndex.GetLine(0).offset);
        CollectionAssert.AreEqual(new[] { "INFO first\n", "WARN second" }, log.ReadLines());
    }

    [TestMethod]
    [DataRow(new byte[] { 0xEF, 0xBB, 0xBF })]
    [DataRow(new byte[] { 0xEF })]
    [DataRow(new byte[0])]
    public void FileWithoutTextIsFinishedWithoutLines(byte[] content)
    {
        using var log = new LoadedLog(content);

        log.WaitUntilFinished();

        Assert.AreEqual(0, log.LineIndex.Count);
    }

    [TestMethod]
    [DataRow("INFO first\nINFO second\nWARN third\nINFO fourth\n", 2)]
    [DataRow("WARN first\nINFO second\n", 0)]
    public void IndexingFailureFinishesTheIndexWithCompletelyIndexedLines(string content, int expectedCount)
    {
        var failure = new InvalidOperationException("Indexing failed");
        using var log = new LoadedLog(Encoding.UTF8.GetBytes(content), indexer =>
            indexer.NewComponentAdded += added =>
            {
                if (added.key.GetComponent(0).SequenceEqual("WARN"))
                    throw failure;
            });

        log.WaitUntilFinished();

        Assert.AreSame(failure, log.LineIndex.Error);
        Assert.AreEqual(expectedCount, log.LineIndex.Count);
        Assert.AreEqual(expectedCount, log.TimeIndex.Count);
        CollectionAssert.AreEqual(content.Split('\n').Take(expectedCount).Select(line => line + "\n").ToArray(),
            log.ReadLines());
        Assert.AreEqual(expectedCount,
            log.Indexer.GetIndexedLinesProvider(new Dictionary<int, IEnumerable<string>>()).Count);
    }

    [TestMethod]
    public void TruncatedTimeIndexCoversOnlyTheKeptLines()
    {
        var day = new DateTime(2026, 1, 1).Ticks;
        var index = new TimeIndex();
        index.Add(-1);
        index.Add(day + 10);
        index.Add(day + 20);
        index.Add(day + TimeSpan.TicksPerDay);
        index.Add(day);
        var prefix = index.CapturePrefix(4);
        Assert.IsFalse(index.IsMonotonic);

        index.Truncate(3);
        index.Add(day + 2 * TimeSpan.TicksPerDay);

        Assert.AreEqual(3, index.Count);
        Assert.AreEqual(day + 10, index.MinTicks);
        Assert.AreEqual(day + 20, index.MaxTicks);
        Assert.IsTrue(index.HasTime);
        Assert.IsTrue(index.IsMonotonic);
        Assert.IsFalse(index.DayBoundaries.Any(line => line >= 3));
        Assert.AreEqual((1, 3), index.FindLineRange(day, long.MaxValue));
        Assert.AreEqual(day + TimeSpan.TicksPerDay, prefix.GetTicksAt(3));
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    public void TruncatedTimeIndexWithoutTimestampsHasNoTime(int count)
    {
        var index = new TimeIndex();
        index.Add(-1);
        index.Add(new DateTime(2026, 1, 1).Ticks);

        index.Truncate(count);

        Assert.AreEqual(count, index.Count);
        Assert.IsFalse(index.HasTime);
        Assert.IsNull(index.FindLineRange(0, long.MaxValue));
    }

    [TestMethod]
    public void AbortedIndexDropsTheIncompleteLineAcrossBlocks()
    {
        const int completeLines = 512;
        var index = new LineIndex();
        for (var i = 0; i <= completeLines; i++)
            index.Add(i * 10L);
        var error = new InvalidOperationException();

        index.Abort(error);
        index.Abort(new IOException());

        Assert.IsTrue(index.IsFinished);
        Assert.AreSame(error, index.Error);
        Assert.AreEqual(completeLines, index.Count);
        Assert.AreEqual(((completeLines - 1) * 10L, 10), index.GetLine(completeLines - 1));
    }

    private sealed class LoadedLog : IDisposable
    {
        private readonly string _path;
        private readonly LogFile _file;
        private readonly ParsedBufferConsumer _consumer;
        private readonly Loader _loader;

        public LoadedLog(byte[] content, Action<Indexer>? configure = null, byte xorMask = 0)
        {
            _path = TestHelpers.WriteTempBytes(content);
            var meta = TestHelpers.CreateMeta(LevelRegex, ["Level"], xorMask: xorMask);
            _file = new LogFile(_path, xorMask);
            configure?.Invoke(Indexer);
            var pool = new StringPool();
            _consumer = new ParsedBufferConsumer(LineIndex, Indexer, meta, pool, TimeIndex);
            var processor = new LineProcessor(_file, meta, new RegexBasedLineParser(meta, true), _consumer, pool,
                TimeIndex);
            _loader = new Loader(_file, processor, NullLogger.Instance);
        }

        public LineIndex LineIndex { get; } = new();
        public Indexer Indexer { get; } = new();
        public TimeIndex TimeIndex { get; } = new();

        public void WaitUntilFinished() =>
            Assert.IsTrue(SpinWait.SpinUntil(() => LineIndex.IsFinished, TimeSpan.FromSeconds(5)),
                "The line index was not finished.");

        public string[] ReadLines()
        {
            using var provider = new LineProvider(LineIndex, _file);
            if (provider.Count == 0)
                return [];
            var lines = new (int, string text)[provider.Count];
            provider.Fetch(0, lines);
            return lines.Select(line => line.text).ToArray();
        }

        public void Dispose()
        {
            _loader.Dispose();
            _consumer.Dispose();
            File.Delete(_path);
        }
    }
}
