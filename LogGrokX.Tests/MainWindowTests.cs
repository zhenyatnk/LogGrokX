#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AvalonDock.Layout;
using LogGrokX.Controls.ListControls;
using LogGrokX.Controls.TextRender;
using LogGrokX.Data;
using LogGrokX.Platform;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using LogListView = LogGrokX.Controls.ListControls.ListView;
using LogPanel = LogGrokX.Controls.ListControls.VirtualizingStackPanel.VirtualizingStackPanel;

namespace LogGrokX.Tests;

[TestClass]
[DoNotParallelize]
public sealed class MainWindowTests
{
    private const string Format =
        @"^(?<Time>\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\.\d{3}) (?<Level>\S+) (?<Thread>\S+) (?<Component>\S+) (?<Message>.*)";

    [TestMethod]
    public void WindowSavesItsLayoutAndPlacement() => WpfTest.RunWithApplication(application =>
    {
        using var app = new TestServices.TestApp();
        var files = app.Resolve<MainWindowFiles>();
        var window = Show(application, app);

        window.Close();

        StringAssert.Contains(File.ReadAllText(files.Layout), Constants.MarkedLinesContentId);
        StringAssert.Contains(File.ReadAllText(files.Placement), "Width");
    });

    [TestMethod]
    public void WindowRestoresSavedSizeAndLayout() => WpfTest.RunWithApplication(application =>
    {
        using var app = new TestServices.TestApp();
        var files = app.Resolve<MainWindowFiles>();
        File.WriteAllText(files.Placement, """{"Left":-90000,"Top":-90000,"Width":1030,"Height":700,"State":0}""");
        File.WriteAllText(files.Layout, Constants.DefaultAvalonDockLayout.Replace("DockWidth=\"300\"", "DockWidth=\"345\""));

        var window = Show(application, app);

        // Windows limits a window to the size of the screen, which is 1024x768 in CI.
        Assert.AreEqual(1030, window.Width);
        Assert.AreEqual(700, window.Height);
        Assert.AreEqual(-20000, window.Left, "A position outside of all screens must be ignored.");
        Assert.AreEqual(345, window.DockingManager.Layout.Descendents().OfType<LayoutAnchorablePane>().First().DockWidth.Value);
    });

    [TestMethod]
    public void DamagedPlacementIsIgnored() => WpfTest.RunWithApplication(application =>
    {
        using var app = new TestServices.TestApp();
        File.WriteAllText(app.Resolve<MainWindowFiles>().Placement, "{ broken");

        Assert.IsTrue(Show(application, app).IsLoaded);
    });

    [TestMethod]
    public void ControlWheelChangesTheTextSize() => WpfTest.RunWithApplication(application =>
    {
        using var app = new TestServices.TestApp();
        var window = Show(application, app);
        var zoom = app.Resolve<TextZoomService>();
        var initial = zoom.FontSize;

        Wheel(120, ModifierKeys.None);
        Assert.AreEqual(initial, zoom.FontSize);
        Wheel(120, ModifierKeys.Control);
        Assert.IsTrue(zoom.FontSize > initial);
        Wheel(-120, ModifierKeys.Control);
        Assert.AreEqual(initial, zoom.FontSize);

        void Wheel(int delta, ModifierKeys modifiers)
        {
            using var _ = WpfTest.HoldKeys(modifiers);
            window.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, delta) { RoutedEvent = UIElement.PreviewMouseWheelEvent });
        }
    });

    [TestMethod]
    public void EscapeCancelsTheActiveBulkOperation() => WpfTest.RunWithApplication(application =>
    {
        using var app = new TestServices.TestApp();
        var window = Show(application, app);
        Assert.IsFalse(WpfTest.PressKey(window, Key.Escape).Handled);
        var token = app.Main.BulkOperations.Begin("Test", 10, window);

        Assert.IsTrue(WpfTest.PressKey(window, Key.Escape).Handled);

        Assert.IsTrue(token.IsCancellationRequested);
    });

    [TestMethod]
    public void MergedDocumentFollowsTheMergedViewSetting() => WpfTest.RunWithApplication(application =>
    {
        using var app = CreateApp();
        var window = Show(application, app);
        app.Main.AddDocument(WriteLog(20));
        app.Main.AddDocument(WriteLog(30));

        app.Main.IsMergedView = true;
        WpfTest.Flush();
        WpfTest.PumpUntil(() => app.Main.MergedViewModel.Lines.Count == 50);
        var merged = window.DockingManager.Layout.Descendents().OfType<LayoutDocument>()
            .Single(document => document.ContentId == Constants.MergedViewContentId);
        Assert.IsTrue(app.Main.IsMergedViewActive);

        window.DockingManager.Layout.Descendents().OfType<LayoutDocument>().First(document => document != merged).IsActive = true;
        WpfTest.Flush();
        Assert.IsFalse(app.Main.IsMergedViewActive);

        app.Main.IsMergedView = false;
        WpfTest.Flush();
        Assert.IsFalse(window.DockingManager.Layout.Descendents().Contains(merged));
    });

    [TestMethod]
    public void SelectingAProfileInTheTitleBarAppliesIt() => WpfTest.RunWithApplication(application =>
    {
        using var app = CreateApp();
        var window = Show(application, app);
        app.Main.AddDocument(WriteLog(5));
        var other = app.Main.Profiles.Single(profile => profile.Name == "Plain");

        window.ProfileSelector.SelectedItem = other;

        Assert.AreSame(other, app.Main.SelectedProfile);
        Assert.AreEqual(1, app.Main.Documents.Count);
    });

    [TestMethod]
    public void KeyboardMovesAndExtendsTheSelection() => RunWithDocument(300, (_, list, panel) =>
    {
        panel.NavigateTo(5);
        Press(Key.Down, ModifierKeys.None, 6, [6]);
        Press(Key.Up, ModifierKeys.None, 5, [5]);
        Press(Key.Down, ModifierKeys.Shift, 6, [5, 6]);
        Press(Key.Down, ModifierKeys.Shift, 7, [5, 6, 7]);
        Press(Key.Up, ModifierKeys.Shift, 6, [5, 6]);
        Press(Key.Up, ModifierKeys.Shift, 5, [5]);
        Press(Key.Up, ModifierKeys.Shift, 4, [4, 5]);
        Press(Key.Down, ModifierKeys.Shift, 5, [5]);

        WpfTest.PressKey(list, Key.A, ModifierKeys.Control);
        Assert.AreEqual(300, panel.SelectedCount);

        void Press(Key key, ModifierKeys modifiers, int current, int[] selected)
        {
            WpfTest.PressKey(list, key, modifiers);
            Assert.AreEqual(current, panel.CurrentPosition, $"{modifiers}+{key}");
            CollectionAssert.AreEqual(selected, panel.SelectedIndices.ToArray(), $"{modifiers}+{key}");
        }
    });

    [TestMethod]
    public void KeyboardScrollsToTheEdgesOfTheDocument() => RunWithDocument(300, (_, list, panel) =>
    {
        panel.NavigateTo(0);
        WpfTest.PressKey(list, Key.Up);
        Assert.AreEqual(0, panel.CurrentPosition);
        for (var i = 1; i <= 60; i++)
        {
            WpfTest.PressKey(list, Key.Down);
            WpfTest.Flush();
            Assert.AreEqual(i, panel.CurrentPosition);
        }
        Assert.IsTrue(panel.VerticalOffset > 0, "The current row must stay visible.");

        var offset = panel.VerticalOffset;
        WpfTest.PressKey(list, Key.PageDown);
        WpfTest.Flush();
        Assert.IsTrue(panel.VerticalOffset > offset);
        offset = panel.VerticalOffset;
        WpfTest.PressKey(list, Key.PageUp);
        WpfTest.Flush();
        Assert.IsTrue(panel.VerticalOffset < offset);

        panel.NavigateTo(299, center: true);
        WpfTest.PressKey(list, Key.Down);
        Assert.AreEqual(299, panel.CurrentPosition);
        panel.NavigateTo(150, center: true);
        WpfTest.Flush();
        Assert.IsTrue(panel.VerticalOffset is > 100 and < 150, $"Offset {panel.VerticalOffset}");
    });

    [TestMethod]
    public void MouseSelectsRowsWithModifiers() => RunWithDocument(300, (_, list, panel) =>
    {
        ClickRow(3, ModifierKeys.None);
        CollectionAssert.AreEqual(new[] { 3 }, panel.SelectedIndices.ToArray());
        ClickRow(6, ModifierKeys.Shift);
        CollectionAssert.AreEqual(new[] { 3, 4, 5, 6 }, panel.SelectedIndices.ToArray());
        ClickRow(5, ModifierKeys.Control);
        CollectionAssert.AreEqual(new[] { 3, 4, 6 }, panel.SelectedIndices.ToArray());
        ClickRow(8, ModifierKeys.Control);
        CollectionAssert.AreEqual(new[] { 3, 4, 6, 8 }, panel.SelectedIndices.ToArray());
        ClickRow(4, ModifierKeys.None, MouseButton.Right);
        CollectionAssert.AreEqual(new[] { 3, 4, 6, 8 }, panel.SelectedIndices.ToArray(),
            "A right click on a selected row keeps the selection for the context menu.");

        void ClickRow(int index, ModifierKeys modifiers, MouseButton button = MouseButton.Left)
        {
            var row = WpfTest.Find<LogListViewItem>(panel, item => ((LineViewModel)item.Content).Index == index);
            WpfTest.PlaceCursor(row, new Point(row.ActualWidth / 2, row.ActualHeight / 2));
            using var _ = WpfTest.HoldKeys(modifiers);
            WpfTest.PressMouse(row, UIElement.PreviewMouseDownEvent, button);
            WpfTest.PressMouse(row, UIElement.MouseDownEvent, button);
            WpfTest.PressMouse(row, UIElement.PreviewMouseUpEvent, button);
            WpfTest.PressMouse(row, UIElement.MouseUpEvent, button);
        }
    });

    [TestMethod]
    public void MouseSelectsTextInACell() => RunWithDocument(20, (_, _, panel) =>
    {
        var view = WpfTest.Find<TextView>(panel, text => text.DataContext is LinePartViewModel part && part.OriginalText.StartsWith("message 2", StringComparison.Ordinal));
        var text = WpfTest.Find<TextControl>(view);

        WpfTest.PlaceCursor(text, new Point(20, 5));
        WpfTest.MoveMouse(text, Mouse.MouseEnterEvent);
        WpfTest.PressMouse(text, Mouse.MouseDownEvent, clickCount: 2);
        Assert.AreEqual("message", view.SelectedText);

        WpfTest.PlaceCursor(text, new Point(0, 5));
        WpfTest.PressMouse(text, Mouse.MouseDownEvent);
        WpfTest.PlaceCursor(text, new Point(text.ActualWidth, 5));
        WpfTest.MoveMouse(text, Mouse.MouseMoveEvent);
        WpfTest.PressMouse(text, Mouse.MouseUpEvent);
        StringAssert.StartsWith(view.SelectedText, "message 2");
        WpfTest.MoveMouse(text, Mouse.MouseLeaveEvent);
    });

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void JumpCancelsTextSelectionInReusedCell(bool dragBeforeJump) => RunWithDocument(512, (_, _, panel) =>
    {
        var view = WpfTest.Find<TextView>(panel, cell => cell.DataContext is LinePartViewModel part &&
            part.OriginalText.StartsWith("message 2 ", StringComparison.Ordinal));
        var text = WpfTest.Find<TextControl>(view);
        var original = view.TextModel;
        WpfTest.PlaceCursor(text, new Point(20, 5));
        WpfTest.MoveMouse(text, Mouse.MouseEnterEvent);
        if (!dragBeforeJump)
        {
            WpfTest.PressMouse(text, Mouse.MouseDownEvent, clickCount: 2);
            WpfTest.PressMouse(text, Mouse.MouseUpEvent);
            Assert.AreEqual("message", view.SelectedText);
        }

        WpfTest.PlaceCursor(text, new Point(0, 5));
        WpfTest.PressMouse(text, Mouse.MouseDownEvent);
        if (dragBeforeJump)
        {
            WpfTest.PlaceCursor(text, new Point(60, 5));
            WpfTest.MoveMouse(text, Mouse.MouseMoveEvent, () =>
            {
                Assert.IsTrue(text.IsMouseCaptured);
                Assert.IsNotNull(text.TextLines![0].glyphLine.Selection);
                Jump();
            });
        }
        else
            Jump();

        Assert.AreEqual(300, panel.FirstVisibleIndex);
        Assert.AreSame(view, WpfTest.Find<TextView>(panel, cell => cell.DataContext is LinePartViewModel part &&
            part.OriginalText.StartsWith("message 302 ", StringComparison.Ordinal)));
        Assert.IsTrue(text.IsVisible);
        Assert.AreNotSame(original, view.TextModel);
        Assert.IsFalse(text.IsMouseCaptured);
        Assert.AreEqual(string.Empty, view.SelectedText);

        WpfTest.PlaceCursor(text, new Point(text.ActualWidth, 5));
        WpfTest.MoveMouse(text, Mouse.MouseMoveEvent);
        Assert.IsFalse(text.IsMouseCaptured);
        Assert.IsNull(text.TextLines![0].glyphLine.Selection);
        WpfTest.PressMouse(text, Mouse.MouseUpEvent);
        Assert.AreEqual(string.Empty, view.SelectedText);
        WpfTest.MoveMouse(text, Mouse.MouseLeaveEvent);

        void Jump()
        {
            panel.SetVerticalOffset(300);
            Window.GetWindow(panel).UpdateLayout();
        }
    });

    [TestMethod]
    public void AltClickAddsTheTermToTheSearch() => RunWithDocument(20, (app, _, panel) =>
    {
        var view = WpfTest.Find<TextView>(panel, text => text.DataContext is LinePartViewModel part && part.OriginalText.StartsWith("message 2", StringComparison.Ordinal));
        var text = WpfTest.Find<TextControl>(view);
        WpfTest.PlaceCursor(text, new Point(20, 5));
        WpfTest.MoveMouse(text, Mouse.MouseEnterEvent);
        using (WpfTest.HoldKeys(ModifierKeys.Alt))
        {
            WpfTest.MoveMouse(text, Mouse.MouseMoveEvent);
            Assert.IsNotNull(text.AltHoverBounds);
            WpfTest.PressMouse(text, Mouse.MouseDownEvent);
        }
        WpfTest.MoveMouse(text, Mouse.MouseLeaveEvent);

        Assert.IsNull(text.AltHoverBounds);
        Assert.AreEqual("message", app.Main.CurrentDocument!.SearchViewModel.TextToSearch);
    });

    internal static MainWindow Show(Application application, TestServices.TestApp app)
    {
        var window = app.Resolve<MainWindow>();
        application.MainWindow = window;
        return WpfTest.ShowOffscreen(window);
    }

    private static void RunWithDocument(int lines, Action<TestServices.TestApp, LogListView, LogPanel> action) =>
        RunWithDocument(WriteLog(lines), lines, action);

    internal static void RunWithDocument(string path, int lines, Action<TestServices.TestApp, LogListView, LogPanel> action) =>
        WpfTest.RunWithApplication(application =>
        {
            using var app = CreateApp();
            var window = Show(application, app);
            app.Main.AddDocument(path);
            WpfTest.PumpUntil(() => !app.Main.CurrentDocument!.LogViewModel.IsLoading &&
                                    app.Main.CurrentDocument.LogViewModel.Lines.Count >= lines);
            WpfTest.Flush();
            var list = WpfTest.Find<LogListView>(window);
            action(app, list, WpfTest.Find<LogPanel>(list));
        });

    internal static TestServices.TestApp CreateApp() => new(new ApplicationSettings(TestEnvironment.NewPath("appsettings.yaml"))
    {
        Profiles =
        [
            new ProfileSettings
            {
                Name = "Structured",
                InheritLegacySettings = false,
                LogFormats =
                [
                    new LogFormat
                    {
                        Regex = Format,
                        IndexedFields = ["Level", "Thread", "Component"],
                        TimeField = "Time",
                        TimeFormat = "yyyy-MM-dd HH:mm:ss.fff"
                    }
                ]
            },
            new ProfileSettings { Name = "Plain", InheritLegacySettings = false }
        ],
        SelectedProfile = "Structured"
    });

    internal static string WriteLog(int lines)
    {
        var path = TestEnvironment.NewPath("sample.log");
        var start = new DateTime(2026, 1, 2, 3, 4, 5);
        File.WriteAllLines(path, Enumerable.Range(0, lines).Select(i =>
            $"{start.AddSeconds(i):yyyy-MM-dd HH:mm:ss.fff} {(i % 3 == 0 ? "ERROR" : "INFO")} T{i % 4} Comp{i % 5} message {i} value={i * 7}"));
        return path;
    }
}
