#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Threading;
using LogGrokX.Controls;
using LogGrokX.Controls.ListControls;
using LogGrokX.Controls.TextRender;
using LogGrokX.Data;
using LogGrokX.Data.Index;
using LogGrokX.Data.Tests;
using LogGrokX.Filter;
using LogGrokX.Localization;
using LogGrokX.Platform;
using LogGrokX.Search;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Tests;

[TestClass]
public class SearchDocumentViewModelTests
{
    [STATestMethod(UseSTASynchronizationContext = true)]
    public async Task ChangingLineAndTimeRangesRestartsSearchWithTheSamePattern()
    {
        using var log = new SearchLog("INFO needle zero", "WARN needle one", "INFO other", "INFO needle three", "WARN needle four");
        log.Finish();
        var search = log.StartSearch();
        await log.AssertMatchesAsync(search, 0, 1, 3, 4);
        search.FindNext();
        Assert.AreEqual(0, search.CurrentMatchLine);

        log.Filter.SetLineRange(1, 4);
        Assert.IsNull(search.CurrentItemIndex);
        await log.AssertMatchesAsync(search, 1, 3);

        log.Filter.SetTimeRange(log.Time.GetTicksAt(3), log.Time.GetTicksAt(4));
        await log.AssertMatchesAsync(search, 3, 4);

        log.Filter.ClearTimeRange();
        log.Filter.ClearLineRange();
        await log.AssertMatchesAsync(search, 0, 1, 3, 4);

        search.SearchPattern = new SearchPattern("other", false, false);
        await log.AssertMatchesAsync(search, 2);
        Assert.AreEqual("other (1)", search.Title);
        Assert.IsTrue(search.HighlightRegex!.IsMatch("INFO other"));
    }

    [STATestMethod(UseSTASynchronizationContext = true)]
    public async Task ExclusionsUpdateBucketsAndNavigationUsesOriginalLineNumbers()
    {
        using var log = new SearchLog("INFO needle", "WARN needle", "INFO other", "INFO needle", "WARN needle");
        log.Finish();
        var search = log.StartSearch();
        await log.AssertMatchesAsync(search, 0, 1, 3, 4);
        Assert.AreEqual(Strings.Format("MatchCount", 4), search.MatchCounterText);

        var originalLine = -1;
        var resultIndex = -1;
        var positionChanges = 0;
        search.NavigateToIndexRequested += line => originalLine = line;
        search.NavigateToLineRequest.Navigate += (index, _) => resultIndex = index;
        search.MatchPositionChanged += () => positionChanges++;

        search.FindPrevious();
        Assert.AreEqual((4, 3), (originalLine, resultIndex));
        Assert.AreEqual(Strings.Format("MatchPosition", 4, 4), search.MatchCounterText);
        search.FindNext();
        Assert.AreEqual((0, 0), (originalLine, resultIndex));

        log.Filter[(0, "WARN")] = false;
        await log.AssertMatchesAsync(search, 0, 3);
        Assert.AreEqual(0, resultIndex);
        await search.BucketsUpdateTask;
        CollectionAssert.AreEqual(new[] { 0, 600 }, EnabledBuckets(search));
        search.FindPrevious(0);
        Assert.AreEqual((3, 1), (originalLine, resultIndex));
        search.FindNext(4);
        Assert.AreEqual((0, 0), (originalLine, resultIndex));
        search.FindNext(1);
        Assert.AreEqual((3, 1), (originalLine, resultIndex));

        search.ItemActivatedCommand.Execute(new object());
        search.ItemActivatedCommand.Execute(search.Lines[0]);
        Assert.AreEqual(0, search.CurrentMatchLine);
        Assert.AreEqual(0, originalLine);
        Assert.AreEqual(6, positionChanges);

        log.Filter[(0, "INFO")] = false;
        await log.AssertMatchesAsync(search);
        Assert.AreEqual(-1, search.CurrentMatchLine);
        Assert.AreEqual(string.Empty, search.MatchCounterText);
        await search.BucketsUpdateTask;
        Assert.AreEqual(0, EnabledBuckets(search).Length);
        search.FindPrevious();
        Assert.AreEqual(0, originalLine);
    }

    [STATestMethod(UseSTASynchronizationContext = true)]
    public async Task OutdatedFilteredBucketsAreNotPublished()
    {
        using var log = new SearchLog("INFO needle", "WARN needle", "INFO other", "INFO needle", "WARN needle");
        log.Finish();
        var search = log.StartSearch();
        await log.AssertMatchesAsync(search, 0, 1, 3, 4);

        log.Filter[(0, "WARN")] = false;
        var outdated = search.BucketsUpdateTask;
        log.Filter.ClearAllExclusions();
        await outdated;
        CollectionAssert.AreEqual(new[] { 0, 200, 600, 800 }, EnabledBuckets(search));

        log.Filter[(0, "WARN")] = false;
        outdated = search.BucketsUpdateTask;
        search.SearchPattern = new SearchPattern("other", false, false);
        Assert.AreEqual(0, EnabledBuckets(search).Length);
        await outdated;
        await log.AssertMatchesAsync(search, 2);
        await search.BucketsUpdateTask;
        CollectionAssert.AreEqual(new[] { 400 }, EnabledBuckets(search));

        log.Filter[(0, "INFO")] = false;
        outdated = search.BucketsUpdateTask;
        log.SearchTabs.CloseDocumentCommand.Execute(search);
        await outdated;
        CollectionAssert.AreEqual(new[] { 400 }, EnabledBuckets(search));
    }

    [STATestMethod(UseSTASynchronizationContext = true)]
    public async Task SearchPublishesMoreMatchesAsTheFileAndIndexGrow()
    {
        using var log = new SearchLog(["INFO needle first", .. Enumerable.Repeat("INFO other", 256)]);
        var search = log.StartSearch();
        await WaitForAsync(() => search.Lines.Count == 1 && search.IsSearching);
        Assert.AreEqual(0, ((LineViewModel)search.Lines[0]).Index);
        Assert.IsFalse(log.Model.WaitForSearches(TimeSpan.Zero));

        log.Append("WARN needle appended", "INFO other");
        log.Finish();
        await log.AssertMatchesAsync(search, 0, 257);
        CollectionAssert.AreEqual(new[] { 0, 992 }, EnabledBuckets(search));
    }

    [STATestMethod(UseSTASynchronizationContext = true)]
    public async Task ClosingTheSearchTabCancelsItsWorkerAndDetachesFilterEvents()
    {
        using var log = new SearchLog(["INFO needle first", .. Enumerable.Repeat("INFO other", 256)]);
        var search = log.StartSearch();
        await WaitForAsync(() => search.Lines.Count == 1);
        Assert.IsFalse(log.Model.WaitForSearches(TimeSpan.Zero));
        var searchUpdate = search.SearchUpdateTask;
        Assert.IsFalse(searchUpdate.IsCompleted);
        var notifications = 0;
        search.PropertyChanged += (_, _) => notifications++;

        log.SearchTabs.CloseDocumentCommand.Execute(search);
        Assert.AreEqual(0, log.SearchTabs.Documents.Count);
        Assert.IsTrue(log.Model.WaitForSearches(TimeSpan.FromSeconds(5)), "Closing left the search worker running.");
        log.Filter[(0, "INFO")] = false;
        log.Filter.SetLineRange(0, 1);
        log.Filter.SetTimeRange(log.Time.GetTicksAt(0), log.Time.GetTicksAt(1));
        log.Append("INFO needle after close");
        log.Finish();

        await searchUpdate.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreSame(searchUpdate, search.SearchUpdateTask);
        Assert.AreEqual(0, notifications);
        Assert.AreEqual(1, search.Lines.Count);
        Assert.IsTrue(log.Model.WaitForSearches(TimeSpan.Zero));
    }

    [STATestMethod(UseSTASynchronizationContext = true)]
    public async Task SearchCanRetryTheSamePatternAfterAReadFailure()
    {
        const string line = "INFO needle";
        using var log = new SearchLog(line);
        log.Finish();
        File.WriteAllText(log.FilePath, "");
        var search = log.StartSearch();

        await WaitForAsync(() => search.SearchError != null);
        Assert.AreEqual(Strings.Get("SearchFailed"), search.SearchError);
        Assert.IsNull(search.HighlightRegex);
        Assert.AreEqual(0, search.Lines.Count);
        Assert.AreEqual(0, search.MatchBuckets.Length);
        Assert.AreEqual(0.0, search.SearchProgress);
        log.Filter.ClearAllExclusions();

        File.WriteAllText(log.FilePath, line + "\n");
        search.SearchPattern = search.SearchPattern.Clone();
        await log.AssertMatchesAsync(search, 0);
        Assert.IsNotNull(search.HighlightRegex);
    }

    [STATestMethod(UseSTASynchronizationContext = true)]
    public async Task SelectedMatchLinesStopsEnumeratingAt4096AndClearsWithSelection()
    {
        using var log = new SearchLog(Enumerable.Repeat("INFO needle", 4100).ToArray());
        log.Finish();
        var search = log.StartSearch();
        await WaitForAsync(() => search.Lines.Count == 4100);
        var changes = 0;
        search.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(search.SelectedMatchLines))
                changes++;
        };

        var visited = 0;
        IEnumerable<object> Selection()
        {
            yield return new object();
            foreach (var line in search.Lines)
            {
                visited++;
                yield return line;
            }
        }

        var selection = Selection();
        search.SelectedItems = selection;
        Assert.AreSame(selection, search.SelectedItems);
        Assert.AreEqual(4096, visited);
        CollectionAssert.AreEqual(Enumerable.Range(0, 4096).ToArray(), search.SelectedMatchLines.ToArray());
        CollectionAssert.AreEqual(search.SelectedMatchLines.ToArray(), log.SearchTabs.CurrentSelectedMatchLines.ToArray());

        search.SelectedItems = selection;
        Assert.AreEqual(1, changes);
        search.SelectedItems = null;
        Assert.AreEqual(0, search.SelectedMatchLines.Count);
        Assert.AreEqual(2, changes);
    }

    private static int[] EnabledBuckets(SearchDocumentViewModel search) => Enumerable.Range(0, search.MatchBuckets.Length)
        .Where(index => search.MatchBuckets[index]).ToArray();

    private static async Task WaitForAsync(Func<bool> ready)
    {
        var started = Stopwatch.GetTimestamp();
        while (!ready() && Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(10))
            await Task.Delay(10);
        Assert.IsTrue(ready(), "The search did not reach the expected state.");
    }

    private sealed class SearchLog : IDisposable
    {
        private readonly LogMetaInformation _meta = TestHelpers.CreateMeta(@"^(?<Level>[A-Z]+) (?<Message>.*)$", ["Level"]);
        private readonly LineIndex _lineIndex = new();
        private readonly Indexer _indexer = new();
        private readonly LineProvider _provider;
        private readonly LogGridModel _grid;
        private long _fileLength;
        private int _lastLength;
        private int _nextLine;

        public SearchLog(params string[] initialLines)
        {
            FilePath = TestHelpers.WriteTempFile(string.Empty);
            Append(initialLines);
            var file = new LogFile(FilePath, 0);
            _provider = new LineProvider(_lineIndex, file);
            Model = new LogModelFacade(file, _lineIndex, _provider, new RegexBasedLineParser(_meta), _indexer, _meta);
            Filter = new FilterSettings(_indexer, _meta);
            var columns = new ColumnSettings();
            _grid = new LogGridModel(_meta, columns);
            var dispatcher = new WpfUiDispatcher(Dispatcher.CurrentDispatcher);
            var operations = new BulkOperationService(dispatcher);
            SearchTabs = new SearchViewModel(pattern => new SearchDocumentViewModel(Model, Filter, _grid, pattern,
                new Selection(), columns, new TransformationPerformer([]), Time, new TextViewSharedFoldingState(),
                TestServices.DisplaySettings, operations), TestServices.CreateAutocompleteCache(), TestServices.CreateSavedSearchStore(),
                dispatcher, TestServices.Dialogs);
        }

        public string FilePath { get; }
        public LogModelFacade Model { get; }
        public FilterSettings Filter { get; }
        public TimeIndex Time { get; } = new();
        public SearchViewModel SearchTabs { get; }

        public SearchDocumentViewModel StartSearch()
        {
            SearchTabs.RestoreSearches([new UpdateRestartSearch("needle", false, false)], 0);
            return (SearchDocumentViewModel)SearchTabs.CurrentDocument!;
        }

        public void Append(params string[] lines)
        {
            var bytes = Encoding.UTF8.GetBytes(string.Join('\n', lines) + "\n");
            using (var stream = new FileStream(FilePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
                stream.Write(bytes);

            foreach (var line in lines)
            {
                _indexer.Add(TestHelpers.CreateIndexKey(_meta, line, out _), _nextLine++);
                Time.Add(_nextLine * TimeSpan.TicksPerSecond);
                _lineIndex.Add(_fileLength);
                _lastLength = Encoding.UTF8.GetByteCount(line) + 1;
                _fileLength += _lastLength;
            }
        }

        public void Finish()
        {
            _lineIndex.Finish(_lastLength);
        }

        public async Task AssertMatchesAsync(SearchDocumentViewModel search, params int[] expected)
        {
            await WaitForAsync(() => search.SearchError != null || Model.WaitForSearches(TimeSpan.Zero) &&
                !search.IsIndeterminateProgress && !search.IsSearching && search.Lines.Count == expected.Length);
            Assert.IsNull(search.SearchError);
            CollectionAssert.AreEqual(expected, search.Lines.Cast<LineViewModel>().Select(row => row.Index).ToArray());
            Assert.IsNotNull(search.CustomView);
            Assert.AreSame(_grid.ColumnSettings, search.ColumnSettings);
            Assert.IsNotNull(search.FoldingState);
        }

        public void Dispose()
        {
            SearchTabs.Dispose();
            Model.WaitForSearches(TimeSpan.FromSeconds(5));
            _grid.Dispose();
            _provider.Dispose();
            _indexer.Dispose();
            File.Delete(FilePath);
        }
    }
}
