using System;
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
                StringAssert.EndsWith(model.GetDisplayedText(state[model.UniqueId]), "</r>");

                view.FoldingManager!.ExpandRecursivelyCommand!.Execute(null);
                Assert.IsFalse(state[model.UniqueId]!.Contains(0));
                view.FoldingManager.CollapseRecursivelyCommand!.Execute(null);
                Assert.IsTrue(state[model.UniqueId]!.Contains(0));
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
