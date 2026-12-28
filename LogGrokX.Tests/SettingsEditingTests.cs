#nullable enable
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using LogGrokX.Data;
using LogGrokX.Localization;
using LogGrokX.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Tests;

[TestClass]
[DoNotParallelize]
public sealed class SettingsEditingTests
{
    [TestMethod]
    public void EveryOptionNotifiesOnceAndIsSaved() => WithSettings((app, settings) =>
    {
        foreach (var section in new ViewModelBase[] { settings.View, settings.Debug, settings.Symbols })
        {
            foreach (var property in section.GetType().GetProperties(BindingFlags.Instance | BindingFlags.Public)
                .Where(property => property.SetMethod is { IsPublic: true }))
            {
                var notified = 0;
                PropertyChangedEventHandler count = (_, e) => notified += e.PropertyName == property.Name ? 1 : 0;
                section.PropertyChanged += count;
                var original = property.GetValue(section);
                property.SetValue(section, original);
                Assert.AreEqual(0, notified, property.Name);
                property.SetValue(section, Change(property, original));
                Assert.AreEqual(1, notified, property.Name);
                section.PropertyChanged -= count;
                property.SetValue(section, original);
            }
        }

        settings.View.DetectBinary = !settings.View.DetectBinary;
        settings.View.LogFontSize = 17;
        settings.Symbols.CachePath = @"C:\symbols";
        Assert.IsTrue(settings.Save(), settings.ValidationMessage);

        using var saved = ApplicationSettings.LoadFromFile(settings.SettingsFileName);
        Assert.AreEqual(settings.View.DetectBinary, saved.ViewSettings.DetectBinary);
        Assert.AreEqual(17, saved.ViewSettings.LogFontSize);
    });

    [TestMethod]
    public void ValueMappingsAreExportedAndImported() => WithSettings((app, settings) =>
    {
        var directory = Path.GetDirectoryName(settings.SettingsFileName)!;
        settings.AddValueMappingCommand.Execute(null);
        settings.AddValueMappingCommand.Execute(null);
        Assert.AreEqual(2, settings.ValueMappings.Select(list => list.Name).Distinct().Count());
        settings.RemoveValueMappingCommand.Execute(null);
        settings.RemoveValueMappingCommand.Execute(null);
        settings.RemoveValueMappingCommand.Execute(null);
        Assert.IsNull(settings.SelectedValueMapping);

        settings.ImportValueMappings(
        [
            new ValueMappingList { Name = "Types", IgnoreCase = true, Fields = ["Message"], Items = [new ValueMappingItem { Value = "1", Mapping = "one" }] },
            new ValueMappingList { Name = "Codes", Enabled = false, Items = [new ValueMappingItem { Value = "5", Mapping = "denied" }] }
        ]);
        var one = Path.Combine(directory, "one.json");
        var all = Path.Combine(directory, "all.json");
        Assert.IsTrue(settings.ExportValueMappings(one, all: false));
        Assert.IsTrue(settings.ExportValueMappings(all, all: true));
        Assert.IsFalse(settings.ExportValueMappings(directory, all: true));
        StringAssert.StartsWith(settings.ValueMappingMessage, Strings.Format("ExportFailed", string.Empty).TrimEnd('.', ' '));

        settings.ValueMappings.Clear();
        Assert.IsTrue(settings.ImportValueMappings([one]));
        Assert.AreEqual("Codes", settings.ValueMappings.Single().Name);
        Assert.IsTrue(settings.ImportValueMappings([all]));
        Assert.AreEqual(Strings.Format("ImportReplaced", 2, 2, 1), settings.ValueMappingMessage);
        var types = settings.ValueMappings.Single(list => list.Name == "Types").ToData();
        Assert.IsTrue(types.IgnoreCase);
        CollectionAssert.AreEqual(new[] { "Message" }, types.Fields);
        Assert.AreEqual("one", types.Items.Single().Mapping);
        Assert.IsFalse(settings.ValueMappings.Single(list => list.Name == "Codes").ToData().Enabled);
    });

    [TestMethod]
    [DataRow("{\"0x1\": \"one\", \"0x2\": 2, \"0x3\": null}", "mapping", 3)]
    [DataRow("{\"name\": \"Named\", \"enabled\": \"false\", \"ignoreCase\": 1, \"fields\": \"A; B\", \"items\": {\"1\": \"one\"}}", "Named", 1)]
    [DataRow("[{\"Items\": null, \"Fields\": null, \"Enabled\": true}, ]", "mapping", 0)]
    public void HandWrittenMappingFilesAreAccepted(string json, string name, int items) => WithSettings((app, settings) =>
    {
        settings.ValueMappings.Clear();

        Assert.IsTrue(settings.ImportValueMappings([Write(settings, json)]), settings.ValueMappingMessage);

        var list = settings.ValueMappings.Single().ToData();
        Assert.AreEqual(name, list.Name);
        Assert.HasCount(items, list.Items);
    });

    [TestMethod]
    [DataRow("5")]
    [DataRow("[5]")]
    [DataRow("{")]
    [DataRow("{\"Items\": 5}")]
    [DataRow("{\"Items\": [5]}")]
    [DataRow("{\"Items\": [], \"Fields\": 5}")]
    [DataRow("{\"Items\": [{\"Value\": []}]}")]
    public void DamagedMappingFileIsReported(string json) => WithSettings((app, settings) =>
    {
        var count = settings.ValueMappings.Count;

        Assert.IsFalse(settings.ImportValueMappings([Write(settings, json)]));

        Assert.AreEqual(count, settings.ValueMappings.Count);
        StringAssert.Contains(settings.ValueMappingMessage, "mapping.json");
    });

    [TestMethod]
    public void ProfilesColorRulesAndFormatsAreAddedAndRemoved() => WithSettings((app, settings) =>
    {
        settings.AddProfileCommand.Execute(null);
        settings.AddProfileCommand.Execute(null);
        settings.DuplicateProfileCommand.Execute(null);
        Assert.AreEqual(settings.Profiles.Count, settings.Profiles.Select(profile => profile.Name).Distinct().Count());
        var profile = settings.SelectedProfile;

        settings.AddLogFormatCommand.Execute(null);
        settings.AddColorRuleCommand.Execute(null);
        var (formats, rules) = (profile.LogFormats.Count, profile.ColorRules.Count);
        settings.RemoveLogFormatCommand.Execute(profile.LogFormats[^1]);
        settings.SelectedColorRule = profile.ColorRules[^1];
        settings.RemoveColorRuleCommand.Execute(null);
        Assert.AreEqual(formats - 1, profile.LogFormats.Count);
        Assert.AreEqual(rules - 1, profile.ColorRules.Count);

        settings.RemoveProfileCommand.Execute(null);
        Assert.IsFalse(settings.Profiles.Contains(profile));
    });

    [TestMethod]
    public void ReadOnlySettingsFileIsReported() => WithSettings((app, settings) =>
    {
        File.SetAttributes(settings.SettingsFileName, FileAttributes.ReadOnly);
        try
        {
            settings.View.LogFontSize++;
            Assert.IsFalse(settings.Save());
            Assert.IsTrue(settings.HasValidationMessage);
        }
        finally
        {
            File.SetAttributes(settings.SettingsFileName, FileAttributes.Normal);
        }
    });

    private static object? Change(PropertyInfo property, object? value) => value switch
    {
        bool flag => !flag,
        double number => number + 1,
        Enum => Enum.GetValues(property.PropertyType).Cast<object>().First(other => !other.Equals(value)),
        string text when property.Name == nameof(ViewSettingsViewModel.Language) =>
            text == "en" ? "ru" : "en",
        string text => text + "1",
        _ => throw new NotSupportedException(property.Name)
    };

    private static string Write(SettingsViewModel settings, string json)
    {
        var path = Path.Combine(Path.GetDirectoryName(settings.SettingsFileName)!, "mapping.json");
        File.WriteAllText(path, json);
        return path;
    }

    private static void WithSettings(Action<TestServices.TestApp, SettingsViewModel> action) => WpfTest.Run(() =>
    {
        var directory = Directory.CreateTempSubdirectory("LogGrokX-settings-");
        try
        {
            var path = Path.Combine(directory.FullName, "appsettings.yaml");
            File.WriteAllText(path, "Settings:\n  ViewSettings:\n    TimelineAtTop: false\n");
            using var app = new TestServices.TestApp(ApplicationSettings.LoadFromFile(path));
            action(app, app.Resolve<SettingsViewModel>());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    });
}
