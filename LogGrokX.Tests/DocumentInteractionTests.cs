#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using AvalonDock.Layout;
using LogGrokX.Controls;
using LogGrokX.Controls.ListControls;
using LogGrokX.Controls.TextRender;
using LogGrokX.MarkedLines;
using LogGrokX.MergedView;
using LogGrokX.Platform;
using LogGrokX.Search;
using LogGrokX.Theming;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using LogListView = LogGrokX.Controls.ListControls.ListView;
using LogPanel = LogGrokX.Controls.ListControls.VirtualizingStackPanel.VirtualizingStackPanel;

namespace LogGrokX.Tests;

[TestClass]
[DoNotParallelize]
public sealed class DocumentInteractionTests
{
    private const string Json = "{\"user\":{\"name\":\"admin\",\"roles\":[\"a\",\"b\"]},\"items\":[1,2,3]}";

    [TestMethod]
    public void ClickOnAnOutlineFoldsJson() => WithDocument(20, [Json], (app, _, panel) =>
    {
        var view = WpfTest.Find<TextView>(panel, text => text.DataContext is LinePartViewModel part && part.OriginalText.StartsWith('{'));
        var folded = view.ActualHeight;

        ClickFirstOutline();
        Assert.IsTrue(view.ActualHeight > folded * 2, $"Expanded height {view.ActualHeight}, folded {folded}");

        ClickFirstOutline();
        Assert.AreEqual(folded, view.ActualHeight);

        void ClickFirstOutline()
        {
            WpfTest.PlaceCursor(view, new Point(6, folded / 2));
            WpfTest.PressMouse(view, UIElement.MouseLeftButtonDownEvent);
            WpfTest.PressMouse(view, UIElement.MouseLeftButtonUpEvent);
            WpfTest.Flush();
        }
    });

    [TestMethod]
    public void DraggingSelectsTextAcrossLines() => WithDocument(300, [Json], (_, _, panel) =>
    {
        var view = WpfTest.Find<TextView>(panel, text => text.DataContext is LinePartViewModel part && part.OriginalText.StartsWith('{'));
        WpfTest.PlaceCursor(view, new Point(6, view.ActualHeight / 2));
        WpfTest.PressMouse(view, UIElement.MouseLeftButtonDownEvent);
        WpfTest.PressMouse(view, UIElement.MouseLeftButtonUpEvent);
        WpfTest.Flush();
        var text = WpfTest.Find<TextControl>(view);

        WpfTest.PlaceCursor(text, new Point(14, 4));
        WpfTest.PressMouse(text, Mouse.MouseDownEvent);
        WpfTest.PlaceCursor(text, new Point(60, text.ActualHeight - 4));
        WpfTest.MoveMouse(text, Mouse.MouseMoveEvent);
        WpfTest.Flush();
        WpfTest.PlaceCursor(text, new Point(60, text.ActualHeight - 4));
        WpfTest.PressMouse(text, Mouse.MouseUpEvent);
        WpfTest.Flush();
        StringAssert.Contains(view.SelectedText, "admin");
        StringAssert.Contains(view.SelectedText, "\r\n");

        WpfTest.MoveMouse(text, Mouse.MouseEnterEvent);
        text.UpdateAltHover(new Point(30, text.ActualHeight / 2), ModifierKeys.Alt);
        Assert.IsNotNull(text.AltHoverBounds);
        WpfTest.Flush();
        panel.LineDown();
        WpfTest.PumpUntil(() => text.AltHoverBounds == null);
        WpfTest.MoveMouse(text, Mouse.MouseLeaveEvent);
    });

    [TestMethod]
    public void SearchHighlightsAndNavigatesMatches() => WithDocument(300, [], (app, list, panel) =>
    {
        var document = app.Main.CurrentDocument!;
        var search = document.SearchViewModel;
        search.UseRegex = true;
        search.TextToSearch = "message .*value=7";
        WpfTest.PumpUntil(() => search.CurrentDocument is SearchDocumentViewModel { IsSearching: false } current && current.Lines.Count > 0);
        WpfTest.Flush();

        app.Main.FindNextCommand.Execute(null);
        app.Main.FindNextCommand.Execute(null);
        WpfTest.Flush();
        Assert.AreEqual(search.CurrentMatchLine, panel.CurrentPosition);
        Assert.IsFalse(string.IsNullOrEmpty(search.MatchCounterText));
        app.Main.FindPreviousCommand.Execute(null);
        search.FindNext(0);
        search.FindPrevious(0);
        WpfTest.Flush();

        var results = WpfTest.Find<LogListView>(Window.GetWindow(list), view => !ReferenceEquals(view, list));
        Assert.AreEqual(((SearchDocumentViewModel)search.CurrentDocument!).Lines.Count, results.Items.Count);
        WpfTest.PressKey(results, Key.Enter);

        app.Main.ClearSearchCommand.Execute(null);
        Assert.AreEqual(string.Empty, search.TextToSearch);
    });

    [TestMethod]
    public void LongDocumentIsNavigatedByPages() => WithDocument(6000, ["wide " + new string('w', 300)], (app, list, panel) =>
    {
        panel.NavigateTo(3000);
        WpfTest.Flush();
        Assert.AreEqual(3000, panel.CurrentPosition);
        panel.PageDown();
        WpfTest.Flush();
        var offset = panel.VerticalOffset;
        Assert.IsTrue(offset > 3000 - panel.ViewportHeight);
        panel.PageUp();
        panel.PageUp();
        WpfTest.Flush();
        Assert.IsTrue(panel.VerticalOffset < offset);

        WpfTest.PressKey(list, Key.A, ModifierKeys.Control);
        Assert.AreEqual(6001, panel.SelectedCount);

        panel.NavigateTo(0);
        WpfTest.PressKey(list, Key.Up, ModifierKeys.Shift);
        WpfTest.PressKey(list, Key.Down, ModifierKeys.Shift);
        Assert.AreEqual(2, panel.SelectedCount);
        panel.NavigateTo(6000);
        WpfTest.Flush();
        WpfTest.PressKey(list, Key.Down, ModifierKeys.Shift);
        Assert.AreEqual(6000, panel.CurrentPosition);
        Assert.IsTrue(panel.GetVisualChildren<LogListViewItem>().Any(row => ((LineViewModel)row.Content).Index == 6000));
    });

    [TestMethod]
    public void RowsAreGroupedByThread() => WithDocument(40, [], (app, _, panel) =>
    {
        app.Main.IsGroupByThread = true;
        panel.NavigateTo(4);
        WpfTest.Flush();
        Assert.IsTrue(app.Main.IsGroupByThread);

        var rows = panel.GetVisualChildren<LogListViewItem>().ToDictionary(row => ((LineViewModel)row.Content).Index);
        Assert.IsTrue(BaseLogListViewItem.GetIsGroupFirst(rows[1]));
        Assert.IsFalse(BaseLogListViewItem.GetIsGroupContinuation(rows[1]));
        Assert.IsTrue(BaseLogListViewItem.GetIsOtherThread(rows[5]), "T1 differs from T0 of the current line.");
        Assert.IsFalse(BaseLogListViewItem.GetIsOtherThread(rows[8]));

        app.Main.IsGroupByThread = false;
        WpfTest.Flush();
        Assert.IsFalse(BaseLogListViewItem.GetIsOtherThread(rows[5]));
    });

    [TestMethod]
    public void LongLinesScrollHorizontally() => WithDocument(300, [new string('x', 2000)], (app, _, panel) =>
    {
        app.Main.CurrentDocument!.NavigateTo(0);
        WpfTest.Flush();
        Assert.IsTrue(panel.ExtentWidth > panel.ViewportWidth);

        panel.LineRight();
        Assert.IsTrue(panel.HorizontalOffset > 0);
        panel.MouseWheelRight();
        panel.PageRight();
        var offset = panel.HorizontalOffset;
        panel.LineLeft();
        panel.MouseWheelLeft();
        panel.PageLeft();
        Assert.IsTrue(panel.HorizontalOffset < offset);
        panel.SetHorizontalOffset(0);
        WpfTest.Flush();

        using (WpfTest.SetMouseOver(WpfTest.Find<LogListViewItem>(panel)))
        {
            var message = new MSG { message = 0x020E, wParam = new IntPtr(120 << 16) };
            Assert.IsTrue(ComponentDispatcher.RaiseThreadMessage(ref message));
            Assert.IsTrue(panel.HorizontalOffset > 0);
        }

        panel.LineDown();
        panel.MouseWheelDown();
        WpfTest.Flush();
        Assert.IsTrue(panel.VerticalOffset > 0);
        panel.LineUp();
        panel.MouseWheelUp();
        panel.MouseWheelUp();
        WpfTest.Flush();
        Assert.AreEqual(0, panel.VerticalOffset);
    });

    [TestMethod]
    public void TimelineFollowsTheMouse() => WithDocument(300, [], (app, list, _) =>
    {
        var document = app.Main.CurrentDocument!.LogViewModel;
        var timeline = WpfTest.Find<LogMinimapControl>(Window.GetWindow(list));

        PressAt(0.5);
        WpfTest.Flush();
        Assert.IsTrue(document.CurrentOriginalLine is > 140 and < 160, $"Line {document.CurrentOriginalLine}");

        WpfTest.PlaceCursor(timeline, new Point(1, 5));
        WpfTest.PressMouse(timeline, UIElement.MouseLeftButtonDownEvent);
        WpfTest.PlaceCursor(timeline, new Point(timeline.ActualWidth / 3, 5));
        WpfTest.MoveMouse(timeline, Mouse.MouseMoveEvent);
        WpfTest.PressMouse(timeline, UIElement.MouseLeftButtonUpEvent);
        WpfTest.PumpUntil(() => document.Lines.Count < 300);

        document.ClearFiltersCommand.Execute(null);
        WpfTest.PumpUntil(() => document.Lines.Count == 300);

        void PressAt(double part)
        {
            WpfTest.PlaceCursor(timeline, new Point(timeline.ActualWidth * part, 5));
            WpfTest.PressMouse(timeline, UIElement.MouseLeftButtonDownEvent);
            WpfTest.PressMouse(timeline, UIElement.MouseLeftButtonUpEvent);
        }
    });

    [TestMethod]
    public void TimelineMarkersFollowExclusionsWithoutRemovingMarks() => WithDocument(6, [], (app, _, _) =>
    {
        var document = app.Main.CurrentDocument!;
        var view = document.LogViewModel;
        document.MarkedLines.SetRange(0, 5);
        view.SelectedItems = new[] { view.Lines[0] };
        view.ExcludeCommand.Execute(Array.IndexOf(view.MetaInformation.FieldNames, "Level"));
        WpfTest.PumpUntil(() => view.Lines.Count == 4);
        CollectionAssert.AreEqual(new[] { 1, 2, 4, 5 }, view.Markers.ToArray());

        view.ClearExclusionsCommand.Execute(null);
        WpfTest.PumpUntil(() => view.Lines.Count == 6);
        CollectionAssert.AreEqual(new[] { 0, 1, 2, 3, 4, 5 }, view.Markers.ToArray());
    });

    [TestMethod]
    public void MarkedAndExcludedLinesStayConsistent() => WithDocument(60, [Json], (app, _, _) =>
    {
        var document = app.Main.CurrentDocument!;
        var view = document.LogViewModel;
        foreach (var index in new[] { 0, 1, 2, 5 })
            ((LineViewModel)view.Lines[index]).IsMarked = true;
        var marked = app.Main.MarkedLinesViewModel;
        WpfTest.PumpUntil(() => marked.MarkedLines.Count == 4);
        WpfTest.Flush();
        CollectionAssert.AreEqual(new[] { 0, 1, 2, 5 }, document.MarkedLineViewModels.Select(line => line.number).ToArray());
        Assert.IsTrue(marked.MarkedLines.Cast<MarkedLineViewModel>().All(line => line.GetDisplayText(null).Length > 0));

        view.SelectedItems = new[] { view.Lines[2] };
        view.ExcludeCommand.Execute(Array.IndexOf(view.MetaInformation.FieldNames, "Level"));
        WpfTest.PumpUntil(() => view.Lines.Count < 61);
        WpfTest.Flush();
        marked.ItemActivatedCommand.Execute(marked.MarkedLines[3]);
        WpfTest.Flush();
        view.ClearFiltersCommand.Execute(null);
        WpfTest.PumpUntil(() => view.Lines.Count == 61);

        view.SelectedItems = new[] { view.Lines[2] };
        view.ExcludeAllButCommand.Execute(Array.IndexOf(view.MetaInformation.FieldNames, "Level"));
        WpfTest.PumpUntil(() => view.Lines.Count < 61);
        view.ClearExclusionsCommand.Execute(null);
        WpfTest.PumpUntil(() => view.Lines.Count == 61);
        view.NavigateToMarkerCommand.Execute(5);
        WpfTest.Flush();
        Assert.AreEqual(5, view.CurrentOriginalLine);
        marked.ClearDocumentMarksCommand.Execute(document);
        Assert.AreEqual(0, marked.MarkedLines.Count);
    });

    [TestMethod]
    public void DroppedFilesAndFoldersAreOpened() => WithDocument(5, [], (app, list, _) =>
    {
        var window = Window.GetWindow(list);
        var directory = Directory.CreateTempSubdirectory("LogGrokX-drop-");
        try
        {
            File.Copy(MainWindowTests.WriteLog(3), Path.Combine(directory.FullName, "nested.log"));
            var data = new DataObject();
            data.SetFileDropList([MainWindowTests.WriteLog(4), directory.FullName, Path.Combine(directory.FullName, "missing.log")]);
            Drop(data);
            WpfTest.Flush();
            Assert.AreEqual(3, app.Main.Documents.Count);
            Drop(new DataObject("text"));
            Assert.AreEqual(3, app.Main.Documents.Count);

            var layout = ((MainWindow)window).DockingManager.Layout.Descendents().OfType<LayoutDocument>()
                .First(document => document.Title?.Contains("nested", StringComparison.Ordinal) == true);
            layout.Close();
            WpfTest.Flush();
            Assert.AreEqual(2, app.Main.Documents.Count);
        }
        finally
        {
            directory.Delete(recursive: true);
        }

        void Drop(DataObject data)
        {
            var args = (DragEventArgs)Activator.CreateInstance(typeof(DragEventArgs), BindingFlags.Instance | BindingFlags.NonPublic, null,
                [data, DragDropKeyStates.None, DragDropEffects.Copy, window, new Point()], null)!;
            args.RoutedEvent = UIElement.DropEvent;
            window.RaiseEvent(args);
        }
    });

    [TestMethod]
    public void ThemeIsAppliedToOpenDocuments() => WithDocument(10, [Json], (app, _, _) =>
    {
        var theme = app.Resolve<UiThemeService>();
        theme.ApplySavedTheme(AccentColorKind.Green);
        var isDark = theme.IsDark;
        try
        {
            theme.Toggle();
            WpfTest.Flush();
            Assert.AreNotEqual(isDark, theme.IsDark);
        }
        finally
        {
            theme.Toggle();
            theme.ApplySavedTheme();
            WpfTest.Flush();
        }
        Assert.AreEqual(isDark, theme.IsDark);
    });

    [TestMethod]
    public void MergedViewNavigatesAndSearches() => WithDocument(30, [Json], (app, list, _) =>
    {
        var first = app.Main.CurrentDocument!;
        app.Main.AddDocument(MainWindowTests.WriteLog(2000));
        app.Main.IsMergedView = true;
        app.Main.IsGroupByThread = true;
        var merged = app.Main.MergedViewModel;
        WpfTest.PumpUntil(() => !merged.IsLoading && merged.Lines.Count == 2031);
        WpfTest.Flush();
        var window = Window.GetWindow(list);
        var mergedList = window.GetVisualChildren<LogListView>().Single(view => ReferenceEquals(view.DataContext, merged));

        Assert.IsTrue(merged.TryNavigateToDocumentLine(first, 20));
        WpfTest.Flush();
        var panel = WpfTest.Find<LogPanel>(mergedList);
        Assert.AreEqual(20, ((MergedLineViewModel)merged.Lines[panel.CurrentPosition]).Index);
        Assert.IsFalse(merged.TryNavigateToDocumentLine(first, 5000));

        app.Main.ActivateSearchCommand.Execute(null);
        merged.Search.TextToSearch = "message 1";
        WpfTest.PumpUntil(() => merged.Search.CurrentDocument is MergedSearchDocumentViewModel { IsSearching: false } current && current.Lines.Count > 1000);
        WpfTest.Flush();
        merged.Search.FindNext(0);
        merged.Search.FindPrevious(0);
        var results = (MergedSearchDocumentViewModel)merged.Search.CurrentDocument!;
        Assert.AreEqual("message 1 (" + results.Lines.Count + ")", results.Title);
        Assert.IsTrue(results.MatchBuckets.Length > 0);
        var target = -1;
        merged.NavigateToLineRequest.Navigate += (line, _) => target = line;
        results.ItemActivatedCommand.Execute(results.Lines[3]);
        Assert.AreEqual(((MergedLineViewModel)results.Lines[3]).MergedIndex, target);
        merged.NavigateToMarkerCommand.Execute(7);
        Assert.AreEqual(7, target);

        results.SearchPattern = new SearchPattern(string.Empty, false, false);
        Assert.AreEqual(0, results.Lines.Count);
        app.Main.ClearSearchCommand.Execute(null);
        StringAssert.Contains(((MergedLineViewModel)merged.Lines[0]).GetDisplayText(null), "{");
    });

    private static void WithDocument(int lines, string[] messages, Action<TestServices.TestApp, LogListView, LogPanel> action)
    {
        var path = TestEnvironment.NewPath("document.log");
        File.WriteAllLines(path, messages.Select(message => $"2026-01-02 03:04:04.000 INFO T0 Comp0 {message}")
            .Concat(File.ReadLines(MainWindowTests.WriteLog(lines))));
        MainWindowTests.RunWithDocument(path, lines + messages.Length, action);
    }
}
