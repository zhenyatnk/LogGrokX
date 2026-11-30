using System.Collections.Generic;
using LogGrokX.Data.Index;
using LogGrokX.Data.IndexTree;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Data.Tests;

[TestClass]
public class CountIndexTests
{
    [TestMethod]
    public void AddAtGranularityCapturesSnapshots()
    {
        var indices = new Dictionary<IndexKeyNum, IndexTree<int, SimpleLeaf<int>>>();
        var countIndex = new CountIndex<IndexTree<int, SimpleLeaf<int>>>(indices);
        var key = new IndexKeyNum { KeyNum = 1 };
        var index = new IndexTree<int, SimpleLeaf<int>>(16, static value => new SimpleLeaf<int>(value, 0));
        index.Add(0);
        indices[key] = index;

        countIndex.Add(0, indices);
        Assert.AreEqual(1, countIndex.Counts.Count);

        countIndex.Add(CountIndex<IndexTree<int, SimpleLeaf<int>>>.Granularity, indices);
        Assert.AreEqual(2, countIndex.Counts.Count);

        countIndex.Finish(indices);
        Assert.AreEqual(2, countIndex.Counts.Count);
    }
}
