using System;
using System.Threading;
using System.Threading.Tasks;
using LogGrokX.Data;
using LogGrokX.Symbols;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Tests;

[TestClass]
public class SettingsMonitorTests
{
    [TestMethod]
    public void ConcurrentPublishersCannotLoseVersionsOrTearSnapshots()
    {
        var monitor = new SettingsMonitor();
        var notifications = 0;
        monitor.Changed += () =>
        {
            Interlocked.Increment(ref notifications);
            var current = monitor.Current;
            Assert.AreEqual(current.Detection.Pem, current.Symbols.Enabled);
            Assert.AreEqual(current.Text.BigLineSize.ToString(), current.Symbols.SymbolPath);
        };

        Parallel.For(1, 1001, i =>
        {
            var enabled = i % 2 == 0;
            monitor.Publish(enabled ? BinaryDetectionOptions.All : BinaryDetectionOptions.None,
                new ValueMapper(null), SymbolOptions.Default with { Enabled = enabled, SymbolPath = i.ToString() },
                new TextOptions(ViewSettings.ViewBigLine.Break, i));
        });

        Assert.AreEqual(1000L, monitor.Current.Version);
        Assert.AreEqual(1000, notifications);
    }

    [TestMethod]
    public void SavePublishesOnceAndOnlyToItsOwnCells()
    {
        using var first = new ApplicationSettings(TestEnvironment.NewPath("appsettings.yaml"));
        using var second = new ApplicationSettings(TestEnvironment.NewPath("appsettings.yaml"));
        using var left = new DisplaySettingsMonitor(TestServices.Inline, settings: first.Monitor);
        using var right = new DisplaySettingsMonitor(TestServices.Inline, settings: second.Monitor);
        const string text = "SGVsbG8sIHdvcmxkIQ==";
        var a = new LinePartViewModel(1, text, left);
        var b = new LinePartViewModel(1, text, right);
        var calls = 0;
        void Count() => calls++;
        first.Monitor.Changed += Count;
        first.Monitor.Changed += Count;
        first.Monitor.Changed -= Count;

        first.ApplyDisplaySettings(new ViewSettings { DetectBinary = false, BigLineSize = 12 },
            new SymbolSettings { Enabled = false }, []);
        Assert.AreEqual(1, calls);
        Assert.IsFalse(a.IsBase64);
        Assert.IsTrue(b.IsBase64);
        Assert.AreEqual(2, a.TextModel.Count);
        Assert.AreEqual(1, b.TextModel.Count);
        Assert.AreEqual(0L, second.Monitor.Current.Version);

        first.Monitor.Changed -= Count;
        first.Monitor.Publish(BinaryDetectionOptions.All);
        Assert.AreEqual(1, calls);
    }
}
