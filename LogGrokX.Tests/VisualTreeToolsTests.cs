using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LogGrokX.Controls;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Tests;

[TestClass]
public sealed class VisualTreeToolsTests
{
    [TestMethod]
    public void InvalidationReachesNestedElementsAndStopsAtTheSubtreeBoundary() => WpfTest.Run(() =>
    {
        var leaf = new Border();
        var branch = new Border { Child = leaf };
        var sibling = new Border();
        var root = new Grid { Children = { branch, sibling } };
        var other = new Border();
        var parent = new Grid { Children = { root, other } };
        var size = new Size(200, 200);
        parent.Measure(size);
        Assert.IsTrue(leaf.IsMeasureValid);
        Assert.IsTrue(sibling.IsMeasureValid);

        root.InvalidateMeasureSubtree();

        Assert.IsFalse(root.IsMeasureValid);
        Assert.IsFalse(branch.IsMeasureValid);
        Assert.IsFalse(leaf.IsMeasureValid);
        Assert.IsFalse(sibling.IsMeasureValid);
        Assert.IsTrue(other.IsMeasureValid);
        root.Measure(size);
        Assert.IsTrue(leaf.IsMeasureValid);
        Assert.IsTrue(sibling.IsMeasureValid);
    });

    [TestMethod]
    public void TraversalCrossesNonFrameworkVisualsWithoutAllocatingIterators() => WpfTest.Run(() =>
    {
        var leaf = new Border();
        var root = new ContainerVisual { Children = { new ContainerVisual { Children = { leaf } } } };
        leaf.Measure(new Size(10, 10));
        Assert.IsTrue(leaf.IsMeasureValid);
        root.InvalidateMeasureSubtree();
        Assert.IsFalse(leaf.IsMeasureValid);

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1000; i++)
            root.InvalidateMeasureSubtree();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.AreEqual(0L, allocated);
    });
}
