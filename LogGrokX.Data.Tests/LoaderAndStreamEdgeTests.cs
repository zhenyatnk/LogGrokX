using System;
using System.IO;
using System.Text;
using System.Threading;
using Microsoft.Extensions.Logging;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Data.Tests;

[TestClass]
public class LoaderEdgeTests
{
    [TestMethod]
    public void FaultedLoadIsObservedAndDisposed()
    {
        var path = TestHelpers.WriteTempFile("hello");
        var logFile = new LogFile(path, 0);
        _ = logFile.Encoding;
        File.Delete(path);

        var consumer = new RecordingConsumer();
        var logger = new RecordingLogger();
        var loader = new Loader(logFile, consumer, logger);
        loader.Dispose();

        Assert.IsFalse(loader.IsLoading);
        Assert.IsInstanceOfType<FileNotFoundException>(logger.Error);
        Assert.AreSame(logger.Error, consumer.CompletionError);
        Assert.AreEqual(0L, consumer.CompletedLength);
        Assert.AreEqual(1, consumer.CompletionCount);
    }

    [TestMethod]
    public void FailedLoadFinalizesOnlyTheAcceptedLines()
    {
        const string firstLine = "first\r\n";
        var path = TestHelpers.WriteTempBytes(Encoding.UTF8.GetBytes(firstLine + "second\r\nthird"));
        try
        {
            var exception = new IOException("Line reader failed.");
            var consumer = new RecordingConsumer(exception);
            var logger = new RecordingLogger();
            using (var loader = new Loader(new LogFile(path, 0), consumer, logger))
            {
                Assert.IsTrue(SpinWait.SpinUntil(() => !loader.IsLoading, TimeSpan.FromSeconds(5)));
            }

            Assert.AreSame(exception, logger.Error);
            Assert.AreSame(exception, consumer.CompletionError);
            Assert.AreEqual((long)Encoding.UTF8.GetByteCount(firstLine), consumer.CompletedLength);
            Assert.AreEqual(1, consumer.CompletionCount);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private sealed class RecordingConsumer(Exception? failure = null) : ILineDataConsumer
    {
        public long CompletedLength { get; private set; }
        public int CompletionCount { get; private set; }
        public Exception? CompletionError { get; private set; }

        public void AddLineData(long offset, Span<byte> lineData)
        {
            if (offset > 0 && failure != null)
                throw failure;
        }

        public void CompleteAdding(long totalBytesRead, Exception? error = null)
        {
            CompletionError = error;
            CompletedLength = totalBytesRead;
            CompletionCount++;
        }
    }

    private sealed class RecordingLogger : ILogger
    {
        public Exception? Error { get; private set; }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Error)
                Error = exception;
        }
    }
}

[TestClass]
public class MaskedStreamEdgeTests
{
    [TestMethod]
    public void ReadWithUnalignedBufferOffset()
    {
        var original = Encoding.UTF8.GetBytes("masked data");
        var masked = new byte[original.Length];
        for (var i = 0; i < original.Length; i++)
            masked[i] = (byte)(original[i] ^ 0x33);

        var path = TestHelpers.WriteTempBytes(masked);
        try
        {
            var logFile = new LogFile(path, 0x33);
            using var stream = logFile.OpenForSequentialRead();
            var buffer = new byte[original.Length + 1];

            var read = stream.Read(buffer, 1, original.Length);

            Assert.AreEqual(original.Length, read);
            CollectionAssert.AreEqual(original, buffer[1..]);
        }
        finally
        {
            File.Delete(path);
        }
    }
}

[TestClass]
public class TimeIndexUpperBoundTests
{
    [TestMethod]
    public void FindLineRangeWithUpperBoundBelowAll()
    {
        var index = new TimeIndex();
        index.Add(new DateTime(2024, 1, 1).Ticks);
        index.Add(new DateTime(2024, 1, 2).Ticks);

        var range = index.FindLineRange(0, 0);

        Assert.IsNotNull(range);
        Assert.AreEqual(0, range.Value.StartLine);
        Assert.AreEqual(0, range.Value.EndLine);
    }
}
