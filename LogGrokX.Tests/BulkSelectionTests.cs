#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using LogGrokX.Controls.ListControls;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Tests;

[TestClass]
public sealed class BulkSelectionTests
{
    [STATestMethod]
    public void MarkedLinesCopyAvailabilityUsesTheCurrentSelection()
    {
        var list = new MarkedLinesListView { ItemsSource = new[] { "first", "last" } };
        Assert.IsFalse(RoutedCommands.CopyToClipboard.CanExecute(null, list));
        list.SelectedIndex = 1;
        Assert.IsTrue(RoutedCommands.CopyToClipboard.CanExecute(null, list));
        list.UnselectAll();
        Assert.IsFalse(RoutedCommands.CopyToClipboard.CanExecute(null, list));
    }

    [TestMethod]
    public async Task CopyUsesBoundedWorkAndPreservesLineFormatting()
    {
        var clipboard = string.Empty;

        var result = await BulkSelection.CopyAsync(new[] { "one  ", "t\0w\0\0o\0", null, "three \0 " },
            text => clipboard = text, CancellationToken.None);

        Assert.AreEqual(BulkCopyResult.Copied, result);
        Assert.AreEqual("one\r\ntwo\r\n\r\nthree \r\n", clipboard);
    }

    [TestMethod]
    public async Task ClipboardLimitUsesCleanedTextLength()
    {
        var clipboard = string.Empty;
        var lines = new[] { new string('\0', BulkSelection.MaxClipboardCharacters) };

        var result = await BulkSelection.CopyAsync(lines, value => clipboard = value, CancellationToken.None);

        Assert.AreEqual(BulkCopyResult.Copied, result);
        Assert.AreEqual("\r\n", clipboard);
    }

    [TestMethod]
    public async Task OversizedClipboardTextIsRejectedBeforeClipboardAccess()
    {
        var clipboardCalls = 0;
        var lines = new[] { new string('x', BulkSelection.MaxClipboardCharacters) };

        var result = await BulkSelection.CopyAsync(lines, _ => clipboardCalls++, CancellationToken.None);

        Assert.AreEqual(BulkCopyResult.TooLarge, result);
        Assert.AreEqual(0, clipboardCalls);
    }

    [TestMethod]
    public void ProcessingReportsCompletedBatches() => WpfTest.RunAsync(async () =>
    {
        var reports = new List<long>();

        await BulkSelection.ProcessAsync(Enumerable.Range(0, 300), _ => { }, CancellationToken.None,
            reports.Add);

        CollectionAssert.AreEqual(new long[] { 128, 256 }, reports);
    });

    [TestMethod]
    public void ProcessingLetsBindingAndRenderWorkRunBetweenBatches()
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                var dispatcher = Dispatcher.CurrentDispatcher;
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));

                var completed = false;
                var bindingRanBeforeCompletion = false;

                dispatcher.BeginInvoke(new Action(async () =>
                {
                    await BulkSelection.ProcessAsync(Enumerable.Range(0, 1024), _ => { }, CancellationToken.None);
                    completed = true;
                }), DispatcherPriority.Normal);

                dispatcher.BeginInvoke(new Action(() => bindingRanBeforeCompletion = !completed),
                    DispatcherPriority.DataBind);

                dispatcher.BeginInvoke(
                    new Action(() => dispatcher.BeginInvokeShutdown(DispatcherPriority.Background)),
                    DispatcherPriority.ApplicationIdle);

                Dispatcher.Run();

                Assert.IsTrue(bindingRanBeforeCompletion,
                    "Bulk processing starved binding/render work on the UI thread.");
            }
            catch (Exception exception)
            {
                error = exception;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error != null)
            ExceptionDispatchInfo.Capture(error).Throw();
    }

    [TestMethod]
    public void ProcessingDoesNotFetchNextItemAfterCancellation() => WpfTest.RunAsync(async () =>
    {
        using var cancellation = new CancellationTokenSource();
        var lines = new CancellationAwareEnumerable<int>(Enumerable.Range(0, 300), cancellation.Token);

        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => BulkSelection.ProcessAsync(lines,
            _ => { }, cancellation.Token, processed =>
            {
                if (processed == 128)
                    cancellation.Cancel();
            }));
    });

    [TestMethod]
    public void SavingDoesNotFetchNextItemAfterCancellation() => WpfTest.RunAsync(async () =>
    {
        using var cancellation = new CancellationTokenSource();
        var lines = new CancellationAwareEnumerable<string?>(Enumerable.Range(0, 300).Select(index => $"line {index}"), cancellation.Token);
        var path = Path.Combine(Path.GetTempPath(), $"loggrokx-cancel-copy-{Guid.NewGuid():N}.txt");
        try
        {
            await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => BulkSelection.SaveAsync(lines,
                path, cancellation.Token, processed =>
                {
                    if (processed == 128)
                        cancellation.Cancel();
                }));
        }
        finally
        {
            File.Delete(path);
        }
    });

    [TestMethod]
    public void ReadFailureDoesNotPublishClipboardOrReplaceExport() => WpfTest.RunAsync(async () =>
    {
        var directory = Directory.CreateTempSubdirectory("LogGrokX.ExportTests-").FullName;
        var path = Path.Combine(directory, "selection.txt");
        try
        {
            const string original = "previous export";
            File.WriteAllText(path, original);
            var clipboardChanged = false;

            await Assert.ThrowsExactlyAsync<IOException>(() => BulkSelection.CopyAsync(
                UnreadableSelection(), _ => clipboardChanged = true, CancellationToken.None));
            await Assert.ThrowsExactlyAsync<IOException>(() => BulkSelection.SaveAsync(
                UnreadableSelection(), path, CancellationToken.None));

            Assert.IsFalse(clipboardChanged);
            Assert.AreEqual(original, File.ReadAllText(path));
            CollectionAssert.AreEqual(new[] { path }, Directory.GetFiles(directory));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    });

    private static IEnumerable<string> UnreadableSelection()
    {
        for (var i = 0; i < 256; i++)
            yield return $"line {i}";

        throw new IOException("Log file changed");
    }

    [TestMethod]
    public void SavingWritesAllLinesInBatches() => WpfTest.RunAsync(async () =>
    {
        var path = Path.Combine(Path.GetTempPath(), $"loggrokx-selection-{Guid.NewGuid():N}.txt");
        try
        {
            await BulkSelection.SaveAsync(
                Enumerable.Range(0, 300).Select(index => $"line {index}  "), path, CancellationToken.None);

            var lines = File.ReadAllLines(path);
            Assert.AreEqual(300, lines.Length);
            Assert.AreEqual("line 0", lines[0]);
            Assert.AreEqual("line 299", lines[^1]);
        }
        finally
        {
            File.Delete(path);
        }
    });

    private sealed class CancellationAwareEnumerable<T>(IEnumerable<T> items, CancellationToken cancellationToken) : IEnumerable<T>
    {
        public IEnumerator<T> GetEnumerator()
        {
            foreach (var item in items)
            {
                if (cancellationToken.IsCancellationRequested)
                    throw new InvalidOperationException("The next item was fetched after cancellation.");
                yield return item;
            }
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
