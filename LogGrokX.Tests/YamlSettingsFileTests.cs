#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using LogGrokX.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Primitives;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Tests
{
    [TestClass]
    public class YamlSettingsFileTests
    {
        private DirectoryInfo? _tempDirectory;
        private string _tempFile = string.Empty;

        [TestInitialize]
        public void Setup()
        {
            _tempDirectory = Directory.CreateTempSubdirectory("LogGrokX.SettingsTests-");
            _tempFile = Path.Combine(_tempDirectory.FullName, "appsettings.yaml");
        }

        [TestCleanup]
        public void Cleanup()
        {
            _tempDirectory?.Delete(recursive: true);
        }

        [TestMethod]
        public void InvalidSettingsPathDoesNotThrowWhenChangingViewSetting()
        {
            using var settings = new ApplicationSettings("\0");
            var atTop = !settings.ViewSettings.TimelineAtTop;

            settings.SetTimelineAtTop(atTop);

            Assert.AreEqual(atTop, settings.ViewSettings.TimelineAtTop);
        }

        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public void SaveReplacesExistingFileOrCreatesNewFile(bool existing)
        {
            if (existing)
                WriteFile("Settings:\n  SelectedProfile: old-profile-that-is-longer\n");

            var file = new YamlSettingsFile(_tempFile);
            file.SetScalar("Settings", "SelectedProfile", "new");
            file.Save();

            var configuration = new ConfigurationBuilder().AddYamlFile(_tempFile, false, false).Build();
            Assert.AreEqual("new", configuration["Settings:SelectedProfile"]);
            CollectionAssert.AreEqual(new[] { _tempFile }, Directory.GetFiles(Path.GetDirectoryName(_tempFile)!));
        }

        [TestMethod]
        public void FailedReplacementPreservesOriginalAndCanBeRetried()
        {
            const string original = "Settings:\n  SelectedProfile: old\n";
            WriteFile(original);
            var file = new YamlSettingsFile(_tempFile);
            file.SetScalar("Settings", "SelectedProfile", "new");

            using (File.Open(_tempFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                var error = Assert.Throws<Exception>(file.Save);
                Assert.IsTrue(error is IOException or UnauthorizedAccessException, error.ToString());
                Assert.AreEqual(original, File.ReadAllText(_tempFile));
                CollectionAssert.AreEqual(new[] { _tempFile }, Directory.GetFiles(Path.GetDirectoryName(_tempFile)!));
            }

            file.Save();
            var configuration = new ConfigurationBuilder().AddYamlFile(_tempFile, false, false).Build();
            Assert.AreEqual("new", configuration["Settings:SelectedProfile"]);
        }

        [TestMethod]
        public async Task WatcherReloadsAfterAtomicReplacement()
        {
            WriteFile("Settings:\n  SelectedProfile: old\n");
            var source = new ProfileYamlConfigurationSource { Path = _tempFile, ReloadOnChange = true };
            using var configuration = (ConfigurationRoot)new ConfigurationBuilder().Add(source).Build();
            var reloaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var subscription = ChangeToken.OnChange(configuration.GetReloadToken,
                () => reloaded.TrySetResult());

            var file = new YamlSettingsFile(_tempFile);
            file.SetScalar("Settings", "SelectedProfile", "new");
            file.Save();

            await reloaded.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.AreEqual("new", configuration["Settings:SelectedProfile"]);
        }

        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public void TimelineWithoutVisibilitySettingKeepsExistingPosition(bool atTop)
        {
            WriteFile($"Settings:\n  ViewSettings:\n    TimelineAtTop: {atTop.ToString().ToLowerInvariant()}\n");
            var settings = new ViewSettings();
            new ConfigurationBuilder().AddYamlFile(_tempFile, false, false).Build()
                .GetSection("Settings:ViewSettings").Bind(settings);

            Assert.IsTrue(settings.TimelineVisible);
            Assert.AreEqual(atTop, new LogGrokX.Settings.ViewSettingsViewModel(settings).TimelineAtTop);
        }

        [TestMethod]
        public void SetScalarReplacesBlockScalar()
        {
            WriteFile(
                "Settings:\n" +
                "  SymbolSettings:\n" +
                "    SymbolPath: |\n" +
                "      srv*C:\\Symbols*https://msdl.microsoft.com/download/symbols\n" +
                "\n" +
                "      C:\\Build\n" +
                "\n" +
                "    SourcePath: 'srv*'\n");

            var file = new YamlSettingsFile(_tempFile);
            file.SetScalar("SymbolSettings", "SymbolPath", "'C:\\Other'");
            file.Save();

            Assert.AreEqual(
                "Settings:\n" +
                "  SymbolSettings:\n" +
                "    SymbolPath: 'C:\\Other'\n" +
                "\n" +
                "    SourcePath: 'srv*'\n",
                File.ReadAllText(_tempFile).Replace("\r\n", "\n"));
        }

        [TestMethod]
        public void SetScalarReplacesValueAndKeepsComments()
        {
            WriteFile(
                "Settings:\n" +
                "  ViewSettings:\n" +
                "    # BigLine: prune|break\n" +
                "    BigLine: prune\n" +
                "    BigLineSize: 4096\n");

            var file = new YamlSettingsFile(_tempFile);
            file.SetScalar("ViewSettings", "BigLine", "break");
            file.Save();

            var text = File.ReadAllText(_tempFile);
            StringAssert.Contains(text, "# BigLine: prune|break");
            StringAssert.Contains(text, "    BigLine: break");
            StringAssert.Contains(text, "    BigLineSize: 4096");
        }

        [TestMethod]
        public void SetScalarKeepsInlineComment()
        {
            WriteFile(
                "Settings:\n" +
                "  DebugSettings:\n" +
                "    MaxDumpsCount: 10 # keep me\n");

            var file = new YamlSettingsFile(_tempFile);
            file.SetScalar("DebugSettings", "MaxDumpsCount", "20");
            file.Save();

            StringAssert.Contains(File.ReadAllText(_tempFile), "    MaxDumpsCount: 20 # keep me");
        }

        [TestMethod]
        public void SetScalarDoesNotTouchOtherSections()
        {
            WriteFile(
                "Settings:\n" +
                "  ViewSettings:\n" +
                "    BigLine: prune\n" +
                "  DebugSettings:\n" +
                "    MaxDumpsCount: 10\n");

            var file = new YamlSettingsFile(_tempFile);
            file.SetScalar("ViewSettings", "BigLine", "break");
            file.Save();

            var text = File.ReadAllText(_tempFile);
            StringAssert.Contains(text, "    BigLine: break");
            StringAssert.Contains(text, "    MaxDumpsCount: 10");
        }

        [TestMethod]
        [DataRow("5", 5)]
        [DataRow("0", 20)]
        [DataRow("-3", 20)]
        [DataRow("abc", 20)]
        public void CollapseToLinesLoadsValidValueOrFallsBackToDefault(string value, int expected)
        {
            WriteFile($"Settings:\n  ViewSettings:\n    CollapseToLines: {value}\n");
            Assert.AreEqual(expected, LogGrokX.ApplicationSettings.LoadFromFile(_tempFile).ViewSettings.CollapseToLines);

            var file = new YamlSettingsFile(_tempFile);
            file.SetScalar("ViewSettings", "CollapseToLines", "7");
            file.Save();
            var configuration = new ConfigurationBuilder().AddYamlFile(_tempFile, false, false).Build();
            Assert.AreEqual("7", configuration["Settings:ViewSettings:CollapseToLines"]);
            Assert.AreEqual(7, LogGrokX.ApplicationSettings.LoadFromFile(_tempFile).ViewSettings.CollapseToLines);
        }

        [TestMethod]
        public void ReplaceSequenceRewritesRulesAndKeepsSectionComment()
        {
            WriteFile(
                "Settings:\n" +
                "  ColorSettings:\n" +
                "    # comment before rules\n" +
                "    Rules:\n" +
                "      - RegexString: No error #use default color\n" +
                "  ViewSettings:\n" +
                "    BigLine: prune\n");

            var file = new YamlSettingsFile(_tempFile);
            file.ReplaceSequence("ColorSettings", "Rules", indent => SettingsYamlRenderer.RenderColorRules(
                new List<ColorRuleData>
                {
                    new() { RegexString = "IMP", ForegroundColor = "Red" },
                    new() { RegexString = "fatal", BackgroundColor = "#FFCD5C5C" }
                }, indent));
            file.Save();

            var text = File.ReadAllText(_tempFile);
            StringAssert.Contains(text, "# comment before rules");
            StringAssert.Contains(text, "      - RegexString: IMP");
            StringAssert.Contains(text, "        ForegroundColor: Red");
            StringAssert.Contains(text, "      - RegexString: fatal");
            StringAssert.Contains(text, "        BackgroundColor: '#FFCD5C5C'");
            StringAssert.Contains(text, "  ViewSettings:");
            StringAssert.Contains(text, "    BigLine: prune");
        }

        [TestMethod]
        public void ReplaceSequenceWithUnchangedContentKeepsInlineComments()
        {
            WriteFile(
                "Settings:\n" +
                "  ColorSettings:\n" +
                "    Rules:\n" +
                "      - RegexString: No error #use default color\n");

            var file = new YamlSettingsFile(_tempFile);
            file.ReplaceSequence("ColorSettings", "Rules", indent => SettingsYamlRenderer.RenderColorRules(
                new List<ColorRuleData>
                {
                    new() { RegexString = "No error" }
                }, indent));
            file.Save();

            Assert.IsFalse(file.HasChanges);
            StringAssert.Contains(File.ReadAllText(_tempFile), "#use default color");
        }

        [TestMethod]
        public void ReplaceSequenceRoundTripsThroughConfiguration()
        {
            WriteFile(
                "Settings:\n" +
                "  ColorSettings:\n" +
                "    Rules:\n" +
                "      - RegexString: No error\n" +
                "  ViewSettings:\n" +
                "    BigLine: prune\n" +
                "  LogFormats:\n" +
                "    - Regex: ^old$\n" +
                "      IndexedFields:\n" +
                "        - Level\n");

            const string regex = @"^(?<Time>\d{4}-\d{2}-\d{2}\s[^\s]+)\s+(?<Level>[^\s]+)";

            var file = new YamlSettingsFile(_tempFile);
            file.ReplaceSequence("ColorSettings", "Rules", indent => SettingsYamlRenderer.RenderColorRules(
                new List<ColorRuleData>
                {
                    new() { RegexString = "error: 0x0" }
                }, indent));
            file.ReplaceSequence("Settings", "LogFormats", indent => SettingsYamlRenderer.RenderLogFormats(
                new List<LogFormatData>
                {
                    new()
                    {
                        Regex = regex,
                        IndexedFields = new[] { "Level", "Thread" },
                        TimeFormat = "HH:mm:ss.fff",
                        Transformations = new[] { @"lic\t\[.*\]" },
                        XorMask = "0xef"
                    }
                }, indent));
            file.Save();

            var configuration = new ConfigurationBuilder()
                .AddYamlFile(_tempFile, optional: false, reloadOnChange: false)
                .Build();

            Assert.AreEqual("error: 0x0", configuration["Settings:ColorSettings:Rules:0:RegexString"]);
            Assert.AreEqual(regex, configuration["Settings:LogFormats:0:Regex"]);
            Assert.AreEqual("Thread", configuration["Settings:LogFormats:0:IndexedFields:1"]);
            Assert.AreEqual("HH:mm:ss.fff", configuration["Settings:LogFormats:0:TimeFormat"]);
            Assert.AreEqual(@"lic\t\[.*\]", configuration["Settings:LogFormats:0:Transformations:0"]);
            Assert.AreEqual("0xef", configuration["Settings:LogFormats:0:XorMask"]);
            Assert.AreEqual("prune", configuration["Settings:ViewSettings:BigLine"]);
        }

        [TestMethod]
        public void ReplaceSequenceInsertsBlockWhenKeyHasNoItems()
        {
            WriteFile(
                "Settings:\n" +
                "  ColorSettings:\n" +
                "    Rules:\n" +
                "  ViewSettings:\n" +
                "    BigLine: prune\n");

            var file = new YamlSettingsFile(_tempFile);
            file.ReplaceSequence("ColorSettings", "Rules", indent => SettingsYamlRenderer.RenderColorRules(
                new List<ColorRuleData>
                {
                    new() { RegexString = "IMP", ForegroundColor = "Red" }
                }, indent));
            file.Save();

            var text = File.ReadAllText(_tempFile);
            StringAssert.Contains(text, "    Rules:");
            StringAssert.Contains(text, "      - RegexString: IMP");
            StringAssert.Contains(text, "  ViewSettings:");
        }

        [TestMethod]
        public void ReplaceSequenceRoundTripsTrickyScalars()
        {
            WriteFile(
                "Settings:\n" +
                "  ViewSettings:\n" +
                "    BigLine: prune\n" +
                "  ColorSettings:\n" +
                "    Rules:\n" +
                "  LogFormats:\n");

            const string transformation = @"lic\t\[.*ContentImp.*\].*""TicketBody""\s+:\s+\{[^}]+""Data""\s+:\s+(?'Base64Decode'""[^""]+"")";
            const string quoted = "a: 'b'";
            const string regex = @"^(?'Time'\d{2}\:\d{2}\:\d{2}\.\d{3})\t(?'Thread'0x[0-9a-fA-F]+)\t(?'Severity'\w+)\t(?:(?'Component'[^\t]+)?\t)?(?'Message'.*)";

            var file = new YamlSettingsFile(_tempFile);
            file.ReplaceSequence("ColorSettings", "Rules", indent => SettingsYamlRenderer.RenderColorRules(
                new List<ColorRuleData>
                {
                    new() { RegexString = quoted }
                }, indent));
            file.ReplaceSequence("Settings", "LogFormats", indent => SettingsYamlRenderer.RenderLogFormats(
                new List<LogFormatData>
                {
                    new()
                    {
                        Regex = regex,
                        IndexedFields = new[] { "Thread", "Severity" },
                        Transformations = new[] { transformation }
                    }
                }, indent));
            file.Save();

            var configuration = new ConfigurationBuilder()
                .AddYamlFile(_tempFile, optional: false, reloadOnChange: false)
                .Build();

            Assert.AreEqual(quoted, configuration["Settings:ColorSettings:Rules:0:RegexString"]);
            Assert.AreEqual(regex, configuration["Settings:LogFormats:0:Regex"]);
            Assert.AreEqual(transformation, configuration["Settings:LogFormats:0:Transformations:0"]);
        }

        [TestMethod]
        public void ReplaceSequenceUnchangedLogFormatsKeepsComments()
        {
            const string regex = @"^(?'Time'\d{2}\:\d{2}\:\d{2}\.\d{3})\t(?'Thread'0x[0-9a-fA-F]+)\t(?'Severity'\w+)\t(?:(?'Component'[^\t]+)?\t)?(?'Message'.*)";
            const string transformation = @"lic\t\[.*ContentImp.*\].*""TicketBody""\s+:\s+\{[^}]+""Data""\s+:\s+(?'Base64Decode'""[^""]+"")";

            WriteFile(
                "Settings:\n" +
                "  LogFormats:\n" +
                "    # Tab-separated logs\n" +
                "    - Regex: " + regex + "\n" +
                "      IndexedFields:\n" +
                "        - Thread\n" +
                "        - Severity\n" +
                "        - Component\n" +
                "      TimeFormat: HH:mm:ss.fff\n" +
                "      Transformations:\n" +
                "        - " + transformation + "\n" +
                "    # xor-ed tab-separated logs\n" +
                "    - Regex: " + regex + "\n" +
                "      TimeFormat: HH:mm:ss.fff\n" +
                "      XorMask : 0xef\n");

            var file = new YamlSettingsFile(_tempFile);
            file.ReplaceSequence("Settings", "LogFormats", indent => SettingsYamlRenderer.RenderLogFormats(
                new List<LogFormatData>
                {
                    new()
                    {
                        Regex = regex,
                        IndexedFields = new[] { "Thread", "Severity", "Component" },
                        TimeFormat = "HH:mm:ss.fff",
                        Transformations = new[] { transformation }
                    },
                    new()
                    {
                        Regex = regex,
                        TimeFormat = "HH:mm:ss.fff",
                        XorMask = "0xef"
                    }
                }, indent));
            file.Save();

            Assert.IsFalse(file.HasChanges);
            var text = File.ReadAllText(_tempFile);
            StringAssert.Contains(text, "# Tab-separated logs");
            StringAssert.Contains(text, "# xor-ed tab-separated logs");
        }

        private void WriteFile(string content)
        {
            File.WriteAllText(_tempFile, content);
        }

        [TestMethod]
        public void SetScalarInsertsDirectChildWithoutReplacingNestedProfileValue()
        {
            WriteFile("Settings:\n    Profiles:\n        - Name: First\n          SelectedProfile: nested\n");
            var file = new YamlSettingsFile(_tempFile);
            file.SetScalar("Settings", "SelectedProfile", "First");
            file.Save();
            var configuration = new ConfigurationBuilder().AddYamlFile(_tempFile, false, false).Build();
            Assert.AreEqual("First", configuration["Settings:SelectedProfile"]);
            Assert.AreEqual("nested", configuration["Settings:Profiles:0:SelectedProfile"]);
        }

        [TestMethod]
        public void ReplaceSequenceExpandsInlineEmptyList()
        {
            WriteFile("Settings:\n  LogFormats: []\n  CustomValue: preserved\n");
            var file = new YamlSettingsFile(_tempFile);
            file.ReplaceSequence("Settings", "LogFormats", indent => SettingsYamlRenderer.RenderLogFormats(
                new[] { new LogFormatData { Regex = "^new$" } }, indent));
            file.Save();
            var configuration = new ConfigurationBuilder().AddYamlFile(_tempFile, false, false).Build();
            Assert.AreEqual("^new$", configuration["Settings:LogFormats:0:Regex"]);
            Assert.AreEqual("preserved", configuration["Settings:CustomValue"]);
        }
    }
}
