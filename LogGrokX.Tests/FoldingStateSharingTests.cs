using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using LogGrokX.Controls.TextRender;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Tests
{
    [TestClass]
    public class FoldingStateSharingTests
    {
        [TestMethod]
        public void DefaultSettingsCollapseJsonRegardlessOfSize()
        {
            var model = new TextModel(42, "{\"a\":{\"b\":1,\"c\":2}}");
            var state = new TextViewSharedFoldingState();

            var collapsed = state.GetDefaultSettings(model.CollapsibleRanges!, model.Count);

            Assert.AreEqual(model.CollapsibleRanges!.Count, collapsed.Count);
            foreach (var range in model.CollapsibleRanges)
                Assert.IsTrue(collapsed.Contains(range.start));
        }

        [TestMethod]
        [DataRow("<r>t<a>x&#10;y</a></r>", 2)]
        [DataRow("<r>t<a>x&#10;y</a><b>x&#10;y</b></r>", 3)]
        public void FoldsXmlElementsStartingOnTheSameLine(string xml, int outerLength)
        {
            RunOnSta(() =>
            {
                var model = new TextModel(42, xml);
                var state = new TextViewSharedFoldingState();
                var view = new TextView();
                TextView.SetSharedFoldingState(view, state);
                view.TextModel = model;

                Assert.AreEqual((0, outerLength), model.CollapsibleRanges!.Single(range => range.start == 0));
                var defaults = state.GetDefaultSettings(model.CollapsibleRanges!, model.Count);
                StringAssert.EndsWith(model.GetDisplayedText(defaults), "</r>");

                view.FoldingManager!.ExpandRecursivelyCommand!.Execute(null);
                Assert.IsFalse(state[model.UniqueId]!.Contains(0));
                view.FoldingManager.CollapseRecursivelyCommand!.Execute(null);
                Assert.IsNull(state[model.UniqueId]);
            });
        }

        [TestMethod]
        public void StartingRangeKeepsItsToggleOnALineThatAlsoEndsARange()
        {
            var machine = new CollapsibleRegionsMachine(3, [(0, 2), (1, 2)], () => null);

            Assert.IsInstanceOfType<ExpandedUpper>(machine[1].Item1);
            ((Expandable)machine[1].Item1).Toggle();

            Assert.IsFalse(machine.IsCollapsed(0));
            Assert.IsTrue(machine.IsCollapsed(1));
            Assert.AreEqual(2, machine.LineCount);
        }

        [TestMethod]
        public void SharedEndToggleCollapsesTheInnermostRange()
        {
            var machine = new CollapsibleRegionsMachine(4, [(0, 4), (1, 3)], () => null);

            Assert.IsInstanceOfType<ExpandedLower>(machine[3].Item1);
            ((Expandable)machine[3].Item1).Toggle();

            Assert.IsFalse(machine.IsCollapsed(0));
            Assert.IsTrue(machine.IsCollapsed(1));
            Assert.AreEqual(2, machine.LineCount);
        }

        [TestMethod]
        public void ExpandingAndCollapsingOneTextViewUpdatesAnotherViewOfTheSameText()
        {
            RunOnSta(() =>
            {
                const string json = "{\"a\":{\"b\":1,\"c\":2}}";
                var state = new TextViewSharedFoldingState();
                var first = new TextView();
                var second = new TextView();
                TextView.SetSharedFoldingState(first, state);
                TextView.SetSharedFoldingState(second, state);
                first.TextModel = new TextModel(42, json);
                second.TextModel = new TextModel(42, json);

                Assert.IsTrue(first.FoldingManager!.ExpandRecursivelyCommand!.CanExecute(null));
                Assert.IsTrue(second.FoldingManager!.ExpandRecursivelyCommand!.CanExecute(null));

                first.FoldingManager.ExpandRecursivelyCommand.Execute(null);
                Assert.IsTrue(second.FoldingManager.CollapseRecursivelyCommand!.CanExecute(null));
                Assert.IsFalse(second.FoldingManager.ExpandRecursivelyCommand.CanExecute(null));

                first.FoldingManager.CollapseRecursivelyCommand!.Execute(null);

                Assert.IsTrue(first.FoldingManager.ExpandRecursivelyCommand.CanExecute(null));
                Assert.IsTrue(second.FoldingManager.ExpandRecursivelyCommand.CanExecute(null));
                Assert.IsFalse(second.FoldingManager.CollapseRecursivelyCommand.CanExecute(null));
            });
        }

        [TestMethod]
        public void ToggleInOneTextViewIsNotPropagatedToDifferentUniqueId()
        {
            RunOnSta(() =>
            {
                const string json = "{\"a\":{\"b\":1,\"c\":2}}";
                var state = new TextViewSharedFoldingState();
                var first = new TextView();
                var other = new TextView();
                TextView.SetSharedFoldingState(first, state);
                TextView.SetSharedFoldingState(other, state);
                first.TextModel = new TextModel(1, json);
                other.TextModel = new TextModel(2, json);
                first.FoldingManager!.ExpandRecursivelyCommand!.Execute(null);
                other.FoldingManager!.ExpandRecursivelyCommand!.Execute(null);

                first.FoldingManager.CollapseRecursivelyCommand!.Execute(null);

                Assert.IsFalse(first.FoldingManager.CollapseRecursivelyCommand.CanExecute(null));
                Assert.IsTrue(other.FoldingManager!.CollapseRecursivelyCommand!.CanExecute(null));
            });
        }

        [TestMethod]
        public void ShowingRowsDoesNotStoreTheDefaultState()
        {
            RunOnSta(() =>
            {
                var state = new TextViewSharedFoldingState();
                var view = new TextView();
                TextView.SetSharedFoldingState(view, state);

                for (var id = 0; id < 100; id++)
                    view.TextModel = new TextModel(id, Json);

                Assert.AreEqual(0, state.StoredCount);
                Assert.IsFalse(view.FoldingManager!.CollapseRecursivelyCommand!.CanExecute(null));
            });
        }

        [TestMethod]
        public void ReturningToTheDefaultStateRemovesItAndUpdatesOtherViews()
        {
            RunOnSta(() =>
            {
                var state = new TextViewSharedFoldingState();
                var (first, second) = (CreateView(state, 42), CreateView(state, 42));

                first.FoldingManager!.ExpandRecursivelyCommand!.Execute(null);
                Assert.AreEqual(1, state.StoredCount);
                Assert.IsTrue(second.FoldingManager!.CollapseRecursivelyCommand!.CanExecute(null));

                first.FoldingManager.ResetToDefaultCommand!.Execute(null);
                Assert.AreEqual(0, state.StoredCount);
                Assert.IsFalse(second.FoldingManager.CollapseRecursivelyCommand.CanExecute(null));
            });
        }

        [TestMethod]
        public void ChangedStateSurvivesRecyclingOfTheView()
        {
            RunOnSta(() =>
            {
                var state = new TextViewSharedFoldingState();
                var view = CreateView(state, 1);
                view.FoldingManager!.ExpandRecursivelyCommand!.Execute(null);

                view.TextModel = new TextModel(2, Json);
                Assert.IsTrue(view.FoldingManager!.ExpandRecursivelyCommand!.CanExecute(null));

                view.TextModel = new TextModel(1, Json);
                Assert.IsFalse(view.FoldingManager!.ExpandRecursivelyCommand!.CanExecute(null));
                Assert.IsFalse(CreateView(state, 1).FoldingManager!.ExpandRecursivelyCommand!.CanExecute(null));
            });
        }

        [TestMethod]
        public void CollapsedRowIsStoredWhileEveryRowIsExpandedByDefault()
        {
            RunOnSta(() =>
            {
                var state = new TextViewSharedFoldingState();
                var (first, second) = (CreateView(state, 1), CreateView(state, 2));

                first.FoldingManager!.ExpandAllCommand!.Execute(null);
                Assert.AreEqual(0, state.StoredCount);
                Assert.IsFalse(second.FoldingManager!.ExpandRecursivelyCommand!.CanExecute(null));

                first.FoldingManager.ResetToDefaultCommand!.Execute(null);
                Assert.AreEqual(1, state.StoredCount);
                Assert.IsFalse(CreateView(state, 1).FoldingManager!.CollapseRecursivelyCommand!.CanExecute(null));
                Assert.IsFalse(second.FoldingManager.ExpandRecursivelyCommand.CanExecute(null));

                first.FoldingManager.ResetAllToDefaultCommand!.Execute(null);
                Assert.AreEqual(0, state.StoredCount);
                Assert.IsTrue(second.FoldingManager.ExpandRecursivelyCommand.CanExecute(null));
            });
        }

        [TestMethod]
        public void JsonlTailIsPartOfSharedFoldingState()
        {
            RunOnSta(() =>
            {
                var source = string.Join("\n", Enumerable.Range(0, 8).Select(i => $"{{\"v{i}\":{i}}}"));
                var model = new TextModel(42, source, false, new TextOptions(ViewSettings.ViewBigLine.Break, 9728, 2));
                var tail = model.CollapsibleRanges!.Last(range => range.start + range.length == model.Count);
                var state = new TextViewSharedFoldingState();
                var view = new TextView();
                TextView.SetSharedFoldingState(view, state);
                view.TextModel = model;

                var defaults = state.GetDefaultSettings(model.CollapsibleRanges!, model.Count);
                Assert.IsTrue(defaults.Contains(tail.start));
                Assert.IsTrue(view.FoldingManager!.ExpandAllCommand!.CanExecute(null));

                view.FoldingManager.ExpandAllCommand.Execute(null);
                Assert.IsFalse(state.GetDefaultSettings(model.CollapsibleRanges!, model.Count).Contains(tail.start));

                view.FoldingManager.CollapseAllCommand!.Execute(null);
                Assert.IsTrue(state.GetDefaultSettings(model.CollapsibleRanges!, model.Count).Contains(tail.start));

                view.FoldingManager.ResetAllToDefaultCommand!.Execute(null);
                Assert.IsTrue(state.GetDefaultSettings(model.CollapsibleRanges!, model.Count).Contains(tail.start));
                Assert.IsFalse(view.FoldingManager.CollapseRecursivelyCommand!.CanExecute(null));
            });
        }

        [TestMethod]
        public void ChangingCollapseLimitDoesNotCarryExpansionState()
        {
            RunOnSta(() =>
            {
                var source = string.Join("\n", Enumerable.Range(0, 30).Select(i => $"line {i}"));
                var state = new TextViewSharedFoldingState();
                var view = new TextView();
                TextView.SetSharedFoldingState(view, state);
                var oldModel = new TextModel(42, source, false, new TextOptions(ViewSettings.ViewBigLine.Break, 9728, 20));
                view.TextModel = oldModel;
                view.FoldingManager!.ExpandRecursivelyCommand!.Execute(null);
                Assert.IsFalse(view.FoldingManager.ExpandRecursivelyCommand.CanExecute(null));

                var newModel = new TextModel(42, source, false, new TextOptions(ViewSettings.ViewBigLine.Break, 9728, 5));
                view.TextModel = newModel;

                Assert.IsNull(state[newModel.UniqueId]);
                Assert.IsFalse(view.FoldingManager.CollapseRecursivelyCommand!.CanExecute(null));
                Assert.IsTrue(view.FoldingManager.ExpandRecursivelyCommand.CanExecute(null));

                var restoredLimitModel = new TextModel(42, source, false,
                    new TextOptions(ViewSettings.ViewBigLine.Break, 9728, 20));
                view.TextModel = restoredLimitModel;
                Assert.IsNull(state[restoredLimitModel.UniqueId]);
                Assert.IsFalse(view.FoldingManager.CollapseRecursivelyCommand.CanExecute(null));
                Assert.IsTrue(view.FoldingManager.ExpandRecursivelyCommand.CanExecute(null));
            });
        }

        [TestMethod]
        public void ChangingCollapseLimitClearsStoredStateWithoutLiveTextView()
        {
            RunOnSta(() =>
            {
                using var monitor = new DisplaySettingsMonitor(TestServices.Inline, new SettingsMonitor());
                var state = new TextViewSharedFoldingState();
                monitor.RegisterFoldingState(state);
                var source = string.Join("\n", Enumerable.Range(0, 30).Select(i => $"line {i}"));
                var model = new TextModel(42, source, false,
                    new TextOptions(ViewSettings.ViewBigLine.Break, 9728, 20));
                var defaults = state.GetDefaultSettings(model.CollapsibleRanges!, model.Count);
                state.SetCollapsedLines(model.UniqueId, new HashSet<int>(), defaults);
                Assert.IsNotNull(state[model.UniqueId]);

                monitor.Settings.Publish(text: new TextOptions(ViewSettings.ViewBigLine.Break, 9728, 5));

                Assert.IsNull(state[model.UniqueId]);
            });
        }

        private const string Json = "{\"a\":{\"b\":1,\"c\":2}}";

        private static TextView CreateView(TextViewSharedFoldingState state, int id)
        {
            var view = new TextView();
            TextView.SetSharedFoldingState(view, state);
            view.TextModel = new TextModel(id, Json);
            return view;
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
