using System;
using System.IO;
using LogGrokX.Data;
using LogGrokX.Data.Index;
using LogGrokX.Filter;
using LogGrokX.Localization;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Tests;

[TestClass]
public sealed class TimeRangeFilterViewModelTests
{
    [TestMethod]
    public void RefreshResetsSingleHandlesButPreservesMergedSelection()
    {
        using var fixture = new Fixture();
        fixture.Append(-1, -1, -1, -1);
        var single = fixture.ViewModel;
        var merged = new MergedView.MergedTimeRangeFilterViewModel();
        single.Refresh();
        merged.Refresh(single.TimeIndex, 4);
        single.LowerValue = merged.LowerValue = 1;
        Assert.AreEqual(single.SelectedRangeText, merged.SelectedRangeText);
        var changes = 0;
        merged.Changed += () => changes++;

        single.Refresh();
        merged.Refresh(single.TimeIndex, 4);

        Assert.AreEqual(0d, single.LowerValue);
        Assert.AreEqual(1d, merged.LowerValue);
        Assert.AreEqual(0, changes);
        merged.ResetCommand.Execute(null);
        Assert.AreEqual(single.DurationText, merged.DurationText);
        Assert.AreEqual(1, changes);
    }

    private const long Second = TimeSpan.TicksPerSecond;
    private const long Start = 10 * TimeSpan.TicksPerHour;

    [TestMethod]
    [DataRow(61, "1:01.000")]
    [DataRow(3661, "1:01:01.000")]
    public void TimeLabelsIncludeBothEndpointsAndDurationInBothViews(int seconds, string duration)
    {
        using var fixture = new Fixture();
        fixture.Append(Start, Start + seconds * Second);
        var single = fixture.ViewModel;
        single.Refresh();
        var merged = new MergedView.MergedTimeRangeFilterViewModel();
        merged.Refresh(single.TimeIndex, 2);

        var expected = $"{TimestampParser.Format(Start)} - {TimestampParser.Format(Start + seconds * Second)} ({duration})";
        Assert.AreEqual(expected, single.SelectedRangeText);
        Assert.AreEqual(expected, merged.SelectedRangeText);
    }

    [TestMethod]
    public void RefreshExpandsHandlesAndClampsAppliedFilterToTheGrownTimeIndex()
    {
        using var fixture = new Fixture();
        fixture.Append(Start, Start + Second);
        var filter = fixture.ViewModel;
        filter.Refresh();
        Assert.IsTrue(filter.IsAvailable);
        Assert.IsFalse(filter.IsLineNumberMode);
        Assert.AreEqual((double)(Start + Second), filter.UpperValue);

        fixture.Append(Start + 2 * Second, Start + 3 * Second);
        filter.Refresh();

        Assert.AreEqual((double)Start, filter.Minimum);
        Assert.AreEqual((double)(Start + 3 * Second), filter.Maximum);
        Assert.AreEqual(filter.Minimum, filter.LowerValue);
        Assert.AreEqual(filter.Maximum, filter.UpperValue);
        Assert.IsNull(fixture.Settings.TimeRange);

        filter.UpperValue = Start + 2 * Second;
        filter.LowerValue = Start - Second;
        Assert.AreEqual<(long, long)?>((Start, Start + 2 * Second), fixture.Settings.TimeRange);

        filter.LowerValue = Start + Second;
        filter.UpperValue = Start + 4 * Second;
        Assert.AreEqual<(long, long)?>((Start + Second, Start + 3 * Second), fixture.Settings.TimeRange);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void CrossingTheUpperHandleClearsTheAppliedRange(bool timeMode)
    {
        using var fixture = new Fixture();
        fixture.Append(timeMode ? [Start, Start + Second, Start + 2 * Second, Start + 3 * Second] : [-1, -1, -1, -1]);
        var filter = fixture.ViewModel;
        filter.Refresh();
        filter.UpperValue = timeMode ? Start + Second : 2;
        Assert.AreEqual(timeMode, fixture.Settings.HasTimeRange);
        Assert.AreEqual(!timeMode, fixture.Settings.HasLineRange);

        filter.LowerValue = timeMode ? Start + 2 * Second : 3;

        Assert.IsNull(fixture.Settings.TimeRange);
        Assert.IsNull(fixture.Settings.LineRange);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void ResetCommandRestoresFullRangeAndClearsTheAppliedFilter(bool timeMode)
    {
        using var fixture = new Fixture();
        fixture.Append(timeMode ? [Start, Start + Second, Start + 2 * Second, Start + 3 * Second] : [-1, -1, -1, -1]);
        var filter = fixture.ViewModel;
        filter.Refresh();
        filter.LowerValue = timeMode ? Start + Second : 1;
        filter.UpperValue = timeMode ? Start + 2 * Second : 3;
        Assert.AreEqual(timeMode, fixture.Settings.HasTimeRange);
        Assert.AreEqual(!timeMode, fixture.Settings.HasLineRange);

        filter.ResetCommand.Execute(null);

        Assert.AreEqual(filter.Minimum, filter.LowerValue);
        Assert.AreEqual(filter.Maximum, filter.UpperValue);
        Assert.IsNull(fixture.Settings.TimeRange);
        Assert.IsNull(fixture.Settings.LineRange);
    }

    [TestMethod]
    public void RefreshWithEmptyIndexesDisablesFiltering()
    {
        using var fixture = new Fixture();
        var filter = fixture.ViewModel;

        filter.Refresh();

        Assert.IsFalse(filter.IsAvailable);
        Assert.IsTrue(filter.IsLineNumberMode);
        Assert.AreEqual(0.0, filter.Minimum);
        Assert.AreEqual(0.0, filter.Maximum);
        Assert.AreEqual(0.0, filter.LowerValue);
        Assert.AreEqual(0.0, filter.UpperValue);
        Assert.AreEqual(string.Empty, filter.DurationText);
        filter.UpperValue = 1;
        Assert.IsNull(fixture.Settings.LineRange);
        Assert.IsNull(fixture.Settings.TimeRange);
    }

    [TestMethod]
    public void LineNumberModeUsesOneBasedLabelsAndClampsTheZeroBasedFilter()
    {
        using var fixture = new Fixture();
        fixture.Append(-1, -1, -1, -1, -1, -1);
        var filter = fixture.ViewModel;
        filter.Refresh();
        Assert.IsTrue(filter.IsAvailable);
        Assert.IsTrue(filter.IsLineNumberMode);
        Assert.AreEqual("1", filter.MinText);
        Assert.AreEqual("6", filter.MaxText);

        filter.UpperValue = 4;
        filter.LowerValue = -2;
        Assert.AreEqual<(int, int)?>((0, 4), fixture.Settings.LineRange);

        filter.LowerValue = 1;
        Assert.AreEqual<(int, int)?>((1, 4), fixture.Settings.LineRange);
        Assert.AreEqual($"2 - 4 ({Strings.LineCount(3)})", filter.SelectedRangeText);
        Assert.AreEqual(Strings.LineCount(3), filter.DurationText);

        filter.UpperValue = 10;
        Assert.AreEqual<(int, int)?>((1, 6), fixture.Settings.LineRange);
        Assert.IsNull(fixture.Settings.TimeRange);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly string _path = Path.GetTempFileName();
        private readonly TimeIndex _timeIndex = new();
        private readonly LineIndex _lineIndex = new();
        private readonly Indexer _indexer = new();
        private readonly LineProvider _lineProvider;

        public Fixture()
        {
            _lineIndex.Add(0);
            var file = new LogFile(_path, 0);
            var meta = LogMetaInformation.CreateTextFileMetaInformation();
            _lineProvider = new LineProvider(_lineIndex, file);
            var model = new LogModelFacade(file, _lineIndex, _lineProvider, new RegexBasedLineParser(meta), _indexer, meta);
            Settings = new FilterSettings(_indexer, meta);
            ViewModel = new TimeRangeFilterViewModel(_timeIndex, Settings, model);
        }

        public FilterSettings Settings { get; }
        public TimeRangeFilterViewModel ViewModel { get; }

        public void Append(params long[] timestamps)
        {
            foreach (var ticks in timestamps)
            {
                _timeIndex.Add(ticks);
                _lineIndex.Add(2L * (_lineIndex.Count + 1));
            }
        }

        public void Dispose()
        {
            _lineProvider.Dispose();
            _indexer.Dispose();
            File.Delete(_path);
        }
    }
}
