using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using LogGrokX.Controls;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Tests;

[TestClass]
public sealed class SelectionTests
{
    [TestMethod]
    public void EmptySelectionAndReversedRangesAreNormalized()
    {
        var selection = new Selection();
        var changes = 0;
        selection.Changed += () => changes++;
        selection.Clear();
        selection.Remove(3);
        Assert.AreEqual(0, changes);

        selection.AddRangeToValue(4);
        CollectionAssert.AreEqual(new[] { 4 }, selection.ToArray());
        selection.SetRange(9, 6);
        CollectionAssert.AreEqual(new[] { 6, 7, 8, 9 }, selection.ToArray());
        selection.SetRange(6, 9);
        selection.Remove(2);
        Assert.AreEqual(2, changes, "Only actual changes are reported.");

        var snapshot = selection.CaptureSnapshot();
        selection.Remove(7);
        selection.Restore(snapshot, snapshot);
        CollectionAssert.AreEqual(new[] { 6, 7, 8, 9 }, selection.ToArray());
    }

    [TestMethod]
    public void HugeRangeUsesConstantStorageAndSupportsLookupWithoutEnumeration()
    {
        var selection = new Selection();
        selection.Set(0);
        selection.AddRangeToValue(13_662_285);

        Assert.AreEqual(13_662_286L, selection.Count);
        Assert.AreEqual((0, 13_662_285), selection.Bounds!.Value);
        Assert.IsTrue(selection.Contains(0));
        Assert.IsTrue(selection.Contains(6_000_000));
        Assert.IsTrue(selection.Contains(13_662_285));
        Assert.IsFalse(selection.Contains(13_662_286));
    }

    [TestMethod]
    public void AdjacentRangesMergeAndRemovingAnIndexSplitsThem()
    {
        var selection = new Selection();
        selection.Set(5);
        selection.AddRangeToValue(10);
        selection.Add(2);
        selection.Add(3);
        selection.Add(4);
        selection.Add(20);
        selection.AddRangeToValue(25);

        CollectionAssert.AreEqual(
            new[] { 2, 3, 4, 5, 6, 7, 8, 9, 10, 20, 21, 22, 23, 24, 25 },
            selection.ToArray());

        selection.Remove(5);
        CollectionAssert.AreEqual(
            new[] { 2, 3, 4, 6, 7, 8, 9, 10, 20, 21, 22, 23, 24, 25 },
            selection.ToArray());
    }

    [TestMethod]
    public void IntersectionAndClippedSnapshotPreserveGapsAndEndpoints()
    {
        var selection = new Selection();
        selection.SetRange(10, 20);
        selection.Add(30);
        selection.AddRangeToValue(40);

        Assert.IsFalse(selection.Intersects(21, 29));
        Assert.IsTrue(selection.Intersects(20, 21));
        Assert.IsTrue(selection.Intersects(29, 30));
        Assert.IsFalse(selection.Intersects(41, int.MaxValue));
        Assert.IsFalse(selection.Intersects(25, 24));

        var snapshot = selection.CaptureSnapshot(19, 31);
        selection.Clear();
        CollectionAssert.AreEqual(new[] { 19, 20, 30, 31 }, snapshot.ToArray());
    }

    [TestMethod]
    public void UnchangedSelectionDoesNotRaiseChangedAgain()
    {
        var selection = new Selection();
        var changes = 0;
        selection.Changed += () => changes++;

        selection.Set(1);
        selection.Add(1);
        selection.AddRangeToValue(3);
        selection.Add(2);
        selection.Set(3);
        selection.Set(3);
        selection.Clear();
        selection.Clear();

        Assert.AreEqual(4, changes);
    }

    [TestMethod]
    public void BulkUpdatePublishesOneChangeOnDispose()
    {
        var selection = new Selection();
        var changes = 0;
        selection.Changed += () => changes++;

        using (selection.BeginBulkUpdate())
        {
            selection.Set(1);
            selection.AddRangeToValue(1000);
            selection.Remove(500);
            Assert.AreEqual(0, changes);
        }

        Assert.AreEqual(1, changes);
    }

    [TestMethod]
    public void RestoreReappliesOriginalOnlyInsideAffectedRanges()
    {
        var selection = new Selection();
        selection.SetRange(0, 100);
        var original = selection.CaptureSnapshot();
        selection.Remove(15);
        selection.Remove(60);
        selection.Add(200);

        selection.Restore(original, Selection.SelectionSnapshot.FromRanges([(10, 20)]));

        Assert.IsTrue(selection.Contains(15));
        Assert.IsFalse(selection.Contains(60));
        Assert.IsTrue(selection.Contains(200));
        Assert.AreEqual(101, selection.Count);
    }

    [TestMethod]
    public void RestoreNormalizesUnsortedAffectedRanges()
    {
        var selection = new Selection();
        selection.SetRange(0, 100);
        var original = selection.CaptureSnapshot();
        selection.Remove(10);
        selection.Remove(20);
        selection.Remove(30);

        selection.Restore(original, Selection.SelectionSnapshot.FromRanges([(30, 30), (10, 10), (20, 20)]));

        CollectionAssert.AreEqual(Enumerable.Range(0, 101).ToArray(), selection.ToArray());
    }

    [TestMethod]
    public void SnapshotDoesNotChangeWithLaterSelectionUpdates()
    {
        var selection = new Selection();
        selection.Set(1);
        selection.AddRangeToValue(3);
        var snapshot = selection.CaptureSnapshot();

        selection.Clear();
        selection.Add(10);

        CollectionAssert.AreEqual(new[] { 1, 2, 3 }, snapshot.ToArray());
    }

    [TestMethod]
    public void DeadWeakSubscriptionsAreRemovedWithoutChangingTheSelection()
    {
        var selection = new Selection();
        var calls = 0;
        Action alive = () => calls++;
        selection.SubscribeWeak(alive);

        for (var batch = 0; batch < 20; batch++)
        {
            SubscribeTemporaryHandlers(selection, 1000);
            GC.Collect();
        }

        Assert.IsLessThan(5000, selection.WeakHandlerCount);
        selection.Set(1);
        Assert.AreEqual(1, calls);
        Assert.AreEqual(1, selection.WeakHandlerCount);
        GC.KeepAlive(alive);
    }

    [TestMethod]
    public void SubscribingFromAHandlerDoesNotSkipOtherHandlers()
    {
        var selection = new Selection();
        var calls = 0;
        var handlers = new List<Action>();
        for (var i = 0; i < 300; i++)
        {
            Action handler = () => calls++;
            handlers.Add(handler);
            selection.SubscribeWeak(handler);
        }
        SubscribeTemporaryHandlers(selection, 200);
        GC.Collect();
        Action subscribing = () => SubscribeTemporaryHandlers(selection, 2000);
        selection.SubscribeWeak(subscribing);

        selection.Set(1);

        Assert.AreEqual(300, calls);
        GC.KeepAlive(handlers);
        GC.KeepAlive(subscribing);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void SubscribeTemporaryHandlers(Selection selection, int count)
    {
        for (var i = 0; i < count; i++)
        {
            var target = new object();
            selection.SubscribeWeak(() => GC.KeepAlive(target));
        }
    }
}
