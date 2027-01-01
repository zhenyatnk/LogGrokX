using System.IO;
using System.Linq;
using System.Windows.Controls;
using System.Windows.Data;
using LogGrokX.Controls;
using LogGrokX.Controls.GridView;
using LogGrokX.Controls.ListControls;
using LogGrokX.Controls.TextRender;
using LogGrokX.MergedView;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using LogListView = LogGrokX.Controls.ListControls.ListView;
using LogPanel = LogGrokX.Controls.ListControls.VirtualizingStackPanel.VirtualizingStackPanel;

namespace LogGrokX.Tests;

[TestClass]
[DoNotParallelize]
public sealed class MergedGridRecyclingTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void GridAndSearchFollowTheSourceOfRecycledRows(bool intermediateJump) => WpfTest.RunWithApplication(application =>
    {
        const int count = 160;
        using var app = MainWindowTests.CreateApp();
        var window = MainWindowTests.Show(application, app);
        for (var day = 1; day <= 2; day++)
        {
            var path = TestEnvironment.NewPath("merged.log");
            File.WriteAllLines(path, Enumerable.Range(0, count).Select(i =>
                $"2026-01-{day:D2} 00:00:00.{i:D3} INFO T1 Comp {{\"match\":{{\"day\":{day},\"line\":{i}}}}}"));
            app.Main.AddDocument(path);
        }

        app.Main.IsMergedView = true;
        var merged = app.Main.MergedViewModel;
        WpfTest.PumpUntil(() => !merged.IsLoading && merged.Lines.Count == 2 * count);
        merged.Search.SearchTextCommand.Execute("match");
        WpfTest.PumpUntil(() => merged.Search.CurrentDocument is MergedSearchDocumentViewModel search &&
                                search.Lines.Count == 2 * count && !search.IsSearching);
        WpfTest.Flush();

        var grid = WpfTest.Find<LogListView>(window, list => list.IsVisible && list.DataContext == merged);
        var results = WpfTest.Find<LogListView>(window,
            list => list.IsVisible && list.DataContext == merged.Search.CurrentDocument);
        var gridText = Recycle(grid);
        var searchText = Recycle(results);
        var id = gridText.TextModel!.UniqueId;
        Assert.AreEqual(id, searchText.TextModel!.UniqueId);
        var height = searchText.ActualHeight;
        gridText.FoldingManager!.ExpandRecursivelyCommand!.Execute(null);
        WpfTest.Flush();
        Assert.IsGreaterThan(height, searchText.ActualHeight);
        Assert.IsNull(app.Main.Documents[0].FoldingState[id]);

        TextView Recycle(LogListView list)
        {
            var panel = WpfTest.Find<LogPanel>(list);
            var original = panel.GetVisualChildren<BaseLogListViewItem>().Where(row => row.IsVisible).ToHashSet();
            Assert.IsNotEmpty(original);
            var initial = TextView.GetSharedFoldingState(original.First());
            Assert.IsNotNull(initial);

            if (intermediateJump)
            {
                panel.SetVerticalOffset(count / 2);
                window.UpdateLayout();
                Assert.AreEqual(count / 2, panel.FirstVisibleIndex);
            }
            panel.SetVerticalOffset(count);
            window.UpdateLayout();
            Assert.AreEqual(count, panel.FirstVisibleIndex);

            var rows = panel.GetVisualChildren<BaseLogListViewItem>().Where(row => row.IsVisible).ToArray();
            Assert.IsNotEmpty(rows);
            Assert.IsTrue(rows.All(original.Contains));
            foreach (var row in rows)
            {
                var line = (MergedLineViewModel)row.Content;
                var state = line.Source.Document.FoldingState;
                Assert.AreNotSame(initial, state);
                Assert.AreSame(state, TextView.GetSharedFoldingState(row));
                var cells = row.GetVisualChildren<LogGridViewCell>().ToArray();
                Assert.IsNotEmpty(cells);
                for (var i = 0; i < cells.Length; i++)
                {
                    var cell = cells[i];
                    var part = i == 0 ? line.IndexViewModel : line[i - 1];
                    Assert.AreSame(part, cell.Content);
                    Assert.AreEqual(BindingMode.OneTime, cell.GetBindingExpression(ContentControl.ContentProperty).ParentBinding.Mode);
                    Assert.IsFalse(BindingOperations.IsDataBound(cell, TextView.SharedFoldingStateProperty));
                    var text = WpfTest.Find<TextView>(cell);
                    Assert.AreSame(state, TextView.GetSharedFoldingState(text));
                    Assert.AreSame(part.TextModel, text.TextModel);
                }
            }

            return WpfTest.Find<TextView>(rows.Single(row => ((MergedLineViewModel)row.Content).Index == 0),
                text => text.FoldingManager != null);
        }
    });
}
