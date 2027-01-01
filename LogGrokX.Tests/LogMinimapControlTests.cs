using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LogGrokX.Controls;
using LogGrokX.Data;
using LogGrokX.Localization;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Tests;

[TestClass]
public class LogMinimapControlTests
{
    private const double CoordinateTolerance = 0.1;

    [STATestMethod]
    public void TimestampRangeUsesLinePositionsOnAnUnevenTimeline()
    {
        var index = new TimeIndex();
        var start = new DateTime(2026, 4, 9, 23, 58, 0);
        foreach (var seconds in new[] { 0, 1, 120, 600 })
            index.Add(start.AddSeconds(seconds).Ticks);

        var minimap = new RenderableMinimap
        {
            ItemCount = 4,
            TimeIndex = index,
            Minimum = index.MinTicks,
            Maximum = index.MaxTicks,
            LowerValue = index.GetTicksAt(1),
            UpperValue = index.GetTicksAt(2),
            IsRangeEnabled = true,
            MinText = "Start",
            MaxText = "End",
            DurationText = "Range"
        };
        minimap.Layout(200);

        var drawing = minimap.Render();
        AssertHandlePositions(minimap, drawing, 1, 3);
        var dayBoundary = drawing.Children.OfType<GeometryDrawing>().Single(item =>
            item.Brush == minimap.DayBoundaryBrush && item.Geometry is RectangleGeometry).Geometry.Bounds;
        Assert.AreEqual(LinePosition(minimap, 2), dayBoundary.Left + dayBoundary.Width / 2, CoordinateTolerance);

        Assert.IsTrue(minimap.HandlePointerDown(150, 1, false));
        minimap.HandlePointerMove(200, false);
        Assert.AreEqual((double)index.GetTicksAt(2), minimap.UpperValue);
        AssertHandlePositions(minimap, minimap.Render(), 1, 4);
        Assert.IsTrue(minimap.CommitDrag());
        Assert.AreEqual((double)index.MaxTicks, minimap.UpperValue);

        Assert.IsTrue(minimap.HandlePointerDown(50, 1, false));
        minimap.HandlePointerMove(110, false);
        Assert.IsTrue(minimap.CommitDrag());
        Assert.AreEqual((double)index.GetTicksAt(2), minimap.LowerValue);
    }

    [STATestMethod]
    public void HandlesClampAndCtrlDragMovesTheRangeAsAUnit()
    {
        var minimap = CreateLineMinimap();
        minimap.HandlePointerMove(21, false);
        Assert.AreSame(Cursors.SizeWE, minimap.Cursor);
        minimap.HandlePointerMove(35, true);
        Assert.AreSame(Cursors.SizeAll, minimap.Cursor);
        minimap.HandlePointerMove(95, false);
        Assert.AreSame(Cursors.Arrow, minimap.Cursor);

        Assert.IsTrue(minimap.HandlePointerDown(20, 1, false));
        minimap.HandlePointerMove(95, false);
        Assert.AreEqual(2.0, minimap.LowerValue);
        AssertHandlePositions(minimap, minimap.Render(), 4, 5);
        Assert.IsTrue(minimap.CommitDrag());
        Assert.AreEqual(4.0, minimap.LowerValue);

        Assert.IsTrue(minimap.HandlePointerDown(50, 1, false));
        minimap.HandlePointerMove(-10, false);
        Assert.IsTrue(minimap.CommitDrag());
        Assert.AreEqual(5.0, minimap.UpperValue);

        minimap.LowerValue = 2;
        Assert.IsTrue(minimap.HandlePointerDown(35, 1, true));
        minimap.HandlePointerMove(135, true);
        Assert.IsTrue(minimap.CommitDrag());
        Assert.AreEqual((7.0, 10.0), (minimap.LowerValue, minimap.UpperValue));

        Assert.IsTrue(minimap.HandlePointerDown(85, 1, true));
        minimap.HandlePointerMove(-50, true);
        Assert.IsTrue(minimap.CommitDrag());
        Assert.AreEqual((0.0, 3.0), (minimap.LowerValue, minimap.UpperValue));

        Assert.IsFalse(minimap.HandlePointerDown(50, 2, false));
        Assert.AreEqual((0.0, 10.0), (minimap.LowerValue, minimap.UpperValue));
        Assert.IsFalse(minimap.CommitDrag());
    }

    [STATestMethod]
    public void HoverShowsTimestampOrOneBasedLineAndClearsOnMouseLeave()
    {
        var index = new TimeIndex();
        index.Add(new DateTime(2026, 4, 9, 12, 34, 56, 789).Ticks);
        var minimap = CreateLineMinimap();
        minimap.TimeIndex = index;
        minimap.UseLineNumbers = false;
        Assert.AreEqual("2026-04-09 12:34:56.789", minimap.GetHoverText(8));
        Assert.AreEqual("2026-04-09 12:34:56.789", minimap.GetHoverText(-1));

        minimap.TimeIndex = new TimeIndex();
        Assert.AreEqual(Strings.Format("LineNumber", 9), minimap.GetHoverText(8));
        minimap.TimeIndex = index;
        minimap.UseLineNumbers = true;
        Assert.AreEqual(Strings.Format("LineNumber", 3), minimap.GetHoverText(2));

        var withoutHover = minimap.Render().Children.Count;
        minimap.HandlePointerMove(99, false);
        Assert.IsGreaterThan(withoutHover, minimap.Render().Children.Count);
        minimap.Leave();
        Assert.AreEqual(withoutHover, minimap.Render().Children.Count);
    }

    [STATestMethod]
    public void ClickSnapsToAnExecutableNearbyMarkerOrNavigatesToTheLine()
    {
        var minimap = CreateLineMinimap();
        minimap.IsRangeEnabled = false;
        minimap.Markers = new object[] { "invalid", -1, 4, 10 };
        var navigated = -1;
        minimap.NavigateCommand = new DelegateCommand(value => navigated = (int)value);

        Assert.IsFalse(minimap.HandlePointerDown(36, 1, false));
        Assert.AreEqual(4, navigated);

        minimap.NavigateCommand = new DelegateCommand(value => navigated = (int)value!, value => (int)value! != 4);
        Assert.IsFalse(minimap.HandlePointerDown(36, 1, false));
        Assert.AreEqual(3, navigated);
        Assert.IsFalse(minimap.HandlePointerDown(100, 1, false));
        Assert.AreEqual(9, navigated);
        Assert.IsFalse(minimap.HandlePointerDown(-3, 1, false));
        Assert.AreEqual(0, navigated);

        Assert.AreSame(minimap, VisualTreeHelper.HitTest(minimap, new Point(50, 10))?.VisualHit);
        Assert.IsNull(VisualTreeHelper.HitTest(minimap, new Point(101, 10)));
    }

    [STATestMethod]
    public void DrawsBucketsAndLayersDistinctSelectedMatchesUnderTheCurrentMatch()
    {
        var minimap = new RenderableMinimap
        {
            ItemCount = 1000,
            UseLineNumbers = true,
            ScrollPosition = 800,
            MatchLine = 500,
            MatchLines = [-1, 250, 251, 500, 1000],
            Markers = new object[] { "ignored", -1, 100, 1000 },
            TimelineSegments = new object[] { "ignored", new TimelineSegment(-10, 200, "Blue"),
                new TimelineSegment(1001, 1002, "Blue") }
        };
        minimap.Layout(100);
        var previous = new ObservableCollection<bool> { true };
        minimap.MatchBuckets = previous;
        var buckets = new ObservableCollection<bool> { false, true, false, false };
        minimap.MatchBuckets = buckets;
        previous.Clear();

        var drawing = minimap.Render();
        var selected = drawing.Children.OfType<DrawingGroup>().Single(group => group.Opacity < 1);
        Assert.AreEqual(0.35, selected.Opacity);
        Assert.AreEqual(2, selected.Children.Count);
        Assert.AreEqual(24.0, ((GeometryDrawing)selected.Children[0]).Geometry.Bounds.Left);
        var current = drawing.Children.Skip(drawing.Children.IndexOf(selected) + 1).OfType<GeometryDrawing>().ToArray();
        Assert.AreEqual(2, current.Length);
        Assert.AreSame(minimap.MatchLineBrush, current[0].Brush);
        Assert.AreEqual(49.0, current[0].Geometry.Bounds.Left);

        var layers = drawing.Children.OfType<GeometryDrawing>().ToArray();
        Assert.AreEqual(new Rect(25, 0, 25, 30), layers.Single(item => item.Brush == minimap.MatchBrush).Geometry.Bounds);
        Assert.AreEqual(9.0, layers.Single(item => item.Brush == minimap.MarkerBrush).Geometry.Bounds.Left);
        Assert.AreEqual(79.0, layers.Single(item => item.Brush == minimap.ScrollIndicatorBrush).Geometry.Bounds.Left);
        Assert.IsTrue(layers.Any(item => item.Brush is SolidColorBrush brush && brush.Color == System.Windows.Media.Colors.Blue
            && item.Geometry.Bounds == new Rect(0, 0, 20, 30)));

        buckets.Clear();
        Assert.IsFalse(minimap.Render().Children.OfType<GeometryDrawing>().Any(item => item.Brush == minimap.MatchBrush));
    }

    [STATestMethod]
    public void ScrollingReusesOnlyTheSegmentLayerAndKeepsTheIndicatorLive()
    {
        var minimap = new RenderableMinimap
        {
            ItemCount = 100,
            TimelineSegments = new TimelineSegmentSnapshot([new(0, 40, "#660000FF"), new(40, 100, "#66FF0000")]),
            ScrollPosition = 12
        };
        minimap.Layout(100);
        var first = minimap.Render();
        var layer = SegmentLayer(first);
        var segments = layer.Drawing;
        Assert.AreEqual(2, segments.Children.Count);
        Assert.AreEqual(new Rect(0, 0, 40, 30), segments.Children[0].Bounds);
        Assert.AreEqual(new Rect(40, 0, 60, 30), segments.Children[1].Bounds);

        minimap.ScrollPosition = 70;
        var second = minimap.Render();
        Assert.AreSame(layer, SegmentLayer(second));
        Assert.AreEqual(11.0, IndicatorLeft(first));
        Assert.AreEqual(69.0, IndicatorLeft(second));

        double IndicatorLeft(DrawingGroup group) => group.Children.OfType<GeometryDrawing>()
            .Single(item => item.Brush == minimap.ScrollIndicatorBrush).Bounds.Left;
    }

    [STATestMethod]
    public void SegmentDrawingFollowsGeometryTotalAndSourceColors()
    {
        var minimap = new RenderableMinimap
        {
            ItemCount = 10,
            TimelineSegments = new TimelineSegmentSnapshot([new(-1, 5, "Blue")])
        };
        minimap.Layout(100);
        Assert.AreEqual(new Rect(0, 0, 50, 30), Segment().Bounds);
        minimap.Layout(200);
        Assert.AreEqual(new Rect(0, 0, 100, 30), Segment().Bounds);
        minimap.Layout(200, 21);
        Assert.AreEqual(new Rect(0, 0, 100, 21), Segment().Bounds);
        minimap.ItemCount = 20;
        Assert.AreEqual(new Rect(0, 0, 50, 21), Segment().Bounds);

        minimap.TimelineSegments = new TimelineSegmentSnapshot([new(0, 5, "Red")]);
        Assert.AreEqual(System.Windows.Media.Colors.Red, ((SolidColorBrush)Segment().Brush).Color);
        minimap.TimelineSegments = null;
        Assert.IsFalse(minimap.Render().Children.OfType<GeometryDrawing>().Any(item => item.Brush is VisualBrush));

        GeometryDrawing Segment() => (GeometryDrawing)SegmentLayer(minimap.Render()).Drawing.Children.Single();
    }

    private static DrawingVisual SegmentLayer(DrawingGroup drawing) =>
        (DrawingVisual)drawing.Children.OfType<GeometryDrawing>().Select(item => item.Brush)
            .OfType<VisualBrush>().Single().Visual;

    [STATestMethod]
    [DataRow(96)]
    [DataRow(120)]
    [DataRow(144)]
    [DataRow(168)]
    [DataRow(192)]
    public void CachedLayerPreservesTranslucentOverlapsAndGaps(int dpi)
    {
        TimelineSegment[] segments = [new(5, 6, "#665588FF"), new(6, 8, "#66FF0000"),
            new(8, 201, "#6600FF00"), new(780, 999, "#66FF0000"), new(999, 1000, "#660000FF")];
        var minimap = new RenderableMinimap { ItemCount = 1000, ScrollPosition = 555, TimelineSegments = segments };
        minimap.Layout(100);
        var direct = Pixels();
        Assert.IsTrue(direct.Any(pixel => pixel != 0));
        minimap.TimelineSegments = new TimelineSegmentSnapshot([.. segments]);
        CollectionAssert.AreEqual(direct, Pixels());

        byte[] Pixels()
        {
            var visual = new DrawingVisual();
            using (var context = visual.RenderOpen())
                context.DrawDrawing(minimap.Render());
            var bitmap = new RenderTargetBitmap(102 * dpi / 96, 30 * dpi / 96, dpi, dpi, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
            bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
            return pixels;
        }
    }

    [STATestMethod]
    public void MutableTimelineSourceIsReadAgainOnRender()
    {
        var segments = new ObservableCollection<TimelineSegment> { new(0, 1, "Blue") };
        var minimap = new RenderableMinimap { ItemCount = 10, TimelineSegments = segments };
        minimap.Layout(100);
        Assert.AreEqual(10.0, SegmentWidth());
        segments[0] = new TimelineSegment(0, 5, "Blue");
        Assert.AreEqual(50.0, SegmentWidth());

        double SegmentWidth() => minimap.Render().Children.OfType<GeometryDrawing>()
            .Single(item => item.Brush == ColorBrushConverter.GetBrush("Blue")).Bounds.Width;
    }

    [STATestMethod]
    public void DenseMarksAreClippedToTheLogAndOnlyOpaqueMarksAreCombined()
    {
        var minimap = new RenderableMinimap { ItemCount = 10, MarkerBrush = Brushes.Goldenrod };
        minimap.Markers = Selection.SelectionSnapshot.FromRanges([(1, 3), (8, 12), (15, 16)]);
        minimap.Layout(10);

        var opaque = minimap.Render().Children.OfType<DrawingGroup>().Single();
        CollectionAssert.AreEqual(new[] { new Rect(0, 0, 4, 30), new Rect(7, 0, 3, 30) },
            opaque.Children.Select(mark => mark.Bounds).ToArray());

        minimap.MarkerBrush = new SolidColorBrush(Color.FromArgb(128, 200, 80, 0));
        var translucent = minimap.Render().Children.OfType<DrawingGroup>().Single();
        CollectionAssert.AreEqual(new[] { 0.0, 1.0, 2.0, 7.0, 8.0 },
            translucent.Children.Select(mark => mark.Bounds.Left).ToArray());
    }

    private static RenderableMinimap CreateLineMinimap()
    {
        var minimap = new RenderableMinimap
        {
            ItemCount = 10,
            UseLineNumbers = true,
            Minimum = 0,
            Maximum = 10,
            LowerValue = 2,
            UpperValue = 5,
            IsRangeEnabled = true
        };
        minimap.Layout(100);
        return minimap;
    }

    private static void AssertHandlePositions(LogMinimapControl minimap, DrawingGroup drawing, params int[] lines)
    {
        var handles = drawing.Children.OfType<GeometryDrawing>().Where(item => item.Brush == minimap.HandleBrush)
            .Select(item => item.Geometry.Bounds).ToArray();
        Assert.AreEqual(lines.Length, handles.Length);
        for (var i = 0; i < lines.Length; i++)
        {
            var halfWidth = handles[i].Width / 2;
            var expected = Math.Clamp(LinePosition(minimap, lines[i]), halfWidth, minimap.ActualWidth - halfWidth);
            Assert.AreEqual(expected, handles[i].Left + halfWidth, CoordinateTolerance);
        }
    }

    private static double LinePosition(LogMinimapControl minimap, int line) =>
        minimap.ActualWidth * line / minimap.ItemCount;

    private sealed class RenderableMinimap : LogMinimapControl
    {
        public void Layout(double width, double height = 30)
        {
            var size = new Size(width, height);
            Measure(size);
            Arrange(new Rect(size));
        }

        public DrawingGroup Render()
        {
            var drawing = new DrawingGroup();
            using (var context = drawing.Open())
                OnRender(context);
            return drawing;
        }

        public void Leave() => OnMouseLeave(new MouseEventArgs(Mouse.PrimaryDevice, 0));
    }
}
