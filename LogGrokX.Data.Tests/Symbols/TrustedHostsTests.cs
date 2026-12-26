using System.Linq;
using LogGrokX.Data.Symbols;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Data.Tests.Symbols;

[TestClass]
public class TrustedHostsTests
{
    [TestMethod]
    [DataRow(@"C:\symbols\test.pdb", true)]
    [DataRow(@"src\main.cpp", true)]
    [DataRow(@"\\build\symbols\test.pdb", true)]
    [DataRow(@"\\BUILD\other\test.pdb", true)]
    [DataRow("//build/symbols/test.pdb", true)]
    [DataRow(@"\\cache\test.pdb", true)]
    [DataRow(@"\\symbols.example.com\share\test.pdb", true)]
    [DataRow(@"\\evil.example.com\share\test.pdb", false)]
    [DataRow("//evil.example.com/share/test.pdb", false)]
    [DataRow(@"/\evil.example.com\share\test.pdb", false)]
    [DataRow(@"  \\evil.example.com\share\test.pdb", false)]
    [DataRow(@"\\build.evil.example.com\share\test.pdb", false)]
    [DataRow(@"\\build@80\share\test.pdb", false)]
    [DataRow(@"\\?\UNC\evil.example.com\share\test.pdb", false)]
    [DataRow(@"\??\UNC\evil.example.com\share\test.pdb", false)]
    [DataRow(@"\\.\pipe\test", false)]
    [DataRow(@"\\", false)]
    public void OnlyConfiguredHostsAreAllowed(string path, bool expected)
    {
        var symbolPath = SymbolPath.Parse(@"C:\flat;\\build\symbols;srv*\\cache\pdb*https://symbols.example.com/download", @"C:\cache");

        Assert.AreEqual(expected, new TrustedHosts(symbolPath.Locations).Allows(path));
    }

    [TestMethod]
    public void LocationsContainDirectoriesServersAndCaches()
    {
        var path = SymbolPath.Parse(@"C:\flat;srv*C:\first*\\second\pdb*https://symbols.example.com", @"C:\cache");

        CollectionAssert.AreEqual(new[] { @"C:\flat", @"C:\first", @"\\second\pdb", "https://symbols.example.com" },
            path.Locations.ToArray());
        Assert.AreEqual(0, SymbolPath.Empty.Locations.Count());
    }
}
