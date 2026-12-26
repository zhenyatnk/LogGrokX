using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using LogGrokX.Platform;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Tests;

[TestClass]
public sealed class SettingsFileLocationTests
{
    private string _root = string.Empty;
    private string _installDirectory = string.Empty;
    private string _userRoot = string.Empty;
    private SettingsFileLocation _location = null!;

    [TestInitialize]
    public void Setup()
    {
        _root = Directory.CreateTempSubdirectory("LogGrokX.SettingsLocation-").FullName;
        _installDirectory = Directory.CreateDirectory(Path.Combine(_root, "Program Files", "LogGrokX")).FullName;
        _userRoot = Path.Combine(_root, "AppData", "Local");
        _location = new SettingsFileLocation(_userRoot, _installDirectory);
    }

    [TestCleanup]
    public void Cleanup() => Directory.Delete(_root, recursive: true);

    [TestMethod]
    public void SettingsOfDifferentLocationsAreIndependent()
    {
        var otherLocation = new SettingsFileLocation(Path.Combine(_root, "Other"), _installDirectory);
        File.WriteAllText(Path.Combine(_installDirectory, "appsettings.defaults.yaml"),
            "Settings:\n  SelectedProfile: Classic\n  ViewSettings:\n    UseMessageFoldingGutter: true\n");
        using var settings = ApplicationSettings.Load(_location, reloadOnChange: false);
        using var other = ApplicationSettings.Load(otherLocation, reloadOnChange: false);

        settings.SetSelectedProfile("Changed");
        settings.SetUseMessageFoldingGutter(false);

        Assert.AreEqual("Classic", other.SelectedProfile);
        Assert.IsTrue(other.Monitor.FoldingLayout.UseMessageGutter);
        Assert.IsFalse(settings.Monitor.FoldingLayout.UseMessageGutter);
        StringAssert.Contains(File.ReadAllText(_location.UserFilePath), "SelectedProfile: Changed");
        StringAssert.Contains(File.ReadAllText(otherLocation.UserFilePath), "SelectedProfile: Classic");
    }

    [TestMethod]
    public void CurrentUserPathUsesLocalAppDataForInstalledAndPortableBuilds()
    {
        var expected = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolderOption.DoNotVerify), "LogGrokX", "appsettings.yaml");

        Assert.AreEqual(expected, SettingsFileLocation.ForCurrentUser(_installDirectory).UserFilePath);
        Assert.AreEqual(expected, SettingsFileLocation.ForCurrentUser(Path.Combine(_root, "Portable")).UserFilePath);
    }

    [TestMethod]
    public void FreshInstallCopiesBundledDefaultsIntoNewUserDirectory()
    {
        const string defaults = "Settings:\n  SelectedProfile: Classic\n";
        File.WriteAllText(Path.Combine(_installDirectory, "appsettings.defaults.yaml"), defaults);

        _location.Initialize();

        Assert.AreEqual(Path.Combine(_userRoot, "LogGrokX", "appsettings.yaml"), _location.UserFilePath);
        Assert.AreEqual(defaults, File.ReadAllText(_location.UserFilePath));
        Assert.IsFalse(File.Exists(Path.Combine(_installDirectory, "appsettings.yaml")));
    }

    [TestMethod]
    public void MigrationCopiesLegacyBytesAndLeavesSourceIntact()
    {
        var legacy = Path.Combine(_installDirectory, "appsettings.yaml");
        File.WriteAllText(legacy, "# Профили\r\nSettings:\r\n  SelectedProfile: Custom\r\n", Encoding.UTF8);
        File.WriteAllText(Path.Combine(_installDirectory, "appsettings.defaults.yaml"), "Settings: {}");
        var expected = File.ReadAllBytes(legacy);

        using (File.Open(legacy, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.AreEqual(legacy, _location.Initialize());

        CollectionAssert.AreEqual(expected, File.ReadAllBytes(_location.UserFilePath));
        File.WriteAllText(_location.UserFilePath, "Settings:\n  SelectedProfile: Changed\n");
        CollectionAssert.AreEqual(expected, File.ReadAllBytes(legacy));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void UpgradeKeepsUserFileWithNewDefaultsAndLegacySettings(bool relocate)
    {
        File.WriteAllText(Path.Combine(_installDirectory, "appsettings.defaults.yaml"), "Settings: {}");
        _location.Initialize();
        const string userSettings = "# User settings\nSettings:\n  SelectedProfile: Kept\n";
        File.WriteAllText(_location.UserFilePath, userSettings);
        var upgradedDirectory = relocate
            ? Directory.CreateDirectory(Path.Combine(_root, "Another installation")).FullName
            : _installDirectory;
        File.WriteAllText(Path.Combine(upgradedDirectory, "appsettings.defaults.yaml"), "# New defaults");
        File.WriteAllText(Path.Combine(upgradedDirectory, "appsettings.yaml"), "# Stale legacy copy");
        var upgrade = new SettingsFileLocation(_userRoot, upgradedDirectory);

        upgrade.Initialize();

        Assert.AreEqual(_location.UserFilePath, upgrade.UserFilePath);
        Assert.AreEqual(userSettings, File.ReadAllText(upgrade.UserFilePath));
    }

    [TestMethod]
    public void MissingSourcesLeaveDirectoryReadyForSaving()
    {
        _location.Initialize();

        Assert.IsTrue(Directory.Exists(Path.GetDirectoryName(_location.UserFilePath)));
        Assert.IsFalse(File.Exists(_location.UserFilePath));
    }

    [TestMethod]
    public void LockedLegacyFileIsRetriedInsteadOfPublishingDefaults()
    {
        const string legacy = "# Legacy settings";
        var legacyPath = Path.Combine(_installDirectory, "appsettings.yaml");
        File.WriteAllText(legacyPath, legacy);
        File.WriteAllText(Path.Combine(_installDirectory, "appsettings.defaults.yaml"), "# Defaults");

        using (File.Open(legacyPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var error = Assert.Throws<Exception>(() => _location.Initialize());
            Assert.IsTrue(error is IOException or UnauthorizedAccessException, error.ToString());
            Assert.IsFalse(File.Exists(_location.UserFilePath));
        }

        _location.Initialize();
        Assert.AreEqual(legacy, File.ReadAllText(_location.UserFilePath));
    }

    [TestMethod]
    public void FailedMigrationCleansTemporaryFileAndCanBeRetried()
    {
        const string legacy = "# Legacy settings";
        File.WriteAllText(Path.Combine(_installDirectory, "appsettings.yaml"), legacy);
        Directory.CreateDirectory(_location.UserFilePath);

        var error = Assert.Throws<Exception>(() => _location.Initialize());
        Assert.IsTrue(error is IOException or UnauthorizedAccessException, error.ToString());
        Assert.IsEmpty(Directory.GetFiles(Path.GetDirectoryName(_location.UserFilePath)!));

        Directory.Delete(_location.UserFilePath);
        _location.Initialize();
        Assert.AreEqual(legacy, File.ReadAllText(_location.UserFilePath));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void ManualSetupAppliesUpdateModeAndKeepsOtherSettings(bool hasUserFile)
    {
        const string settings = "Settings:\n  SelectedProfile: Custom\n  ViewSettings:\n    Language: ru\n    UpdateMode: install\n";
        var legacy = Path.Combine(_installDirectory, "appsettings.yaml");
        File.WriteAllText(legacy, settings);
        if (hasUserFile)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_location.UserFilePath)!);
            File.WriteAllText(_location.UserFilePath, settings.Replace("Custom", "AppData"));
        }

        ApplicationSettings.ApplySetupUpdateMode(_location, ViewSettings.UpdateModeKind.Check);

        var actual = File.ReadAllText(_location.UserFilePath);
        StringAssert.Contains(actual, "UpdateMode: check");
        StringAssert.Contains(actual, "Language: ru");
        StringAssert.Contains(actual, hasUserFile ? "SelectedProfile: AppData" : "SelectedProfile: Custom");
        Assert.AreEqual(settings, File.ReadAllText(legacy));
    }

    [TestMethod]
    public void ManualSetupKeepsUserFileIfScalarUpdateCannotPreserveValidYaml()
    {
        const string settings = "Settings: { ViewSettings: { Language: ru, UpdateMode: install } }";
        Directory.CreateDirectory(Path.GetDirectoryName(_location.UserFilePath)!);
        File.WriteAllText(_location.UserFilePath, settings);

        var error = Assert.Throws<Exception>(() =>
            ApplicationSettings.ApplySetupUpdateMode(_location, ViewSettings.UpdateModeKind.Check));

        Assert.IsTrue(error is FormatException or YamlDotNet.Core.YamlException, error.ToString());
        Assert.AreEqual(settings, File.ReadAllText(_location.UserFilePath));
    }

    [TestMethod]
    public void ManualSetupKeepsUserFileIfTheWrongSectionWasEdited()
    {
        const string settings = "Settings:\n  Other:\n    ViewSettings:\n      UpdateMode: install\n  ViewSettings:\n    UpdateMode: install\n";
        Directory.CreateDirectory(Path.GetDirectoryName(_location.UserFilePath)!);
        File.WriteAllText(_location.UserFilePath, settings);

        Assert.ThrowsExactly<InvalidDataException>(() =>
            ApplicationSettings.ApplySetupUpdateMode(_location, ViewSettings.UpdateModeKind.Check));

        Assert.AreEqual(settings, File.ReadAllText(_location.UserFilePath));
    }

    [TestMethod]
    public async Task ConcurrentInitializationPublishesOneCompleteFile()
    {
        var secondDirectory = Directory.CreateDirectory(Path.Combine(_root, "Portable")).FullName;
        var secondLocation = new SettingsFileLocation(_userRoot, secondDirectory);
        const string firstDefaults = "# First installation\nSettings: {}";
        const string secondDefaults = "# Second installation\nSettings: {}";
        File.WriteAllText(Path.Combine(_installDirectory, "appsettings.defaults.yaml"), firstDefaults);
        File.WriteAllText(Path.Combine(secondDirectory, "appsettings.defaults.yaml"), secondDefaults);
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = Task.Run(async () => { await start.Task; _location.Initialize(); });
        var second = Task.Run(async () => { await start.Task; secondLocation.Initialize(); });

        start.SetResult();
        await Task.WhenAll(first, second);

        CollectionAssert.Contains(new[] { firstDefaults, secondDefaults }, File.ReadAllText(_location.UserFilePath));
        CollectionAssert.AreEqual(new[] { _location.UserFilePath },
            Directory.GetFiles(Path.GetDirectoryName(_location.UserFilePath)!));
    }
}
