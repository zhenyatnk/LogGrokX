using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LogGrokX.Controls;
using LogGrokX.Controls.ListControls;
using LogGrokX.Controls.TextRender;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static LogGrokX.Controls.TextRender.ClippingRectProviderBehavior;

namespace LogGrokX.Tests;

[TestClass]
[DoNotParallelize]
public sealed class ClippingRectTests
{
    [TestMethod]
    [DataRow(640)]
    [DataRow(500)]
    public void FirstWheelStepAfterShrinkingTheWindowRedrawsRecycledRows(int height)
    {
        const int lines = 300;
        MainWindowTests.RunWithDocument(MainWindowTests.WriteLog(lines), lines, (_, list, panel) =>
        {
            var window = Window.GetWindow(list);
            window.Height = 900;
            WpfTest.Flush();
            window.MinHeight = height;
            window.Height = height;
            WpfTest.Flush();
            var hidden = panel.GetVisualChildren<LogListViewItem>().Where(row => !row.IsVisible).ToArray();

            panel.MouseWheelDown();
            WpfTest.Flush();

            var reused = hidden.Where(row => row.IsVisible &&
                row.TranslatePoint(new Point(0, row.ActualHeight), panel).Y <= panel.ActualHeight).ToArray();
            Assert.IsNotEmpty(reused);
            foreach (var row in reused)
                Assert.IsTrue(row.GetVisualChildren<TextControl>().Any(text =>
                    !VisualTreeHelper.GetContentBounds(text).IsEmpty), $"Row {((LineViewModel)row.Content).Index} is blank.");
        });
    }

    [TestMethod]
    public void ScrollingAndRecyclingPublishOnlyChangedVisibleBounds() => WpfTest.Run(() =>
    {
        var viewport = CreateViewport();
        var row = new Canvas { Width = 400, Height = 300 };
        var cell = new ClipObserver { Width = 300, Height = 200 };
        row.Children.Add(cell);
        viewport.Children.Add(row);
        Canvas.SetLeft(cell, 10);
        Canvas.SetTop(cell, 5);
        var window = WpfTest.Host(viewport);
        try
        {
            Assert.AreEqual(new Rect(0, 0, 150, 85), cell.LastClip);
            var changes = cell.Changes;
            viewport.InvalidateArrange();
            window.UpdateLayout();
            Assert.AreEqual(changes, cell.Changes);

            Canvas.SetLeft(row, -45);
            Canvas.SetTop(row, -30);
            window.UpdateLayout();
            Assert.AreEqual(new Rect(35, 25, 160, 90), cell.LastClip);
            Assert.AreEqual(cell.LastClip, GetClippingRect(cell));

            row.Visibility = Visibility.Collapsed;
            window.UpdateLayout();
            changes = cell.Changes;
            Canvas.SetLeft(row, -70);
            Canvas.SetTop(row, -50);
            viewport.Width = 100;
            cell.Width = 120;
            window.UpdateLayout();
            Assert.AreEqual(changes, cell.Changes);

            row.Visibility = Visibility.Visible;
            window.UpdateLayout();
            Assert.AreEqual(new Rect(60, 45, 60, 90), cell.LastClip);
            Canvas.SetTop(row, 200);
            window.UpdateLayout();
            Assert.IsTrue(cell.LastClip.IsEmpty);
        }
        finally
        {
            window.Close();
        }
    });

    [TestMethod]
    public void TextAndGuidesUseCurrentProviderBeforeFirstLayoutUpdateAndAfterReparenting() => WpfTest.Run(() =>
    {
        var first = CreateViewport();
        var second = CreateViewport();
        second.Height = 40;
        var text = new TextView { Width = 300, Height = 200 };
        var guides = new GuideLinesControl { Width = 10, Height = 200 };
        var row = new Canvas { Width = 300, Height = 200 };
        row.Children.Add(text);
        row.Children.Add(guides);
        first.Children.Add(row);
        Layout(first);
        Assert.AreEqual(new Rect(0, 0, 160, 90), text.GetClippingRect());
        Assert.AreEqual(new Rect(0, 0, 10, 90), GetClippingRect(guides));

        first.Children.Remove(row);
        Assert.IsNull(text.GetClippingRect());
        Assert.IsNull(GetClippingRect(guides));
        Canvas.SetTop(row, -25);
        second.Children.Add(row);
        Layout(second);
        Assert.AreEqual(new Rect(0, 25, 160, 40), text.GetClippingRect());
        Assert.AreEqual(new Rect(0, 25, 10, 40), GetClippingRect(guides));

        static void Layout(Canvas canvas)
        {
            canvas.Measure(new Size(canvas.Width, canvas.Height));
            canvas.Arrange(new Rect(canvas.DesiredSize));
        }
    });

    [TestMethod]
    public void NestedTransformsUseTheEntireViewportInLocalCoordinates() => WpfTest.Run(() =>
    {
        var viewport = CreateViewport();
        var row = new Canvas { Width = 400, Height = 300 };
        var cell = new ClipObserver { Width = 400, Height = 300 };
        row.Children.Add(cell);
        viewport.Children.Add(row);
        var window = WpfTest.Host(viewport);
        try
        {
            row.RenderTransform = new ScaleTransform(1.25, 1.5);
            window.UpdateLayout();
            Assert.AreEqual(new Rect(0, 0, 128, 60), cell.LastClip);

            row.RenderTransform = new MatrixTransform(-1, 0, 0, 1, 200, -30);
            window.UpdateLayout();
            Assert.AreEqual(new Rect(40, 30, 160, 90), cell.LastClip);

            row.RenderTransform = new MatrixTransform(1, 1, -1, 1, 0, -160);
            window.UpdateLayout();
            Assert.AreEqual(new Rect(80, 0, 125, 125), cell.LastClip);

            row.RenderTransform = new ScaleTransform(0, 1);
            window.UpdateLayout();
            Assert.IsTrue(cell.LastClip.IsEmpty);
        }
        finally
        {
            window.Close();
        }
    });

    private static Canvas CreateViewport()
    {
        var viewport = new Canvas { Width = 160, Height = 90 };
        SetClippingRectProvider(viewport, viewport);
        return viewport;
    }

    private sealed class ClipObserver : FrameworkElement, IClippingRectChangesAware
    {
        public int Changes { get; private set; }
        public Rect LastClip { get; private set; } = Rect.Empty;

        public void OnChildRectChanged(Rect rect)
        {
            Changes++;
            LastClip = rect;
        }
    }
}
