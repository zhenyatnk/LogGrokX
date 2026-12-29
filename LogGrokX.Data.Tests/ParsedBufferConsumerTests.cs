using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LogGrokX.Data.Index;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Data.Tests;

[TestClass]
public class ParsedBufferConsumerTests
{
    private static LineBatch MakeBatch()
    {
        var batch = new LineBatch(Encoding.UTF8, 0, 10, 1);
        Assert.IsTrue(batch.TryAppend(0, "INFO hello"u8));
        return batch;
    }

    [TestMethod]
    public void InitializationFailureStopsProducerAndReturnsRejectedBuffer()
    {
        var meta = TestHelpers.CreateMeta("^(?<Message>.*)$", ["Process"]);
        var lines = new LineIndex();
        using var consumer = new ParsedBufferConsumer(lines, new Indexer(), meta, new StringPool(), new TimeIndex());
        var rejected = MakeBatch();
        Assert.ThrowsExactly<InvalidOperationException>(() => consumer.Add(rejected));
        Assert.IsTrue(rejected.IsDisposed);
        Assert.IsTrue(lines.IsFinished);
        Assert.IsInstanceOfType<ArgumentException>(lines.Error);
        consumer.Dispose();
        var afterDisposal = MakeBatch();
        Assert.ThrowsExactly<ObjectDisposedException>(() => consumer.Add(afterDisposal));
        Assert.IsTrue(afterDisposal.IsDisposed);
    }

    [TestMethod]
    public async Task IndexingFailureUnblocksFullQueueAndReturnsPendingBuffers()
    {
        using var indexing = new ManualResetEventSlim();
        using var fail = new ManualResetEventSlim();
        var meta = TestHelpers.CreateMeta("^(?<Level>INFO) (?<Message>.*)$", ["Level"]);
        var pool = new StringPool();
        var indexer = new Indexer();
        indexer.NewComponentAdded += _ =>
        {
            indexing.Set();
            fail.Wait();
            throw new InvalidOperationException("Indexing failed in component subscriber");
        };
        var lines = new LineIndex();
        using var consumer = new ParsedBufferConsumer(lines, indexer, meta, pool, new TimeIndex(),
            () => new RegexBasedLineParser(meta, true), 2);
        var batches = Enumerable.Range(0, 6).Select(_ => MakeBatch()).ToArray();
        try
        {
            consumer.Add(batches[0]);
            Assert.IsTrue(indexing.Wait(TimeSpan.FromSeconds(5)));
            for (var i = 1; i < 5; i++)
                consumer.Add(batches[i]);
            var producer = Task.Run(() => consumer.Add(batches[5]));

            fail.Set();

            await Assert.ThrowsExactlyAsync<InvalidOperationException>(
                () => producer.WaitAsync(TimeSpan.FromSeconds(5)));
            await Task.Run(consumer.Dispose).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.IsTrue(lines.IsFinished);
            Assert.IsInstanceOfType<InvalidOperationException>(lines.Error);
            Assert.IsTrue(batches.All(batch => batch.IsDisposed));
            var rented = batches.Select(batch => batch.Buffer).Where(buffer => buffer.Length > 0)
                .Distinct(ReferenceEqualityComparer.Instance).Count();
            Assert.AreEqual(rented, pool.GetPooledCount(32));
        }
        finally
        {
            fail.Set();
        }
    }

    [TestMethod]
    public async Task IndexingFailureDoesNotBlockLoaderDisposal()
    {
        var path = TestHelpers.WriteTempFile(string.Concat(
            Enumerable.Repeat("INFO " + new string('x', 64 * 1024) + "\n", 32)));
        var meta = TestHelpers.CreateMeta("^(?<Level>INFO) (?<Message>.*)$", ["Level"]);
        var pool = new StringPool();
        var indexer = new Indexer();
        indexer.NewComponentAdded += _ => throw new InvalidOperationException("Indexing failed");
        using var consumer = new ParsedBufferConsumer(new LineIndex(), indexer, meta, pool, new TimeIndex());
        Loader? loader = null;
        try
        {
            var file = new LogFile(path, 0);
            var processor = new LineProcessor(file, consumer);
            loader = new Loader(file, processor, NullLogger.Instance);

            Assert.IsTrue(await Task.Run(() => SpinWait.SpinUntil(() => !loader.IsLoading,
                TimeSpan.FromSeconds(5))));
            await Task.Run(loader.Dispose).WaitAsync(TimeSpan.FromSeconds(5));
            loader = null;
        }
        finally
        {
            consumer.Dispose();
            loader?.Dispose();
            File.Delete(path);
        }
    }
}
