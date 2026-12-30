#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using LogGrokX.Platform;
using LogGrokX.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Tests;

[TestClass]
public sealed class SettingsSaveErrorTests
{
    private readonly string _path = TestEnvironment.NewPath("appsettings.yaml");

    [TestInitialize]
    public void CreateSettings() => File.WriteAllText(_path,
        "Settings:\n  Profiles:\n    - Name: First\n    - Name: Second\n  ViewSettings:\n    GroupByThread: false\n");

    [TestMethod]
    public void EverySaveErrorIsReportedOnceUntilASaveSucceeds()
    {
        using var settings = ApplicationSettings.LoadFromFile(_path);
        var errors = new List<Exception>();
        settings.SaveFailed += errors.Add;

        using (LockFile())
        {
            settings.SetSelectedProfile("Second");
            settings.SetLogFontSize(settings.ViewSettings.LogFontSize + 1);
            settings.SetGroupByThread(true);
        }
        Assert.HasCount(1, errors);
        Assert.IsInstanceOfType<IOException>(errors[0]);
        Assert.IsTrue(settings.ViewSettings.GroupByThread, "The change applies to the current session.");

        settings.SetTimelineAtTop(!settings.ViewSettings.TimelineAtTop);
        Assert.HasCount(1, errors);
        using (LockFile())
            settings.SetGroupByThread(false);
        Assert.HasCount(2, errors);
    }

    [TestMethod]
    public void MainWindowShowsTheSaveError() => WpfTest.Run(() =>
    {
        var dialogs = new WarningDialogs();
        using var app = new TestServices.TestApp(ApplicationSettings.LoadFromFile(_path), dialogs: dialogs);

        using (LockFile())
            app.Main.IsTimelineAtTop = !app.Main.IsTimelineAtTop;

        Assert.IsEmpty(dialogs.Warnings, "The message must not open inside the command.");
        WpfTest.PumpUntil(() => dialogs.Warnings.Count > 0);
        StringAssert.Contains(dialogs.Warnings[0], _path);
    });

    [TestMethod]
    public void SavingOnlyLanguageInSettingsWindowRestoresSaveErrorReporting() => WpfTest.Run(() =>
    {
        var settings = ApplicationSettings.LoadFromFile(_path);
        using var app = new TestServices.TestApp(settings);
        var errors = new List<Exception>();
        settings.SaveFailed += errors.Add;

        using (LockFile())
            app.Main.IsTimelineAtTop = !app.Main.IsTimelineAtTop;
        Assert.HasCount(1, errors);

        var dialog = app.Resolve<SettingsViewModel>();
        dialog.View.Language = "ru";
        Assert.IsTrue(dialog.Save());
        using var saved = ApplicationSettings.LoadFromFile(_path);
        Assert.AreEqual("ru", saved.ViewSettings.Language);

        using (LockFile())
            app.Main.IsTimelineAtTop = !app.Main.IsTimelineAtTop;
        Assert.HasCount(2, errors);
    });

    [TestMethod]
    public void SettingsWindowShowsTheErrorOnlyInItself() => WpfTest.Run(() =>
    {
        var settings = ApplicationSettings.LoadFromFile(_path);
        using var app = new TestServices.TestApp(settings);
        var errors = new List<Exception>();
        settings.SaveFailed += errors.Add;
        var dialog = app.Resolve<SettingsViewModel>();
        dialog.View.GroupByThread = true;

        using (LockFile())
            Assert.IsFalse(dialog.Save());

        StringAssert.Contains(dialog.ValidationMessage, _path);
        Assert.IsEmpty(errors);
        Assert.IsTrue(dialog.Save());
        Assert.IsTrue(ApplicationSettings.LoadFromFile(_path).ViewSettings.GroupByThread);

        using (LockFile())
            settings.SetGroupByThread(false);
        Assert.HasCount(1, errors);
    });

    private FileStream LockFile() => new(_path, FileMode.Open, FileAccess.Read, FileShare.None);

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
