#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using LogGrokX.Controls;
using LogGrokX.Data.Symbols;
using LogGrokX.Platform;
using LogGrokX.Symbols;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Wpf.Ui.Markup;

namespace LogGrokX.Tests;

[TestClass]
[DoNotParallelize]
public sealed class SymbolDownloadMonitorTests
{
    private const long Megabyte = 1024 * 1024;

    private readonly CultureInfo _culture = CultureInfo.CurrentUICulture;
    private readonly QueueDispatcher _dispatcher = new();

    [TestInitialize]
    public void Initialize() => CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en");

    [TestCleanup]
    public void Cleanup() => CultureInfo.CurrentUICulture = _culture;

    [TestMethod]
    public void IndicatorAppearsAfterDelayAndDisappearsWithTheLastDownload()
    {
        var monitor = new SymbolDownloadMonitor(_dispatcher);

        monitor.Report(new SymbolDownloadProgress(1, "a.pdb", SymbolDownloadState.Connecting));
        _dispatcher.Run();
        Assert.IsFalse(monitor.IsVisible);
        Assert.AreEqual(SymbolDownloadMonitor.IndicatorDelay, _dispatcher.Timers.Single().Interval);
        _dispatcher.Tick();
        Assert.IsTrue(monitor.IsVisible);

        monitor.Report(new SymbolDownloadProgress(2, "a.pdb", SymbolDownloadState.Connecting));
        monitor.Report(new SymbolDownloadProgress(1, "a.pdb", SymbolDownloadState.Finished));
        _dispatcher.Run();
        Assert.IsTrue(monitor.IsVisible);

        monitor.Report(new SymbolDownloadProgress(2, "a.pdb", SymbolDownloadState.Finished));
        _dispatcher.Run();
        Assert.IsFalse(monitor.IsVisible);
        Assert.IsFalse(_dispatcher.Timers.Any(timer => timer.IsEnabled));
    }

    [TestMethod]
    public void QuickDownloadDoesNotFlash()
    {
        var monitor = new SymbolDownloadMonitor(_dispatcher);
        var changes = new List<string?>();
        monitor.PropertyChanged += (_, e) => changes.Add(e.PropertyName);

        monitor.Report(new SymbolDownloadProgress(1, "a.pdb", SymbolDownloadState.Connecting));
        _dispatcher.Run();
        monitor.Report(new SymbolDownloadProgress(1, "a.pdb", SymbolDownloadState.Finished));
        _dispatcher.Run();
        _dispatcher.Tick();

        Assert.IsFalse(monitor.IsVisible);
        CollectionAssert.DoesNotContain(changes, nameof(monitor.IsVisible));
    }

    [TestMethod]
    public void StatusShowsSearchSizeAndPercent()
    {
        var monitor = new SymbolDownloadMonitor(_dispatcher);

        monitor.Report(new SymbolDownloadProgress(1, "ntdll.pdb", SymbolDownloadState.Connecting));
        _dispatcher.Run();
        Assert.AreEqual("Looking for ntdll.pdb", monitor.Text);
        Assert.IsTrue(monitor.IsIndeterminate);

        monitor.Report(new SymbolDownloadProgress(1, "ntdll.pdb", SymbolDownloadState.Downloading, 3 * Megabyte));
        _dispatcher.Run();
        Assert.AreEqual("3.0 MB \u00B7 ntdll.pdb", monitor.Text);
        Assert.AreEqual(0, monitor.Progress);

        monitor.Report(new SymbolDownloadProgress(1, "ntdll.pdb", SymbolDownloadState.Downloading, 5 * Megabyte, 20 * Megabyte));
        _dispatcher.Run();
        Assert.AreEqual("25% \u00B7 ntdll.pdb", monitor.Text);
        Assert.AreEqual(25, monitor.Progress);
        Assert.IsFalse(monitor.IsIndeterminate);
    }

    [TestMethod]
    public void SeveralDownloadsAreSummedAndListedInTheToolTip()
    {
        var monitor = new SymbolDownloadMonitor(_dispatcher);

        monitor.Report(new SymbolDownloadProgress(1, "a.pdb", SymbolDownloadState.Downloading, 10, 100));
        monitor.Report(new SymbolDownloadProgress(2, "b.pdb", SymbolDownloadState.Downloading, 290, 300));
        _dispatcher.Run();

        Assert.AreEqual("75% \u00B7 PDB files: 2", monitor.Text);
        Assert.AreEqual(75, monitor.Progress);
        Assert.AreEqual(string.Join(Environment.NewLine, "Downloading symbols", "10% \u00B7 a.pdb", "96% \u00B7 b.pdb"), monitor.ToolTip);

        monitor.Report(new SymbolDownloadProgress(3, "c.pdb", SymbolDownloadState.Connecting));
        _dispatcher.Run();
        Assert.IsTrue(monitor.IsIndeterminate);
        Assert.AreEqual(0, monitor.Progress);
        StringAssert.EndsWith(monitor.Text, "PDB files: 3");
    }

    [TestMethod]
    public void ReportsAreCoalescedIntoOneUiUpdate()
    {
        var monitor = new SymbolDownloadMonitor(_dispatcher);

        for (var received = 0; received <= 100; received++)
            monitor.Report(new SymbolDownloadProgress(1, "a.pdb", SymbolDownloadState.Downloading, received, 100));

        Assert.AreEqual(1, _dispatcher.PendingCount);
        Assert.AreEqual(string.Empty, monitor.Text);
        _dispatcher.Run();
        Assert.AreEqual("100% \u00B7 a.pdb", monitor.Text);
    }

    [TestMethod]
    public void ReportAfterDispatcherShutdownIsIgnored()
    {
        var monitor = new SymbolDownloadMonitor(_dispatcher);
        _dispatcher.IsShutDown = true;

        monitor.Report(new SymbolDownloadProgress(1, "a.pdb", SymbolDownloadState.Connecting));

        Assert.IsFalse(monitor.IsVisible);
    }

    [STATestMethod]
    public void IndicatorShowsProgressAndCancelsThroughTheCross()
    {
        var monitor = new SymbolDownloadMonitor(_dispatcher);
        var cancelled = 0;
        monitor.CancelRequested += () => cancelled++;
        var indicator = new SymbolDownloadIndicator { DataContext = monitor };
        var host = new Window
        {
            Content = indicator,
            Width = 300,
            Height = 100,
            Left = -10000,
            Top = -10000,
            WindowStartupLocation = WindowStartupLocation.Manual,
            ShowActivated = false,
            ShowInTaskbar = false
        };
        host.Resources.MergedDictionaries.Add(new ControlsDictionary());
        host.Resources["AccentFillColorDefaultBrush"] = Brushes.Blue;
        host.Show();
        try
        {
            var progress = (ProgressBar)indicator.FindName("DownloadProgress");
            var text = (TextBlock)indicator.FindName("StatusText");
            foreach (var percent in new[] { 0, 43, 100 })
            {
                monitor.Report(new SymbolDownloadProgress(1, "ntdll.pdb", SymbolDownloadState.Downloading, percent, 100));
                _dispatcher.Run();
                FlushBindings();
                indicator.UpdateLayout();

                var track = (FrameworkElement)progress.Template.FindName("PART_Track", progress);
                var bar = (Border)progress.Template.FindName("PART_Indicator", progress);
                Assert.AreEqual(track.ActualWidth * percent / 100, bar.ActualWidth, 1);
                Assert.AreSame(Brushes.Blue, ((Border)bar.Child).Background);
                Assert.AreEqual($"{percent}% \u00B7 ntdll.pdb", text.Text);
            }

            Assert.AreEqual(monitor.ToolTip, indicator.ToolTip);
            var cancel = (Button)indicator.FindName("CancelButton");
            Assert.AreEqual("Cancel symbol download", AutomationProperties.GetName(cancel));
            Assert.IsGreaterThan(0, cancel.ActualWidth);
            Assert.IsLessThanOrEqualTo(indicator.ActualWidth, cancel.TranslatePoint(new Point(cancel.ActualWidth, 0), indicator).X);
            ((IInvokeProvider)new ButtonAutomationPeer(cancel).GetPattern(PatternInterface.Invoke)).Invoke();
            FlushBindings();
            Assert.AreEqual(1, cancelled);
        }
        finally
        {
            host.Close();
        }
    }

    [STATestMethod]
    public void MainWindowUsesTheMonitorOfTheSymbolService()
    {
        using var app = new TestServices.TestApp();

        Assert.AreSame(app.Resolve<SymbolDownloadMonitor>(), app.Main.SymbolDownloads);
        Assert.IsFalse(app.Main.SymbolDownloads.IsVisible);
    }

    private static void FlushBindings() =>
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);

    private sealed class QueueDispatcher : IUiDispatcher
    {
        private readonly Queue<Action> _actions = new();

        public List<Timer> Timers { get; } = [];
        public bool IsShutDown { get; set; }
        public int PendingCount => _actions.Count;
        public bool CheckAccess() => false;

        public IDisposable Post(Action action)
        {
            if (IsShutDown)
                throw new InvalidOperationException();
            _actions.Enqueue(action);
            return new Timer(TimeSpan.Zero, action);
        }

        public IUiTimer CreateTimer(TimeSpan interval, Action tick, UiTimerPriority priority = UiTimerPriority.Normal)
        {
            var timer = new Timer(interval, tick);
            Timers.Add(timer);
            return timer;
        }

        public void Run()
        {
            while (_actions.TryDequeue(out var action))
                action();
        }

        public void Tick()
        {
            foreach (var timer in Timers.Where(timer => timer.IsEnabled).ToArray())
                timer.Tick();
        }
    }

    private sealed class Timer(TimeSpan interval, Action tick) : IUiTimer
    {
        public TimeSpan Interval { get; set; } = interval;
        public bool IsEnabled { get; private set; }
        public void Start() => IsEnabled = true;
        public void Stop() => IsEnabled = false;
        public void Dispose() => Stop();
        public void Tick() => tick();
    }
}
