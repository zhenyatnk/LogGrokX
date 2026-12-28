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
public class LoaderSeparatorTests
{
    private static readonly string[] MixedLines =
        ["INFO cr\r", "INFO crlf\r\n", "INFO lf\n", "INFO lfcr\n\r", "INFO blank\r\n\r\n", "INFO two cr\r\r", "INFO last"];

    [TestMethod]
    [DataRow("a\rb\rc", new[] { "a\r", "b\r", "c" }, DisplayName = "Single CR")]
    [DataRow("a\rb\r", new[] { "a\r", "b\r" }, DisplayName = "CR at the end")]
    [DataRow("a\r", new[] { "a\r" }, DisplayName = "Only one line with CR")]
    [DataRow("\ra", new[] { "\r", "a" }, DisplayName = "CR at the beginning")]
    [DataRow("a\rb\nc\r\nd\n\re", new[] { "a\r", "b\n", "c\r\n", "d\n\r", "e" }, DisplayName = "Mixed")]
    [DataRow("a\r\r\n\nb", new[] { "a\r\r\n\n", "b" }, DisplayName = "Blank lines")]
    public void SeparatorsEndTheLineRegardlessOfBufferBoundaries(string text, string[] expected)
    {
        foreach (var encoding in new Encoding[] { new UTF8Encoding(false), Encoding.Unicode, Encoding.BigEndianUnicode, Encoding.UTF32 })
        {
            var data = encoding.GetBytes(text);
            for (var bufferSize = 1; bufferSize <= data.Length + 1; bufferSize++)
            {
                var consumer = new RecordingConsumer(encoding);
                new LoaderImpl(bufferSize, consumer).Load(new MemoryStream(data), encoding.GetBytes("\r"),
                    encoding.GetBytes("\n"), CancellationToken.None);

                var message = $"{encoding.WebName}, buffer size {bufferSize}";
                CollectionAssert.AreEqual(expected, consumer.Lines, message);
                Assert.AreEqual(data.Length, consumer.TotalBytesRead, message);
            }
        }
    }

    [TestMethod]
    [DataRow("utf-8")]
    [DataRow("utf-16")]
    public void FileWithMixedSeparatorsKeepsEveryLine(string encodingName)
    {
        var path = TestHelpers.WriteTempFile(string.Concat(MixedLines), Encoding.GetEncoding(encodingName));
        try
        {
            using var load = new FileLoad(new LogFile(path, 0));

            Assert.IsNull(load.LineIndex.Error);
            CollectionAssert.AreEqual(MixedLines, load.ReadLines());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public void FileOpenedExclusivelyByAnotherProcessCannotBeOpened()
    {
        var path = TestHelpers.WriteTempFile("INFO first\n");
        try
        {
            using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                Assert.ThrowsExactly<IOException>(() => new LogFile(path, 0));

            Assert.AreEqual(11, new LogFile(path, 0).FileSize);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public void SharingViolationAtTheStartOfLoadingFinishesTheIndexWithTheError()
    {
        var path = TestHelpers.WriteTempFile("INFO first\nINFO second\n");
        try
        {
            var file = new LogFile(path, 0);
            Assert.AreEqual(Encoding.UTF8, file.Encoding);

            using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                using var load = new FileLoad(file);
                Assert.IsInstanceOfType<IOException>(load.LineIndex.Error);
                Assert.AreEqual(0, load.LineIndex.Count);
                Assert.AreEqual(0, load.TimeIndex.Count);
            }

            using var retry = new FileLoad(file);
            Assert.IsNull(retry.LineIndex.Error);
            Assert.AreEqual(2, retry.LineIndex.Count);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public void FileThatIsBeingWrittenByAnotherProcessIsLoaded()
    {
        var path = TestHelpers.WriteTempFile(string.Empty);
        try
        {
            using var writer = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
            writer.Write("INFO first\nINFO second\n"u8);
            writer.Flush();

            using var load = new FileLoad(new LogFile(path, 0));

            Assert.IsNull(load.LineIndex.Error);
            CollectionAssert.AreEqual(new[] { "INFO first\n", "INFO second\n" }, load.ReadLines());
        }
        finally
        {
            File.Delete(path);
        }
    }

    private sealed class RecordingConsumer(Encoding encoding) : ILineDataConsumer
    {
        public List<string> Lines { get; } = [];
        public long TotalBytesRead { get; private set; } = -1;

        public void AddLineData(long offset, Span<byte> lineData) => Lines.Add(encoding.GetString(lineData));

        public void CompleteAdding(long totalBytesRead, Exception? error = null) => TotalBytesRead = totalBytesRead;
    }

    private sealed class FileLoad : IDisposable
    {
        private readonly ParsedBufferConsumer _consumer;
        private readonly Loader _loader;
        private readonly LineProvider _lines;

        public FileLoad(LogFile file)
        {
            var meta = TestHelpers.CreateMeta("^(?<Level>INFO) (?<Message>.*)", ["Level"]);
            var pool = new StringPool();
            _consumer = new ParsedBufferConsumer(LineIndex, new Indexer(), meta, pool, TimeIndex);
            _loader = new Loader(file,
                new LineProcessor(file, meta, new RegexBasedLineParser(meta, true), _consumer, pool, TimeIndex),
                NullLogger.Instance);
            _lines = new LineProvider(LineIndex, file);
            Assert.IsTrue(SpinWait.SpinUntil(() => LineIndex.IsFinished, TimeSpan.FromSeconds(10)),
                "The line index was not finished.");
        }

        public LineIndex LineIndex { get; } = new();
        public TimeIndex TimeIndex { get; } = new();

        public string[] ReadLines()
        {
            var lines = new (int, string text)[LineIndex.Count];
            _lines.Fetch(0, lines);
            return lines.Select(line => line.text).ToArray();
        }

        public void Dispose()
        {
            _loader.Dispose();
            _consumer.Dispose();
            _lines.Dispose();
        }
    }
}
