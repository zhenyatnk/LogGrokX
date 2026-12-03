using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Tests
{
    [TestClass]
    public class TextModelTests
    {
        private const string Json = "{\"a\":1,\"b\":[1,2]}";

        [TestMethod]
        [DataRow("", "")]
        [DataRow("message \t\r\n", "message")]
        public void ShortSingleLineRetainsItsTrimmedDisplay(string source, string expected)
        {
            var model = new TextModel(1, source);

            Assert.AreEqual(1, model.Count);
            Assert.AreEqual(expected, model[0].ToString());
            Assert.IsNull(model.CollapsibleRanges);
        }

        [TestMethod]
        public void ShortPlainTextKeepsAWhitespaceOnlySecondVisualLine()
        {
            var model = new TextModel(1, "message\n  ");

            Assert.AreEqual(2, model.Count);
            Assert.AreEqual("  ", model[1].ToString());
        }

        [TestMethod]
        public void CollapsedTailOfManyLinesIsCopiedFully()
        {
            var lines = Enumerable.Range(0, 50).Select(i => $"line {i}").ToArray();
            var model = new TextModel(1, string.Join("\n", lines));
            Assert.IsNotNull(model.CollapsibleRanges);

            var collapsed = model.CollapsibleRanges!.Select(r => r.start).ToHashSet();
            var displayed = model.GetDisplayedText(collapsed);

            Assert.IsFalse(displayed.Contains(">>>"), displayed);
            StringAssert.Contains(displayed, "line 49");
            StringAssert.Contains(displayed, "line 25");
        }

        [TestMethod]
        public void PlainTextWithManyLinesKeepsItsLastLine()
        {
            const int lineCount = 50_000;
            var source = string.Concat(Enumerable.Repeat("line\n", lineCount - 1)) + "last";
            var model = new TextModel(1, source);

            Assert.AreEqual(lineCount, model.Count);
            var range = model.CollapsibleRanges!.Single();
            Assert.AreEqual(lineCount - range.start, range.length);
            Assert.AreEqual("last", model[lineCount - 1].ToString());
        }

        [TestMethod]
        public void DisplayedTextOfLongSingleLineIsNotTruncated()
        {
            var source = new string('x', 200_000);
            var model = new TextModel(1, source);

            Assert.AreEqual(source, model.GetDisplayedText(null));
        }

        [TestMethod]
        [DataRow(4096, 1)]
        [DataRow(4097, 2)]
        [DataRow(10000, 3)]
        [DataRow(100000, 25)]
        public void LongSingleLineIsWrappedIntoVisualLines(int length, int expectedVisualLines)
        {
            WithBigLine(ViewSettings.ViewBigLine.Break, 4096, () =>
            {
                var source = new string('a', length);
                var model = new TextModel(1, source);

                Assert.AreEqual(expectedVisualLines, model.Count);

                for (var i = 0; i < model.Count; i++)
                    Assert.IsTrue(model[i].Length <= 4096, $"Visual line {i} is too long.");

                Assert.AreEqual(source, model.GetDisplayedText(null));
            });
        }

        [TestMethod]
        public void LongLineInsideMultiLineMessageIsWrapped()
        {
            WithBigLine(ViewSettings.ViewBigLine.Break, 4096, () =>
            {
                var source = "first\n" + new string('b', 5000) + "\nlast";
                var model = new TextModel(1, source);

                Assert.AreEqual(4, model.Count);
                Assert.AreEqual("first", model[0].ToString());
                Assert.AreEqual(new string('b', 4096), model[1].ToString());
                Assert.AreEqual(new string('b', 904), model[2].ToString());
                Assert.AreEqual("last", model[3].ToString());
                StringAssert.Contains(model.GetDisplayedText(null), new string('b', 5000));
            });
        }

        [TestMethod]
        public void WrappedSingleLineDoesNotCollapseItsVisualLines()
        {
            WithBigLine(ViewSettings.ViewBigLine.Break, 4096, () =>
            {
                var model = new TextModel(1, new string('a', 100000));

                Assert.AreEqual(25, model.Count);
                Assert.IsNull(model.CollapsibleRanges);
            });
        }

        [TestMethod]
        public void BigLineSizeChangeReWrapsSingleLine()
        {
            WithBigLine(ViewSettings.ViewBigLine.Break, 5000, () =>
            {
                Assert.AreEqual(2, new TextModel(1, new string('a', 10000)).Count);
                Assert.AreEqual(1, new TextModel(2, new string('a', 4097)).Count);
            });
        }

        private static void WithBigLine(ViewSettings.ViewBigLine bigLine, int bigLineSize, Action action)
        {
            var settings = ApplicationSettings.Instance().ViewSettings;
            var previousBigLine = settings.BigLine;
            var previousBigLineSize = settings.BigLineSize;
            try
            {
                settings.BigLine = bigLine;
                settings.BigLineSize = bigLineSize;
                action();
            }
            finally
            {
                settings.BigLine = previousBigLine;
                settings.BigLineSize = previousBigLineSize;
            }
        }

        [TestMethod]
        public void DisplayedTextOfLongMultiLineIsNotTruncated()
        {
            var longLine = new string('y', 200_000);
            var source = "first\n" + longLine + "\nlast";
            var model = new TextModel(1, source);

            var displayed = model.GetDisplayedText(null);

            StringAssert.Contains(displayed, longLine);
            Assert.IsFalse(displayed.Contains("..."));
            StringAssert.StartsWith(displayed, "first");
            StringAssert.EndsWith(displayed, "last");
        }

        [TestMethod]
        public void ExpandedJsonIsIndented()
        {
            var model = new TextModel(1, Json);

            var displayed = model.GetDisplayedText(new HashSet<int>());

            StringAssert.Contains(displayed, "\"a\": 1");
            StringAssert.Contains(displayed, "\"b\": [");
        }

        [TestMethod]
        public void XmlInsideJsonStringIsIndented()
        {
            const string source = "{\"payload\":\"<root><item id=\\\"1\\\"><name>a</name></item></root>\"}";

            var displayed = new TextModel(1, source).GetDisplayedText(null);

            StringAssert.Contains(displayed, "\"payload\": \"<root>");
            StringAssert.Contains(displayed, "    <item id=\\\"1\\\">");
            StringAssert.Contains(displayed, "      <name>a</name>");
        }

        [TestMethod]
        public void XmlInsideJsonStringHasCollapsibleElements()
        {
            const string source = "{\"payload\":\"<root><item id=\\\"1\\\"><name>a</name></item></root>\"}";
            var model = new TextModel(1, source);

            var xmlRootLine = Enumerable.Range(0, model.Count).Single(i => model[i].ToString().Contains("<root>"));
            var xmlItemLine = Enumerable.Range(0, model.Count).Single(i => model[i].ToString().Contains("<item"));

            Assert.AreEqual(3, model.CollapsibleRanges!.Count);
            var xmlRoot = model.CollapsibleRanges.Single(r => r.start == xmlRootLine && r.length > 1);
            var xmlItem = model.CollapsibleRanges.Single(r => r.start == xmlItemLine && r.length > 1);

            var collapsedRoot = model.GetDisplayedText(new HashSet<int> { xmlRoot.start });
            StringAssert.Contains(collapsedRoot,
                "\"payload\": \"<root><item id=\\\"1\\\"><name>a</name></item></root>\"");

            var collapsedItem = model.GetDisplayedText(new HashSet<int> { xmlItem.start });
            StringAssert.Contains(collapsedItem, "<item id=\\\"1\\\"><name>a</name></item>");
            StringAssert.Contains(collapsedItem, Environment.NewLine + "  </root>");
        }

        [TestMethod]
        public void XmlLikeTextInsideJsonCommentDoesNotGetFolding()
        {
            const string source = "{\"a\":1, /* <root>\n<item>value</item>\n</root> */ \"b\":2}";

            var model = new TextModel(1, source);

            Assert.AreEqual(1, model.CollapsibleRanges!.Count);
        }

        [TestMethod]
        [DataRow("{\"payload\":\"<ok><item>1</item></ok>\\n<root>\\n<item>value\\n</root>\"}")]
        [DataRow("{\"payload\":\"<ok><item>1</item></ok>\\n<a>\\ntext\\n</a>\"}")]
        public void OnlyValidatedXmlInsideJsonStringGetsFolding(string source)
        {
            var model = new TextModel(1, source);

            Assert.AreEqual(2, model.CollapsibleRanges!.Count);
        }

        [TestMethod]
        public void XmlInsideJsonStringPreservesLiteralBackslashN()
        {
            const string source = "{\"payload\":\"literal \\\\n before <root><item>value</item></root> literal \\\\n after\"}";

            var displayed = new TextModel(1, source).GetDisplayedText(null);

            StringAssert.Contains(displayed, "literal \\\\n before <root>");
            StringAssert.Contains(displayed, "</root> literal \\\\n after");
        }

        [TestMethod]
        public void XmlInsideJsonStringSupportsUnicodeAndMultipleValues()
        {
            const string source = "{\"first\":\"<root><item>Алиса 😀</item></root>\",\"second\":\"<root><item>東京</item></root>\"}";

            var displayed = new TextModel(1, source).GetDisplayedText(null);

            StringAssert.Contains(displayed, "<item>Алиса \\uD83D\\uDE00</item>");
            StringAssert.Contains(displayed, "<item>東京</item>");
            Assert.IsTrue(displayed.IndexOf("<item>Алиса \\uD83D\\uDE00</item>", StringComparison.Ordinal) <
                          displayed.IndexOf("<item>東京</item>", StringComparison.Ordinal));
        }

        [TestMethod]
        public void XmlInsideJsonStringSupportsCommentsAndTrailingCommas()
        {
            const string source = "{\"payload\":\"<root><item>1</item></root>\", /* note */ \"enabled\":true,}";

            var displayed = new TextModel(1, source).GetDisplayedText(null);

            StringAssert.Contains(displayed, Environment.NewLine + "      <item>1</item>");
            StringAssert.Contains(displayed, "/* note */");
        }

        [TestMethod]
        [DataRow("{\"<root><item>1</item></root>\":\"value\"}")]
        [DataRow("{\"payload\":\"<root><item>unfinished</root>\"}")]
        [DataRow("{\"payload\":\"<a>text</a>\"}")]
        public void XmlInsideJsonStringRejectsPropertyNamesMalformedAndChildlessXml(string source)
        {
            var model = new TextModel(1, source);

            Assert.AreEqual(1, model.CollapsibleRanges!.Count);
        }

        [TestMethod]
        public void XmlInsideJsonStringKeepsDeclarationAndCdata()
        {
            const string source = "{\"payload\":\"<?xml version=\\\"1.0\\\"?><root><item><![CDATA[<raw>]]></item></root>\"}";

            var displayed = new TextModel(1, source).GetDisplayedText(null);

            StringAssert.Contains(displayed, "<?xml version=\\\"1.0\\\"?>");
            StringAssert.Contains(displayed, "<![CDATA[<raw>]]>");
        }

        [TestMethod]
        public void OriginalTextAndHighlightPreserveJsonWithEmbeddedXml()
        {
            const string source = "{\"payload\":\"<root><item id = '1'><name>a</name></item></root>\",\"alpha\" : 1}";
            var model = new TextModel(1, source, true);

            AssertOriginalText(source, "id=\\\"1\\\"", "id = '1'");
            AssertOriginalText(source, "\"alpha\": 1", "\"alpha\" : 1");

            var regex = new Regex("id = '1'|\"alpha\" : 1");
            var matches = Enumerable.Range(0, model.Count)
                .SelectMany(i => model.GetOriginalHighlightRanges(i, false, regex)
                    .Select(r => model[i].ToString().Substring(r.start, r.length)))
                .ToList();
            CollectionAssert.AreEquivalent(new[] { "id=\\\"1\\\"", "\"alpha\": 1" }, matches);
        }

        [TestMethod]
        public void CollapsedOuterJsonIsInlined()
        {
            var model = new TextModel(1, Json);
            Assert.IsNotNull(model.CollapsibleRanges);

            var root = model.CollapsibleRanges!.OrderByDescending(r => r.length).First();

            var displayed = model.GetDisplayedText(new HashSet<int> { root.start });

            StringAssert.Contains(displayed, "\"a\": 1");
            StringAssert.Contains(displayed, "\"b\": [1,2]");
            Assert.IsFalse(displayed.Contains('\n'), $"Expected inline json but got: {displayed}");
        }

        [TestMethod]
        public void CollapsedOuterJsonArrayIsInlined()
        {
            const string source = "[{\"k\":1},{\"k\":2},{\"k\":3}]";
            var model = new TextModel(1, source);
            Assert.IsNotNull(model.CollapsibleRanges);

            var root = model.CollapsibleRanges!.OrderByDescending(r => r.length).First();
            var displayed = model.GetDisplayedText(new HashSet<int> { root.start });

            Assert.IsFalse(displayed.Contains('\n'), $"Expected inline json array but got: {displayed}");
            StringAssert.Contains(displayed, "\"k\": 1");
            StringAssert.Contains(displayed, "\"k\": 2");
            StringAssert.Contains(displayed, "\"k\": 3");
        }

        [TestMethod]
        public void CollapsedInnerJsonIsInlined()
        {
            var model = new TextModel(1, Json);
            Assert.IsNotNull(model.CollapsibleRanges);

            var inner = model.CollapsibleRanges!.OrderBy(r => r.length).First();

            var displayed = model.GetDisplayedText(new HashSet<int> { inner.start });

            StringAssert.Contains(displayed, "\"b\": [1,2]");
            StringAssert.Contains(displayed, "\"a\": 1");
        }

        [TestMethod]
        [DataRow("{\"error\":\"division by ] zero\"}")]
        [DataRow("{\"arr\":\"a [ b\"}")]
        [DataRow("{\"message\":\"{\"}")]
        [DataRow("{\"message\":\"}\"}")]
        [DataRow("[\"]\",\"other\"]")]
        [DataRow("[\"[\",\"other\"]")]
        public void JsonWithBracketsInsideStringValuesDoesNotThrow(string source)
        {
            var model = new TextModel(1, source);

            Assert.IsNotNull(model.CollapsibleRanges);
            Assert.AreEqual(1, model.CollapsibleRanges.Count);
        }

        [TestMethod]
        [DataRow("{\"error\":\"quote \\\" then ] bracket\"}")]
        [DataRow("{\"a\":1, // comment with ] bracket\n\"b\":2}")]
        [DataRow("{\"a\":1, /* [ in block comment */ \"b\":2}")]
        [DataRow("{\"url\":\"http://x/*y*/\",\"a\":1}")]
        [DataRow("{\"a\":1, /* comment */ \"b\":2}")]
        [DataRow("{\"a\":1, // comment\n\"b\":2}")]
        [DataRow("{\"a\":1, /* } [ */ \"b\":2}")]
        [DataRow("{\"a\":1, // } [\n\"b\":2}")]
        [DataRow("{\"a\":\"he said \\\"hi\\\"\",\"b\":1}")]
        public void JsonBracketsInsideEscapedStringsAndCommentsAreIgnored(string source)
        {
            var model = new TextModel(1, source);

            Assert.IsNotNull(model.CollapsibleRanges);
            Assert.AreEqual(1, model.CollapsibleRanges.Count);
        }

        [TestMethod]
        [DataRow("\n")]
        [DataRow("\r\n")]
        [DataRow("\r")]
        public void JsonLineCommentKeepsTheFollowingArrayFoldable(string newline)
        {
            var source = "{\"a\":1, // ignore } ]" + newline + "\"b\":[1,2]}";
            var model = new TextModel(1, source);

            Assert.IsNotNull(model.CollapsibleRanges);
            Assert.AreEqual(2, model.CollapsibleRanges.Count);
            StringAssert.Contains(model.GetDisplayedText(null), "// ignore } ]" + Environment.NewLine + "    \"b\": [");
        }

        [TestMethod]
        public void WholeLineAndMessageComponentHaveSameCollapsibleStarts()
        {
            const string prefix = "2024-01-01 10:00:00 INF app ";
            const string json = "{\"a\":{\"b\":1,\"c\":2}}";
            var whole = new TextModel(1, prefix + json);
            var component = new TextModel(2, json);

            CollectionAssert.AreEqual(
                whole.CollapsibleRanges!.Select(r => r.start).ToList(),
                component.CollapsibleRanges!.Select(r => r.start).ToList());
        }

        [TestMethod]
        public void NullFoldingStateKeepsExpandedJson()
        {
            var model = new TextModel(1, Json);

            var displayed = model.GetDisplayedText(null);

            StringAssert.Contains(displayed, "\"a\": 1");
        }
        [TestMethod]
        [DataRow("{\"key\":\"value\"}", "\"key\": \"value\"", "\"key\":\"value\"")]
        [DataRow("{\"key\" : \"a  b\"}", "\"key\": \"a  b\"", "\"key\" : \"a  b\"")]
        [DataRow("{\"a\":1, /* keep  spaces */ \"b\":2}", "\"b\": 2", "\"b\":2")]
        public void OriginalJsonTextPreservesSourceWhitespace(string source, string displayedTerm, string expected)
        {
            AssertOriginalText(source, displayedTerm, expected);
        }

        [TestMethod]
        public void OriginalJsonTextUsesOccurrencePositionForDuplicateKeys()
        {
            AssertOriginalText("{\"a\":1,\"a\":2}", "\"a\": 1", "\"a\":1");
            AssertOriginalText("{\"a\":1,\"a\":2}", "\"a\": 2", "\"a\":2");
        }

        [TestMethod]
        public void OriginalJsonTextUsesCorrectInlineFragment()
        {
            AssertOriginalText("before {\"a\":1} middle {\"b\":2} after", "\"b\": 2", "\"b\":2");
        }

        [TestMethod]
        public void OriginalJsonTextSupportsCollapsedSubstitution()
        {
            var model = new TextModel(1, Json, true);
            var root = model.CollapsibleRanges!.OrderByDescending(r => r.length).First();
            var collapsed = model.GetCollapsedTextSubstitution(root.start).ToString();
            const string displayedTerm = "\"a\": 1";
            var start = collapsed.IndexOf(displayedTerm);

            Assert.IsTrue(model.TryGetOriginalText(root.start, start, displayedTerm.Length, true, out var original));
            Assert.AreEqual("\"a\":1", original);
        }

        [TestMethod]
        [DataRow("{\"a\":1,}")]
        [DataRow("{\"a\":\"\\u0061\"}")]
        public void OriginalJsonTextRejectsNonWhitespaceChanges(string source)
        {
            var model = new TextModel(1, source, true);
            const string displayedTerm = "\"a\": ";
            var line = model[1].ToString();
            var start = line.IndexOf(displayedTerm);
            Assert.IsTrue(start >= 0);

            Assert.IsFalse(model.TryGetOriginalText(1, start, line.TrimEnd().Length - start, false, out _));
        }

        [TestMethod]
        public void OriginalXmlTextAndHighlightPreserveSourceWhitespace()
        {
            const string source = "<root><item id = '1'><name>a</name></item></root>";
            var model = new TextModel(1, source, true);
            var line = model[1].ToString();
            var start = line.IndexOf("id=\"1\"");

            Assert.IsTrue(model.TryGetOriginalText(1, start, "id=\"1\"".Length, false, out var original));
            Assert.AreEqual("id = '1'", original);

            var range = model.GetOriginalHighlightRanges(1, false, new Regex("id = '1'")).Single();
            Assert.AreEqual(start, range.start);
            Assert.AreEqual("id=\"1\"".Length, range.length);
        }

        [TestMethod]
        public void OriginalXmlHighlightProjectsCollapsedWildcards()
        {
            const string source = "<root><item id = '1'><name>a</name></item></root>";
            var model = new TextModel(1, source, true);
            var root = model.CollapsibleRanges!.OrderByDescending(r => r.length).First();

            var ranges = model.GetOriginalHighlightRanges(root.start, true,
                new Regex("<item.*<name>a</name>"));

            Assert.IsTrue(ranges.Any(r => r.isWildcard));
            Assert.IsTrue(ranges.Any(r => !r.isWildcard));
        }

        [TestMethod]
        public void OriginalHighlightCrossesJsonPlainTextAndXml()
        {
            const string source = "prefix {\"alpha\":1} middle <root><item id = '1'/></root> suffix";
            var model = new TextModel(1, source, true);
            var regex = new Regex("\"alpha\":1.*id = '1'");

            var ranges = Enumerable.Range(0, model.Count)
                .SelectMany(i => model.GetOriginalHighlightRanges(i, false, regex)).ToList();

            Assert.IsTrue(ranges.Any(r => r.isWildcard));
            Assert.IsTrue(ranges.Any(r => !r.isWildcard));
        }

        [TestMethod]
        public void OriginalTextMappingRequiresStructuredSourceAndOptIn()
        {
            var disabled = new TextModel(1, Json);
            Assert.IsFalse(disabled.TryGetOriginalText(1, 2, 5, false, out _));

            var plain = new TextModel(1, "plain text", true);
            Assert.IsFalse(plain.TryGetOriginalText(0, 0, 5, false, out _));
        }

        [TestMethod]
        public void OriginalJsonHighlightProjectsRawWhitespace()
        {
            const string source = "{\"alpha\" : \"two  words\"}";
            var model = new TextModel(1, source, true);
            var regex = new Regex(Regex.Escape("\"alpha\" : \"two  words\""));
            var line = model[1].ToString();
            const string displayed = "\"alpha\": \"two  words\"";

            var range = model.GetOriginalHighlightRanges(1, false, regex).Single();

            Assert.AreEqual(line.IndexOf(displayed), range.start);
            Assert.AreEqual(displayed.Length, range.length);
        }

        [TestMethod]
        public void OriginalJsonHighlightProjectsMultilineAndCollapsedMatches()
        {
            const string source = "{\"alpha\":1,\"beta\":[2,3]}";
            var model = new TextModel(1, source, true);
            var regex = new Regex("\"alpha\":1.*\"beta\":\\[2,3\\]");

            var expandedCount = Enumerable.Range(0, model.Count)
                .Sum(i => model.GetOriginalHighlightRanges(i, false, regex).Count);
            Assert.IsTrue(expandedCount >= 3, $"Expanded ranges: {expandedCount}");

            var root = model.CollapsibleRanges!.OrderByDescending(r => r.length).First();
            var collapsedRanges = model.GetOriginalHighlightRanges(root.start, true, regex);
            Assert.IsTrue(collapsedRanges.Count >= 3, $"Collapsed ranges: {collapsedRanges.Count}");
            Assert.IsTrue(collapsedRanges.All(r => r.length > 0));
            Assert.IsTrue(collapsedRanges.Any(r => r.isWildcard));
        }

        [TestMethod]
        public void OriginalJsonHighlightUsesCorrectInlineFragment()
        {
            var model = new TextModel(1, "before {\"alpha\":1} middle {\"beta\":2} after", true);
            var regex = new Regex(Regex.Escape("\"beta\":2"));

            var matches = Enumerable.Range(0, model.Count)
                .SelectMany(i => model.GetOriginalHighlightRanges(i, false, regex)
                    .Select(r => model[i].ToString().Substring(r.start, r.length)))
                .ToList();

            CollectionAssert.AreEqual(new[] { "\"beta\": 2" }, matches);
        }

        [TestMethod]
        public void OriginalJsonHighlightRejectsInvalidOrEmptyMappings()
        {
            foreach (var source in new[] { "{\"a\":1,}", "{\"a\":\"\\u0061\"}" })
            {
                var model = new TextModel(1, source, true);
                var regex = new Regex("1|a");
                Assert.IsTrue(Enumerable.Range(0, model.Count)
                    .All(i => model.GetOriginalHighlightRanges(i, false, regex).Count == 0));
            }

            var disabled = new TextModel(1, Json);
            Assert.AreEqual(0, disabled.GetOriginalHighlightRanges(1, false, new Regex("a")).Count);

            var whitespace = new TextModel(1, "{\"a\" : 1}", true);
            Assert.IsTrue(Enumerable.Range(0, whitespace.Count)
                .All(i => whitespace.GetOriginalHighlightRanges(i, false, new Regex(" +")).Count == 0));
            Assert.IsTrue(Enumerable.Range(0, whitespace.Count)
                .All(i => whitespace.GetOriginalHighlightRanges(i, false, new Regex("(?=1)")).Count == 0));
        }

        private static void AssertOriginalText(string source, string displayedTerm, string expected)
        {
            var model = new TextModel(1, source, true);
            for (var i = 0; i < model.Count; i++)
            {
                var line = model[i].ToString();
                var start = line.IndexOf(displayedTerm);
                if (start < 0) continue;

                Assert.IsTrue(model.TryGetOriginalText(i, start, displayedTerm.Length, false, out var original));
                Assert.AreEqual(expected, original);
                return;
            }

            Assert.Fail($"Displayed term not found: {displayedTerm}");
        }

        private const string Xml = "<root><item id=\"1\"><name>a</name></item><item id=\"2\" /></root>";

        [TestMethod]
        public void ExpandedXmlIsIndented()
        {
            var model = new TextModel(1, "request " + Xml);

            var displayed = model.GetDisplayedText(new HashSet<int>());

            StringAssert.StartsWith(displayed, "request <root>");
            StringAssert.Contains(displayed, "  <item id=\"1\">");
            StringAssert.Contains(displayed, "    <name>a</name>");
            StringAssert.Contains(displayed, "  <item id=\"2\" />");
        }

        [TestMethod]
        public void XmlHasCollapsibleRangesForElementsWithChildren()
        {
            var model = new TextModel(1, Xml);
            Assert.IsNotNull(model.CollapsibleRanges);

            CollectionAssert.AreEquivalent(
                new List<(int start, int length)> { (0, 6), (1, 3) },
                model.CollapsibleRanges);
        }

        [TestMethod]
        public void CollapsedOuterXmlIsInlined()
        {
            var model = new TextModel(1, Xml);
            Assert.IsNotNull(model.CollapsibleRanges);

            var root = model.CollapsibleRanges!.OrderByDescending(r => r.length).First();

            var displayed = model.GetDisplayedText(new HashSet<int> { root.start });

            Assert.AreEqual(Xml, displayed);
        }

        [TestMethod]
        public void JsonAndXmlInOneLineAreBothFormatted()
        {
            var model = new TextModel(1, "{\"a\":{\"b\":1}} " + Xml);
            Assert.IsNotNull(model.CollapsibleRanges);

            var displayed = model.GetDisplayedText(new HashSet<int>());

            StringAssert.Contains(displayed, "\"b\": 1");
            StringAssert.Contains(displayed, "    <name>a</name>");
        }

        [TestMethod]
        public void TextWithoutXmlStaysPlain()
        {
            var model = new TextModel(1, "List<int> a < b");

            Assert.IsNull(model.CollapsibleRanges);
            Assert.AreEqual("List<int> a < b", model.GetDisplayedText(null));
        }
    }
}
