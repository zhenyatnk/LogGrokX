using LogGrokX.Platform.Colors;
#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using LogGrokX.Controls;
using LogGrokX.Controls.ListControls;
using LogGrokX.Data;
using LogGrokX.Localization;
using LogGrokX.MarkedLines;
using LogGrokX.MergedView;
using LogGrokX.Search;
using LogGrokX.TestUtilities;
using LogGrokX.Theming;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Tests;

[TestClass]
public class MergedRebuildTests
{
    [TestMethod]
    public void FilteredMergedSearchSkipsHiddenMatchesAndReusesSourceArrays()
    {
        RunOnSta(() =>
        {
            using var fixture = new Fixture();
            fixture.Enable();
            var merged = fixture.Merged;
            using var search = new MergedSearchDocumentViewModel(merged, new SearchPattern("match", false, true));
            WaitFor(() => !search.IsSearching);
            var original = merged.GetSearchSnapshot();
            foreach (var source in original.Sources)
                File.WriteAllText(source.Document.DocumentId, string.Empty);

            fixture.Change(() => merged.TimeRangeFilter.LowerValue = original.Lines[5].Ticks);
            WaitFor(() => !search.IsSearching);
            Assert.IsNull(search.SearchError);
            var rows = search.Lines.Cast<MergedLineViewModel>().ToArray();
            CollectionAssert.AreEqual(Enumerable.Range(5, 7).ToArray(), rows.Select(line => line.MergedIndex).ToArray());
            Assert.IsTrue(rows[0].IsReadUnavailable);
            Assert.AreEqual(string.Empty, rows[0].GetFieldText(0));
        });
    }

    [TestMethod]
    public void MergedRowDecodesTheMessageWhenOtherFieldsAreMissing()
    {
        RunOnSta(() =>
        {
            using var fixture = new Fixture(plainLast: true);
            fixture.Enable();
            var snapshot = fixture.Merged.GetSearchSnapshot();
            var line = snapshot.Lines.First(item => item.SourceIndex == 2);
            var source = snapshot.Sources[2];
            var message = Array.IndexOf(fixture.Merged.MetaInformation.FieldNames, "Message");
            Assert.IsGreaterThanOrEqualTo(0, message);
            var row = new MergedLineViewModel(source, line, "SGVsbG8h");

            Assert.IsTrue(row.IsDecodable);
            row.IsDecoded = true;
            Assert.AreEqual("Hello!", row[message].TextModel.GetDisplayedText(null));
            Assert.IsFalse(new MergedLineViewModel(source, line, null).IsDecodable);
        });
    }

    [TestMethod]
    public void MergedPagesReadInterleavedSourcesInRangesAndKeepRowOrder()
    {
        RunOnSta(() =>
        {
            using var fixture = new Fixture();
            fixture.Enable();
            var snapshot = fixture.Merged.GetSearchSnapshot();
            // The rows of a source are both adjacent and separated, and its lines go back.
            int[] indices = [0, 1, 3, 4, 9, 2, 11, 6, 5];
            var provider = new MergedLineProvider(snapshot, indices);
            Assert.AreEqual(indices.Length, provider.Count);
            Assert.AreEqual(snapshot.Lines.Length, new MergedLineProvider(snapshot).Count);

            var rows = new MergedLine[indices.Length - 1];
            provider.Fetch(1, rows);
            for (var i = 0; i < rows.Length; i++)
            {
                var line = snapshot.Lines[indices[i + 1]];
                Assert.AreEqual(indices[i + 1], rows[i].VisibleIndex);
                Assert.AreEqual((line.SourceIndex, line.LineNumber), (rows[i].Line.SourceIndex, rows[i].Line.LineNumber));
                Assert.AreEqual(snapshot.Sources[line.SourceIndex].Document.GetTransformedLine(line.LineNumber), rows[i].Text);
            }

            Assert.AreEqual(snapshot.Sources.Sum(source => new FileInfo(source.Document.DocumentId).Length),
                new MergedLineProvider(snapshot).GetSize(0, snapshot.Lines.Length));
            Assert.AreEqual(indices[1..].Sum(index => (long)provider.GetSize(Array.IndexOf(indices, index), 1)),
                provider.GetSize(1, rows.Length));

            snapshot.Sources[0].Document.CloseFile();
            provider.Fetch(1, rows);
            foreach (var row in rows)
                Assert.AreEqual(row.Line.SourceIndex == 0, row.Text == null);
        });
    }

    [TestMethod]
    public void MergedMatchNavigationWrapsAndKeepsFullLineSelection()
    {
        RunOnSta(() =>
        {
            using var fixture = new Fixture();
            fixture.Enable();
            using var search = new MergedSearchDocumentViewModel(fixture.Merged, new SearchPattern("match", false, false));
            WaitFor(() => !search.IsSearching && search.Lines.Count > 1);
            search.CurrentItemIndex = 0;
            search.FindPrevious();
            Assert.AreEqual(search.Lines.Count - 1, search.CurrentItemIndex);
            search.FindNext();
            Assert.AreEqual(0, search.CurrentItemIndex);
            Assert.AreEqual(Strings.Format("MatchPosition", 1, search.Lines.Count), search.MatchCounterText);
            search.SelectedItems = [search.Lines[0]];
            Assert.AreEqual(search.CurrentMatchLine, search.SelectedMatchLines.Single());
        });
    }

    [TestMethod]
    public void EnablingMergeYieldsToDispatcherBeforePublishingRows()
    {
        RunOnSta(() =>
        {
            using var fixture = new Fixture();
            var merged = fixture.Merged;
            fixture.Main.IsMergedView = true;
            Assert.IsTrue(merged.IsLoading);
            Assert.AreEqual(0, merged.Lines.Count);
            var handledInput = false;
            var handledBeforePublish = false;
            Dispatcher.CurrentDispatcher.BeginInvoke(() => handledInput = true, DispatcherPriority.Send);
            merged.Rebuilt += () => handledBeforePublish = handledInput;
            WaitFor(() => !merged.IsLoading && merged.TotalLineCount == 12);
            Assert.IsTrue(handledBeforePublish);
            Assert.AreEqual(12, merged.Lines.Count);
        });
    }

    [TestMethod]
    public void ExcludingSelectedColumnUsesIndexedFieldAndRemovingChipClearsIt()
    {
        RunOnSta(() =>
        {
            using var fixture = new Fixture();
            var view = fixture.Main.Documents[0].LogViewModel;
            var field = Array.IndexOf(view.MetaInformation.FieldNames, "Level");
            Assert.AreNotEqual(field, view.MetaInformation.GetIndexedFieldIndexByFieldIndex(field));
            view.SelectedItems = new[] { view.Lines[0] };
            Assert.IsFalse(view.ExcludeCommand.CanExecute(null));
            Assert.IsTrue(view.ExcludeCommand.CanExecute(field));
            view.ExcludeCommand.Execute(field);
            Assert.AreEqual("Level: INFO", view.ActiveFilters.Single().DisplayText);
            view.ActiveFilters.Single().RemoveCommand.Execute(null);
            Assert.IsFalse(view.HaveExclusions);
        });
    }

    [TestMethod]
    public void SourceExclusionsPreservePlainRowsAndTheirFullIndexes()
    {
        RunOnSta(() =>
        {
            using var fixture = new Fixture(plainLast: true);
            fixture.Enable();
            var merged = fixture.Merged;
            var original = merged.GetSearchSnapshot().Lines;
            var plain = original.Select((line, index) => (line, index))
                .Where(pair => pair.line.SourceIndex == 2).ToArray();
            Assert.AreEqual(4, plain.Length);

            merged.SelectedItems = new[] { merged.Lines[Array.FindIndex(original, line => line.SourceIndex == 0)] };
            fixture.Change(() => merged.ExcludeCommand.Execute(Array.IndexOf(merged.MetaInformation.FieldNames, "Level")));

            var snapshot = merged.GetSearchSnapshot();
            CollectionAssert.AreEqual(plain.Select(pair => pair.line).ToArray(), snapshot.Lines);
            CollectionAssert.AreEqual(plain.Select(pair => pair.index).ToArray(), snapshot.FullIndexMap!);
        });
    }

    [TestMethod]
    public void FiltersReuseMergedOrderAndKeepFullTimelineAndPreviousSnapshot()
    {
        RunOnSta(() =>
        {
            using var fixture = new Fixture();
            fixture.Enable();
            var merged = fixture.Merged;
            var original = merged.GetSearchSnapshot();
            var originalLines = original.Lines.ToArray();
            var maximum = merged.TimeRangeFilter.Maximum;
            var sourceField = Array.IndexOf(merged.MetaInformation.FieldNames, "Source");
            merged.SelectedItems = new[] { merged.Lines[0] };
            fixture.Change(() => merged.ExcludeCommand.Execute(sourceField));
            Assert.AreEqual(6, merged.Lines.Count);
            Assert.AreSame(original.Data, merged.GetSearchSnapshot().Data);
            Assert.AreSame(original.Data.TimeIndex, merged.MergedTimeIndex);
            Assert.AreSame(original.Data.TimelineSegments, merged.TimelineSegments);
            Assert.AreEqual(maximum, merged.TimeRangeFilter.Maximum);
            Assert.AreEqual(12, merged.TotalLineCount);
            CollectionAssert.AreEqual(originalLines, original.Lines);

            var lower = original.Data.Lines[6].Ticks;
            fixture.Change(() => merged.TimeRangeFilter.LowerValue = lower);
            Assert.AreEqual(3, merged.Lines.Count);
            Assert.AreSame(original.Data, merged.GetSearchSnapshot().Data);
            Assert.AreEqual((double)lower, merged.TimeRangeFilter.LowerValue);
            Assert.AreEqual(maximum, merged.TimeRangeFilter.Maximum);
            var snapshot = merged.GetSearchSnapshot();
            CollectionAssert.AreEqual(new[] { 9, 10, 11 }, snapshot.FullIndexMap!);
            merged.FirstVisibleIndex = 0;
            Assert.AreEqual(9, merged.ScrollPosition);
            var target = -1;
            merged.NavigateToLineRequest.Navigate += (index, _) => target = index;
            merged.NavigateTo(10);
            Assert.AreEqual(1, target);

            fixture.Change(() => merged.ClearFiltersCommand.Execute(null));
            Assert.AreSame(original.Data.Lines, merged.GetSearchSnapshot().Lines);
            Assert.IsNull(merged.GetSearchSnapshot().FullIndexMap);
            Assert.AreEqual(12, merged.Lines.Count);
        });
    }

    [TestMethod]
    public void TimeRangeKeepsUntimedRowsInMixedMerge()
    {
        RunOnSta(() =>
        {
            using var fixture = new Fixture(plainLast: true);
            fixture.Enable();
            var merged = fixture.Merged;
            var original = merged.GetSearchSnapshot();
            var lower = original.Lines[4].Ticks;
            fixture.Change(() => merged.TimeRangeFilter.LowerValue = lower);
            Assert.AreEqual(8, merged.Lines.Count);
            Assert.AreEqual(4, merged.GetSearchSnapshot().Lines.Count(line => line.Ticks < 0));
            Assert.AreSame(original.Data, merged.GetSearchSnapshot().Data);
        });
    }

    [TestMethod]
    public void StaleTimeRangeIsDroppedWhenAxisFlipsToLineNumbers()
    {
        RunOnSta(() =>
        {
            using var fixture = new Fixture(plainLast: true);
            fixture.Enable();
            var merged = fixture.Merged;
            var snapshot = merged.GetSearchSnapshot();
            var lower = snapshot.Lines[4].Ticks;
            fixture.Change(() => merged.TimeRangeFilter.LowerValue = lower);
            Assert.IsFalse(merged.TimeRangeFilter.IsLineNumberMode);
            Assert.IsLessThan(12, merged.Lines.Count);

            fixture.Change(() =>
            {
                merged.AvailableDocuments[0].IsSelected = false;
                merged.AvailableDocuments[1].IsSelected = false;
            });

            var filter = merged.TimeRangeFilter;
            Assert.IsTrue(filter.IsLineNumberMode);
            Assert.AreEqual(filter.Minimum, filter.LowerValue);
            Assert.AreEqual(filter.Maximum, filter.UpperValue);
            Assert.IsNull(filter.LineRange);
            Assert.AreEqual(4, merged.Lines.Count);

            fixture.Change(() => merged.RetryRebuildCommand.Execute(null));
            Assert.AreEqual(4, merged.Lines.Count);
        });
    }

    [TestMethod]
    public void StaleLineRangeIsDroppedWhenAxisFlipsToTime()
    {
        RunOnSta(() =>
        {
            using var fixture = new Fixture(plainLast: true);
            fixture.Enable();
            var merged = fixture.Merged;
            var filter = merged.TimeRangeFilter;
            fixture.Change(() =>
            {
                merged.AvailableDocuments[0].IsSelected = false;
                merged.AvailableDocuments[1].IsSelected = false;
            });
            fixture.Change(() => filter.LowerValue = 1);
            Assert.IsNotNull(filter.LineRange);
            Assert.AreEqual(3, merged.Lines.Count);

            fixture.Change(() => merged.AvailableDocuments[0].IsSelected = true);
            Assert.IsFalse(filter.IsLineNumberMode);
            Assert.AreEqual(filter.Minimum, filter.LowerValue);
            Assert.AreEqual(filter.Maximum, filter.UpperValue);
            Assert.IsNull(filter.TimeRange);
            Assert.AreEqual(8, merged.Lines.Count);

            fixture.Change(() => merged.RetryRebuildCommand.Execute(null));
            Assert.AreEqual(8, merged.Lines.Count);
        });
    }

    [TestMethod]
    public void FileReadFailureClearsSingleSearchAndAllowsRetry()
    {
        RunOnSta(() =>
        {
            using var fixture = new Fixture();
            var document = fixture.Main.Documents[0];
            var path = document.DocumentId;
            var original = File.ReadAllText(path);
            document.SearchViewModel.SearchTextCommand.Execute("match");
            var search = (SearchDocumentViewModel)document.SearchViewModel.CurrentDocument!;
            WaitFor(() => search.Lines.Count == 4 && !search.IsIndeterminateProgress);

            File.WriteAllText(path, string.Empty);
            var pattern = new SearchPattern("match", true, false);
            search.SearchPattern = pattern;
            WaitFor(() => search.SearchError != null && !search.IsSearching && !search.IsIndeterminateProgress);
            Assert.AreEqual(Strings.Get("SearchFailed"), search.SearchError);
            Assert.AreEqual(0, search.Lines.Count);

            File.WriteAllText(path, original);
            search.SearchPattern = pattern;
            WaitFor(() => search.Lines.Count == 4 && !search.IsIndeterminateProgress);
            Assert.IsNull(search.SearchError);
        });
    }

    [TestMethod]
    public void SearchInTruncatedFileFailsWithoutMarkingTheDocumentUnreadable()
    {
        RunOnSta(() =>
        {
            using var fixture = new Fixture(linesPerSource: 1500);
            var document = fixture.Main.Documents[0];
            using (var stream = new FileStream(document.DocumentId, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
                stream.SetLength(stream.Length - 1);

            Assert.Throws<IOException>(() => document.FindMatchingLines(new Regex("match"), CancellationToken.None));
            Assert.IsFalse(document.HasFileReadError);
        });
    }

    [TestMethod]
    public void FileReadFailureClearsMergedSearchAndAllowsRetry()
    {
        RunOnSta(() =>
        {
            using var fixture = new Fixture();
            fixture.Enable();
            using var search = new MergedSearchDocumentViewModel(fixture.Merged, new SearchPattern("match", false, false));
            WaitFor(() => !search.IsSearching);
            Assert.AreEqual(12, search.Lines.Count);

            var path = fixture.Main.Documents[0].DocumentId;
            var original = File.ReadAllText(path);
            File.WriteAllText(path, string.Empty);
            var pattern = new SearchPattern("match", true, false);
            search.SearchPattern = pattern;
            WaitFor(() => !search.IsSearching);
            Assert.AreEqual(Strings.Get("SearchFailed"), search.SearchError);
            Assert.IsFalse(fixture.Main.Documents[0].HasFileReadError);
            Assert.AreEqual(0, search.Lines.Count);
            Assert.AreEqual(0.0, search.SearchProgress);
            Assert.IsFalse(search.IsIndeterminateProgress);

            File.WriteAllText(path, original);
            search.SearchPattern = pattern;
            WaitFor(() => !search.IsSearching);
            Assert.IsNull(search.SearchError);
            Assert.AreEqual(12, search.Lines.Count);
            foreach (var line in search.Lines.Cast<MergedLineViewModel>())
                StringAssert.Contains(line.ToString(), "match", StringComparison.Ordinal);
        });
    }

    [TestMethod]
    public void MergedSearchTimeoutClearsPreviousResultsAndAllowsRetry()
    {
        RunOnSta(() =>
        {
            using var fixture = new Fixture();
            fixture.Enable();
            var merged = fixture.Merged;
            var previousPattern = new SearchPattern("match", false, false);
            using var search = new MergedSearchDocumentViewModel(merged, previousPattern);
            WaitFor(() => !search.IsSearching);
            Assert.AreEqual(12, search.Lines.Count);

            var regex = new SimulatedRegexTimeout();
            var run = typeof(MergedSearchDocumentViewModel).GetMethod(
                "RunSearchAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var failedSearch = (Task)run.Invoke(search,
                [merged.GetSearchSnapshot(), new SearchPattern("other", false, true), regex, CancellationToken.None])!;
            WaitFor(() => failedSearch.IsCompleted);
            failedSearch.GetAwaiter().GetResult();
            Assert.AreEqual(1, regex.Attempts);
            Assert.AreEqual(Strings.Get("SearchTimedOut"), search.SearchError);
            Assert.AreEqual(0, search.Lines.Count);
            Assert.AreEqual(0.0, search.SearchProgress);
            Assert.IsFalse(search.IsSearching);

            search.SearchPattern = previousPattern;
            WaitFor(() => !search.IsSearching);
            Assert.IsNull(search.SearchError);
            Assert.AreEqual(12, search.Lines.Count);
        });
    }

    [TestMethod]
    public void OpenDocumentBlocksFileReplacementUntilClose()
    {
        RunOnSta(() =>
        {
            using var fixture = new Fixture();
            var document = fixture.Main.Documents[0];
            var path = document.DocumentId;
            var movedPath = path + ".old";
            Assert.ThrowsExactly<IOException>(() => File.Move(path, movedPath));
            StringAssert.Contains(document.GetTransformedLine(0), "match 0");
            Assert.ThrowsExactly<IOException>(() => File.Move(path, movedPath));

            fixture.Main.Documents.Remove(document);
            File.Move(path, movedPath);
            Assert.IsTrue(File.Exists(movedPath));
        });
    }

    [TestMethod]
    public void MatchOnTheBoundaryOfSplitLineIsFound()
    {
        RunOnSta(() =>
        {
            using var fixture = new Fixture();
            var path = Path.Combine(Path.GetDirectoryName(fixture.Main.Documents[0].DocumentId)!, "long.log");
            var part = "tch" + new string('x', 8 * 1024 * 1024 - 5) + "ma";
            File.WriteAllText(path, string.Concat(Enumerable.Repeat(part, 5)) + "tch\nmatch\n");
            fixture.Main.AddDocument(path);
            var document = fixture.Main.Documents[^1];
            WaitFor(() => !document.LogViewModel.IsLoading);

            CollectionAssert.AreEqual(new[] { 0, 1, 2, 3, 4, 6 },
                document.FindMatchingLines(new Regex("match"), CancellationToken.None).ToArray());
        });
    }

    [TestMethod]
    public void ClosingSourceDuringSnapshotSearchReleasesItsFile()
    {
        RunOnSta(() =>
        {
            const int count = 5000;
            using var fixture = new Fixture(linesPerSource: count);
            var document = fixture.Main.Documents[0];
            var pending = document.FindMatchingLinesAsync(new Data.Search.RegexPool(new Regex("match")), count, CancellationToken.None);
            fixture.Main.Documents.Remove(document);

            var result = pending.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            Assert.IsTrue(result.Length is 0 or count);
            using var exclusive = File.Open(document.DocumentId, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            Assert.IsTrue(exclusive.CanRead);
        });
    }

    [TestMethod]
    public void DocumentAndGridUseOneProviderAndReleasedSourcesAreReadableAsEmpty()
    {
        RunOnSta(() =>
        {
            using var fixture = new Fixture();
            var document = fixture.Main.Documents[0];
            const BindingFlags fields = BindingFlags.NonPublic | BindingFlags.Instance;
            var provider = (LineProvider)typeof(DocumentViewModel).GetField("_lineProvider", fields)!.GetValue(document)!;
            var model = (LogModelFacade)typeof(DocumentViewModel).GetField("_logModelFacade", fields)!.GetValue(document)!;
            Assert.AreSame(provider, model.LineProvider);

            var rows = new (int, string)[1];
            provider.Fetch(0, rows);
            Assert.AreEqual(4, document.FindMatchingLines(new Regex("match"), CancellationToken.None).Count);
            fixture.Main.Documents.Remove(document);

            Assert.ThrowsExactly<ObjectDisposedException>(() => provider.Fetch(0, rows));
            Assert.AreEqual(string.Empty, document.GetTransformedLine(0));
            Assert.IsEmpty(document.FindMatchingLines(new Regex("match"), CancellationToken.None));
            using var stream = new FileStream(document.DocumentId, FileMode.Open, FileAccess.Read, FileShare.None);
            Assert.IsTrue(stream.CanRead);
        });
    }

    [TestMethod]
    public void SourceSelectionCreatesNewDataWithoutChangingPreviousSnapshot()
    {
        RunOnSta(() =>
        {
            using var fixture = new Fixture();
            fixture.Enable();
            var merged = fixture.Merged;
            var previous = merged.GetSearchSnapshot();
            fixture.Change(() => merged.AvailableDocuments[0].IsSelected = false);
            Assert.AreEqual(8, merged.Lines.Count);
            Assert.AreNotSame(previous.Data, merged.GetSearchSnapshot().Data);
            Assert.AreEqual(12, previous.Lines.Length);
            Assert.AreEqual(3, previous.Sources.Length);
            Assert.IsTrue(merged.Lines.Cast<MergedLineViewModel>().All(line => line.Source.Document != fixture.Main.Documents[0]));
            fixture.Change(() => merged.AvailableDocuments[0].IsSelected = true);
            Assert.AreEqual(12, merged.Lines.Count);
        });
    }

    [TestMethod]
    public void RapidProfileAndSourceChangesPublishOnlyLatestRequest()
    {
        RunOnSta(() =>
        {
            using var fixture = new Fixture();
            var merged = fixture.Merged;
            fixture.Main.IsMergedView = true;
            merged.AvailableDocuments[0].IsSelected = false;
            merged.AvailableDocuments[1].IsSelected = false;
            fixture.Main.SelectedProfile = fixture.Main.Profiles.Single(profile => profile.Name == "Plain text");
            var published = new List<(int Total, string[] Fields, DocumentViewModel[] Documents)>();
            merged.Rebuilt += () =>
            {
                published.Add((merged.TotalLineCount, merged.MetaInformation.FieldNames,
                    merged.GetSearchSnapshot().Sources.Select(source => source.Document).ToArray()));
            };
            WaitFor(() => !merged.IsLoading && fixture.Main.Documents.All(document => !document.LogViewModel.IsLoading));
            Assert.IsGreaterThan(0, published.Count);
            foreach (var result in published)
            {
                Assert.IsLessThanOrEqualTo(4, result.Total);
                CollectionAssert.AreEqual(new[] { "Text" }, result.Fields);
                CollectionAssert.AreEqual(new[] { fixture.Main.Documents[2] }, result.Documents);
            }
            Assert.AreEqual(4, merged.Lines.Count);
            Assert.AreEqual(1, merged.GetSearchSnapshot().Sources.Length);
        });
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void PendingMergeDoesNotPublishAfterDisableOrDispose(bool dispose)
    {
        RunOnSta(() =>
        {
            using var fixture = new Fixture();
            var merged = fixture.Merged;
            var published = 0;
            merged.Rebuilt += () => published++;
            fixture.Main.IsMergedView = true;
            if (dispose)
                fixture.Main.Dispose();
            else
                fixture.Main.IsMergedView = false;
            WaitFor(() => !merged.IsLoading);
            Assert.AreEqual(0, published);
            Assert.AreEqual(0, merged.TotalLineCount);
        });
    }

    [TestMethod]
    public void SearchesShareSnapshotAndFollowFilteredIndexesAndQueryChanges()
    {
        RunOnSta(() =>
        {
            using var fixture = new Fixture();
            fixture.Enable();
            var merged = fixture.Merged;
            using var first = new MergedSearchDocumentViewModel(merged, new SearchPattern("match", false, false));
            using var second = new MergedSearchDocumentViewModel(merged, new SearchPattern("match", false, false));
            WaitFor(() => !first.IsSearching && !second.IsSearching);
            Assert.AreSame(merged.GetSearchSnapshot(), first.Snapshot);
            Assert.AreSame(first.Snapshot, second.Snapshot);
            Assert.AreEqual(12, first.Lines.Count);
            var previous = first.Snapshot;
            merged.SelectedItems = new[] { merged.Lines[0] };
            fixture.Change(() => merged.ExcludeCommand.Execute(Array.IndexOf(merged.MetaInformation.FieldNames, "Source")));
            WaitFor(() => !first.IsSearching && !second.IsSearching);
            Assert.AreSame(first.Snapshot, second.Snapshot);
            Assert.AreSame(previous.Data, first.Snapshot.Data);
            Assert.AreEqual(12, previous.Lines.Length);
            Assert.AreEqual(6, first.Lines.Count);
            CollectionAssert.AreEqual(new[] { 3, 4, 5, 9, 10, 11 },
                first.Lines.Cast<MergedLineViewModel>().Select(line => line.MergedIndex).ToArray());
            first.SearchPattern = new SearchPattern("match 3", false, false);
            WaitFor(() => !first.IsSearching);
            Assert.AreEqual(3, first.Lines.Count);
            fixture.Change(() => merged.ClearFiltersCommand.Execute(null));
            WaitFor(() => !first.IsSearching && !second.IsSearching);
            Assert.AreEqual(3, first.Lines.Count);
            Assert.AreEqual(12, second.Lines.Count);
        });
    }

    [TestMethod]
    public void SearchEndAnchorMatchesBeforeLineEnding()
    {
        RunOnSta(() =>
        {
            using var fixture = new Fixture();
            fixture.Enable();
            using var search = new MergedSearchDocumentViewModel(fixture.Merged, new SearchPattern(@"match \d+$", false, true));
            WaitFor(() => !search.IsSearching);
            Assert.AreEqual(12, search.Lines.Count);
        });
    }

    [TestMethod]
    public void SearchIsNotLimitedToCurrentThreadWhenGroupingByThread()
    {
        RunOnSta(() =>
        {
            using var fixture = new Fixture();
            fixture.Enable();
            var merged = fixture.Merged;
            fixture.Main.IsGroupByThread = true;
            merged.CurrentItemIndex = 0;
            using var search = new MergedSearchDocumentViewModel(merged, new SearchPattern("match", false, false));
            WaitFor(() => !search.IsSearching);
            Assert.AreEqual(12, search.Lines.Count);
            Assert.AreEqual(3, search.Lines.Cast<MergedLineViewModel>().Select(line => line.Source.Document).Distinct().Count());
            merged.CurrentItemIndex = 5;
            Assert.AreEqual(12, search.Lines.Count);
            fixture.Change(() => merged.TimeRangeFilter.LowerValue = merged.GetSearchSnapshot().Data.Lines[6].Ticks);
            WaitFor(() => !search.IsSearching);
            Assert.AreEqual(6, search.Lines.Count);
            Assert.AreEqual(3, search.Lines.Cast<MergedLineViewModel>().Select(line => line.Source.Document).Distinct().Count());
        });
    }

    [TestMethod]
    public void LoadingSourcesEventuallyPublishCompleteMerge()
    {
        RunOnSta(() =>
        {
            using var fixture = new Fixture(linesPerSource: 2000, waitForLoading: false);
            fixture.Main.IsMergedView = true;
            WaitFor(() => !fixture.Merged.IsLoading && fixture.Merged.TotalLineCount == 6000);
            Assert.AreEqual(6000, fixture.Merged.Lines.Count);
            Assert.AreEqual(6000, fixture.Merged.MergedTimeIndex.Count);
        });
    }

    [TestMethod]
    public void GrowingSourcesPublishAnInFlightSnapshotBeforeLoadingFinishes()
    {
        RunOnSta(() =>
        {
            using var entered = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            var calls = 0;
            var capturedToken = CancellationToken.None;
            using var fixture = new Fixture(buildData: (sources, indexes, token) =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                {
                    capturedToken = token;
                    entered.Set();
                    release.Wait(token);
                }
                return BuildSnapshot(sources, indexes, token);
            });
            var rows = fixture.Main.Documents.Select(document => Enumerable.Range(0, document.LogViewModel.Lines.Count)
                .Select(index => document.LogViewModel.Lines[index]).ToArray()).ToArray();
            foreach (var document in fixture.Main.Documents)
            {
                document.LogViewModel.IsLoading = true;
                document.LogViewModel.Lines.Reset([], []);
            }
            var intermediate = false;
            fixture.Merged.Rebuilt += () => intermediate |= fixture.Merged.TotalLineCount > 0
                && fixture.Main.Documents.All(document => document.LogViewModel.IsLoading);
            try
            {
                fixture.Merged.IsActive = true;
                WaitFor(() => entered.IsSet);
                for (var count = 1; count <= 4; count++)
                    for (var source = 0; source < rows.Length; source++)
                        fixture.Main.Documents[source].LogViewModel.Lines.Reset([], rows[source].Take(count).ToArray());
                Assert.IsFalse(capturedToken.IsCancellationRequested);
                release.Set();
                WaitFor(() => intermediate);
                Assert.AreEqual(12, fixture.Merged.TotalLineCount);
                Assert.IsTrue(fixture.Merged.IsLoading);
            }
            finally
            {
                release.Set();
                foreach (var document in fixture.Main.Documents)
                    document.LogViewModel.IsLoading = false;
                WaitFor(() => !fixture.Merged.IsLoading);
            }
            Assert.IsGreaterThanOrEqualTo(2, calls);
            Assert.AreEqual(12, fixture.Merged.Lines.Count);
        });
    }

    [TestMethod]
    public void FailedRebuildKeepsPreviousSnapshotAndCanBeRetried()
    {
        RunOnSta(() =>
        {
            var fail = false;
            using var fixture = new Fixture(buildData: (sources, indexes, token) => fail
                ? throw new IOException("test failure") : BuildSnapshot(sources, indexes, token));
            fixture.Enable();
            var original = fixture.Merged.GetSearchSnapshot();
            fixture.Merged.AvailableDocuments[2].IsSelected = false;
            fail = true;
            WaitFor(() => fixture.Merged.RebuildError != null && !fixture.Merged.IsLoading);
            Assert.AreSame(original, fixture.Merged.GetSearchSnapshot());
            Assert.AreEqual(12, fixture.Merged.Lines.Count);
            fail = false;
            fixture.Merged.RetryRebuildCommand.Execute(null);
            WaitFor(() => !fixture.Merged.IsLoading && fixture.Merged.TotalLineCount == 8);
            Assert.IsNull(fixture.Merged.RebuildError);
            Assert.AreEqual(8, fixture.Merged.Lines.Count);
        });
    }

    [TestMethod]
    public void SourceRemovalCancelsMergedSelectionOperation()
    {
        RunOnSta(() =>
        {
            using var fixture = new Fixture();
            fixture.Enable();
            var token = fixture.Main.BulkOperations.Begin("Copy", 100, fixture.Merged);

            fixture.Main.Documents.RemoveAt(0);

            Assert.IsTrue(token.IsCancellationRequested);
            Assert.IsFalse(fixture.Main.BulkOperations.IsActive);
        });
    }

    [TestMethod]
    public void FilterChangeCancelsInFlightDataAndPublishesOnlyFilteredRows()
    {
        RunOnSta(() =>
        {
            using var entered = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            var calls = 0;
            var capturedToken = CancellationToken.None;
            using var fixture = new Fixture(buildData: (sources, indexes, token) =>
            {
                if (Interlocked.Increment(ref calls) == 2)
                {
                    capturedToken = token;
                    entered.Set();
                    release.Wait(token);
                }
                return BuildSnapshot(sources, indexes, token);
            });
            fixture.Enable();
            var merged = fixture.Merged;
            var publishedCounts = new List<int>();
            merged.Rebuilt += () => publishedCounts.Add(merged.Lines.Count);
            merged.AvailableDocuments[2].IsSelected = false;
            try
            {
                WaitFor(() => entered.IsSet);
                merged.SelectedItems = new[] { merged.Lines[0] };
                merged.ExcludeCommand.Execute(Array.IndexOf(merged.MetaInformation.FieldNames, "Source"));
                Assert.IsTrue(capturedToken.IsCancellationRequested);
            }
            finally { release.Set(); }
            WaitFor(() => !merged.IsLoading && merged.Lines.Count == 4);
            CollectionAssert.AreEqual(new[] { 4 }, publishedCounts);
        });
    }

    [TestMethod]
    public void FailureFromAnInvalidatedBuildIsNotDisplayed()
    {
        RunOnSta(() =>
        {
            using var entered = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            var first = true;
            using var fixture = new Fixture(buildData: (sources, indexes, token) =>
            {
                if (first)
                {
                    first = false;
                    entered.Set();
                    if (!release.Wait(TimeSpan.FromSeconds(5), CancellationToken.None))
                        throw new TimeoutException();
                    throw new IOException("stale failure");
                }
                return BuildSnapshot(sources, indexes, token);
            });
            fixture.Merged.IsActive = true;
            try
            {
                WaitFor(() => entered.IsSet);
                fixture.Merged.AvailableDocuments[2].IsSelected = false;
            }
            finally { release.Set(); }
            WaitFor(() => !fixture.Merged.IsLoading && fixture.Merged.TotalLineCount == 8);
            Assert.IsNull(fixture.Merged.RebuildError);
        });
    }

    [TestMethod]
    public void ThreadIdentitySurvivesSourceSnapshotsAndSearchKeepsAllMatches()
    {
        RunOnSta(() =>
        {
            using var fixture = new Fixture();
            fixture.Enable();
            var merged = fixture.Merged;
            fixture.Main.IsGroupByThread = true;
            merged.CurrentItemIndex = 0;
            var previous = (MergedLineViewModel)merged.Lines[0];
            fixture.Change(() => merged.AvailableDocuments[2].IsSelected = false);
            var current = (MergedLineViewModel)merged.Lines[0];
            Assert.AreNotSame(previous.Source, current.Source);
            Assert.IsTrue(previous.HasSameThread(current, merged.ThreadFieldIndex));
            using var search = new MergedSearchDocumentViewModel(merged, new SearchPattern("match", false, false));
            WaitFor(() => !search.IsSearching);
            Assert.AreEqual(8, search.Lines.Count);
        });
    }

    [TestMethod]
    public void ColorRulesUpdateExistingContainersWithoutRebuildingRows()
    {
        RunOnSta(() =>
        {
            using var fixture = new Fixture();
            fixture.Enable();
            var merged = fixture.Merged;
            var snapshot = merged.GetSearchSnapshot();
            var revision = merged.Revision;
            merged.SetColorSettings(new ColorRuleSet(new Platform.Colors.Configuration.ColorSettings { Rules = [] }, new Platform.WpfColorValidator()));
            var list = new Controls.ListControls.ListView();
            var row = new LogListViewItem(list) { Content = merged.Lines[0] };
            var root = new Border { Child = row };
            root.SetBinding(Colors.ColorSettings.ColorSettingsProperty,
                new Binding(nameof(merged.ColorSettings)) { Source = merged });
            var window = new Window
            {
                Content = root,
                Width = 400,
                Height = 100,
                Left = -10000,
                Top = -10000,
                ShowInTaskbar = false,
                ShowActivated = false
            };
            try
            {
                window.Show();
                var originalForeground = row.Foreground;
                foreach (var color in new[] { "White", "Yellow" })
                {
                    merged.SetColorSettings(new ColorRuleSet(new Platform.Colors.Configuration.ColorSettings
                    {
                        Rules = [new Platform.Colors.Configuration.ColorRule
                        { RegexString = ".*", ForegroundColor = color, BackgroundColor = "Black" }]
                    }, new Platform.WpfColorValidator()));
                    window.UpdateLayout();
                    Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
                    Assert.AreEqual((Color)ColorConverter.ConvertFromString(color), ((SolidColorBrush)row.Foreground).Color);
                    Assert.AreEqual(System.Windows.Media.Colors.Black, ((SolidColorBrush)row.Background).Color);
                }
                merged.SetColorSettings(new ColorRuleSet(new Platform.Colors.Configuration.ColorSettings { Rules = [] }, new Platform.WpfColorValidator()));
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
                Assert.AreSame(originalForeground, row.Foreground);
                Assert.AreSame(snapshot, merged.GetSearchSnapshot());
                Assert.AreEqual(revision, merged.Revision);
            }
            finally { window.Close(); }
        });
    }

    private static MergedDataSnapshot BuildSnapshot(MergedDocumentItem[] sources, MergeSource[] indexes,
        CancellationToken token)
    {
        var lines = MergedLineOrder.Build(indexes, [], token).ToArray();
        return new MergedDataSnapshot(lines, sources, MergedLineOrder.BuildTimeIndex(lines), [],
            indexes.All(index => index.HasTime), indexes.Select(index => index.LineCount).ToArray());
    }

    private sealed class Fixture : IDisposable
    {
        private readonly TestServices.TestApp _app;
        private readonly string _directory = Path.Combine(Path.GetTempPath(), "loggrokx-merge-rebuild-" + Guid.NewGuid().ToString("N"));
        public MainWindowViewModel Main { get; }
        public MergedViewModel Merged { get; }

        public Fixture(bool plainLast = false, int linesPerSource = 4, bool waitForLoading = true,
            Func<MergedDocumentItem[], MergeSource[], CancellationToken, MergedDataSnapshot>? buildData = null)
        {
            Directory.CreateDirectory(_directory);
            var settingsPath = Path.Combine(_directory, "appsettings.yaml");
            File.Copy(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..",
                "LogGrokX", "appsettings.yaml")), settingsPath);
            var settings = ApplicationSettings.LoadFromFile(settingsPath);
            settings.SelectedProfile = "Venn";
            _app = new TestServices.TestApp(settings);
            Main = _app.Main;
            Merged = buildData == null ? Main.MergedViewModel : new MergedViewModel(Main.Documents,
                TestServices.CreateAutocompleteCache(), TestServices.CreateSavedSearchStore(), settings,
                new ThreadGroupingService(settings), new TimelinePlacementService(settings), buildData, new Platform.WpfColorValidator(),
                new Platform.WpfUiDispatcher(Dispatcher.CurrentDispatcher), TestServices.Dialogs, Main.BulkOperations);
            for (var source = 0; source < 3; source++)
            {
                var path = Path.Combine(_directory, $"sample-{source}.log");
                var lines = Enumerable.Range(0, linesPerSource).Select(line => plainLast && source == 2 ? $"plain match {line}" :
                    new DateTime(2026, 10, 22).AddSeconds(line * 3 + source).ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)
                    + $" - [INFO] - [1:{source + 1}:{line % 2 + 1}:M:U] - [process.exe] - [{(line % 2 == 0 ? "IPC" : "FS")}] - match {line}");
                File.WriteAllLines(path, lines);
                Main.AddDocument(path);
            }
            if (waitForLoading)
                WaitFor(() => Main.Documents.All(document => !document.LogViewModel.IsLoading));
        }

        public void Enable()
        {
            if (ReferenceEquals(Merged, Main.MergedViewModel))
                Main.IsMergedView = true;
            else
                Merged.IsActive = true;
            WaitFor(() => !Merged.IsLoading && Merged.TotalLineCount == 12);
        }

        public void Change(Action action)
        {
            var revision = Merged.Revision;
            action();
            WaitFor(() => !Merged.IsLoading && Merged.Revision > revision);
        }

        public void Dispose()
        {
            if (!ReferenceEquals(Merged, Main.MergedViewModel))
                Merged.Dispose();
            _app.Dispose();
            Directory.Delete(_directory, true);
        }
    }

    private static void WaitFor(Func<bool> ready) =>
        WpfTest.PumpUntil(ready, "Merged operation did not finish");

    private static void RunOnSta(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            try { action(); }
            catch (Exception exception) { error = exception; }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error != null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
    }
}
