using System;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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
        public void FoldGuidesOutsideClippingRectAreNotRetained()
        {
            RunOnSta(() =>
            {
                var json = string.Join("\n", Enumerable.Range(0, 500)
                    .Select(i => $"{{\"k{i}\":{{\"a\":{i}}}}}"));
                var state = new TextViewSharedFoldingState();
                var textView = CreateTextView(state, json);
                var container = new Grid();
                container.Children.Add(textView);
                ClippingRectProviderBehavior.SetClippingRectProvider(textView, container);

                container.Measure(new Size(200, 40));
                container.Arrange(new Rect(0, 0, 200, 40));

                var guides = Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(textView))
                    .Select(i => VisualTreeHelper.GetChild(textView, i))
                    .OfType<GuideLinesControl>()
                    .Single();
                Assert.IsGreaterThan(100, textView.TextModel!.Count);
                Assert.IsLessThan(100, guides.Lines!.Count);
            });
        }

        [TestMethod]
        public void FoldGuideSpanningViewportRemainsVisible()
        {
            RunOnSta(() =>
            {
                var json = "{" + string.Join(",", Enumerable.Range(0, 100).Select(i => $"\"k{i}\":{i}")) + "}";
                var state = new TextViewSharedFoldingState();
                state.ExpandAll();
                var textView = CreateTextView(state, json);
                textView.Height = 500;
                textView.Margin = new Thickness(0, -100, 0, 0);
                textView.VerticalAlignment = VerticalAlignment.Top;
                var container = new Grid();
                container.Children.Add(textView);
                ClippingRectProviderBehavior.SetClippingRectProvider(textView, container);
                container.Measure(new Size(200, 40));
                container.Arrange(new Rect(0, 0, 200, 40));
                textView.OnChildRectChanged(new Rect(0, 100, 200, 40));
                textView.Arrange(new Rect(0, 0, 200, 40));

                var guides = Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(textView))
                    .Select(i => VisualTreeHelper.GetChild(textView, i))
                    .OfType<GuideLinesControl>()
                    .Single();

                Assert.HasCount(1, guides.Lines!);
            });
        }

        [TestMethod]
        public void FoldGuideHitTestIsLimitedToOutlines()
        {
            RunOnSta(() =>
            {
                var guide = new GuideLinesControl
                {
                    Outlines = [(new Rect(0, 0, 8, 8), OutlineExpanderState.Collapsed)]
                };
                guide.Measure(new Size(100, 100));
                guide.Arrange(new Rect(0, 0, 100, 100));
                var hitTest = typeof(GuideLinesControl).GetMethod("HitTestCore", BindingFlags.Instance | BindingFlags.NonPublic,
                    null, [typeof(PointHitTestParameters)], null);
                Assert.IsNotNull(hitTest);

                Assert.IsNull(hitTest.Invoke(guide, new object[] { new PointHitTestParameters(new Point(20, 20)) }));
                Assert.IsNotNull(hitTest.Invoke(guide, new object[] { new PointHitTestParameters(new Point(4, 4)) }));
            });
        }

        [TestMethod]
        public void FoldGuidesHaveHitTestBackground()
        {
            RunOnSta(() => Assert.IsNotNull(new GuideLinesControl().Background));
        }

        [TestMethod]
        public void FoldToggleUsesDirectRenderingAndKeepsClickBehavior()
        {
            RunOnSta(() =>
            {
                var state = new TextViewSharedFoldingState();
                var textView = CreateTextView(state, "{\"a\":{\"b\":1}}");
                var container = new Grid();
                container.Children.Add(textView);
                ClippingRectProviderBehavior.SetClippingRectProvider(textView, container);
                var window = new Window
                {
                    Content = container,
                    Width = 200,
                    Height = 200,
                    Left = -10000,
                    Top = -10000,
                    ShowActivated = false,
                    ShowInTaskbar = false
                };
                try
                {
                    window.Show();
                    container.UpdateLayout();
                    var root = textView.TextModel!.CollapsibleRanges!.OrderByDescending(range => range.length).First().start;
                    Assert.IsNull(state[textView.TextModel.UniqueId]);

                    var outlineData = typeof(TextView).GetField("_outlineData", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .GetValue(textView)!;
                    var rectangles = (System.Collections.IDictionary)outlineData.GetType()
                        .GetField("ChildrenRectangles")!.GetValue(outlineData)!;
                    var outlineRect = rectangles.Values.Cast<Rect>().First();
                    var outlinePoint = new Point(outlineRect.X + outlineRect.Width / 2,
                        outlineRect.Y + outlineRect.Height / 2);
                    var click = typeof(TextView).GetMethod("HandleOutlineClick", BindingFlags.Instance | BindingFlags.NonPublic);
                    Assert.IsNotNull(click);
                    Assert.AreEqual(true, click.Invoke(textView, new object[] { outlinePoint }));

                    Assert.IsFalse(state[textView.TextModel.UniqueId]!.Contains(root));
                    var expanders = Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(textView))
                        .Select(i => VisualTreeHelper.GetChild(textView, i))
                        .OfType<System.Windows.Controls.Primitives.ButtonBase>();
                    Assert.IsFalse(expanders.Any());
                }
                finally { window.Close(); }
            });
        }

        [TestMethod]
        public void LostMouseCaptureCancelsPressedOutline()
        {
            RunOnSta(() =>
            {
                var textView = new TextView();
                var field = typeof(TextView).GetField("_pressedOutlineIndex", BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.IsNotNull(field);
                field.SetValue(textView, 1);
                var lostCapture = typeof(TextView).GetMethod("OnLostMouseCapture", BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.IsNotNull(lostCapture);

                lostCapture.Invoke(textView, new object[] { new MouseEventArgs(Mouse.PrimaryDevice, 0) });

                Assert.IsNull(field.GetValue(textView));
            });
        }

        [TestMethod]
        public void ArrangeDoesNotMaterializeFoldLinesOutsideClippingRect()
        {
            RunOnSta(() =>
            {
                var json = string.Join("\n", Enumerable.Range(0, 500)
                    .Select(i => $"{{\"k{i}\":{{\"a\":{i}}}}}"));
                var state = new TextViewSharedFoldingState();
                var textView = CreateTextView(state, json);
                var container = new Grid();
                container.Children.Add(textView);
                ClippingRectProviderBehavior.SetClippingRectProvider(textView, container);
                container.Measure(new Size(200, 40));
                container.Arrange(new Rect(0, 0, 200, 40));

                var field = typeof(TextView).GetField("_textLines", BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.IsNotNull(field);
                var lines = (GlyphLine?[])field.GetValue(textView)!;
                for (var i = 20; i < lines.Length; i++)
                    lines[i] = null;

                textView.InvalidateArrange();
                textView.Arrange(new Rect(0, 0, 200, 40));

                Assert.IsNull(lines[100]);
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
        public void InfiniteMeasureIsRebuiltForFiniteColumnWidth()
        {
            RunOnSta(() =>
            {
                var view = new TextView { TextModel = new TextModel(9, new string('W', 8192)) };
                view.Measure(Infinite);
                view.Arrange(new Rect(view.DesiredSize));
                var content = (TextControl)VisualTreeHelper.GetChild(view, 0);
                var original = content.TextLines![0].glyphLine;

                view.Measure(new Size(200, double.PositiveInfinity));

                Assert.AreNotSame(original, content.TextLines![0].glyphLine);
                Assert.IsLessThan(original.Size.Width, content.TextLines![0].glyphLine.Size.Width);
            });
        }

        [TestMethod]
        public void LargeWidthReductionRebuildsGlyphLines()
        {
            RunOnSta(() =>
            {
                var view = new TextView { TextModel = new TextModel(9, new string('W', 8192)) };
                view.Measure(new Size(4000, double.PositiveInfinity));
                view.Arrange(new Rect(view.DesiredSize));
                var content = (TextControl)VisualTreeHelper.GetChild(view, 0);
                var original = content.TextLines![0].glyphLine;

                view.Measure(new Size(200, double.PositiveInfinity));

                Assert.AreNotSame(original, content.TextLines![0].glyphLine);
                Assert.IsLessThan(original.Size.Width, content.TextLines![0].glyphLine.Size.Width);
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
            Exception? error = null;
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
