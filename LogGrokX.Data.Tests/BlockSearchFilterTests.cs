using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using LogGrokX.Data.Search;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Data.Tests;

[TestClass]
public class BlockSearchFilterTests
{
    [TestMethod]
    [DataRow("timeout", "meout")]
    [DataRow("TIMEOUT", "MEOUT")]
    [DataRow("строка Kilo", "lo")]
    [DataRow("kIiK", "")]
    [DataRow("K", "")]
    [DataRow("a|longer", "")]
    [DataRow("a.*b", "")]
    [DataRow("a?", "")]
    [DataRow("(?:timeout)", "")]
    [DataRow("(?i)match", "")]
    [DataRow("foo{0,2}", "")]
    [DataRow(@"foo\d", "")]
    [DataRow(@"a\ b\.c", "a b.c")]
    [DataRow(@"[abc]", "")]
    public void UsesOnlyRequiredLiteralText(string pattern, string expected)
    {
        Assert.AreEqual(expected, BlockSearchFilter.GetRequiredFragment(new Regex(pattern, RegexOptions.IgnoreCase)));
    }

    [TestMethod]
    [DataRow("first line\nsecond TIMEOUT\n", false)]
    [DataRow("first line\nsecond line\n", true)]
    [DataRow("", true)]
    public void SkipsOnlyBlocksWithoutTheText(string block, bool expected)
    {
        foreach (var encoding in new[] { Encoding.UTF8, Encoding.Unicode, Encoding.UTF32 })
        {
            var filter = BlockSearchFilter.Create(new Regex("timeout", RegexOptions.IgnoreCase), encoding);
            Assert.IsNotNull(filter);
            Assert.AreEqual(expected, filter.CanSkip(encoding.GetBytes(block)));
        }
    }

    [TestMethod]
    public void FilterIsTurnedOffWhenNoBlockIsSkippedForLong()
    {
        var filter = BlockSearchFilter.Create(new Regex("timeout"), Encoding.UTF8);
        Assert.IsNotNull(filter);

        for (var i = 1; i < BlockSearchFilter.MaxFailuresInRow; i++)
            Assert.IsFalse(filter.CanSkip("timeout"u8));
        Assert.IsTrue(filter.CanSkip("other"u8), "A skipped block starts the count again.");

        for (var i = 0; i < BlockSearchFilter.MaxFailuresInRow; i++)
            Assert.IsFalse(filter.CanSkip("timeout"u8));
        Assert.IsFalse(filter.CanSkip("other"u8), "The filter must be off.");
    }

    [TestMethod]
    public async Task MatchesAreFoundAfterTheFilterIsTurnedOff()
    {
        const int blockSize = 1024;
        const int lineCount = blockSize * 40;
        var path = TestHelpers.WriteTempFile(string.Concat(Enumerable.Range(0, lineCount)
            .Select(i => i < blockSize * 20 || i == lineCount - 1 ? "INFO timeout\n" : "INFO other\n")));
        try
        {
            var model = TestHelpers.LoadFile(path, TestHelpers.CreateMeta("^(?<Level>INFO) (?<Message>.*)", ["Level"]));
            using var provider = (LineProvider)model.LineProvider;
            var (progress, _, matches) = Data.Search.Search.CreateSearchIndex(model, new Regex("timeout"), CancellationToken.None);
            await progress.Completion.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.IsNull(progress.Error);
            var actual = new int[matches.Count];
            matches.Fetch(0, actual);
            CollectionAssert.AreEqual(Enumerable.Range(0, blockSize * 20).Append(lineCount - 1).ToArray(), actual);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public void HugeBlockIsNeverSkipped()
    {
        var filter = BlockSearchFilter.Create(new Regex("timeout"), Encoding.UTF8);
        Assert.IsNotNull(filter);
        Assert.IsFalse(filter.CanSkip(new byte[LoaderImpl.MinSplitLineSize]));
    }

    [TestMethod]
    public void IgnoresNonLiteralRegexOptionsAndCustomRunners()
    {
        Assert.IsNull(BlockSearchFilter.Create(new Regex("ab cd", RegexOptions.IgnorePatternWhitespace), Encoding.UTF8));
        Assert.IsNull(BlockSearchFilter.Create(new TestUtilities.SimulatedRegexTimeout(), Encoding.UTF8));
    }

    [TestMethod]
    [DataRow(65001)]
    [DataRow(1200)]
    [DataRow(1201)]
    [DataRow(12000)]
    public async Task FilteredSearchAgreesWithRecordByRecordRegex(int codePage)
    {
        var records = Enumerable.Range(0, 4101).Select(i => "INFO " + (i switch
        {
            1023 => "TIMEOUT",
            1024 => "time\r\nout",
            2048 => "Kernel",
            2049 => "KERNEL",
            3050 => "exception\r\n  at [Stack.Trace]",
            4100 => "end: 中文 timeout",
            _ => "no match №" + i
        }) + "\r\n").ToArray();
        var path = TestHelpers.WriteTempFile(string.Concat(records), Encoding.GetEncoding(codePage));
        try
        {
            var meta = TestHelpers.CreateMeta(@"^\uFEFF?(?<Level>INFO) (?<Message>.*)", ["Level"]);
            var model = TestHelpers.LoadFile(path, meta);
            using var provider = (LineProvider)model.LineProvider;
            Assert.AreEqual(records.Length, model.LineCount);
            var rows = new (int, string)[records.Length];
            provider.Fetch(0, rows);

            foreach (var regex in new[]
            {
                new Regex("timeout", RegexOptions.IgnoreCase | RegexOptions.Compiled),
                new Regex("timeout"),
                new Regex("kernel", RegexOptions.IgnoreCase),
                new Regex(Regex.Escape("at [Stack.Trace]"), RegexOptions.IgnoreCase),
                new Regex("end: 中文 timeout", RegexOptions.IgnoreCase),
                new Regex("time(out|s)", RegexOptions.IgnoreCase),
                new Regex("k", RegexOptions.IgnoreCase),
                new Regex("missing", RegexOptions.IgnoreCase),
                new Regex("TRACE", RegexOptions.IgnoreCase)
            })
            {
                var expected = rows.Where(row => regex.IsMatch(row.Item2.TrimEnd('\r', '\n'))).Select(row => row.Item1).ToArray();
                var (progress, _, matches) = Data.Search.Search.CreateSearchIndex(model, regex, CancellationToken.None);
                await progress.Completion.WaitAsync(TimeSpan.FromSeconds(10));
                Assert.IsNull(progress.Error);
                var actual = new int[matches.Count];
                if (actual.Length != 0)
                    matches.Fetch(0, actual);
                CollectionAssert.AreEqual(expected, actual, regex.ToString());
            }
        }
        finally
        {
            File.Delete(path);
        }
    }
}
