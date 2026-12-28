using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Data.Tests;

[TestClass]
public class MultilineRecordTests
{
    private const string Format =
        @"^(?'Time'\d{2}:\d{2}:\d{2}) (?'Level'[A-Z]+) (?'Message'.*)";

    private static readonly string[] Records =
    [
        "10:00:00 INFO start\r\n",
        "10:00:01 ERROR failed\r\n   at A.B()\r\n\r\n   at C.D()\r\n",
        "10:00:02 INFO {\n  \"value\": 1\n}\n",
        "10:00:03 WARN end"
    ];

    [TestMethod]
    [DataRow(16)]
    [DataRow(4096)]
    public void ContinuationLinesBelongToThePrecedingRecord(int bufferSize)
    {
        WithFile(string.Concat(Records), path =>
        {
            var model = TestHelpers.LoadFile(path,
                TestHelpers.CreateMeta(Format, ["Level"], "Time", "HH:mm:ss"), bufferSize: bufferSize);

            CollectionAssert.AreEqual(Records, ReadLines(model));
            Assert.AreEqual(2, model.Indexer.GetIndexCountForComponent(0, "INFO"));
            Assert.AreEqual(1, model.Indexer.GetIndexCountForComponent(0, "ERROR"));

            CollectionAssert.AreEqual(new[] { "10:00:01", "ERROR", "failed\r\n   at A.B()\r\n\r\n   at C.D()\r\n" },
                Parse(model, Records[1]));
            CollectionAssert.AreEqual(new[] { "10:00:02", "INFO", "{\n  \"value\": 1\n}\n" }, Parse(model, Records[2]));
        });
    }

    [TestMethod]
    public void ContinuationThatLooksLikeAnotherRecordInsideTheMessageStartsANewRecord()
    {
        var text = "10:00:00 INFO request\n10:00:01 INFO nested\n plain\n";
        WithFile(text, path =>
        {
            var model = TestHelpers.LoadFile(path, TestHelpers.CreateMeta(Format, ["Level"], "Time", "HH:mm:ss"));

            CollectionAssert.AreEqual(new[] { "10:00:00 INFO request\n", "10:00:01 INFO nested\n plain\n" },
                ReadLines(model));
        });
    }

    [TestMethod]
    public void RecordWhoseFirstLineDoesNotMatchIsParsedAsAWhole()
    {
        var parser = new RegexBasedLineParser(TestHelpers.CreateMeta(@"^(?'Level'[A-Z]+)\s+BODY (?'Message'.*)$"));
        const string record = "INFO\nBODY first\nsecond";

        var components = parser.Parse(record).Get().ParsedLineComponents;

        Assert.AreEqual("INFO", record.Substring(components.ComponentStart(0), components.ComponentLength(0)));
        Assert.AreEqual("first\nsecond", record.Substring(components.ComponentStart(1), components.ComponentLength(1)));
    }

    [TestMethod]
    public void ContinuationIsNotAddedToAFieldThatDoesNotEndTheFirstLine()
    {
        var parser = new RegexBasedLineParser(TestHelpers.CreateMeta(@"^(?'Level'[A-Z]+) (?'Message'\w+);"));
        const string record = "INFO first;\nsecond";

        var components = parser.Parse(record).Get().ParsedLineComponents;

        Assert.AreEqual("first".Length, components.ComponentLength(1));
    }

    [TestMethod]
    public void LineThatTimesOutWhileLoadingIsAddedToThePrecedingRecord()
    {
        var slowLine = new string('a', 80) + "!\n";
        var text = "aa first\n" + slowLine + "aa last\n";
        WithFile(text, path =>
        {
            var meta = TestHelpers.CreateMeta(@"^(?'Level'(?:a|aa)+) (?'Message'.*)", ["Level"]);
            var stopwatch = Stopwatch.StartNew();
            var model = TestHelpers.LoadFile(path, meta);

            // The timeout is measured with the coarse system timer and can fire slightly early.
            Assert.IsTrue(stopwatch.Elapsed >= UserRegex.MatchTimeout * 0.9, "The regex has not timed out.");
            Assert.IsNull(model.LoadError);
            CollectionAssert.AreEqual(new[] { "aa first\n" + slowLine, "aa last\n" }, ReadLines(model));
            Assert.AreEqual(2, model.Indexer.GetIndexCountForComponent(0, "aa"));
        });
    }

    private static string[] Parse(LogModelFacade model, string record)
    {
        var result = model.LineParser.Parse(record);
        var components = result.Get().ParsedLineComponents;
        var values = new string[result.ComponentCount];
        for (var i = 0; i < values.Length; i++)
            values[i] = record.Substring(components.ComponentStart(i), components.ComponentLength(i));
        return values;
    }

    private static string[] ReadLines(LogModelFacade model)
    {
        var lines = new (int, string text)[model.LineCount];
        model.LineProvider.Fetch(0, lines);
        ((IDisposable)model.LineProvider).Dispose();
        return lines.Select(line => line.text).ToArray();
    }

    private static void WithFile(string text, Action<string> test)
    {
        var path = TestHelpers.WriteTempFile(text);
        try
        {
            test(path);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
