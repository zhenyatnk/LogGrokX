#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Threading;
using System.Xml.Linq;
using LogGrokX.Data;
using LogGrokX.Localization;
using LogGrokX.MarkedLines;
using LogGrokX.Platform;
using LogGrokX.Search;
using LogGrokX.Theming;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Tests;

[TestClass]
[DoNotParallelize]
public class DocumentLoadingLifecycleTests
{
    [TestMethod]
    public void DocumentScopesShareApplicationServicesButReleaseTheirOwnFiles()
    {
        RunOnDispatcher(() =>
        {
            var firstPath = Path.GetTempFileName();
            var secondPath = Path.GetTempFileName();
            try
            {
                File.WriteAllText(firstPath, "first");
                File.WriteAllText(secondPath, "second");
                var settings = new ApplicationSettings(TestEnvironment.NewPath("appsettings.yaml"));
                using var app = new TestServices.TestApp(settings);
                var profile = settings.GetSelectedProfile();
                using var first = app.Open(firstPath, profile);
                using var second = app.Open(secondPath, profile);
                var a = first.GetDocumentViewModel();
                var b = second.GetDocumentViewModel();

                Assert.AreSame(a, first.GetDocumentViewModel());
                Assert.AreSame(a.DisplaySettings, b.DisplaySettings);
                Assert.AreSame(app.Main.BulkOperations, b.LogViewModel.BulkOperations);
                Assert.AreNotSame(a.Indexer, b.Indexer);
                Assert.AreNotSame(a.MarkedLines, b.MarkedLines);
                Assert.AreNotSame(a.FoldingState, b.FoldingState);
                Assert.AreNotSame(a.TimeIndex, b.TimeIndex);
                Assert.AreNotSame(a.SearchViewModel, b.SearchViewModel);

                first.Dispose();
                using var exclusive = File.Open(firstPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                Assert.IsTrue(PumpUntil(() => !b.LogViewModel.IsLoading, TimeSpan.FromSeconds(10)));
                Assert.AreEqual("second", b.GetTransformedLine(0));
            }
            finally
            {
                File.Delete(firstPath);
                File.Delete(secondPath);
            }
        });
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ClosingDocument_ReleasesLoadingResources(bool waitUntilLoaded)
    {
        RunOnDispatcher(() =>
        {
            var fileName = Path.Combine(Path.GetTempPath(), $"loggrokx-close-{Guid.NewGuid():N}.log");
            try
            {
                var lineCount = WriteLog(fileName, waitUntilLoaded ? 4 : 96);
                var settings = new ApplicationSettings(TestEnvironment.NewPath("appsettings.yaml"))
                {
                    Profiles =
                    [
                        new ProfileSettings
                        {
                            Name = "Lifecycle test",
                            InheritLegacySettings = false,
                            LogFormats =
                            [
                                new LogFormat
                                {
                                    Regex = @"^(?<Time>\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\.\d{3}) (?<Level>\S+) (?<Thread>\S+) (?<Component>\S+) (?<Message>.*)",
                                    IndexedFields = ["Level", "Thread", "Component"],
                                    TimeField = "Time",
                                    TimeFormat = "yyyy-MM-dd HH:mm:ss.fff"
                                }
                            ]
                        }
                    ],
                    SelectedProfile = "Lifecycle test"
                };
                using var testApp = new TestServices.TestApp(settings);
                var viewModel = testApp.Main;

                var references = OpenAndCloseDocument(viewModel, fileName, lineCount, waitUntilLoaded);

                using (var stream = new FileStream(fileName, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    Assert.IsTrue(stream.CanRead);

                PumpUntil(() =>
                {
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    GC.Collect();
                    return references.Values.All(reference => !reference.IsAlive);
                }, TimeSpan.FromSeconds(3));

                foreach (var (name, reference) in references)
                    Assert.IsFalse(reference.IsAlive, $"{name} is retained after closing the document.");
                Assert.AreEqual(0, viewModel.Documents.Count);
                GC.KeepAlive(viewModel);
            }
            finally
            {
                File.Delete(fileName);
            }
        });
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void TruncatedLogReportsReadErrorAndCanBeReopened(bool useGrid)
    {
        RunOnDispatcher(() =>
        {
            var fileName = Path.Combine(Path.GetTempPath(), $"loggrokx-truncate-{Guid.NewGuid():N}.log");
            try
            {
                const int lineCount = 300;
                File.WriteAllLines(fileName, Enumerable.Range(0, lineCount).Select(index => $"line {index}"));
                using var settings = new ApplicationSettings(TestEnvironment.NewPath("appsettings.yaml"));
                using var testApp = new TestServices.TestApp(settings);
                var viewModel = testApp.Main;
                viewModel.AddDocument(fileName);
                var document = viewModel.CurrentDocument;
                Assert.IsNotNull(document);
                Assert.IsTrue(PumpUntil(() => !document.LogViewModel.IsLoading, TimeSpan.FromSeconds(10)));
                Assert.AreEqual(lineCount, document.LineCount);
                StringAssert.Contains(document.GetTransformedLine(0), "line 0");
                Assert.IsFalse(document.HasFileReadError);
                var notifications = 0;
                var dispatcher = Dispatcher.CurrentDispatcher;
                document.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == nameof(DocumentViewModel.HasFileReadError))
                    {
                        Assert.IsTrue(dispatcher.CheckAccess());
                        notifications++;
                    }
                };

                using (var stream = new FileStream(fileName, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
                    stream.SetLength(0);

                if (useGrid)
                {
                    var grid = document.LogViewModel.Lines;
                    var row = (BaseLogLineViewModel)grid[grid.Count - 1];
                    Assert.ThrowsExactly<IOException>(() => row.GetCopyText(false, null));
                    Assert.ThrowsExactly<IOException>(() => row.GetCopyText(true, null));
                }
                else
                {
                    Assert.AreEqual(string.Empty, document.GetTransformedLine(lineCount - 1));
                }

                Assert.IsTrue(document.HasFileReadError);
                Assert.IsTrue(PumpUntil(() => notifications == 1, TimeSpan.FromSeconds(5)));
                Assert.AreEqual(string.Empty, document.GetTransformedLine(0));

                viewModel.Documents.Remove(document);
                File.WriteAllText(fileName, "replacement");
                viewModel.AddDocument(fileName);
                var reopened = viewModel.CurrentDocument;
                Assert.IsNotNull(reopened);
                Assert.IsTrue(PumpUntil(() => !reopened.LogViewModel.IsLoading, TimeSpan.FromSeconds(10)));
                Assert.IsFalse(reopened.HasFileReadError);
                Assert.AreEqual("replacement", reopened.GetTransformedLine(0));
            }
            finally
            {
                File.Delete(fileName);
            }
        });
    }

    [TestMethod]
    public void InterruptedLoadingShowsTheLoadedPartAndReportsTheError()
    {
        RunOnDispatcher(() =>
        {
            var fileName = Path.Combine(Path.GetTempPath(), $"loggrokx-interrupted-{Guid.NewGuid():N}.log");
            try
            {
                var lineCount = WriteLog(fileName, 4);
                using var settings = new ApplicationSettings(TestEnvironment.NewPath("appsettings.yaml"));
                using var testApp = new TestServices.TestApp(settings);
                DocumentViewModel document;
                var notifications = new List<string?>();
                using (var locked = new FileStream(fileName, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
                {
                    locked.Lock(3 * 1024 * 1024, 1);
                    testApp.Main.AddDocument(fileName);
                    document = testApp.Main.CurrentDocument!;
                    Assert.IsNotNull(document);
                    document.PropertyChanged += (_, args) => notifications.Add(args.PropertyName);
                    Assert.IsTrue(PumpUntil(() => !document.LogViewModel.IsLoading, TimeSpan.FromSeconds(10)));
                }

                Assert.IsTrue(document.LineCount > 0 && document.LineCount < lineCount);
                Assert.IsTrue(document.HasLoadError);
                StringAssert.StartsWith(document.LoadErrorMessage, GetFormatPrefix("LogLoadFailed"));
                CollectionAssert.Contains(notifications, nameof(DocumentViewModel.HasLoadError));
                CollectionAssert.Contains(notifications, nameof(DocumentViewModel.LoadErrorMessage));
                Assert.IsFalse(document.HasFileReadError);
                StringAssert.EndsWith(document.GetTransformedLine(document.LineCount - 1).TrimEnd(), "xxx");

                testApp.Main.Documents.Remove(document);
                testApp.Main.AddDocument(fileName);
                var reopened = testApp.Main.CurrentDocument!;
                Assert.IsTrue(PumpUntil(() => !reopened.LogViewModel.IsLoading, TimeSpan.FromSeconds(10)));
                Assert.AreEqual(lineCount, reopened.LineCount);
                Assert.IsFalse(reopened.HasLoadError);
                Assert.IsNull(reopened.LoadErrorMessage);
            }
            finally
            {
                File.Delete(fileName);
            }
        });
    }

    [TestMethod]
    public void InterruptedLoadingWithoutLinesDoesNotClaimThatAPartIsShown()
    {
        RunOnDispatcher(() =>
        {
            var fileName = Path.Combine(Path.GetTempPath(), $"loggrokx-interrupted-{Guid.NewGuid():N}.log");
            try
            {
                File.WriteAllText(fileName, new string('x', 4 * 1024 * 1024));
                using var settings = new ApplicationSettings(TestEnvironment.NewPath("appsettings.yaml"));
                using var testApp = new TestServices.TestApp(settings);
                using var locked = new FileStream(fileName, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
                locked.Lock(3 * 1024 * 1024, 1);
                testApp.Main.AddDocument(fileName);
                var document = testApp.Main.CurrentDocument!;
                Assert.IsNotNull(document);
                Assert.IsTrue(PumpUntil(() => !document.LogViewModel.IsLoading, TimeSpan.FromSeconds(10)));

                Assert.AreEqual(0, document.LineCount);
                Assert.IsTrue(document.HasLoadError);
                StringAssert.StartsWith(document.LoadErrorMessage, GetFormatPrefix("LogLoadFailedEmpty"));
                testApp.Main.Documents.Remove(document);
            }
            finally
            {
                File.Delete(fileName);
            }
        });
    }

    private static string GetFormatPrefix(string key) => Strings.Get(key).Split("{0}")[0];

    [TestMethod]
    public void LoadErrorBannerFollowsTheDocumentState()
    {
        RunOnDispatcher(() =>
        {
            var template = XDocument.Load(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
                "..", "..", "..", "..", "LogGrokX", "Styles", "DocumentTemplate.xaml")));
            var element = template.Descendants().Single(item => item.Name.LocalName == "Border" &&
                item.Attribute("Visibility")?.Value.Contains("HasLoadError") == true);
            var context = new ParserContext();
            context.XmlnsDictionary.Add("", "http://schemas.microsoft.com/winfx/2006/xaml/presentation");
            var host = (Grid)XamlReader.Parse("<Grid><Grid.Resources><BooleanToVisibilityConverter " +
                "xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' x:Key='BooleanToVisibilityConverter' />" +
                $"</Grid.Resources>{element}</Grid>", context);
            var banner = (Border)host.Children[0];

            host.DataContext = new { HasLoadError = true, LoadErrorMessage = "partial" };
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
            Assert.AreEqual(Visibility.Visible, banner.Visibility);
            Assert.AreEqual("partial", ((TextBlock)banner.Child).Text);

            host.DataContext = new { HasLoadError = false, LoadErrorMessage = (string?)null };
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
            Assert.AreEqual(Visibility.Collapsed, banner.Visibility);
        });
    }

    [TestMethod]
    public void OpeningEmptyFile_MarksDocumentAsEmpty()
    {
        RunOnDispatcher(() =>
        {
            var fileName = Path.Combine(Path.GetTempPath(), $"loggrokx-empty-{Guid.NewGuid():N}.log");
            try
            {
                File.WriteAllBytes(fileName, Array.Empty<byte>());
                var settings = new ApplicationSettings(TestEnvironment.NewPath("appsettings.yaml"))
                {
                    Profiles =
                    [
                        new ProfileSettings
                        {
                            Name = "Empty file test",
                            InheritLegacySettings = false,
                            LogFormats =
                            [
                                new LogFormat
                                {
                                    Regex = @"^(?<Message>.*)",
                                    IndexedFields = [],
                                    TimeField = string.Empty,
                                    TimeFormat = string.Empty
                                }
                            ]
                        }
                    ],
                    SelectedProfile = "Empty file test"
                };
                using var testApp = new TestServices.TestApp(settings);
                var viewModel = testApp.Main;

                viewModel.AddDocument(fileName);
                var document = viewModel.CurrentDocument;
                Assert.IsNotNull(document);
                Assert.IsTrue(PumpUntil(() => !document.LogViewModel.IsLoading, TimeSpan.FromSeconds(10)));

                Assert.AreEqual(0, document.LineCount);
                Assert.IsTrue(document.IsFileEmpty);
            }
            finally
            {
                File.Delete(fileName);
            }
        });
    }

    [TestMethod]
    public void RestoringDocument_AppliesStateAndWaitsForLoadingBeforeNavigation()
    {
        RunOnDispatcher(() =>
        {
            var fileName = Path.Combine(Path.GetTempPath(), $"loggrokx-restore-{Guid.NewGuid():N}.log");
            File.WriteAllLines(fileName, Enumerable.Range(0, 8).Select(index => $"line {index}"));
            try
            {
                using var testApp = new TestServices.TestApp(new ApplicationSettings(TestEnvironment.NewPath("appsettings.yaml")));
                var viewModel = testApp.Main;
                var state = new UpdateRestartDocument(fileName)
                {
                    Searches =
                    [
                        new UpdateRestartSearch("line 1", true, false),
                        new UpdateRestartSearch("line [24]", false, true)
                    ],
                    CurrentSearchIndex = 1,
                    MarkedLines = [1, 6],
                    CurrentLine = 6,
                    ScrollPosition = 2
                };

                viewModel.RestoreDocuments([state]);
                var document = viewModel.CurrentDocument!;
                var currentIndex = -2;
                var scrollIndex = -2;
                document.LogViewModel.NavigateToLineRequest.RestorePosition += (current, scroll) =>
                    (currentIndex, scrollIndex) = (current, scroll);

                Assert.IsTrue(PumpUntil(() => !document.LogViewModel.IsLoading && currentIndex != -2,
                    TimeSpan.FromSeconds(10)));
                Assert.AreEqual(2, document.SearchViewModel.Documents.Count);
                Assert.AreEqual("line [24]", document.SearchViewModel.TextToSearch);
                Assert.IsFalse(document.SearchViewModel.CurrentDocument!.SearchPattern.IsCaseSensitive);
                Assert.IsTrue(document.SearchViewModel.CurrentDocument.SearchPattern.UseRegex);
                CollectionAssert.AreEqual(new[] { 1, 6 }, document.MarkedLines.Snapshot().ToArray());
                Assert.AreEqual(6, currentIndex);
                Assert.AreEqual(2, scrollIndex);
            }
            finally
            {
                File.Delete(fileName);
            }
        });
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Dictionary<string, WeakReference> OpenAndCloseDocument(MainWindowViewModel viewModel,
        string fileName, int totalLineCount, bool waitUntilLoaded)
    {
        viewModel.AddDocument(fileName);
        var document = viewModel.CurrentDocument!;
        Assert.IsNotNull(document);
        Assert.IsTrue(PumpUntil(() => waitUntilLoaded
            ? !document.LogViewModel.IsLoading
            : document.LineCount >= 10000, TimeSpan.FromSeconds(10)));
        if (!waitUntilLoaded)
            Assert.IsTrue(document.LineCount < totalLineCount, "The document must be closed before loading finishes.");

        var references = new Dictionary<string, WeakReference>
        {
            [nameof(DocumentViewModel)] = new(document),
            [nameof(LogViewModel)] = new(document.LogViewModel),
            ["Indexer"] = new(document.Indexer),
            [nameof(TimeIndex)] = new(document.TimeIndex)
        };

        viewModel.CurrentDocument = null;
        viewModel.Documents.Remove(document);
        viewModel.OnDocumentCloseCommand.Execute(document);
        return references;
    }

    private static int WriteLog(string fileName, int sizeMiB)
    {
        var line = "2026-01-01 12:34:56.789 INFO 123 Component " + new string('x', 64) + "\r\n";
        var buffer = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat(line, 8192)));
        using var stream = File.Create(fileName);
        var lineCount = 0;
        while (stream.Length < (long)sizeMiB * 1024 * 1024)
        {
            stream.Write(buffer);
            lineCount += 8192;
        }
        return lineCount;
    }

    private static bool PumpUntil(Func<bool> condition, TimeSpan timeout)
    {
        var frame = new DispatcherFrame();
        var stopwatch = Stopwatch.StartNew();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(20) };
        timer.Tick += (_, _) =>
        {
            if (condition() || stopwatch.Elapsed >= timeout)
                frame.Continue = false;
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
        timer.Stop();
        return condition();
    }

    private static void RunOnDispatcher(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            try
            {
                action();
            }
            catch (Exception exception)
            {
                error = exception;
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        })
        { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.IsTrue(thread.Join(TimeSpan.FromSeconds(30)), "Document loading or closing did not finish.");
        if (error != null)
            throw error;
    }
}
