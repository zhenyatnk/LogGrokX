using System;
using System.Collections.Generic;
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
public class HugeInputTests
{
    private const long Gigabyte = 1024L * 1024 * 1024;

    [TestMethod]
    [DataRow("abcdefghijklmnopqrstuvwxyz\nnext\n", "abcdefghijklmnop|qrstuvwxyz\n|next\n")]
    [DataRow("abcdefghijklmno\nnext\n", "abcdefghijklmno\n|next\n")]
    [DataRow("abcdefghijklmnop\nnext", "abcdefghijklmnop|\n|next")]
    [DataRow("abcdefghijklmno\u0416xyz\nnext", "abcdefghijklmno|\u0416xyz\n|next")]
    [DataRow("abcdefghijklmn\u20ACxyz\nnext", "abcdefghijklmn|\u20ACxyz\n|next")]
    [DataRow("a\nabcdefghijklmnopqrst", "a\n|abcdefghijklmnop|qrst")]
    public void LongLineIsSplitWithoutBreakingCharacters(string text, string expected)
    {
        foreach (var bufferSize in new[] { 1, 4, 16 })
            CollectionAssert.AreEqual(expected.Split('|'), ReadLines(text, new UTF8Encoding(false), bufferSize, 16));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void LongUtf16LineIsNotSplitInsideSurrogatePair(bool bigEndian)
    {
        CollectionAssert.AreEqual(new[] { "abcdefg", "\U0001F600xyz\n", "next" },
            ReadLines("abcdefg\U0001F600xyz\nnext", new UnicodeEncoding(bigEndian, false), 4, 16));
    }

    [TestMethod]
    public void RunOfSeparatorsIsSplitToo()
    {
        var text = "a" + new string('\n', 40) + "b";

        var lines = ReadLines(text, Encoding.UTF8, 4, 16);

        Assert.AreEqual(text, string.Concat(lines));
        Assert.IsTrue(lines.All(line => line.Length is > 0 and <= 16));
        Assert.AreEqual("b", lines[^1]);
    }

    [TestMethod]
    public void EndlessLineUsesBoundedMemory()
    {
        using var stream = new EndlessLineStream(200L * 1024 * 1024);
        var consumer = new RecordingConsumer(null);
        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();

        new LoaderImpl(1024 * 1024, consumer).Load(stream, "\r"u8, "\n"u8, CancellationToken.None);

        Assert.IsLessThan(64L * 1024 * 1024, GC.GetAllocatedBytesForCurrentThread() - allocatedBefore);
        Assert.AreEqual(stream.TotalLength, consumer.TotalBytesRead);
        Assert.AreEqual(stream.TotalLength, consumer.ReceivedBytes);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void LineOffsetsSurviveGapsLargerThanInt32(bool startsWithUnparsedLine)
    {
        var path = TestHelpers.WriteTempFile("INFO");
        try
        {
            var meta = TestHelpers.CreateMeta("^(?<Level>INFO) (?<Message>.*)$", ["Level"]);
            var lineIndex = new LineIndex();
            var timeIndex = new TimeIndex();
            var indexer = new Indexer();
            var pool = new StringPool();
            using (var consumer = new ParsedBufferConsumer(lineIndex, indexer, meta, pool, timeIndex))
            {
                var processor = new LineProcessor(new LogFile(path, 0), meta, new RegexBasedLineParser(meta, true),
                    consumer, pool, timeIndex);
                processor.AddLineData(0, Encoding.UTF8.GetBytes(startsWithUnparsedLine ? "garbage" : "INFO first"));
                processor.AddLineData(10, "garbage"u8.ToArray());
                processor.AddLineData(3 * Gigabyte, "INFO second"u8.ToArray());
                processor.AddLineData(3 * Gigabyte + 12, "INFO third"u8.ToArray());
                processor.CompleteAdding(9 * Gigabyte);
            }

            var offsets = Enumerable.Range(0, lineIndex.Count).Select(line => lineIndex.GetLine(line).offset).ToArray();
            CollectionAssert.AreEqual(
                (startsWithUnparsedLine ? [] : new[] { 0L }).Concat([3 * Gigabyte, 3 * Gigabyte + 12]).ToArray(),
                offsets);
            Assert.AreEqual(lineIndex.Count, timeIndex.Count);
            Assert.AreEqual(12, lineIndex.GetLine(lineIndex.Count - 2).length);
            Assert.AreEqual(int.MaxValue, lineIndex.GetLine(lineIndex.Count - 1).length);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public void HugeRecordLengthIsLimited()
    {
        var index = new LineIndex();
        index.Add(0);
        index.Add(5 * Gigabyte);
        index.Add(5 * Gigabyte + 7);
        index.Finish(3 * Gigabyte);

        var lines = new (long, int)[3];
        index.Fetch(0, lines);

        (long, int)[] expected =
        [
            (0L, int.MaxValue), (5 * Gigabyte, 7), (5 * Gigabyte + 7, int.MaxValue)
        ];
        CollectionAssert.AreEqual(expected, lines);
        for (var i = 0; i < expected.Length; i++)
            Assert.AreEqual(expected[i], index.GetLine(i));
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(20)]
    [DataRow(1000)]
    public void LargeRangeIsReadInParts(int maxReadSize)
    {
        var expected = Enumerable.Range(0, 50).Select(i => $"line {i}\n").ToArray();
        var path = TestHelpers.WriteTempFile(string.Concat(expected));
        try
        {
            var model = TestHelpers.LoadFile(path, LogMetaInformation.CreateTextFileMetaInformation());
            using var provider = new LineProvider(model.LineIndex, model.LogFile) { MaxReadSize = maxReadSize };
            var lines = new (int, string)[45];

            provider.Fetch(3, lines);

            CollectionAssert.AreEqual(Enumerable.Range(3, 45).Select(i => (i, expected[i])).ToArray(), lines);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public async Task OnlyTheBeginningOfHugeRecordIsReadAndSearched()
    {
        var path = TestHelpers.WriteTempFile("INFO first\n");
        try
        {
            using (var stream = new FileStream(path, FileMode.Append))
            {
                var block = Encoding.UTF8.GetBytes(new string('x', 1024 * 1024 - 1) + "\n");
                for (var i = 0; i < 70; i++)
                    stream.Write(block);
                stream.Write("needle\nINFO needle\n"u8);
            }

            var model = TestHelpers.LoadFile(path, TestHelpers.CreateMeta("^(?<Level>INFO) (?<Message>.*)$", ["Level"]));
            var lines = new (int, string text)[2];
            using (var provider = new LineProvider(model.LineIndex, model.LogFile))
                provider.Fetch(0, lines);

            Assert.AreEqual(LineProvider.MaxLineLength, lines[0].text.Length);
            Assert.AreEqual("INFO needle\n", lines[1].text);
            CollectionAssert.AreEqual(new[] { 1 }, await SearchAsync(model, "needle"));
            CollectionAssert.AreEqual(new[] { 0 }, await SearchAsync(model, "first"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static async Task<int[]> SearchAsync(LogModelFacade model, string text)
    {
        var (progress, _, lineIndex) = LogGrokX.Data.Search.Search.CreateSearchIndex(
            model, new Regex(text), CancellationToken.None);
        await progress.Completion;

        return Enumerable.Range(0, lineIndex.Count).Select(i => lineIndex.GetLine(i).sourceIndex).ToArray();
    }

    private static string[] ReadLines(string text, Encoding encoding, int bufferSize, int maxLineSize)
    {
        var data = encoding.GetBytes(text);
        var consumer = new RecordingConsumer(encoding);
        using var stream = new MemoryStream(data);
        new LoaderImpl(bufferSize, consumer, maxLineSize)
            .Load(stream, encoding.GetBytes("\r"), encoding.GetBytes("\n"), CancellationToken.None);

        Assert.AreEqual((long)data.Length, consumer.TotalBytesRead);
        Assert.AreEqual((long)data.Length, consumer.ReceivedBytes);
        return consumer.Lines.ToArray();
    }

    private sealed class RecordingConsumer(Encoding? encoding) : ILineDataConsumer
    {
        public List<string> Lines { get; } = new();
        public long ReceivedBytes { get; private set; }
        public long TotalBytesRead { get; private set; }

        public void AddLineData(long offset, Span<byte> lineData)
        {
            Assert.AreEqual(ReceivedBytes, offset);
            ReceivedBytes += lineData.Length;
            if (encoding != null)
                Lines.Add(encoding.GetString(lineData));
        }

        public void CompleteAdding(long totalBytesRead, Exception? error = null) => TotalBytesRead = totalBytesRead;
    }

    private sealed class EndlessLineStream(long length) : MemoryStream
    {
        private long _position;

        public long TotalLength => length;

        public override int Read(Span<byte> buffer)
        {
            var count = (int)Math.Min(buffer.Length, length - _position);
            buffer[..count].Fill((byte)'x');
            _position += count;
            return count;
        }
    }
}
