using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using LogGrokX.Data.Index;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Data.Tests;

[TestClass]
public class LoaderFileChangeTests
{
    private const int LineLength = 64;
    private const int ReadBufferSize = 1024 * 1024;
    private const int LineCount = 3 * ReadBufferSize / LineLength;

    private string _path = null!;

    [TestInitialize]
    public void CreateFile() => _path = TestHelpers.WriteTempFile(CreateLines("old", LineCount));

    [TestCleanup]
    public void DeleteFile() => File.Delete(_path);

    [TestMethod]
    public void LinesAppendedWhileLoadingAreIndexed()
    {
        File.AppendAllText(_path, "INFO unfinished");

        using var log = new LoadedLog(_path, () => Append(" line\nINFO appended\n"));

        Assert.IsNull(log.LineIndex.Error);
        Assert.AreEqual(LineCount + 2, log.LineIndex.Count);
        CollectionAssert.AreEqual(new[] { Line("old", LineCount - 1), "INFO unfinished line\n", "INFO appended\n" },
            log.ReadLines(LineCount - 1, 3));
    }

    [TestMethod]
    public void LinesAppendedAfterLoadingDoNotChangeTheIndex()
    {
        File.AppendAllText(_path, "INFO last");
        using var log = new LoadedLog(_path);

        Append(" continued\nINFO appended\n");

        Assert.AreEqual(LineCount + 1, log.LineIndex.Count);
        CollectionAssert.AreEqual(new[] { Line("old", LineCount - 1), "INFO last" }, log.ReadLines(LineCount - 1, 2));
        Assert.IsFalse(log.LineProvider.HasReadError);
    }

    [TestMethod]
    public void FileTruncatedWhileLoadingKeepsTheReadPartAndReportsAReadError()
    {
        const int remainingLines = 100;

        using var log = new LoadedLog(_path, () => Rewrite(stream => stream.SetLength(remainingLines * LineLength)));

        Assert.IsNull(log.LineIndex.Error);
        Assert.AreEqual(ReadBufferSize / LineLength, log.LineIndex.Count);
        Assert.AreEqual((ReadBufferSize - LineLength, LineLength), log.LineIndex.GetLine(log.LineIndex.Count - 1));
        Assert.AreEqual(log.LineIndex.Count, log.TimeIndex.Count);
        CollectionAssert.AreEqual(Enumerable.Range(0, remainingLines).Select(i => Line("old", i)).ToArray(),
            log.ReadLines(0, remainingLines));
        Assert.IsFalse(log.LineProvider.HasReadError);

        Assert.AreEqual(string.Empty, log.ReadLines(remainingLines, 1).Single());
        Assert.IsTrue(log.LineProvider.HasReadError);
    }

    [TestMethod]
    public void ContentReplacedInPlaceWhileLoadingIsReadFromTheCurrentFile()
    {
        var replacement = Encoding.UTF8.GetBytes(CreateLines("new", LineCount + 10));

        using var log = new LoadedLog(_path, () => Rewrite(stream => stream.Write(replacement)));

        Assert.IsNull(log.LineIndex.Error);
        Assert.AreEqual(LineCount + 10, log.LineIndex.Count);
        CollectionAssert.AreEqual(new[] { Line("new", 0), Line("new", 1) }, log.ReadLines(0, 2));
        CollectionAssert.AreEqual(new[] { Line("new", LineCount + 8), Line("new", LineCount + 9) },
            log.ReadLines(LineCount + 8, 2));
    }

    [TestMethod]
    public void FileReplacedBeforeLoadingStartsIsLoadedFromTheNewFile()
    {
        var file = new LogFile(_path, 0);
        File.Delete(_path);
        File.WriteAllText(_path, "INFO new first\nINFO new second\n");

        using var log = new LoadedLog(file);

        CollectionAssert.AreEqual(new[] { "INFO new first\n", "INFO new second\n" }, log.ReadLines(0, 2));
        Assert.AreEqual(2, log.LineIndex.Count);
    }

    private static string Line(string text, int index) => $"INFO {text} {index}".PadRight(LineLength - 1) + "\n";

    private static string CreateLines(string text, int count) =>
        string.Concat(Enumerable.Range(0, count).Select(i => Line(text, i)));

    private void Append(string text) => Rewrite(stream =>
    {
        stream.Seek(0, SeekOrigin.End);
        stream.Write(Encoding.UTF8.GetBytes(text));
    });

    private void Rewrite(Action<FileStream> change)
    {
        using var stream = new FileStream(_path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
        change(stream);
    }

    private sealed class ChangingConsumer(ILineDataConsumer target, Action? change) : ILineDataConsumer
    {
        private Action? _change = change;

        public void AddLineData(long offset, Span<byte> lineData)
        {
            Interlocked.Exchange(ref _change, null)?.Invoke();
            target.AddLineData(offset, lineData);
        }

        public void CompleteAdding(long totalBytesRead, Exception? error = null) =>
            target.CompleteAdding(totalBytesRead, error);
    }

    private sealed class LoadedLog : IDisposable
    {
        private readonly ParsedBufferConsumer _consumer;
        private readonly Loader _loader;

        public LoadedLog(string path, Action? changeAfterFirstRead = null)
            : this(new LogFile(path, 0), changeAfterFirstRead)
        {
        }

        public LoadedLog(LogFile file, Action? changeAfterFirstRead = null)
        {
            var meta = TestHelpers.CreateMeta("^(?<Level>INFO) (?<Message>.*)$", ["Level"]);
            var pool = new StringPool();
            _consumer = new ParsedBufferConsumer(LineIndex, new Indexer(), meta, pool, TimeIndex);
            var processor = new LineProcessor(file, meta, new RegexBasedLineParser(meta, true), _consumer, pool,
                TimeIndex);
            _loader = new Loader(file, new ChangingConsumer(processor, changeAfterFirstRead), NullLogger.Instance);
            LineProvider = new LineProvider(LineIndex, file);
            Assert.IsTrue(SpinWait.SpinUntil(() => LineIndex.IsFinished, TimeSpan.FromSeconds(10)),
                "The line index was not finished.");
        }

        public LineIndex LineIndex { get; } = new();
        public TimeIndex TimeIndex { get; } = new();
        public LineProvider LineProvider { get; }

        public string[] ReadLines(int start, int count)
        {
            var lines = new (int, string text)[count];
            LineProvider.DisplayLines.Fetch(start, lines);
            return lines.Select(line => line.text).ToArray();
        }

        public void Dispose()
        {
            _loader.Dispose();
            _consumer.Dispose();
            LineProvider.Dispose();
        }
    }
}
