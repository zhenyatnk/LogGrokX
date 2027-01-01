#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using LogGrokX.Data;
using LogGrokX.Diagnostics;
using LogGrokX.Filter;
using LogGrokX.Platform;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Tests;

[TestClass]
public sealed class BackgroundTaskTests
{
    [TestMethod]
    public void FailureOfABackgroundTaskDoesNotReachTheDispatcher() => WpfTest.Run(() =>
    {
        var unhandled = CollectUnhandledErrors();
        var failed = new TaskCompletionSource();
        failed.Task.LogFailure("Test");
        Task.FromException(new InvalidOperationException("sync")).LogFailure("Test");
        Task.FromCanceled(new(true)).LogFailure("Test");

        failed.SetException(new InvalidOperationException("async"));
        PumpAll();

        Assert.IsEmpty(unhandled);
    });

    [TestMethod]
    public void FailedShareOfAFilterValueShowsNoError() => WpfTest.Run(() =>
    {
        var unhandled = CollectUnhandledErrors();
        var filters = new FilterSettings(new Data.Index.Indexer(),
            new LogMetaInformation(new LogFormat { Regex = "^(?<Level>.*)", IndexedFields = ["Level"] }));
        var called = false;
        using var element = new ElementViewModel("INFO", 0, filters, () =>
        {
            called = true;
            throw new InvalidOperationException("share");
        });

        Assert.AreEqual(0, element.Percent);
        WpfTest.PumpUntil(() => called);
        PumpAll();

        Assert.IsEmpty(unhandled);
    });

    [TestMethod]
    public void FailureWhileLoadingIsShownAndEndsTheLoadingState() => WpfTest.Run(() =>
    {
        var unhandled = CollectUnhandledErrors();
        var dialogs = new WarningDialogs();
        using var app = new TestServices.TestApp(dialogs: dialogs);
        var path = TestEnvironment.NewPath("loading.log");
        File.WriteAllLines(path, ["line"]);
        using var container = app.Open(path, new ProfileSettings { Name = "Text", InheritLegacySettings = false });
        var view = container.GetDocumentViewModel().LogViewModel;
        WpfTest.PumpUntil(() => !view.IsLoading);
        view.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(LogViewModel.IsLoading) && view.IsLoading)
                throw new InvalidOperationException("broken view");
        };

        view.UpdateDocumentWhileLoadingAsync().LogFailure("Test");
        PumpAll();

        Assert.IsFalse(view.IsLoading);
        StringAssert.Contains(dialogs.Warnings.Single(), "broken view");
        Assert.IsEmpty(unhandled);
    });

    [TestMethod]
    public void FilterFinishedAfterClosingDoesNotChangeTheDocument() => CheckFilterCompletion(closeBeforeCompletion: true);

    [TestMethod]
    public void FilterFinishedWhileOpenUpdatesTheDocument() => CheckFilterCompletion(closeBeforeCompletion: false);

    private static void CheckFilterCompletion(bool closeBeforeCompletion) => WpfTest.RunAsync(async () =>
    {
        using var app = new TestServices.TestApp();
        var path = TestEnvironment.NewPath("closed.log");
        File.WriteAllLines(path, ["INFO a", "WARN b"]);
        using var container = app.Open(path, new ProfileSettings
        {
            Name = "Levels",
            InheritLegacySettings = false,
            LogFormats = [new LogFormat { Regex = "^(?<Level>\\w+) (?<Message>.*)", IndexedFields = ["Level"] }]
        });
        var view = container.GetDocumentViewModel().LogViewModel;
        WpfTest.PumpUntil(() => !view.IsLoading && view.Lines.Count == 2);
        view.SelectedItems = new[] { view.Lines[0] };
        var changes = 0;
        view.Lines.CollectionChanged += (_, _) => changes++;

        // UpdateFilteredCollection's StartNew inherits this scheduler and queues the filter behind this callback.
        await Task.Factory.StartNew(() =>
        {
            var exclusion = ((ExclusionCommand)view.ExcludeCommand).ExecuteAsync(0);
            Assert.IsTrue(exclusion.IsCompletedSuccessfully);
            Assert.IsTrue(view.HaveExclusions);
            Assert.AreEqual(0, changes);
            if (closeBeforeCompletion)
                container.Dispose();
        }, CancellationToken.None, TaskCreationOptions.None, TaskScheduler.FromCurrentSynchronizationContext());

        await Dispatcher.Yield(DispatcherPriority.Background);
        Assert.AreEqual(closeBeforeCompletion ? 0 : 1, changes);
        Assert.AreEqual(closeBeforeCompletion ? 2 : 1, view.Lines.Count);
    });

    private static List<Exception> CollectUnhandledErrors()
    {
        var errors = new List<Exception>();
        Dispatcher.CurrentDispatcher.UnhandledException += (_, args) =>
        {
            errors.Add(args.Exception);
            args.Handled = true;
        };
        return errors;
    }

    private static void PumpAll()
    {
        var started = Stopwatch.StartNew();
        WpfTest.PumpUntil(() => started.ElapsedMilliseconds > 300);
    }

    private sealed class WarningDialogs : IAppDialogs
    {
        public List<string> Warnings { get; } = [];
        public IReadOnlyList<string> SelectLogFiles() => [];
        public void ShowWarning(string message, string title) => Warnings.Add(message);
        public void ShowSettings() { }
        public void ShowSupport() { }
        public void ShowSavedSearches() { }
    }
}
