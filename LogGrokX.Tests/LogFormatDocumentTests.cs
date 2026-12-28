#nullable enable
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using LogGrokX.Data;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Tests;

[TestClass]
[DoNotParallelize]
public sealed class LogFormatDocumentTests
{
    private DocumentViewModel? _document;

    [TestMethod]
    [DataRow("yyyy-MM-dd HH:mm:ss.fff", @"\S+ \S+")]
    [DataRow("yyyy-MM-dd HH:mm:ss", @"\S+ \S+")]
    [DataRow("HH:mm:ss.fff", @"\S+")]
    [DataRow("HH:mm:ss", @"\S+")]
    [DataRow("dd.MM.yyyy HH:mm:ss,fff", @"\S+ \S+")]
    public void TimeRangeFiltersEveryTimeFormat(string format, string pattern) =>
        WithDocument(Lines(100, format), new LogFormat
        {
            Regex = $"^(?<Time>{pattern}) (?<Level>[A-Z]+) (?<Message>.*)",
            IndexedFields = ["Level"],
            TimeField = "Time",
            TimeFormat = format
        }, 100, view =>
        {
            var range = view.TimeRangeFilter;
            Assert.AreEqual(99 * TimeSpan.TicksPerSecond, range.Maximum - range.Minimum, 1);

            range.LowerValue = range.Minimum + 90 * TimeSpan.TicksPerSecond;
            WpfTest.PumpUntil(() => view.Lines.Count == 10);
            Assert.AreEqual(90, ((LineViewModel)view.Lines[0]).Index);

            range.LowerValue = range.Minimum;
            WpfTest.PumpUntil(() => view.Lines.Count == 100);
        });

    [TestMethod]
    public void HeaderContinuationsAndTransformationsAreShown()
    {
        var payload = Convert.ToBase64String(Encoding.UTF8.GetBytes("decoded text"));
        WithDocument(
        [
            "Product 1.0", "Started by test",
            $"12:00:00.000 INFO data={payload}",
            "12:00:01.000 ERROR first line", "  at second line", "  at third line",
            "12:00:02.000 INFO data=%%%",
            "broken 25:99:99.999", "12:00:03.000 INFO last"
        ], new LogFormat
        {
            Regex = @"^(?<Time>\d{2}:\d{2}:\d{2}\.\d{3}) (?<Level>[A-Z]+) (?<Message>.*)",
            IndexedFields = ["Level"],
            TimeField = "Time",
            TimeFormat = "HH:mm:ss.fff",
            Transformations = [@"data=(?<Base64Decode>\S+)", @"(?<Unknown>last)"]
        }, 5, view =>
        {
            var header = (LogHeaderViewModel)view.Lines[0];
            StringAssert.Contains(header.ToString(), "Started by test");
            StringAssert.Contains(((LineViewModel)view.Lines[1]).ToString(), "data=decoded text");
            StringAssert.Contains(((LineViewModel)view.Lines[2]).ToString(), "third line");
            StringAssert.Contains(((LineViewModel)view.Lines[3]).ToString(), "broken");
        });
    }

    [TestMethod]
    public void FilteredPositionsOfALargeLogMatchItsLines() =>
        WithDocument(Lines(60_000, "HH:mm:ss"), TimeOnlyFormat, 60_000, view =>
        {
            view.SelectedItems = new[] { view.Lines[3] };
            view.ExcludeCommand.Execute(Array.IndexOf(view.MetaInformation.FieldNames, "Level"));
            WpfTest.PumpUntil(() => view.Lines.Count == 45_000);

            foreach (var position in new[] { 0, 1, 20_000, 44_999, 30_000, 16_384 })
                Assert.AreEqual(position / 3 * 4 + position % 3, ((LineViewModel)view.Lines[position]).Index);

            view.TimeRangeFilter.LowerValue = view.TimeRangeFilter.Minimum + 1000 * TimeSpan.TicksPerSecond;
            WpfTest.PumpUntil(() => view.Lines.Count == 44_250);
            Assert.AreEqual(1000, ((LineViewModel)view.Lines[0]).Index);
        });

    [TestMethod]
    public void TimeWithoutDateContinuesAfterMidnight() =>
        WithDocument(["23:59:58 INFO a", "23:59:59 INFO b", "00:00:01 INFO c", "00:00:00 INFO d", "00:00:03 INFO e"], TimeOnlyFormat, 5, view =>
        {
            var range = view.TimeRangeFilter;
            Assert.AreEqual(5 * TimeSpan.TicksPerSecond, range.Maximum - range.Minimum, 1);
            range.LowerValue = range.Minimum + 3 * TimeSpan.TicksPerSecond;
            WpfTest.PumpUntil(() => view.Lines.Count == 3);
            Assert.AreEqual(2, ((LineViewModel)view.Lines[0]).Index);
        });

    [TestMethod]
    public void AlternatingSourcesShareTheMergedTimeline() => WpfTest.Run(() =>
    {
        const int count = 10_500;
        using var app = CreateApp(new LogFormat
        {
            Regex = @"^(?<Time>\S+ \S+) (?<Level>[A-Z]+) (?<Message>.*)",
            IndexedFields = ["Level"],
            TimeField = "Time",
            TimeFormat = "yyyy-MM-dd HH:mm:ss.fff"
        });
        var start = new DateTime(2026, 1, 2, 3, 4, 5);
        for (var source = 0; source < 2; source++)
        {
            var path = TestEnvironment.NewPath("source.log");
            File.WriteAllLines(path, Enumerable.Range(0, count).Select(i =>
                $"{start.AddMilliseconds(2 * i + source).ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)} INFO message {i}"));
            app.Main.AddDocument(path);
        }
        app.Main.IsMergedView = true;
        var merged = app.Main.MergedViewModel;
        WpfTest.PumpUntil(() => !merged.IsLoading && merged.TotalLineCount == 2 * count);

        var segments = merged.TimelineSegments;
        Assert.IsTrue(segments.Count is > 0 and <= 20_000, $"{segments.Count} segments");
        Assert.AreEqual(0, segments[0].StartLine);
        Assert.AreEqual(2 * count, segments[^1].EndLine);
        for (var i = 1; i < segments.Count; i++)
            Assert.AreEqual(segments[i - 1].EndLine, segments[i].StartLine);
        CollectionAssert.AreEqual(new[] { 0, 0, 1, 1 }, merged.Lines.Take(4).Cast<LogGrokX.MergedView.MergedLineViewModel>().Select(line => line.Index).ToArray());

        merged.TimeRangeFilter.LowerValue = merged.TimeRangeFilter.Minimum + 20_000 * TimeSpan.TicksPerMillisecond;
        WpfTest.PumpUntil(() => merged.Lines.Count == 1000);
    });

    [TestMethod]
    public void LineWithoutBreaksIsShownInPieces()
    {
        const int maxLineSize = 8 * 1024 * 1024;
        var path = TestEnvironment.NewPath("huge.log");
        File.WriteAllText(path, new string('a', maxLineSize - 1) + "я" + new string('b', maxLineSize) + "\nlast");
        WithDocument(path, null, 4, view =>
        {
            var rows = view.Lines.Cast<LineViewModel>().Select(line => line.ToString()!.Length).ToArray();
            Assert.AreEqual(2 * maxLineSize + 4, rows.Sum());
            Assert.AreEqual(maxLineSize - 1, rows[0], "A character is never split between two pieces.");
            Assert.AreEqual("last", view.Lines[^1].ToString());

            var search = _document!.SearchViewModel;
            search.SearchTextCommand.Execute("aяb");
            WpfTest.PumpUntil(() => search.CurrentDocument is Search.SearchDocumentViewModel { IsSearching: false } results && results.Lines.Count > 0);
            var results = (Search.SearchDocumentViewModel)search.CurrentDocument!;
            Assert.AreEqual(1, results.Lines.Count, "The match belongs to the piece where it starts.");
            Assert.AreEqual(0, ((LineViewModel)results.Lines[0]).Index);
        });
    }

    private static string[] Lines(int count, string format)
    {
        var start = new DateTime(2026, 1, 2, 3, 4, 5);
        return Enumerable.Range(0, count)
            .Select(i => $"{start.AddSeconds(i).ToString(format, CultureInfo.InvariantCulture)} {(i % 4 == 3 ? "ERROR" : "INFO")} message {i}")
            .ToArray();
    }

    private void WithDocument(string[] content, LogFormat format, int lines, Action<LogViewModel> check)
    {
        var path = TestEnvironment.NewPath("formatted.log");
        File.WriteAllLines(path, content);
        WithDocument(path, format, lines, check);
    }

    private void WithDocument(string path, LogFormat? format, int lines, Action<LogViewModel> check) => WpfTest.Run(() =>
    {
        using var app = CreateApp(format);
        app.Main.AddDocument(path);
        var view = app.Main.CurrentDocument!.LogViewModel;
        WpfTest.PumpUntil(() => !view.IsLoading && view.Lines.Count >= lines);
        _document = app.Main.CurrentDocument;
        check(view);
    });

    private static TestServices.TestApp CreateApp(LogFormat? format) => new(new ApplicationSettings(TestEnvironment.NewPath("appsettings.yaml"))
    {
        Profiles = [new ProfileSettings { Name = "Test", InheritLegacySettings = false, LogFormats = format == null ? [] : [format] }],
        SelectedProfile = "Test"
    });

    private static LogFormat TimeOnlyFormat => new()
    {
        Regex = @"^(?<Time>\S+) (?<Level>[A-Z]+) (?<Message>.*)",
        IndexedFields = ["Level"],
        TimeField = "Time",
        TimeFormat = "HH:mm:ss"
    };
}
