#nullable enable

using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows.Threading;
using LogGrokX.Platform;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Tests;

// ВРЕМЕННЫЙ диагностический тест, будет удалён перед слиянием.
[TestClass]
public class RestartUpdateStressTests
{
    [TestMethod]
    public void StressRestartUpdateFileRelease()
    {
        var firstLocked = 0;
        var secondLocked = 0;
        var maxReleaseMs = 0L;
        const int iterations = 300;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                for (var i = 0; i < iterations; i++)
                {
                    var firstFile = Path.Combine(Path.GetTempPath(), $"stress-first-{Guid.NewGuid():N}.log");
                    var secondFile = Path.Combine(Path.GetTempPath(), $"stress-second-{Guid.NewGuid():N}.log");
                    File.WriteAllText(firstFile, "2026-01-01 00:00:00 INFO 1 First message");
                    File.WriteAllText(secondFile, "2026-01-01 00:00:00 INFO 2 Second message");
                    var updates = new TestServices.UpdatesStub();
                    updates.SetStatus(new UpdateStatus(UpdateState.Ready, "v2.0", 100));
                    using (var viewModel = TestServices.CreateMain(ApplicationSettings.Instance(), updates))
                    {
                        viewModel.AddDocument(firstFile);
                        var first = viewModel.CurrentDocument!;
                        WaitForLoading(first);
                        first.SearchViewModel.AppendToSearchCommand.Execute("first search");
                        first.SearchViewModel.SearchTextCommand.Execute("second search");
                        first.SearchViewModel.TextToSearch = "updated second search";
                        viewModel.AddDocument(secondFile);
                        WaitForLoading(viewModel.CurrentDocument!);
                        viewModel.UpdateCommand.Execute(null);
                    }

                    if (!TryDelete(firstFile)) { firstLocked++; maxReleaseMs = Math.Max(maxReleaseMs, WaitDelete(firstFile)); }
                    if (!TryDelete(secondFile)) { secondLocked++; maxReleaseMs = Math.Max(maxReleaseMs, WaitDelete(secondFile)); }
                }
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
            throw error;
        Assert.Fail($"STRESS iterations={iterations} firstLocked={firstLocked} secondLocked={secondLocked} maxReleaseMs={maxReleaseMs}");
    }

    private static bool TryDelete(string path)
    {
        try { File.Delete(path); return true; }
        catch (IOException) { return false; }
    }

    private static long WaitDelete(string path)
    {
        var sw = Stopwatch.StartNew();
        while (!TryDelete(path))
        {
            if (sw.ElapsedMilliseconds > 10_000) return -1;
            Thread.Sleep(1);
        }
        return sw.ElapsedMilliseconds;
    }

    private static void WaitForLoading(DocumentViewModel document)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (document.LogViewModel.IsLoading && DateTime.UtcNow < deadline)
        {
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Thread.Sleep(1);
        }
    }
}
