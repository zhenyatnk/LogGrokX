using System;
using LogGrokX.Data;
using LogGrokX.MergedView;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Tests;

[TestClass]
public sealed class MergedTimeRangeFilterViewModelTests
{
    private const long Second = TimeSpan.TicksPerSecond;

    [TestMethod]
    [DataRow(30, 50, 30, 40)]
    [DataRow(10, 30, 20, 30)]
    public void RefreshClampsOnlyOutOfBoundsHandleAfterSourceCloses(
        int minimum, int maximum, int expectedLower, int expectedUpper)
    {
        var filter = new MergedTimeRangeFilterViewModel();
        filter.Refresh(CreateTimeIndex(10, 20, 30, 40, 50), 5);
        filter.LowerValue = 20 * Second;
        filter.UpperValue = 40 * Second;
        var remainingIndex = CreateTimeIndex(minimum, maximum);
        var changes = 0;
        filter.Changed += () => changes++;

        filter.Refresh(remainingIndex, remainingIndex.Count);

        Assert.AreSame(remainingIndex, filter.TimeIndex);
        Assert.IsTrue(filter.IsAvailable);
        Assert.IsFalse(filter.IsLineNumberMode);
        Assert.AreEqual((double)(minimum * Second), filter.Minimum);
        Assert.AreEqual((double)(maximum * Second), filter.Maximum);
        Assert.AreEqual((double)(expectedLower * Second), filter.LowerValue);
        Assert.AreEqual((double)(expectedUpper * Second), filter.UpperValue);
        Assert.AreEqual<(long, long)?>((expectedLower * Second, expectedUpper * Second), filter.TimeRange);
        Assert.AreEqual(0, changes);
    }

    [TestMethod]
    public void RefreshResetsSelectedTimeRangeWhenLastTimedSourceCloses()
    {
        var filter = new MergedTimeRangeFilterViewModel();
        filter.Refresh(CreateTimeIndex(10, 20, 30), 7);
        filter.LowerValue = 20 * Second;
        Assert.IsNotNull(filter.TimeRange);

        filter.Refresh(new TimeIndex(), 4);

        Assert.IsTrue(filter.IsAvailable);
        Assert.IsTrue(filter.IsLineNumberMode);
        Assert.AreEqual(0.0, filter.Minimum);
        Assert.AreEqual(4.0, filter.Maximum);
        Assert.AreEqual(0.0, filter.LowerValue);
        Assert.AreEqual(4.0, filter.UpperValue);
        Assert.IsNull(filter.TimeRange);
        Assert.IsNull(filter.LineRange);
    }

    [TestMethod]
    public void RefreshResetsSelectedLineRangeWhenNoSourcesRemain()
    {
        var filter = new MergedTimeRangeFilterViewModel();
        filter.Refresh(new TimeIndex(), 4);
        filter.LowerValue = 1;
        filter.UpperValue = 3;
        Assert.AreEqual<(int, int)?>((1, 3), filter.LineRange);

        filter.Refresh(new TimeIndex(), 0);

        Assert.IsFalse(filter.IsAvailable);
        Assert.AreEqual(0.0, filter.Minimum);
        Assert.AreEqual(0.0, filter.Maximum);
        Assert.AreEqual(0.0, filter.LowerValue);
        Assert.AreEqual(0.0, filter.UpperValue);
        Assert.IsNull(filter.LineRange);
    }

    [TestMethod]
    public void RefreshAfterResetUsesFullBoundsOfRemainingTimedSource()
    {
        var filter = new MergedTimeRangeFilterViewModel();
        filter.Refresh(CreateTimeIndex(10, 20, 30, 40, 50), 5);
        filter.LowerValue = 20 * Second;
        filter.UpperValue = 40 * Second;
        var changes = 0;
        filter.Changed += () => changes++;

        filter.ResetCommand.Execute(null);
        Assert.AreEqual(1, changes);
        Assert.IsNull(filter.TimeRange);
        filter.Refresh(CreateTimeIndex(20, 30, 40), 3);

        Assert.AreEqual((double)(20 * Second), filter.LowerValue);
        Assert.AreEqual((double)(40 * Second), filter.UpperValue);
        Assert.IsNull(filter.TimeRange);
        Assert.AreEqual(1, changes);
    }

    private static TimeIndex CreateTimeIndex(params int[] seconds)
    {
        var index = new TimeIndex();
        foreach (var value in seconds)
            index.Add(value * Second);
        return index;
    }
}
