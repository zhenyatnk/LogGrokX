using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Threading;
using LogGrokX.Controls.GridView;
using LogGrokX.Platform;
using LogGrokX.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Tests;

[TestClass]
public sealed class ColumnWidthSettingsTests
{
    [TestMethod]
    [DoNotParallelize]
    public void EnablingPersistenceKeepsTheOpenGridAndSavesLaterResizesAutomatically()
    {
        MainWindowTests.RunWithDocument(MainWindowTests.WriteLog(10), 10, (app, list, _) =>
        {
            var path = TestEnvironment.NewPath("ColumnWidths.json");
            var settings = app.Resolve<ApplicationSettings>();
            settings.StartColumnWidthPersistence(path, app.Resolve<IUiDispatcher>());
            WpfTest.PumpUntil(() => list.ColumnSettings?.ColumnWidths != null);
            var document = app.Main.CurrentDocument!;
            var format = document.LogViewModel.MetaInformation.LineRegex;
            var grid = (GridView)list.View;
            var time = grid.Columns.OfType<LogGridViewColumn>().Single(column => column.FieldName == "Time");
            time.Width = 214;
            WpfTest.Flush();
            var before = grid.Columns.Select(column => column.ActualWidth).ToArray();
            Assert.IsFalse(File.Exists(path));

            var editor = app.Resolve<SettingsViewModel>();
            editor.View.RememberColumnWidths = true;
            Assert.IsTrue(editor.Save(), editor.ValidationMessage);
            WpfTest.Flush();
            Assert.AreSame(document, app.Main.CurrentDocument);
            Assert.AreSame(grid, list.View);
            CollectionAssert.AreEqual(before, grid.Columns.Select(column => column.ActualWidth).ToArray());
            Assert.AreEqual(214, ReadTimeWidth());

            time.Width = 240;
            time.Width = 265;
            Assert.AreEqual(214, ReadTimeWidth());
            WpfTest.PumpUntil(() => ReadTimeWidth() == 265);

            time.Width = 280;
            editor.View.RememberColumnWidths = false;
            Assert.IsTrue(editor.Save());
            WpfTest.Flush();
            Assert.IsFalse(File.Exists(path));
            Assert.AreEqual(280, time.ActualWidth);

            double ReadTimeWidth()
            {
                using var restored = new ApplicationSettings();
                restored.ViewSettings.RememberColumnWidths = true;
                restored.LoadColumnWidths(path);
                return restored.GetColumnSettings(format).ManualWidths["Time"];
            }
        });
    }

    [TestMethod]
    public void ReloadingTheSettingOnAWorkerSavesCurrentWidthsOnTheDispatcher()
    {
        WpfTest.Run(() =>
        {
            const string key = "Settings:ViewSettings:RememberColumnWidths";
            var path = TestEnvironment.NewPath("ColumnWidths.json");
            var configuration = new ConfigurationBuilder().AddInMemoryCollection().Build();
            using var settings = ApplicationSettings.LoadFromConfiguration(configuration, TestEnvironment.NewPath("appsettings.yaml"));
            settings.StartColumnWidthPersistence(path, new WpfUiDispatcher(Dispatcher.CurrentDispatcher));
            var columns = settings.GetColumnSettings("format");
            columns.SetManualWidth("Time", 123);

            configuration[key] = "true";
            Task.Run(configuration.Reload).GetAwaiter().GetResult();
            WpfTest.Flush();
            Assert.IsTrue(File.Exists(path));
            Assert.AreEqual(123, columns.ManualWidths["Time"]);

            configuration[key] = "false";
            Task.Run(configuration.Reload).GetAwaiter().GetResult();
            WpfTest.Flush();
            Assert.IsFalse(File.Exists(path));
            Assert.AreEqual(123, columns.ManualWidths["Time"]);
        });
    }

    [TestMethod]
    [DoNotParallelize]
    public void SettingsEditorEnablesPersistenceAndDisablingItClearsSavedWidths()
    {
        WpfTest.Run(() =>
        {
            var path = TestEnvironment.NewPath("appsettings.yaml");
            var widths = TestEnvironment.NewPath("ColumnWidths.json");
            File.WriteAllText(path, "Settings:\n  ViewSettings:\n    LogFontSize: 12\n");
            using (var settings = ApplicationSettings.LoadFromFile(path))
            using (var app = new TestServices.TestApp(settings))
            {
                var editor = app.Resolve<SettingsViewModel>();
                Assert.IsFalse(editor.View.RememberColumnWidths);
                settings.GetColumnSettings("first").SetManualWidth("Time", 123);
                settings.GetColumnSettings("second").SetManualWidth("Time", 234);
                app.Main.MergedViewModel.ColumnSettings.SetManualWidth("Time", 345);
                editor.View.RememberColumnWidths = true;
                Assert.IsFalse(settings.ViewSettings.RememberColumnWidths);
                Assert.IsTrue(editor.Save());
                settings.SaveColumnWidths(widths);
            }

            using (var settings = ApplicationSettings.LoadFromFile(path))
            {
                settings.LoadColumnWidths(widths);
                using var app = new TestServices.TestApp(settings);
                var editor = app.Resolve<SettingsViewModel>();
                Assert.IsTrue(editor.View.RememberColumnWidths);
                Assert.AreEqual(123, settings.GetColumnSettings("first").ManualWidths["Time"]);
                Assert.AreEqual(234, settings.GetColumnSettings("second").ManualWidths["Time"]);
                Assert.AreEqual(345, app.Main.MergedViewModel.ColumnSettings.ManualWidths["Time"]);
                editor.View.RememberColumnWidths = false;
                Assert.IsTrue(editor.Save());
                settings.SaveColumnWidths(widths);
            }

            using var next = ApplicationSettings.LoadFromFile(path);
            Assert.IsFalse(next.ViewSettings.RememberColumnWidths);
            Assert.IsFalse(File.Exists(widths));
        });
    }

    [TestMethod]
    public void DisabledSettingIgnoresExistingFile()
    {
        var path = TestEnvironment.NewPath("ColumnWidths.json");
        File.WriteAllText(path, """{"format":{"Time":120}}""");
        using var settings = new ApplicationSettings();
        settings.LoadColumnWidths(path);
        Assert.IsEmpty(settings.GetColumnSettings("format").ManualWidths);
    }

    [TestMethod]
    public void InvalidSavedWidthsDoNotPreventAutomaticSizing()
    {
        var path = TestEnvironment.NewPath("ColumnWidths.json");
        using var settings = new ApplicationSettings();
        settings.ViewSettings.RememberColumnWidths = true;
        File.WriteAllText(path, "{ broken");
        settings.LoadColumnWidths(path);
        Assert.IsEmpty(settings.GetColumnSettings("format").ManualWidths);

        File.WriteAllText(path, """{"format":{"Time":-2,"Message":0,"Level":80},"other":null}""");
        settings.LoadColumnWidths(path);
        var widths = settings.GetColumnSettings("format").ManualWidths;
        Assert.HasCount(1, widths);
        Assert.AreEqual(80, widths["Level"]);
    }
}
