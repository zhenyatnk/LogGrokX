using System;
using System.IO;
using LogGrokX.Platform;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Tests;

[TestClass]
[DoNotParallelize]
public class DbgHelpSymbolReaderTests
{
    private static string PdbPath => Path.Combine(AppContext.BaseDirectory, "Fixtures", "SymbolFixture.pdb");

    [TestMethod]
    public void ResolvesFunctionSourceLineAndDisplacementFromNativePdb()
    {
        using var reader = new DbgHelpSymbolReader();

        var entry = reader.Resolve(PdbPath, 0x1000);
        Assert.IsNotNull(entry);
        Assert.AreEqual("fixture_increment", entry.Function);
        Assert.AreEqual(0UL, entry.Displacement);
        Assert.AreEqual("SymbolFixture.c", Path.GetFileName(entry.File));
        Assert.AreEqual(4, entry.Line);

        var instruction = reader.Resolve(PdbPath, 0x1001);
        Assert.IsNotNull(instruction);
        Assert.AreEqual(entry.Function, instruction.Function);
        Assert.AreEqual(1UL, instruction.Displacement);

        var data = reader.Resolve(PdbPath, 0x3000);
        Assert.IsNotNull(data);
        Assert.AreEqual("fixture_value", data.Function);
        Assert.AreEqual(0UL, data.Displacement);
        Assert.IsNull(data.File);
        Assert.AreEqual(0, data.Line);
    }

    [TestMethod]
    public void MissingPdbAndOutOfRangeAddressReturnNoSymbolAndResetAllowsReloading()
    {
        using var reader = new DbgHelpSymbolReader();
        reader.Reset();

        var missing = Path.Combine(AppContext.BaseDirectory, "Fixtures", "MissingSymbolFixture.pdb");
        Assert.IsNull(reader.Resolve(missing, 0x1000));
        Assert.IsNull(reader.Resolve(missing, 0x1000));
        Assert.IsNull(reader.Resolve(PdbPath, 0x80000000));

        var beforeReset = reader.Resolve(PdbPath, 0x1000);
        Assert.IsNotNull(beforeReset);
        reader.Reset();
        Assert.AreEqual(beforeReset, reader.Resolve(PdbPath, 0x1000));
    }
}
