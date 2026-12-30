#nullable enable
using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using DryIoc;
using LogGrokX.Data;
using LogGrokX.Symbols;
using Microsoft.Extensions.Configuration;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Tests;

[TestClass]
public class SettingsMonitorTests
{
    [TestMethod]
    public void SymbolClientIsOnlyAvailableByKey()
    {
        using var settings = new ApplicationSettings(TestEnvironment.NewPath("appsettings.yaml"));
        using var container = new Container();
        Bootstrap.App.RegisterDependencies(container, settings, TestServices.Inline, TestServices.Desktop);
        Assert.IsNull(container.Resolve<HttpClient>(IfUnresolved.ReturnDefault));
        var client = container.Resolve<HttpClient>(Bootstrap.App.SymbolClientKey);
        Assert.AreEqual(TimeSpan.FromMinutes(5), client.Timeout);
        Assert.AreEqual("Microsoft-Symbol-Server/10.0.0.0 LogGrokX", client.DefaultRequestHeaders.UserAgent.ToString());
        var display = container.Resolve<DisplaySettingsMonitor>();
        Assert.AreSame(container.Resolve<CallStackSymbolService>(), display.Symbols);
        Assert.AreSame(settings.Monitor, display.Settings);
    }

    [TestMethod]
    public void ChangingOnlyCollapseToLinesPublishesNewSnapshot()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection().Build();
        using var settings = ApplicationSettings.LoadFromConfiguration(configuration,
            TestEnvironment.NewPath("appsettings.yaml"));
        var initial = settings.Monitor.Current;
        SettingsSnapshot? published = null;
        settings.Monitor.Changed += () => published = settings.Monitor.Current;

        settings.ApplyDisplaySettings(new ViewSettings { CollapseToLines = 5 }, new SymbolSettings(), null);

        Assert.IsNotNull(published);
        Assert.AreEqual(initial.Version + 1, published.Version);
        Assert.AreEqual(5, published.Text.CollapseToLines);
        Assert.AreNotEqual(initial.Text, published.Text);
    }

    [TestMethod]
    public void SaveAndReloadReleaseSettingsLockBeforeNotifyingSubscribers()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection().Build();
        using var settings = ApplicationSettings.LoadFromConfiguration(configuration, TestEnvironment.NewPath("appsettings.yaml"));
        var folding = settings.Monitor.FoldingLayout;
        var calls = 0;
        void OnChanged()
        {
            calls++;
            var save = Task.Run(() => settings.ApplyDisplaySettings(settings.ViewSettings, settings.SymbolSettings, null));
            Assert.IsTrue(save.Wait(TimeSpan.FromSeconds(5)), "A subscriber blocked a concurrent save.");
        }

        settings.Monitor.Changed += OnChanged;
        settings.ProfilesChanged += OnChanged;
        folding.PropertyChanged += (_, _) => OnChanged();
        settings.ApplyDisplaySettings(new ViewSettings { BigLineSize = 12 }, new SymbolSettings(), null);
        Assert.AreEqual(1, calls);
        configuration["Settings:ViewSettings:BigLineSize"] = "0";
        configuration["Settings:ViewSettings:UseMessageFoldingGutter"] = (!folding.UseMessageGutter).ToString();
        configuration.Reload();
        Assert.AreEqual(4, calls);
        Assert.AreEqual(12, settings.Monitor.Current.Text.BigLineSize);
        settings.Dispose();
        settings.ApplyDisplaySettings(new ViewSettings(), new SymbolSettings(), []);
        Assert.AreEqual(4, calls);
    }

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
