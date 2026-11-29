using System.Text.RegularExpressions;
using LogGrokX.Data;
using LogGrokX.Platform;
using LogGrokX.Platform.Colors;
using LogGrokX.Platform.Colors.Configuration;
using LogGrokX.Search;
using LogGrokX.TestUtilities;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Tests;

[TestClass]
public class RegexTimeoutTests
{
    [TestMethod]
    public void FormatProbeDiscardsTheCandidateAfterOneTimeout()
    {
        var regex = new SimulatedRegexTimeout();
        Assert.AreEqual(0.0, LogMetaInformationProvider.GetMatchRatio(regex, ["first", "second"]));
        Assert.AreEqual(1, regex.Attempts);
        Assert.AreEqual(0.5, LogMetaInformationProvider.GetMatchRatio(new Regex("first"), ["first", "second"]));
    }

    [TestMethod]
    public void ConfiguredColorRegexHasATimeoutAndATimedOutRuleDoesNotMatch()
    {
        var settings = new ColorSettings
        {
            Rules = [new ColorRule { RegexString = "sample", ForegroundColor = "Red" }]
        };
        var configured = new ColorRuleSet(settings, new WpfColorValidator());
        Assert.AreEqual(UserRegex.MatchTimeout, configured.Rules[0].Regex.MatchTimeout);
        Assert.IsTrue(configured.Rules[0].IsMatch("sample"));

        var regex = new SimulatedRegexTimeout();
        var rule = new ColorRuleDefinition(regex, "Red", string.Empty);
        Assert.IsFalse(rule.IsMatch("sample"));
        Assert.AreEqual(1, regex.Attempts);
    }

    [TestMethod]
    public void UserSearchRegexUsesTheMatchTimeout()
    {
        var pattern = new SearchPattern("sample", false, true);
        Assert.AreEqual(UserRegex.MatchTimeout, pattern.GetRegex(RegexOptions.Compiled).MatchTimeout);
    }
}
