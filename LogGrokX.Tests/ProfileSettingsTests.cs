using LogGrokX.Platform.Colors;
using LogGrokX.Platform;
#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using LogGrokX.Platform.Colors.Configuration;
using LogGrokX.Data;
using LogGrokX.Data.Monikers;
using LogGrokX.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Primitives;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Tests;

[TestClass]
public class ProfileSettingsTests
{
    private string _path = string.Empty;

    [TestInitialize]
    public void Setup()
    {
        _path = Path.Combine(Path.GetTempPath(), $"loggrokx-profiles-{Guid.NewGuid():N}.yaml");
    }

    [TestCleanup]
    public void Cleanup()
    {
        File.Delete(_path);
    }

    [TestMethod]
    [DataRow("0")]
    [DataRow("-1")]
    [DataRow("invalid")]
    [DataRow("2147483648")]
    public void InvalidInitialBigLineSizeUsesDefaultAndAppliesOtherSettings(string size)
    {
        File.WriteAllText(_path, $"Settings:\n  ViewSettings:\n    BigLineSize: {size}\n    DetectBinary: false\n");
        using var settings = ApplicationSettings.LoadFromFile(_path);

        Assert.AreEqual(new ViewSettings().BigLineSize, settings.ViewSettings.BigLineSize);
        Assert.IsFalse(settings.ViewSettings.DetectBinary);
    }

    [TestMethod]
    [DataRow("0")]
    [DataRow("-1")]
    [DataRow("invalid")]
    public async Task InvalidReloadKeepsLastBigLineSizeAndAcceptsNextValidSize(string size)
    {
        File.WriteAllText(_path, "Settings:\n  ViewSettings:\n    BigLineSize: 4096\n");
        using var settings = ApplicationSettings.LoadFromFile(_path, reloadOnChange: true);
        var invalid = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var corrected = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        settings.ProfilesChanged += () =>
        {
            if (!settings.ViewSettings.DetectBinary)
                invalid.TrySetResult(settings.ViewSettings.BigLineSize);
            if (settings.ViewSettings.BigLineSize == 2048)
                corrected.TrySetResult(settings.ViewSettings.BigLineSize);
        };

        File.WriteAllText(_path, $"Settings:\n  ViewSettings:\n    BigLineSize: {size}\n    DetectBinary: false\n");
        Assert.AreEqual(4096, await invalid.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.IsFalse(settings.ViewSettings.DetectBinary);

        File.WriteAllText(_path, "Settings:\n  ViewSettings:\n    BigLineSize: 2048\n    DetectBinary: true\n");
        Assert.AreEqual(2048, await corrected.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.IsTrue(settings.ViewSettings.DetectBinary);
    }

    [TestMethod]
    [DataRow("0")]
    [DataRow("-1")]
    [DataRow("invalid")]
    [DataRow("2147483648")]
    public void InvalidInitialCollapseToLinesUsesDefaultAndAppliesOtherSettings(string size)
    {
        File.WriteAllText(_path, $"Settings:\n  ViewSettings:\n    CollapseToLines: {size}\n    DetectBinary: false\n");
        using var settings = ApplicationSettings.LoadFromFile(_path);

        Assert.AreEqual(new ViewSettings().CollapseToLines, settings.ViewSettings.CollapseToLines);
        Assert.IsFalse(settings.ViewSettings.DetectBinary);
    }

    [TestMethod]
    [DataRow("0")]
    [DataRow("-1")]
    [DataRow("invalid")]
    public async Task InvalidReloadKeepsLastCollapseToLinesAndAcceptsNextValidSize(string size)
    {
        File.WriteAllText(_path, "Settings:\n  ViewSettings:\n    CollapseToLines: 5\n");
        using var settings = ApplicationSettings.LoadFromFile(_path, reloadOnChange: true);
        var invalid = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var corrected = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        settings.ProfilesChanged += () =>
        {
            if (!settings.ViewSettings.DetectBinary)
                invalid.TrySetResult(settings.ViewSettings.CollapseToLines);
            if (settings.ViewSettings.CollapseToLines == 7)
                corrected.TrySetResult(settings.ViewSettings.CollapseToLines);
        };

        File.WriteAllText(_path, $"Settings:\n  ViewSettings:\n    CollapseToLines: {size}\n    DetectBinary: false\n");
        Assert.AreEqual(5, await invalid.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.IsFalse(settings.ViewSettings.DetectBinary);

        File.WriteAllText(_path, "Settings:\n  ViewSettings:\n    CollapseToLines: 7\n    DetectBinary: true\n");
        Assert.AreEqual(7, await corrected.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.IsTrue(settings.ViewSettings.DetectBinary);
    }

    [TestMethod]
    public void ValidCollapseToLinesLoadsAndRoundTrips()
    {
        File.WriteAllText(_path, "Settings:\n  ViewSettings:\n    CollapseToLines: 5\n");
        using var settings = ApplicationSettings.LoadFromFile(_path);
        Assert.AreEqual(5, settings.ViewSettings.CollapseToLines);
        Assert.AreEqual(5, settings.Monitor.Current.Text.CollapseToLines);

        var editor = CreateEditor(settings);
        editor.View.CollapseToLinesText = "12";
        Assert.IsTrue(editor.Save(), editor.ValidationMessage);
        StringAssert.Contains(File.ReadAllText(_path), "CollapseToLines: 12");
        Assert.AreEqual(12, ApplicationSettings.LoadFromFile(_path).ViewSettings.CollapseToLines);
    }

    [TestMethod]
    public void LegacyConfigurationBecomesDefaultProfile()
    {
        File.WriteAllText(_path, "Settings:\n  ColorSettings:\n    Rules:\n      - RegexString: error\n  LogFormats:\n    - Regex: ^(?<Message>.*)\n");
        var settings = ApplicationSettings.LoadFromFile(_path);
        var profile = settings.GetSelectedProfile();
        Assert.AreEqual("Default", profile.Name);
        Assert.AreEqual("error", profile.ColorSettings!.Rules.Single().RegexString);
        Assert.AreEqual("^(?<Message>.*)", profile.LogFormats!.Single().Regex);
    }

    [TestMethod]
    public void OmittedSectionsInheritLegacyUnlessExplicitlyDisabled()
    {
        File.WriteAllText(_path, "Settings:\n  LogFormats:\n    - Regex: ^legacy$\n  Profiles:\n    - Name: Inherited\n    - Name: Empty\n      InheritLegacySettings: false\n");
        var profiles = ApplicationSettings.LoadFromFile(_path).GetProfiles();
        Assert.AreEqual("^legacy$", profiles[0].LogFormats!.Single().Regex);
        Assert.AreEqual(0, profiles[1].LogFormats!.Length);
        Assert.AreEqual(0, profiles[1].ColorSettings!.Rules.Length);
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("true")]
    public void ExplicitEmptyCollectionsDoNotInheritLegacySettings(string? inheritanceValue)
    {
        var inheritance = inheritanceValue == null ? string.Empty : $"      InheritLegacySettings: {inheritanceValue}\n";
        File.WriteAllText(_path,
            "Settings:\n  ColorSettings:\n    Rules:\n      - RegexString: legacy\n  LogFormats:\n    - Regex: ^legacy$\n  Profiles:\n" +
            $"    - Name: Empty formats\n{inheritance}      LogFormats: []\n" +
            $"    - Name: Empty colors\n{inheritance}      ColorSettings:\n        Rules: []\n" +
            $"    - Name: Empty both\n{inheritance}      LogFormats: []\n      ColorSettings:\n        Rules: []\n");
        var profiles = ApplicationSettings.LoadFromFile(_path).GetProfiles();
        Assert.AreEqual(0, profiles[0].LogFormats!.Length);
        Assert.AreEqual("legacy", profiles[0].ColorSettings!.Rules.Single().RegexString);
        Assert.AreEqual("^legacy$", profiles[1].LogFormats!.Single().Regex);
        Assert.AreEqual(0, profiles[1].ColorSettings!.Rules.Length);
        Assert.AreEqual(0, profiles[2].LogFormats!.Length);
        Assert.AreEqual(0, profiles[2].ColorSettings!.Rules.Length);
    }

    [TestMethod]
    public async Task ExplicitEmptyCollectionsRemainEmptyAfterReload()
    {
        const string legacy = "Settings:\n  ColorSettings:\n    Rules:\n      - RegexString: legacy\n  LogFormats:\n    - Regex: ^legacy$\n";
        File.WriteAllText(_path, legacy + "  Profiles:\n    - Name: Active\n");
        using var settings = ApplicationSettings.LoadFromFile(_path, reloadOnChange: true);
        Assert.AreEqual(1, settings.GetSelectedProfile().LogFormats!.Length);
        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        settings.ProfilesChanged += () => changed.TrySetResult();
        File.WriteAllText(_path, legacy + "  Profiles:\n    - Name: Active\n      LogFormats: []\n      ColorSettings:\n        Rules: []\n");
        await changed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(0, settings.GetSelectedProfile().LogFormats!.Length);
        Assert.AreEqual(0, settings.GetSelectedProfile().ColorSettings!.Rules.Length);
    }

    [TestMethod]
    public void MalformedYamlFallsBackToDefaultsWithoutThrowing()
    {
        File.WriteAllText(_path, "Settings:\n  ViewSettings: [broken\n    Language: en\n");
        var settings = ApplicationSettings.LoadFromFile(_path);
        Assert.AreEqual(ApplicationSettings.LegacyProfileName, settings.GetSelectedProfile().Name);
        Assert.AreEqual(0, settings.LogFormats.Length);
    }

    [TestMethod]
    public async Task MalformedReloadKeepsLastGoodConfiguration()
    {
        File.WriteAllText(_path, "Settings:\n  LogFormats:\n    - Regex: ^legacy$\n");
        var source = new ProfileYamlConfigurationSource { Path = _path, Optional = true, ReloadOnChange = true };
        var configuration = new ConfigurationBuilder().Add(source).Build();
        Assert.AreEqual("^legacy$", configuration["Settings:LogFormats:0:Regex"]);

        var reloaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ChangeToken.OnChange(() => configuration.GetReloadToken(), () => reloaded.TrySetResult());

        File.WriteAllText(_path, "Settings:\n  ViewSettings: [broken\n    Language: en\n");
        await reloaded.Task.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.IsTrue(source.LastLoadFailed);
        Assert.AreEqual("^legacy$", configuration["Settings:LogFormats:0:Regex"]);
    }

    [TestMethod]
    public void UnknownSelectionFallsBackAndNamesAreCaseInsensitive()
    {
        var settings = new ApplicationSettings(_path)
        {
            Profiles = [new() { Name = "First" }, new() { Name = "first" }, new() { Name = "Second" }],
            SelectedProfile = "missing"
        };
        Assert.AreEqual(2, settings.GetProfiles().Count);
        Assert.AreEqual("First", settings.GetSelectedProfile().Name);
        settings.SelectedProfile = "SECOND";
        Assert.AreEqual("Second", settings.GetSelectedProfile().Name);
    }

    [TestMethod]
    public void SelectedProfileIsSavedWithoutChangingProfileComments()
    {
        File.WriteAllText(_path, "Settings:\n  Profiles:\n    - Name: First # keep this\n    - Name: Second\n  ViewSettings:\n    BigLineSize: 4096 # keep too\n");
        var settings = ApplicationSettings.LoadFromFile(_path);
        settings.SetSelectedProfile("Second");
        var text = File.ReadAllText(_path);
        StringAssert.Contains(text, "First # keep this");
        StringAssert.Contains(text, "4096 # keep too");
        Assert.AreEqual("Second", ApplicationSettings.LoadFromFile(_path).GetSelectedProfile().Name);
    }

    [TestMethod]
    public void EditingProfilesRoundTripsAndKeepsUnrelatedSettings()
    {
        File.WriteAllText(_path, "Settings:\n  LogFormats:\n    - Regex: ^(?<Message>.*)\n  ViewSettings:\n    BigLineSize: 4096 # keep this\n  CustomValue: keep-me\n");
        var settings = ApplicationSettings.LoadFromFile(_path);
        var editor = CreateEditor(settings);
        editor.SelectedProfile.Name = "My profile: 'one'";
        editor.ColorRules.Add(new ColorRuleViewModel(new ColorRule { RegexString = "error", ForegroundColor = "Red" }));
        editor.LogFormats[0].TimeField = "Time";
        editor.LogFormats[0].TimeFormat = "HH:mm:ss.fff";
        editor.DuplicateProfileCommand.Execute(null);
        editor.SelectedProfile.Name = "Empty";
        editor.ColorRules.Clear();
        editor.LogFormats.Clear();
        Assert.IsFalse(editor.RequiresRestart);
        editor.View.DetectBinary = false;
        editor.View.DetectPem = false;
        editor.View.DetectBase64 = false;
        editor.View.DetectHex = false;
        Assert.IsFalse(editor.RequiresRestart);
        Assert.IsTrue(editor.Save(), editor.ValidationMessage);
        Assert.IsFalse(editor.RequiresRestart);

        var loaded = ApplicationSettings.LoadFromFile(_path);
        Assert.IsFalse(loaded.ViewSettings.DetectBinary);
        Assert.IsFalse(loaded.ViewSettings.DetectPem);
        Assert.IsFalse(loaded.ViewSettings.DetectBase64);
        Assert.IsFalse(loaded.ViewSettings.DetectHex);
        var profiles = loaded.GetProfiles();
        Assert.AreEqual(2, profiles.Count);
        Assert.AreEqual("My profile: 'one'", profiles[0].Name);
        Assert.AreEqual("Red", profiles[0].ColorSettings!.Rules.Single().ForegroundColor);
        Assert.AreEqual("Time", profiles[0].LogFormats!.Single().TimeField);
        Assert.AreEqual("Empty", loaded.GetSelectedProfile().Name);
        Assert.AreEqual(0, profiles[1].LogFormats!.Length);
        Assert.AreEqual(0, profiles[1].ColorSettings!.Rules.Length);
        StringAssert.Contains(File.ReadAllText(_path), "4096 # keep this");
        StringAssert.Contains(File.ReadAllText(_path), "CustomValue: keep-me");
    }

    [TestMethod]
    public void AccentColorRoundTripsWithoutRestart()
    {
        File.WriteAllText(_path, "Settings:\n  ViewSettings:\n    AccentColor: purple\n");
        var settings = ApplicationSettings.LoadFromFile(_path);
        var editor = CreateEditor(settings);

        Assert.AreEqual(AccentColorKind.Purple, editor.View.AccentColor);
        Assert.AreEqual(7, editor.View.AccentColorOptions.Count);
        editor.View.AccentColor = AccentColorKind.Green;
        Assert.IsFalse(editor.RequiresRestart);
        Assert.IsTrue(editor.Save(), editor.ValidationMessage);

        StringAssert.Contains(File.ReadAllText(_path), "AccentColor: green");
        Assert.AreEqual(AccentColorKind.Green, settings.ViewSettings.AccentColor);
        Assert.AreEqual(AccentColorKind.Green,
            ApplicationSettings.LoadFromFile(_path).ViewSettings.AccentColor);
        Assert.AreEqual(AccentColorKind.Blue, new ViewSettings().AccentColor);
        Assert.AreEqual(AccentColorKind.Blue,
            LogGrokX.Theming.AccentColorPalette.Normalize((AccentColorKind)999));
    }

    [TestMethod]
    public void CancelRevertsPreviewedAccentColor()
    {
        File.WriteAllText(_path, "Settings:\n  ViewSettings:\n    AccentColor: purple\n");
        var editor = CreateEditor(ApplicationSettings.LoadFromFile(_path));
        editor.View.AccentColor = AccentColorKind.Green;
        editor.Cancel();
        Assert.AreEqual(AccentColorKind.Purple, editor.View.AccentColor);
    }

    [TestMethod]
    public void SwitchingEditorProfilesKeepsIndependentUnsavedChanges()
    {
        var editor = CreateEditor(new ApplicationSettings(_path));
        var first = editor.SelectedProfile;
        editor.ColorRules.Add(new ColorRuleViewModel { RegexString = "first" });
        editor.AddProfileCommand.Execute(null);
        var second = editor.SelectedProfile;
        editor.ColorRules.Add(new ColorRuleViewModel { RegexString = "second" });
        editor.SelectedProfile = first;
        Assert.AreEqual("first", editor.ColorRules.Single().RegexString);
        editor.SelectedProfile = second;
        Assert.AreEqual("second", editor.ColorRules.Single().RegexString);
    }

    [TestMethod]
    public void InvalidNamesAndFormatsInUnselectedProfilePreventSave()
    {
        var editor = CreateEditor(new ApplicationSettings(_path));
        var first = editor.SelectedProfile;
        editor.AddProfileCommand.Execute(null);
        editor.SelectedProfile.Name = first.Name.ToLowerInvariant();
        Assert.IsFalse(editor.Save());
        editor.SelectedProfile.Name = "Other";
        editor.LogFormats.Add(new LogFormatViewModel { Regex = "[" });
        editor.SelectedProfile = first;
        Assert.IsFalse(editor.Save());
        Assert.IsFalse(File.Exists(_path));
    }

    [TestMethod]
    [DataRow("Levl")]
    [DataRow("level")]
    public void UnknownIndexedFieldPreventsSaveWithoutChangingSettings(string field)
    {
        const string original = "Settings:\n  LogFormats:\n    - Regex: ^(?<Message>.*)\n";
        File.WriteAllText(_path, original);
        var settings = ApplicationSettings.LoadFromFile(_path);
        var editor = CreateEditor(settings);
        var activeProfile = editor.SelectedProfile;
        editor.AddProfileCommand.Execute(null);
        editor.SelectedProfile.Name = "Production";
        var format = new LogFormatViewModel
        {
            Regex = @"^(?<Level>[A-Z]+) (?<Message>.*)$",
            IndexedFields = field
        };
        editor.LogFormats.Add(new LogFormatViewModel { Regex = "^(?<Text>.*)$" });
        editor.LogFormats.Add(format);
        editor.SelectedProfile = activeProfile;

        Assert.IsFalse(format.IsValid);
        Assert.IsFalse(editor.Save());
        StringAssert.Contains(editor.ValidationMessage, "Production");
        StringAssert.Contains(editor.ValidationMessage, "2");
        StringAssert.Contains(editor.ValidationMessage, field);
        StringAssert.Contains(editor.ValidationMessage, "Level");
        Assert.AreEqual(original, File.ReadAllText(_path));
        Assert.AreEqual(1, settings.GetProfiles().Count);

        format.IndexedFields = "Level";
        Assert.IsTrue(format.IsValid);
        Assert.IsTrue(editor.Save(), editor.ValidationMessage);
    }

    [TestMethod]
    public void EditingIndexedFieldsRefreshesValidation()
    {
        var format = new LogFormatViewModel { Regex = "^(?<Level>.*)$", IndexedFields = "Level" };
        var changes = new System.Collections.Generic.List<string>();
        format.PropertyChanged += (_, args) => changes.Add(args.PropertyName!);

        format.IndexedFields = "Levl";

        Assert.IsFalse(format.IsValid);
        CollectionAssert.Contains(changes, nameof(LogFormatViewModel.IsValid));
        CollectionAssert.Contains(changes, "ValidationMessage");
    }

    [TestMethod]
    public void RenamingRegexGroupRefreshesValidation()
    {
        var format = new LogFormatViewModel { Regex = "^(?<Level>.*)$", IndexedFields = "Level" };
        var changes = new System.Collections.Generic.List<string>();
        format.PropertyChanged += (_, args) => changes.Add(args.PropertyName!);

        format.Regex = "^(?<Severity>.*)$";

        Assert.IsFalse(format.IsValid);
        CollectionAssert.Contains(changes, "ValidationMessage");
    }

    [TestMethod]
    public void RemovingLastProfileKeepsOneProfile()
    {
        var editor = CreateEditor(new ApplicationSettings(_path));
        editor.RemoveProfileCommand.Execute(null);
        Assert.AreEqual(1, editor.Profiles.Count);
        editor.AddProfileCommand.Execute(null);
        editor.RemoveProfileCommand.Execute(null);
        Assert.AreEqual(1, editor.Profiles.Count);
        Assert.AreSame(editor.Profiles[0], editor.SelectedProfile);
    }

    [TestMethod]
    public void SavingUnchangedProfilesPreservesTheirComments()
    {
        File.WriteAllText(_path, "Settings:\n  Profiles:\n    - Name: First # name comment\n      LogFormats:\n        - Regex: ^(?<Message>.*) # format comment\n");
        var editor = CreateEditor(ApplicationSettings.LoadFromFile(_path));
        Assert.IsTrue(editor.Save(), editor.ValidationMessage);
        StringAssert.Contains(File.ReadAllText(_path), "First # name comment");
        StringAssert.Contains(File.ReadAllText(_path), "# format comment");
    }

    [TestMethod]
    public void AllDefaultProfileFormatsAreValid()
    {
        var path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
            "..", "..", "..", "..", "LogGrokX", "appsettings.yaml"));
        foreach (var profile in ApplicationSettings.LoadFromFile(path).GetProfiles())
        {
            foreach (var format in profile.LogFormats!)
                Assert.IsTrue(format.IsCorrect(), $"Profile '{profile.Name}': {format.Regex}");
        }
    }

    [TestMethod]
    public void DefaultProfilesParseVennTimeAndKeepPlainTextIndependent()
    {
        var path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
            "..", "..", "..", "..", "LogGrokX", "appsettings.yaml"));
        var settings = ApplicationSettings.LoadFromFile(path);
        Assert.AreEqual(0, settings.LogFormats.Length);
        Assert.AreEqual(0, settings.ColorSettings.Rules.Length);
        var profiles = settings.GetProfiles();
        Assert.AreEqual(3, profiles.Count);
        var venn = profiles.Single(profile => profile.Name == "Venn");
        var format = venn.LogFormats!.Single();
        const string line = "2026-07-22 9:01:02.123 - [ERRO] - [123:456:789:M:U] - [agent.exe] - [irql 2] - [driver.cpp:42] - operation failed";
        var parser = new RegexBasedLineParser(new LogMetaInformation(format));
        var metadata = new LineMetaInformation(new int[LineMetaInformation.GetSizeInts(format.FieldNames.Length)],
            format.FieldNames.Length);
        Assert.IsTrue(parser.TryParse(line, 0, line.Length, metadata.ParsedLineComponents, out var ticks));
        Assert.AreEqual(new DateTime(2026, 7, 22, 9, 1, 2, 123).Ticks, ticks);
        Assert.AreEqual("789", Regex.Match(line, format.Regex).Groups["Thread"].Value);
        CollectionAssert.Contains(format.IndexedFields, "Thread");
        var plain = profiles.Single(profile => profile.Name == "Plain text");
        Assert.AreEqual(0, plain.ColorSettings!.Rules.Length);
        CollectionAssert.AreEqual(new[] { "Text" }, plain.LogFormats!.Single().FieldNames);
    }

    [TestMethod]
    [DataRow("\tERR\t failure", "Red", null)]
    [DataRow("prefix error suffix", "Red", null)]
    [DataRow("prefix error: failure", "Red", null)]
    [DataRow("error", null, null)]
    [DataRow("prefix error", null, null)]
    [DataRow("error suffix", null, null)]
    [DataRow("prefix ERROR suffix", null, null)]
    [DataRow("prefix terror suffix", null, null)]
    [DataRow("prefix error_code suffix", null, null)]
    [DataRow("No error\tERR\t", null, null)]
    [DataRow("error: 0x0\tERR\t", null, null)]
    [DataRow("\tERR\t fatal", "Red", null)]
    [DataRow("\tWRN\t warning", "Chocolate", null)]
    [DataRow("fatal problem", null, "#FFCD5C5C")]
    public void ClassicHighlightingKeepsMatchingAndRulePriority(string line,
        string? foreground, string? background)
    {
        var path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
            "..", "..", "..", "..", "LogGrokX", "appsettings.yaml"));
        var profile = ApplicationSettings.LoadFromFile(path).GetProfiles()
            .Single(profile => profile.Name == "Classic");
        var colors = new ColorRuleSet(profile.ColorSettings!, new Platform.WpfColorValidator());
        var match = colors.Rules.FirstOrDefault(rule => rule.IsMatch(line));

        System.Windows.Media.Color? ParseColor(string? value) => string.IsNullOrWhiteSpace(value) ? null :
            (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(value);

        Assert.AreEqual(ParseColor(foreground), ParseColor(match?.ForegroundColor));
        Assert.AreEqual(ParseColor(background), ParseColor(match?.BackgroundColor));
    }

    [TestMethod]
    public async Task ProfilesReloadWhenConfigurationFileChanges()
    {
        File.WriteAllText(_path, "Settings:\n  Profiles:\n    - Name: First\n");
        using var settings = ApplicationSettings.LoadFromFile(_path, reloadOnChange: true);
        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        settings.ProfilesChanged += () => changed.TrySetResult();
        var published = new TaskCompletionSource<SettingsSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        settings.Monitor.Changed += () => published.TrySetResult(settings.Monitor.Current);
        File.WriteAllText(_path, """
            Settings:
              SelectedProfile: Second
              Profiles:
                - Name: Second
              ViewSettings:
                DetectBinary: false
                DetectPem: false
                DetectBase64: false
                DetectHex: false
              SymbolSettings:
                SymbolPath: new-path
              ValueMappings:
                - Name: codes
                  Items:
                    - Value: abc
                      Mapping: expanded
            """);
        var snapshot = await published.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(BinaryDetectionOptions.None, snapshot.Detection);
        Assert.AreEqual("new-path", snapshot.Symbols.SymbolPath);
        Assert.AreEqual("abc(expanded)", snapshot.Mapper.ForField(null).Map("abc"));
        await changed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual("Second", settings.GetSelectedProfile().Name);
        Assert.IsFalse(settings.ViewSettings.DetectBinary);
        Assert.IsFalse(settings.ViewSettings.DetectPem);
        Assert.IsFalse(settings.ViewSettings.DetectBase64);
        Assert.IsFalse(settings.ViewSettings.DetectHex);
    }

    [TestMethod]
    public void InMemorySettingsDoNotFallBackToUserConfiguration()
    {
        using var settings = new ApplicationSettings();
        settings.SetTimelineAtTop(!settings.ViewSettings.TimelineAtTop);
        settings.SetSelectedProfile("In memory");

        Assert.AreNotEqual(new ViewSettings().TimelineAtTop, settings.ViewSettings.TimelineAtTop);
        Assert.AreEqual("In memory", settings.SelectedProfile);
        Assert.ThrowsExactly<InvalidOperationException>(() => _ = settings.FileName);
    }

    [TestMethod]
    public async Task ReloadSurvivesGarbageCollection()
    {
        File.WriteAllText(_path, "Settings:\n  Profiles:\n    - Name: First\n");
        using var settings = ApplicationSettings.LoadFromFile(_path, reloadOnChange: true);
        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        settings.ProfilesChanged += () => changed.TrySetResult();
        await Task.Delay(300);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        File.WriteAllText(_path,
            "Settings:\n  SelectedProfile: Second\n  Profiles:\n    - Name: Second\n" +
            "  ViewSettings:\n    DetectHex: false\n");
        await changed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.AreEqual("Second", settings.GetSelectedProfile().Name);
        Assert.IsFalse(settings.ViewSettings.DetectHex);
    }

    internal static SettingsViewModel CreateEditor(ApplicationSettings settings) => new(settings,
        new TimelinePlacementService(settings), new ThreadGroupingService(settings),
        new MergedFilesViewService(), new TextZoomService(settings), TestServices.CreateThemeService(), new Platform.WpfColorValidator(), TestServices.Desktop, new UpdateIndicatorService(settings));
}
