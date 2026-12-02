using System;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using LogGrokX.Controls.TextRender;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Tests
{
    [TestClass]
    public class TextViewFoldingMeasureTests
    {
        private static readonly Size Infinite = new(double.PositiveInfinity, double.PositiveInfinity);

        private static string CreateJson(int count) =>
            "{" + string.Join(",", Enumerable.Range(0, count)
                .Select(i => $"\"k{i}\":{{\"a\":{i},\"b\":[1,2,3],\"c\":{{\"d\":\"v{i}\"}}}}")) + "}";

        [TestMethod]
        public void FoldingChangesProduceSameSizeAsFreshTextView()
        {
            RunOnSta(() =>
            {
                var json = CreateJson(200);
                var state = new TextViewSharedFoldingState();
                var textView = CreateTextView(state, json);

                textView.Measure(Infinite);
                var defaultSize = textView.DesiredSize;

                textView.FoldingManager!.ExpandRecursivelyCommand!.Execute(null);
                textView.Measure(Infinite);
                var expandedSize = textView.DesiredSize;

                var fresh = CreateTextView(state, json);
                fresh.Measure(Infinite);
                Assert.AreEqual(expandedSize, fresh.DesiredSize);
                Assert.IsTrue(expandedSize.Height > defaultSize.Height);

                textView.FoldingManager.CollapseRecursivelyCommand!.Execute(null);
                textView.Measure(Infinite);
                var collapsedSize = textView.DesiredSize;
                Assert.IsTrue(collapsedSize.Height <= defaultSize.Height);

                textView.FoldingManager.ResetToDefaultCommand!.Execute(null);
                textView.Measure(Infinite);
                Assert.AreEqual(defaultSize, textView.DesiredSize);
            });
        }

        [TestMethod]
        public void NarrowerMeasureReusesGlyphLinesUntilWidthExceedsCache()
        {
            RunOnSta(() =>
            {
                var view = new TextView { TextModel = new TextModel(9, new string('W', 512)) };
                view.Measure(new Size(400, double.PositiveInfinity));
                view.Arrange(new Rect(view.DesiredSize));
                var content = (TextControl)VisualTreeHelper.GetChild(view, 0);
                var original = content.TextLines![0].glyphLine;

                view.Measure(new Size(200, double.PositiveInfinity));
                Assert.AreSame(original, content.TextLines![0].glyphLine);
                view.Measure(new Size(300, double.PositiveInfinity));
                Assert.AreSame(original, content.TextLines![0].glyphLine);

                view.Measure(new Size(600, double.PositiveInfinity));
                Assert.AreNotSame(original, content.TextLines![0].glyphLine);
            });
        }

        [TestMethod]
        public void CollapsedJsonSubstitutionIsInlinedAndCached()
        {
            var model = new TextModel(1, CreateJson(3));
            var root = model.CollapsibleRanges!.OrderByDescending(r => r.length).First();

            var first = model.GetCollapsedTextSubstitution(root.start);
            var second = model.GetCollapsedTextSubstitution(root.start);

            Assert.IsFalse(first.ToString().Contains('\n'));
            StringAssert.Contains(first.ToString(), "\"d\": \"v2\"");
            Assert.AreSame(first.SourceString, second.SourceString);
        }

        [TestMethod]
        public void CollapsedPreviewIsBoundedButFullSubstitutionIsPreserved()
        {
            var model = new TextModel(1, "{\"value\":\"" + new string('x', 20_000) + "\"}");
            var root = model.CollapsibleRanges!.OrderByDescending(r => r.length).First();

            var preview = model.GetCollapsedTextPreview(root.start, 8192);
            var full = model.GetCollapsedTextSubstitution(root.start);

            Assert.AreEqual(8192, preview.Length);
            StringAssert.EndsWith(preview.ToString(), "...");
            Assert.AreEqual(20_000, full.ToString().Count(c => c == 'x'));
        }

        private static TextView CreateTextView(TextViewSharedFoldingState state, string json)
        {
            var textView = new TextView();
            TextView.SetSharedFoldingState(textView, state);
            textView.TextModel = new TextModel(7, json);
            return textView;
        }

        private static void RunOnSta(Action action)
        {
            Exception error = null;
            var thread = new Thread(() =>
            {
                try
                {
                    action();
                }
                catch (Exception e)
                {
                    error = e;
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (error != null)
                throw error;
        }
    }
}
