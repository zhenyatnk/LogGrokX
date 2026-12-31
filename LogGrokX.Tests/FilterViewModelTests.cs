#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using LogGrokX.Controls.GridView;
using LogGrokX.Controls.ListControls;
using LogGrokX.Data;
using LogGrokX.Data.Index;
using LogGrokX.Filter;
using LogGrokX.Search;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Tests;

[TestClass]
public class FilterViewModelTests
{
    [STATestMethod]
    public async Task ExcludeAllButBuildsRemovableChipsAndMergedViewSkipsMissingFields()
    {
        var indexer = new TestIndexer(["INFO", "WARN", "ERROR"]);
        var meta = new LogMetaInformation(new LogFormat { Regex = "^(?<Level>.*)", IndexedFields = ["Level"] });
        var filters = new FilterSettings(indexer, meta);
        var operations = new BulkOperationService(new Platform.WpfUiDispatcher(Dispatcher.CurrentDispatcher));
        var command = new ExclusionCommand((field, allBut) => SelectionExclusion.ApplyAsync<string>(
            new[] { "WARN", "WARN" }, 2, this, operations, value => value, field, filters, allBut), true);
        await command.ExecuteAsync(0);
        CollectionAssert.AreEquivalent(new[] { "INFO", "ERROR" }, filters.Exclusions[0].ToArray());

        filters.SetExclusions(1, ["old field"]);
        var chips = new List<FilterChipViewModel>();
        FilterChipViewModel.Refresh(chips, filters, meta, skipUnknownFields: false);
        Assert.AreEqual(2, chips.Count);
        FilterChipViewModel.Refresh(chips, filters, meta, skipUnknownFields: true);
        Assert.AreEqual("Level", chips.Single().FieldName);
        chips.Single().RemoveCommand.Execute(null);
        Assert.IsFalse(filters.Exclusions.ContainsKey(0));
        Assert.IsTrue(filters.Exclusions.ContainsKey(1));
    }

    [TestMethod]
    public void ElementShowsItsShareAfterCalculation()
    {
        var time = new ManualTime();
        var indexer = new TestIndexer(["INFO", "WARN"]);
        var filters = new FilterSettings(indexer, new LogMetaInformation(new LogFormat { Regex = "^(?<Level>.*)", IndexedFields = ["Level"] }));
        var calls = 0;
        using var element = new ElementViewModel("INFO", 0, filters, () =>
        {
            Interlocked.Increment(ref calls);
            time.Now += TimeSpan.FromSeconds(10);
            return 42;
        }, time);
        using var changed = new AutoResetEvent(false);
        element.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ElementViewModel.Percent)) changed.Set();
        };

        _ = element.Percent;

        Assert.IsTrue(changed.WaitOne(TimeSpan.FromSeconds(30)));
        Assert.AreEqual(42, element.Percent);
        Assert.AreEqual(1, calls, "A slow calculation does not make its own result outdated.");

        time.Now += TimeSpan.FromSeconds(4);
        _ = element.Percent;
        Assert.IsTrue(changed.WaitOne(TimeSpan.FromSeconds(30)));
        Assert.AreEqual(2, calls, "An old share is calculated again.");
        element.IsActive = false;
        Assert.IsTrue(filters.HaveExclusions);
    }

    [TestMethod]
    public void ExclusionSnapshotsAreStableAcrossEdits()
    {
        var indexer = new TestIndexer(["INFO", "WARN"]);
        var meta = new LogMetaInformation(new LogFormat { Regex = "^(?<Level>.*)", IndexedFields = ["Level"] });
        var settings = new FilterSettings(indexer, meta);
        settings[(0, "INFO")] = true;
        Assert.IsFalse(settings.HaveExclusions);

        settings.SetExclusions(0, ["INFO"]);
        var original = settings.Exclusions;
        Assert.AreSame(original, settings.Exclusions);

        settings[(0, "WARN")] = false;
        var updated = settings.Exclusions;
        CollectionAssert.AreEqual(new[] { "INFO" }, original[0].ToArray());
        CollectionAssert.AreEquivalent(new[] { "INFO", "WARN" }, updated[0].ToArray());

        settings[(0, "INFO")] = true;
        settings[(0, "WARN")] = true;
        Assert.IsFalse(settings.HaveExclusions);
        Assert.AreEqual(0, settings.Exclusions.Count);
        Assert.AreEqual(2, updated[0].Count());
    }

    [TestMethod]
    public void ValuesReportedBySeveralSourcesAppearOnlyOnce()
    {
        RunOnSta(() =>
        {
            var indexer = new TestIndexer(["ERRO", "ERRO"]);
            using var filter = CreateFilter(indexer);
            Parallel.For(0, 30, i => indexer.Publish(i % 2 == 0 ? "ERRO" : "INFO"));
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);

            CollectionAssert.AreEquivalent(new[] { "ERRO", "INFO" }, filter.Elements.Select(item => item.Name).ToArray());
            filter.Elements.Single(item => item.Name == "ERRO").IsActive = false;
            Assert.IsTrue(filter.IsFilterApplied);
        });
    }

    [TestMethod]
    public void ValuesAddedWhileReadingSnapshotAreNotLostOrDuplicated()
    {
        RunOnSta(() =>
        {
            var indexer = new TestIndexer(["INFO", "info"]);
            indexer.ReadingSnapshot = () =>
            {
                indexer.Publish("INFO");
                indexer.Publish("WARN");
            };
            using var filter = CreateFilter(indexer);
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);

            CollectionAssert.AreEquivalent(new[] { "INFO", "info", "WARN" }, filter.Elements.Select(item => item.Name).ToArray());
        });
    }

    private static FilterViewModel CreateFilter(TestIndexer indexer)
    {
        var meta = new LogMetaInformation(new LogFormat { Regex = "^(?<Level>.*)", IndexedFields = ["Level"] });
        return new FilterViewModel("Level", new FilterSettings(indexer, meta), indexer, meta, new Platform.WpfUiDispatcher(Dispatcher.CurrentDispatcher));
    }

    [TestMethod]
    public void DisposingFilterRemovesSubscriptionsAndCancelsPendingUpdates()
    {
        RunOnSta(() =>
        {
            var indexer = new TestIndexer(["INFO"]);
            var meta = new LogMetaInformation(new LogFormat { Regex = "^(?<Level>.*)", IndexedFields = ["Level"] });
            var settings = new FilterSettings(indexer, meta);
            var filter = new FilterViewModel("Level", settings, indexer, meta, new Platform.WpfUiDispatcher(Dispatcher.CurrentDispatcher));
            var filterChanges = 0;
            var elementChanges = 0;
            filter.PropertyChanged += (_, _) => filterChanges++;
            filter.Elements[0].PropertyChanged += (_, _) => elementChanges++;
            indexer.Publish("WARN");
            filter.Dispose();
            filter.Dispose();
            Parallel.For(0, 30, _ => indexer.Publish("ERRO"));
            settings.AddExclusions(0, ["INFO"]);
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);

            Assert.AreEqual(0, indexer.SubscriberCount);
            CollectionAssert.AreEqual(new[] { "INFO" }, filter.Elements.Select(item => item.Name).ToArray());
            Assert.AreEqual(0, filterChanges);
            Assert.AreEqual(0, elementChanges);
        });
    }

    [TestMethod]
    [DoNotParallelize]
    public void RecreatedViewsReuseFiltersAndModelDisposalReleasesThem()
    {
        RunOnSta(() =>
        {
            var indexer = new TestIndexer(["INFO"]);
            var meta = new LogMetaInformation(new LogFormat { Regex = "^(?<Level>.*)", IndexedFields = ["Level"] });
            var settings = new FilterSettings(indexer, meta);
            var dispatcher = new Platform.WpfUiDispatcher(Dispatcher.CurrentDispatcher);
            using var model = new LogGridModel(meta, new ColumnSettings(),
                field => new FilterViewModel(field, settings, indexer, meta, dispatcher));
            FilterViewModel GetFilter()
            {
                var view = (GridView)GridViewFactory.CreateView(model, null);
                var template = view.Columns[^1].HeaderTemplate;
                template.Seal();
                return ((HeaderViewModel)((FrameworkElement)template.LoadContent()).DataContext).FilterViewModel!;
            }

            var first = GetFilter();
            for (var i = 0; i < 20; i++)
                Assert.AreSame(first, GetFilter());
            Assert.AreEqual(1, indexer.SubscriberCount);
            model.Dispose();
            Assert.AreEqual(0, indexer.SubscriberCount);
        });
    }

    [TestMethod]
    public void FilterRequiresItsProvidedDispatcherThread()
    {
        RunOnSta(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            var indexer = new TestIndexer(["INFO"]);
            var meta = new LogMetaInformation(new LogFormat { Regex = "^(?<Level>.*)", IndexedFields = ["Level"] });
            var settings = new FilterSettings(indexer, meta);
            // LongRunning gives a new thread: a pool thread may already have a dispatcher from another test
            Task.Factory.StartNew(() =>
            {
                Assert.IsNull(Dispatcher.FromThread(Thread.CurrentThread));
                Assert.ThrowsExactly<InvalidOperationException>(() =>
                    new FilterViewModel("Level", settings, indexer, meta, new Platform.WpfUiDispatcher(dispatcher)));
                Assert.IsNull(Dispatcher.FromThread(Thread.CurrentThread));
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).GetAwaiter().GetResult();
            Assert.AreEqual(0, indexer.SubscriberCount);
        });
    }

    [TestMethod]
    [DoNotParallelize]
    public void ClosingDocumentDisposesItsHeaderFilters()
    {
        RunOnSta(() =>
        {
            var path = Path.Combine(Path.GetTempPath(), $"loggrokx-filter-lifetime-{Guid.NewGuid():N}.log");
            File.WriteAllText(path, "INFO\n");
            DocumentViewModel? document = null;
            try
            {
                var settings = new ApplicationSettings(TestEnvironment.NewPath("appsettings.yaml"));
                var profile = new ProfileSettings
                {
                    Name = "test",
                    InheritLegacySettings = false,
                    LogFormats = [new LogFormat { Regex = "^(?<Level>.*)", IndexedFields = ["Level"] }]
                };
                using var app = new TestServices.TestApp(settings);
                using var container = app.Open(path, profile);
                document = container.GetDocumentViewModel();
                var view = (GridView)new LogGridViewConverter().Convert(document.LogViewModel.CustomView, typeof(GridView), null!, System.Globalization.CultureInfo.InvariantCulture);
                var template = view.Columns[^1].HeaderTemplate;
                template.Seal();
                var filter = ((HeaderViewModel)((FrameworkElement)template.LoadContent()).DataContext).FilterViewModel!;
                var changes = 0;
                filter.PropertyChanged += (_, _) => changes++;
                filter.SelectAllCommand.Execute(null);
                Assert.AreEqual(1, changes);
                container.Dispose();
                filter.SelectAllCommand.Execute(null);
                Assert.AreEqual(1, changes);
            }
            finally
            {
                document?.CloseFile();
                File.Delete(path);
            }
        });
    }

    private sealed class TestIndexer(string[] values) : IComponentIndexer
    {
        public Action? ReadingSnapshot { get; set; }
        public event Action<int, string>? ComponentAdded;
        public int SubscriberCount => ComponentAdded?.GetInvocationList().Length ?? 0;
        public void Publish(string value) => ComponentAdded?.Invoke(0, value);
        public IEnumerable<string> GetAllComponents(int componentNumber)
        {
            ReadingSnapshot?.Invoke();
            return values;
        }
        public int GetIndexCountForComponent(int componentIndex, string componentValue) => 1;
    }

    private static void RunOnSta(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception exception) { error = exception; }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error != null)
            ExceptionDispatchInfo.Capture(error).Throw();
    }

    private sealed class ManualTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
