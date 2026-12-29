using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LogGrokX.Data.Index;
using LogGrokX.Data.Monikers;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Data.Tests;

[TestClass]
public class ParallelLoadingTests
{
    private static LogMetaInformation Format() =>
        TestHelpers.CreateMeta(@"^(?<Time>\S+) (?<Level>INFO|WARN) (?<Message>.*)", ["Level"], "Time", "HH:mm:ss");

    [TestMethod]
    [DataRow(65001)]
    [DataRow(1200)]
    [DataRow(1201)]
    [DataRow(12000)]
    public void ParallelBatchesMatchSequentialRecordsAndTimestamps(int codePage)
    {
        var encoding = Encoding.GetEncoding(codePage);
        var records = Enumerable.Range(0, 10000).Select(i =>
        {
            var time = i switch
            {
                < 5000 => "23:59:59",
                5000 => "unknown",
                _ => "00:00:01"
            };
            var message = i == 4999 ? new string('x', 270000) : $"№ {i} ☺";
            return $"{time} {(i % 3 == 0 ? "INFO" : "WARN")} {message}\r\n    at frame {i}\r\n";
        }).ToArray();
        var path = TestHelpers.WriteTempFile(string.Concat(records), encoding);
        try
        {
            var meta = Format();
            var file = new LogFile(path, 0);
            var lines = new LineIndex();
            var indexer = new Indexer();
            var times = new TimeIndex();
            using (var consumer = new ParsedBufferConsumer(lines, indexer, meta, new StringPool(), times))
            using (var loader = new Loader(file, new LineProcessor(file, consumer), NullLogger.Instance))
                Assert.IsTrue(SpinWait.SpinUntil(() => lines.IsFinished, TimeSpan.FromSeconds(10)));

            Assert.IsNull(lines.Error);
            Assert.AreEqual(records.Length, lines.Count);
            Assert.AreEqual(records.Length, times.Count);
            var expectedTimes = new TimeIndex();
            var parser = new RegexBasedLineParser(meta, true);
            var components = new int[LineMetaInformation.GetSizeInts(1)];
            long offset = encoding.GetPreamble().Length;
            for (var i = 0; i < records.Length; i++)
            {
                var record = records[i];
                var length = encoding.GetByteCount(record);
                var fields = new LineMetaInformation(components, 1).ParsedLineComponents;
                Assert.IsTrue(parser.TryParse(record, 0, record.IndexOf('\n') + 1, fields, out var ticks));
                expectedTimes.Add(ticks);
                Assert.AreEqual((offset, length), lines.GetLine(i));
                Assert.IsTrue(indexer.IsLineComponentEqual(i, 0, fields.GetComponent(record, 0)));
                Assert.AreEqual(expectedTimes.GetTicksAt(i), times.GetTicksAt(i));
                offset += length;
            }
            CollectionAssert.AreEqual(expectedTimes.DayBoundaries.ToArray(), times.DayBoundaries.ToArray());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public async Task OutOfOrderCompletionPublishesOnlyTheOrderedPrefix()
    {
        using var started = new ManualResetEventSlim();
        using var releaseFirst = new ManualResetEventSlim();
        using var second = new ManualResetEventSlim();
        var meta = Format();
        var lines = new LineIndex();
        var times = new TimeIndex();
        var indexer = new Indexer();
        var created = 0;
        using var consumer = new ParsedBufferConsumer(lines, indexer, meta, new StringPool(), times, () =>
        {
            Interlocked.Increment(ref created);
            return new InterceptParser(meta, input =>
            {
                if (input.StartsWith("23", StringComparison.Ordinal))
                {
                    started.Set();
                    releaseFirst.Wait();
                }
                else
                    second.Set();
            });
        }, 2);

        var first = Batch(0, "23:59:59 INFO first\n");
        var next = Batch(20, "00:00:01 WARN second\n");
        try
        {
            consumer.Add(first);
            Assert.IsTrue(started.Wait(TimeSpan.FromSeconds(5)));
            consumer.Add(next);
            consumer.CompleteAdding(41);
            Assert.IsTrue(second.Wait(TimeSpan.FromSeconds(5)));
            Assert.AreEqual(0, times.Count);
        }
        finally
        {
            releaseFirst.Set();
        }

        Assert.IsTrue(SpinWait.SpinUntil(() => lines.IsFinished, TimeSpan.FromSeconds(5)));
        await Task.Run(consumer.Dispose).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(2, created);
        Assert.IsNull(lines.Error);
        Assert.AreEqual((0L, 20), lines.GetLine(0));
        Assert.AreEqual((20L, 21), lines.GetLine(1));
        Assert.IsTrue(indexer.IsLineComponentEqual(0, 0, "INFO"));
        Assert.AreEqual(TimeSpan.FromDays(1).Ticks + TimeSpan.TicksPerSecond, times.GetTicksAt(1));
        Assert.IsTrue(first.IsDisposed && next.IsDisposed);
    }

    [TestMethod]
    public async Task ParserFailureKeepsCompletePrefixAndDrainsLaterBatches()
    {
        var meta = Format();
        var lines = new LineIndex();
        var times = new TimeIndex();
        var indexer = new Indexer();
        var failure = new InvalidDataException("Failed to parse row");
        using var fail = new ManualResetEventSlim();
        using var consumer = new ParsedBufferConsumer(lines, indexer, meta, new StringPool(), times,
            () => new InterceptParser(meta, input =>
            {
                if (input.Contains("bad", StringComparison.Ordinal))
                {
                    fail.Wait();
                    throw failure;
                }
            }), 2);

        var first = Batch(0, "23:59:59 INFO first\n", "00:00:01 WARN bad\n");
        var next = Batch(38, "00:00:02 WARN later\n");
        try
        {
            consumer.Add(first);
            consumer.Add(next);
            consumer.CompleteAdding(58);
        }
        finally
        {
            fail.Set();
        }
        Assert.IsTrue(SpinWait.SpinUntil(() => lines.IsFinished, TimeSpan.FromSeconds(5)));
        await Task.Run(consumer.Dispose).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsTrue(lines.IsFinished);
        Assert.AreSame(failure, lines.Error);
        Assert.AreEqual(1, lines.Count);
        Assert.AreEqual(1, times.Count);
        Assert.AreEqual((0L, 20), lines.GetLine(0));
        Assert.AreEqual(0, indexer.GetIndexCountForComponent(0, "WARN"));
        Assert.IsTrue(first.IsDisposed && next.IsDisposed);
    }

    [TestMethod]
    public async Task CancelDuringParsingFinishesTheIndexAndReleasesAllBatches()
    {
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var meta = Format();
        var lines = new LineIndex();
        var times = new TimeIndex();
        var pool = new StringPool();
        using var consumer = new ParsedBufferConsumer(lines, new Indexer(), meta, pool, times,
            () => new InterceptParser(meta, _ =>
            {
                started.Set();
                release.Wait();
            }), 1);

        var first = Batch(0, "23:59:59 INFO first\n", "00:00:01 WARN next\n");
        var next = Batch(39, "00:00:02 WARN last\n");
        try
        {
            consumer.Add(first);
            consumer.Add(next);
            Assert.IsTrue(started.Wait(TimeSpan.FromSeconds(5)));
            consumer.Cancel();
        }
        finally
        {
            release.Set();
        }
        await Task.Run(consumer.Dispose).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsTrue(lines.IsFinished);
        Assert.IsInstanceOfType<OperationCanceledException>(lines.Error);
        Assert.AreEqual(0, lines.Count);
        Assert.AreEqual(0, times.Count);
        Assert.IsTrue(first.IsDisposed && next.IsDisposed);
        Assert.AreEqual(1, pool.GetPooledCount(first.Buffer.Length));
    }

    [TestMethod]
    public async Task DisposeDoesNotWaitForQueuedLines()
    {
        const int rowCount = 200;
        using var started = new ManualResetEventSlim();
        var meta = Format();
        var lines = new LineIndex();
        var parsed = 0;
        using var consumer = new ParsedBufferConsumer(lines, new Indexer(), meta, new StringPool(), new TimeIndex(),
            () => new InterceptParser(meta, _ =>
            {
                Interlocked.Increment(ref parsed);
                started.Set();
                Thread.Sleep(50);
            }), 1);
        var batch = Batch(0, Enumerable.Repeat("23:59:59 INFO slow\n", rowCount).ToArray());
        consumer.Add(batch);
        consumer.CompleteAdding(19 * rowCount);
        Assert.IsTrue(started.Wait(TimeSpan.FromSeconds(5)));

        await Task.Run(consumer.Dispose).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.IsTrue(parsed < rowCount);
        Assert.IsTrue(lines.IsFinished);
        Assert.IsTrue(batch.IsDisposed);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void HugeLinesDoNotFillTheQueueWithTheirBuffers(bool hasLineBreaks)
    {
        // Every line needs a 32 MB buffer, 384 MB in total. Two source blocks and one text buffer are enough.
        const int lineCount = 12;
        const int lineSize = 7 * 1024 * 1024;
        const long maxAllocated = 144L * 1024 * 1024;
        var path = TestHelpers.WriteTempFile(string.Empty);
        try
        {
            using (var writer = new StreamWriter(path))
            {
                var line = "INFO " + new string('x', lineSize) + (hasLineBreaks ? "\n" : string.Empty);
                for (var i = 0; i < lineCount; i++)
                    writer.Write(line);
            }

            var meta = hasLineBreaks
                ? TestHelpers.CreateMeta("^(?<Level>INFO) (?<Message>.*)", ["Level"])
                : LogMetaInformation.CreateTextFileMetaInformation();
            var file = new LogFile(path, 0);
            var lines = new LineIndex();
            var before = GC.GetTotalAllocatedBytes(true);
            using var consumer = new ParsedBufferConsumer(lines, new Indexer(), meta, new StringPool(), new TimeIndex(),
                () => new RegexBasedLineParser(meta, true), 4);
            using var loader = new Loader(file, new LineProcessor(file, consumer), NullLogger.Instance);
            Assert.IsTrue(SpinWait.SpinUntil(() => lines.IsFinished, TimeSpan.FromSeconds(30)));

            var allocated = GC.GetTotalAllocatedBytes(true) - before;
            Assert.IsNull(lines.Error);
            Assert.IsTrue(lines.Count > 1);
            Assert.IsTrue(allocated < maxAllocated, $"Allocated {allocated >> 20} MB.");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public async Task LargeBatchesAreProcessedOneAtATimeInTheSameBuffer()
    {
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var meta = Format();
        var lines = new LineIndex();
        var indexer = new Indexer();
        using var consumer = new ParsedBufferConsumer(lines, indexer, meta, new StringPool(), new TimeIndex(),
            () => new InterceptParser(meta, _ =>
            {
                started.Set();
                release.Wait();
            }), 2);
        var text = new string('x', StringPool.MaxPooledStringSize);
        var first = Batch(0, $"23:59:59 INFO {text}\n");
        var next = Batch(text.Length + 15, $"23:59:59 WARN {text}\n");
        Assert.IsTrue(first.IsLarge && next.IsLarge);
        Task adding;
        try
        {
            consumer.Add(first);
            Assert.IsTrue(started.Wait(TimeSpan.FromSeconds(5)));
            adding = Task.Run(() => consumer.Add(next));
            Assert.IsFalse(adding.Wait(TimeSpan.FromMilliseconds(100)));
        }
        finally
        {
            release.Set();
        }

        await adding.WaitAsync(TimeSpan.FromSeconds(5));
        consumer.CompleteAdding(2 * (text.Length + 15));
        Assert.IsTrue(SpinWait.SpinUntil(() => lines.IsFinished, TimeSpan.FromSeconds(5)));
        Assert.IsNull(lines.Error);
        Assert.AreEqual(2, lines.Count);
        Assert.IsTrue(indexer.IsLineComponentEqual(0, 0, "INFO"));
        Assert.IsTrue(indexer.IsLineComponentEqual(1, 0, "WARN"));
        Assert.AreSame(first.Buffer, next.Buffer);
    }

    [TestMethod]
    public async Task CancelReleasesTheProducerWaitingWithALargeBatch()
    {
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var meta = Format();
        var lines = new LineIndex();
        using var consumer = new ParsedBufferConsumer(lines, new Indexer(), meta, new StringPool(), new TimeIndex(),
            () => new InterceptParser(meta, _ =>
            {
                started.Set();
                release.Wait();
            }), 2);
        var text = new string('x', StringPool.MaxPooledStringSize);
        var first = Batch(0, $"23:59:59 INFO {text}\n");
        var next = Batch(text.Length + 15, $"23:59:59 WARN {text}\n");
        try
        {
            consumer.Add(first);
            Assert.IsTrue(started.Wait(TimeSpan.FromSeconds(5)));
            var adding = Task.Run(() => consumer.Add(next));
            Assert.IsFalse(SpinWait.SpinUntil(() => adding.IsCompleted, TimeSpan.FromMilliseconds(100)));

            consumer.Cancel();

            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => adding.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.IsTrue(next.IsDisposed);
        }
        finally
        {
            release.Set();
        }

        await Task.Run(consumer.Dispose).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsTrue(lines.IsFinished);
        Assert.IsTrue(first.IsDisposed);
    }

    private static LineBatch Batch(long offset, params string[] rows)
    {
        var batch = new LineBatch(Encoding.UTF8, offset, Encoding.UTF8.GetByteCount(rows[0]), 1);
        foreach (var row in rows)
        {
            var bytes = Encoding.UTF8.GetBytes(row);
            Assert.IsTrue(batch.TryAppend(offset, bytes));
            offset += bytes.Length;
        }

        return batch;
    }

    private sealed class InterceptParser(LogMetaInformation meta, Action<string> intercept) : ILineParser
    {
        private readonly RegexBasedLineParser _inner = new(meta, true);

        public bool TryParse(string input, int beginning, int length, in ParsedLineComponents components, out long timeTicks)
        {
            intercept(input.Substring(beginning, length));
            return _inner.TryParse(input, beginning, length, components, out timeTicks);
        }

        public ParseResult Parse(string input) => throw new NotSupportedException();
    }
}
