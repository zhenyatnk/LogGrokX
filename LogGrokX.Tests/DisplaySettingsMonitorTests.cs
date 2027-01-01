#nullable enable
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using LogGrokX.Data;
using LogGrokX.Platform;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Tests;

[TestClass]
public sealed class DisplaySettingsMonitorTests
{
    [TestMethod]
    public void BackgroundSettingsChangesAreDeliveredOnOwnerThread()
    {
        RunOnSta(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            using var monitor = new DisplaySettingsMonitor(new WpfUiDispatcher(dispatcher), new SettingsMonitor());
            var part = new LinePartViewModel(1, "SGVsbG8sIHdvcmxkIQ==", monitor);
            var threads = new List<int>();
            ((INotifyPropertyChanged)part).PropertyChanged += (_, _) => threads.Add(Environment.CurrentManagedThreadId);
            var owner = Environment.CurrentManagedThreadId;

            // LongRunning gives a new thread: a pool thread may already have a dispatcher from another test
            Task.Factory.StartNew(() =>
            {
                Assert.IsNull(Dispatcher.FromThread(Thread.CurrentThread));
                monitor.Settings.Publish(BinaryDetectionOptions.None);
                Assert.IsNull(Dispatcher.FromThread(Thread.CurrentThread));
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).GetAwaiter().GetResult();

            Assert.AreEqual(0, threads.Count);
            dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            Assert.IsGreaterThan(0, threads.Count);
            Assert.IsTrue(threads.TrueForAll(thread => thread == owner));
            Assert.IsFalse(part.IsBase64);
        });
    }

    [TestMethod]
    public void DisposalCancelsQueuedNotifications()
    {
        RunOnSta(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            using var monitor = new DisplaySettingsMonitor(new WpfUiDispatcher(dispatcher), new SettingsMonitor());
            var part = new LinePartViewModel(1, "SGVsbG8sIHdvcmxkIQ==", monitor);
            var changes = 0;
            part.PropertyChanged += (_, _) => changes++;
            Task.Run(() => monitor.Settings.Publish(BinaryDetectionOptions.None)).GetAwaiter().GetResult();
            monitor.Dispose();
            dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);

            Assert.AreEqual(0, changes);
            GC.KeepAlive(part);
        });
    }

    [TestMethod]
    public void RemovingOneEntryDoesNotTriggerAnotherSweepOnTheNextRegistration()
    {
        using var monitor = new DisplaySettingsMonitor(TestServices.Inline, new SettingsMonitor());
        var client = new LinePartViewModel(1, "value", monitor, detectBase64: false);
        var entries = GetClients(monitor);
        for (var i = 0; i < 256; i++)
            monitor.Register(client);

        entries[0].SetTarget(null!);
        monitor.Register(client);
        Assert.HasCount(256, entries);

        entries[0].SetTarget(null!);
        monitor.Register(client);
        Assert.HasCount(257, entries);
        for (var i = 0; i < 255; i++)
            monitor.Register(client);
        Assert.HasCount(511, entries);
        GC.KeepAlive(client);
    }

    [TestMethod]
    public void CleanupIntervalGrowsWithLiveClientsAndRefreshStillPrunesImmediately()
    {
        using var monitor = new DisplaySettingsMonitor(TestServices.Inline, new SettingsMonitor());
        var clients = new LinePartViewModel[1024];
        var notifications = 0;
        for (var i = 0; i < clients.Length; i++)
        {
            clients[i] = new LinePartViewModel(i, "text", monitor);
            clients[i].PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(LinePartViewModel.TextModel))
                    notifications++;
            };
        }
        monitor.Settings.Publish(BinaryDetectionOptions.None);
        Assert.AreEqual(clients.Length, notifications);

        var entries = GetClients(monitor);
        entries[0].SetTarget(null!);
        var extra = new LinePartViewModel(0, "test", monitor, detectBase64: false);
        for (var i = 0; i < 257; i++)
            monitor.Register(extra);
        Assert.HasCount(clients.Length + 257, entries);

        monitor.Settings.Publish(BinaryDetectionOptions.All);
        Assert.HasCount(clients.Length + 256, entries);
        Assert.AreEqual(2 * clients.Length - 1, notifications);
        GC.KeepAlive(clients);
        GC.KeepAlive(extra);
    }

    private static List<WeakReference<LinePartViewModel>> GetClients(DisplaySettingsMonitor monitor) =>
        (List<WeakReference<LinePartViewModel>>)typeof(DisplaySettingsMonitor)
            .GetField("_clients", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(monitor)!;

    [TestMethod]
    public void MonitorDoesNotKeepDiscardedCellsAlive()
    {
        using var monitor = new DisplaySettingsMonitor(TestServices.Inline, new SettingsMonitor());
        var cell = CreateWeakCell(monitor);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.IsFalse(cell.IsAlive);
        GC.KeepAlive(monitor);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CreateWeakCell(DisplaySettingsMonitor monitor) =>
        new(new LinePartViewModel(1, "value", monitor));

    private static void RunOnSta(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception e) { error = e; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error != null) ExceptionDispatchInfo.Capture(error).Throw();
    }
}
