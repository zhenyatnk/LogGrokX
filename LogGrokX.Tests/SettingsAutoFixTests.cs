#nullable enable
using System;
using System.IO;
using System.Linq;
using LogGrokX.Data;
using LogGrokX.Localization;
using LogGrokX.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Tests;

[TestClass]
[DoNotParallelize]
public sealed class SettingsAutoFixTests
{
    [TestMethod]
    public void FixAndSaveRepairsFixableProblems()
    {
        WithSettings(dialog =>
        {
            dialog.View.BigLineSizeText = "abc";
            dialog.Debug.MaxDumpsCountText = "0";

            var first = dialog.SelectedProfile;
            var firstName = first.Name.Trim();
            dialog.AddProfileCommand.Execute(null);
            var duplicate = dialog.SelectedProfile;
            duplicate.Name = firstName.ToUpperInvariant();
            dialog.AddProfileCommand.Execute(null);
            var unnamed = dialog.SelectedProfile;
            unnamed.Name = " ";

            var format = new LogFormatViewModel
            {
                Regex = @"(?<Time>\S+) (?<Thread>\d+) (?<Message>.*)",
                IndexedFields = "thread\nMissing",
                Transformations = "[\n\\d+",
                XorMask = "zz"
            };
            first.LogFormats.Add(format);

            var rule = new ColorRuleViewModel { RegexString = "[ERROR", ForegroundColor = "notacolor", BackgroundColor = "Red" };
            first.ColorRules.Add(rule);

            var mapping = new ValueMappingListViewModel(new ValueMappingList
            {
                Name = "Codes",
                Enabled = false,
                Items =
                [
                    new ValueMappingItem { Value = "A", Mapping = "1" },
                    new ValueMappingItem { Value = "A", Mapping = "2" },
                    new ValueMappingItem { Value = "", Mapping = "3" }
                ]
            });
            dialog.ValueMappings.Add(mapping);

            Assert.IsFalse(dialog.Save());
            Assert.IsTrue(dialog.HasValidationMessage);
            Assert.IsTrue(dialog.HasAutoFixes);
            Assert.AreEqual(LogGrokX.Localization.Strings.Get("FixAndSave"), dialog.FixAllActionText);
            Assert.AreEqual(11, dialog.AutoFixes.Count, string.Join(Environment.NewLine, dialog.AutoFixes));

            Assert.IsTrue(dialog.FixAndSave(), dialog.ValidationMessage);
            Assert.IsFalse(dialog.HasValidationMessage);
            Assert.IsFalse(dialog.HasAutoFixes);

            Assert.AreEqual("9728", dialog.View.BigLineSizeText);
            Assert.AreEqual("10", dialog.Debug.MaxDumpsCountText);
            Assert.AreEqual(firstName, first.Name);
            Assert.AreEqual($"{firstName.ToUpperInvariant()} 2", duplicate.Name);
            Assert.IsFalse(string.IsNullOrWhiteSpace(unnamed.Name));
            Assert.AreEqual(3, dialog.Profiles.Select(profile => profile.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());

            CollectionAssert.AreEqual(new[] { "Thread" }, format.IndexedFieldsList.ToArray());
            CollectionAssert.AreEqual(new[] { @"\d+" }, format.TransformationsList.ToArray());
            Assert.AreEqual(string.Empty, format.XorMask);

            Assert.AreEqual(@"\[ERROR", rule.RegexString);
            Assert.AreEqual(string.Empty, rule.ForegroundColor);
            Assert.AreEqual("Red", rule.BackgroundColor);

            Assert.AreEqual(1, mapping.Items.Count);
            Assert.AreEqual("A", mapping.Items[0].Value);
            Assert.AreEqual("1", mapping.Items[0].Mapping);
        });
    }

    [TestMethod]
    public void SaveReportsBlankMappingAndDuplicateBeforeFixingBoth()
    {
        WithSettings(dialog =>
        {
            dialog.ImportValueMappings([new ValueMappingList
            {
                Name = "Reg-Types",
                Items = [new ValueMappingItem { Value = "0x00001", Mapping = "first" }]
            }]);
            var list = dialog.ValueMappings.Single();
            var first = list.Items.Single();
            list.AddItemCommand.Execute(null);
            var empty = list.Items[^1];
            list.AddItemCommand.Execute(null);
            var duplicate = list.Items[^1];
            duplicate.Value = first.Value;
            duplicate.Mapping = "second";

            Assert.IsFalse(dialog.Save());
            CollectionAssert.AreEqual(new[]
            {
                Strings.Format("MappingValueMissing", list.Name),
                Strings.Format("MappingDuplicates", list.Name, first.Value)
            }, dialog.Problems.Select(problem => problem.Message).ToArray());
            CollectionAssert.AreEqual(new[] { empty, duplicate },
                dialog.AutoFixes.Select(fix => fix.MappingItem).ToArray());
            Assert.AreEqual(Strings.Get("FixAndSave"), dialog.FixAllActionText);
            Assert.AreEqual(3, list.Items.Count);

            Assert.IsTrue(dialog.FixAndSave(), dialog.ValidationMessage);
            Assert.IsFalse(dialog.HasProblems);
            Assert.AreSame(first, list.Items.Single());
        });
    }

    [TestMethod]
    public void InvalidLogRegexIsNotFixedAutomatically()
    {
        WithSettings(dialog =>
        {
            dialog.SelectedProfile.LogFormats.Add(new LogFormatViewModel { Regex = "(" });

            Assert.IsFalse(dialog.Save());
            Assert.IsFalse(dialog.HasAutoFixes);
            Assert.IsFalse(dialog.FixAndSave());
            Assert.IsTrue(dialog.HasValidationMessage);
            Assert.AreEqual("(", dialog.SelectedProfile.LogFormats[^1].Regex);
        });
    }

    [TestMethod]
    public void FixAndSaveKeepsRemainingErrors()
    {
        WithSettings(dialog =>
        {
            dialog.View.BigLineSizeText = "-1";
            dialog.SelectedProfile.LogFormats.Add(new LogFormatViewModel { Regex = "(" });

            Assert.IsFalse(dialog.Save());
            Assert.AreEqual(1, dialog.AutoFixes.Count);
            Assert.IsFalse(dialog.FixAndSave());
            Assert.AreEqual("9728", dialog.View.BigLineSizeText);
            Assert.IsTrue(dialog.HasValidationMessage);
            Assert.IsFalse(dialog.HasAutoFixes);
        });
    }

    [TestMethod]
    public void ProblemsPointToTheirFields()
    {
        WithSettings(dialog =>
        {
            dialog.View.BigLineSizeText = "abc";
            dialog.Debug.MaxDumpsCountText = "0";
            var first = dialog.SelectedProfile;
            var format = new LogFormatViewModel { Regex = @"(?<Thread>\d+)", IndexedFields = "Missing", XorMask = "zz" };
            first.LogFormats.Add(format);
            var rule = new ColorRuleViewModel { RegexString = "[", BackgroundColor = "notacolor" };
            first.ColorRules.Add(rule);
            var mapping = new ValueMappingListViewModel(new ValueMappingList
            {
                Name = "Codes",
                Enabled = false,
                Items = [new ValueMappingItem { Value = "A", Mapping = "1" }, new ValueMappingItem { Value = "A", Mapping = "2" }]
            });
            dialog.ValueMappings.Add(mapping);
            dialog.AddProfileCommand.Execute(null);
            var second = dialog.SelectedProfile;
            second.Name = first.Name;

            Assert.IsFalse(dialog.Save());
            CollectionAssert.AreEquivalent(new[]
            {
                SettingsField.BigLineSize, SettingsField.MaxDumpsCount, SettingsField.ProfileName,
                SettingsField.IndexedFields, SettingsField.XorMask, SettingsField.ColorRegex,
                SettingsField.BackgroundColor, SettingsField.MappingValue
            }, dialog.Problems.Select(problem => problem.Field).ToArray());
            Assert.AreSame(second, dialog.Problems.Single(problem => problem.Field == SettingsField.ProfileName).Profile);
            Assert.AreSame(format, dialog.Problems.Single(problem => problem.Field == SettingsField.XorMask).LogFormat);
            Assert.AreSame(mapping.Items[1], dialog.Problems.Single(problem => problem.Field == SettingsField.MappingValue).MappingItem);
            Assert.IsTrue(dialog.AutoFixes.All(fix => fix.CanNavigate));
            Assert.AreEqual(string.Join(Environment.NewLine, dialog.Problems.Select(problem => problem.Message)), dialog.ValidationMessage);
        });
    }

    [TestMethod]
    public void NavigateToSelectsProblemTarget()
    {
        WithSettings(dialog =>
        {
            var first = dialog.SelectedProfile;
            var rule = new ColorRuleViewModel { RegexString = "[" };
            first.ColorRules.Add(rule);
            var mapping = new ValueMappingListViewModel(new ValueMappingList
            {
                Name = "Codes",
                Enabled = false,
                Items = [new ValueMappingItem { Value = "", Mapping = "1" }]
            });
            dialog.ValueMappings.Add(mapping);
            dialog.AddProfileCommand.Execute(null);
            dialog.SelectedValueMapping = null;

            Assert.IsFalse(dialog.Save());
            SettingsProblem? requested = null;
            dialog.NavigationRequested += problem => requested = problem;

            var colorProblem = dialog.Problems.Single(problem => problem.Field == SettingsField.ColorRegex);
            dialog.NavigateTo(colorProblem);
            Assert.AreSame(colorProblem, requested);
            Assert.AreSame(first, dialog.SelectedProfile);
            Assert.AreSame(rule, dialog.SelectedColorRule);

            dialog.NavigateTo(dialog.Problems.Single(problem => problem.Field == SettingsField.MappingValue));
            Assert.AreSame(mapping, dialog.SelectedValueMapping);
            Assert.AreSame(mapping.Items[0], mapping.SelectedItem);
        });
    }

    [TestMethod]
    public void ApplyAutoFixAppliesOnlySelectedFix()
    {
        WithSettings(dialog =>
        {
            dialog.View.BigLineSizeText = "abc";
            dialog.Debug.MaxDumpsCountText = "0";

            Assert.IsFalse(dialog.Save());
            Assert.AreEqual(2, dialog.AutoFixes.Count);
            SettingsProblem? requested = null;
            dialog.NavigationRequested += problem => requested = problem;

            var fix = dialog.AutoFixes.Single(problem => problem.Field == SettingsField.BigLineSize);
            Assert.IsTrue(dialog.ApplyAutoFix(fix));

            Assert.AreEqual("9728", dialog.View.BigLineSizeText);
            Assert.AreEqual("0", dialog.Debug.MaxDumpsCountText);
            Assert.AreSame(fix, requested);
            Assert.AreEqual(SettingsField.MaxDumpsCount, dialog.Problems.Single().Field);
            Assert.AreEqual(SettingsField.MaxDumpsCount, dialog.AutoFixes.Single().Field);

            Assert.IsFalse(dialog.ApplyAutoFix(fix));
            Assert.IsTrue(dialog.ApplyAutoFix(dialog.AutoFixes.Single()));
            Assert.IsFalse(dialog.HasProblems);
            Assert.IsFalse(dialog.HasAutoFixes);
            Assert.IsFalse(dialog.HasValidationMessage);
            Assert.IsTrue(dialog.Save());
        });
    }

    [TestMethod]
    public void ManualProblemsContainOnlyProblemsWithoutFixes()
    {
        WithSettings(dialog =>
        {
            dialog.View.BigLineSizeText = "abc";
            dialog.SelectedProfile.LogFormats.Add(new LogFormatViewModel { Regex = "(" });

            Assert.IsFalse(dialog.Save());
            Assert.AreEqual(2, dialog.Problems.Count);
            Assert.AreEqual(1, dialog.AutoFixes.Count);
            Assert.IsTrue(dialog.HasManualProblems);
            Assert.AreEqual(LogGrokX.Localization.Strings.Get("FixAvailable"), dialog.FixAllActionText);
            Assert.AreEqual(SettingsField.LogFormatRegex, dialog.ManualProblems.Single().Field);

            Assert.IsTrue(dialog.ApplyAutoFix(dialog.AutoFixes.Single()));
            Assert.IsFalse(dialog.HasAutoFixes);
            Assert.IsTrue(dialog.HasManualProblems);
            Assert.AreEqual(SettingsField.LogFormatRegex, dialog.ManualProblems.Single().Field);
        });
    }

    [TestMethod]
    public void ApplyAutoFixRevealsProblemHiddenBehindAnotherOne()
    {
        WithSettings(dialog =>
        {
            var rule = new ColorRuleViewModel { ForegroundColor = "notacolor", BackgroundColor = "alsonotacolor" };
            dialog.SelectedProfile.ColorRules.Add(rule);

            Assert.IsFalse(dialog.Save());
            Assert.AreEqual(SettingsField.ForegroundColor, dialog.Problems.Single().Field);
            Assert.AreEqual(2, dialog.AutoFixes.Count);

            var fix = dialog.AutoFixes.Single(problem => problem.Field == SettingsField.ForegroundColor);
            Assert.IsTrue(dialog.ApplyAutoFix(fix));

            Assert.AreEqual(SettingsField.BackgroundColor, dialog.Problems.Single().Field);
            Assert.AreEqual(SettingsField.BackgroundColor, dialog.AutoFixes.Single().Field);
            Assert.IsTrue(dialog.HasAutoFixes);
            Assert.IsFalse(dialog.HasManualProblems);
        });
    }

    [TestMethod]
    public void ManualFixRevealsIndexedFieldProblemAfterRegexIsFixed()
    {
        WithSettings(dialog =>
        {
            var format = new LogFormatViewModel { Regex = "(", IndexedFields = "Missing" };
            dialog.SelectedProfile.LogFormats.Add(format);

            Assert.IsFalse(dialog.Save());
            Assert.AreEqual(SettingsField.LogFormatRegex, dialog.Problems.Single().Field);

            format.Regex = @"(?<Message>.*)";

            Assert.AreEqual(SettingsField.IndexedFields, dialog.Problems.Single().Field);
            Assert.AreEqual(SettingsField.IndexedFields, dialog.AutoFixes.Single().Field);
            Assert.IsTrue(dialog.HasAutoFixes);
            Assert.IsFalse(dialog.HasManualProblems);

            format.IndexedFields = "Message";
            Assert.IsFalse(dialog.HasProblems);
            Assert.IsFalse(dialog.HasAutoFixes);
            Assert.IsFalse(dialog.HasValidationMessage);
        });
    }

    [TestMethod]
    [DataRow("0")]
    [DataRow("-1")]
    [DataRow("abc")]
    public void InvalidCollapseToLinesOffersFixAndNavigates(string value)
    {
        WithSettings(dialog =>
        {
            dialog.View.CollapseToLinesText = value;
            Assert.IsFalse(dialog.Save());
            var problem = dialog.Problems.Single(item => item.Field == SettingsField.CollapseToLines);
            var fix = dialog.AutoFixes.Single(item => item.Field == SettingsField.CollapseToLines);
            SettingsProblem? requested = null;
            dialog.NavigationRequested += item => requested = item;

            Assert.IsTrue(dialog.ApplyAutoFix(fix));

            Assert.AreEqual("20", dialog.View.CollapseToLinesText);
            Assert.AreSame(fix, requested);
            Assert.AreEqual(SettingsField.CollapseToLines, problem.Field);
            Assert.IsFalse(dialog.HasProblems);
            Assert.IsFalse(dialog.HasAutoFixes);

            dialog.View.CollapseToLinesText = "5";
            Assert.IsTrue(dialog.Save(), dialog.ValidationMessage);
            Assert.IsTrue(File.Exists(dialog.SettingsFileName));
            Assert.AreEqual(5, ApplicationSettings.LoadFromFile(dialog.SettingsFileName).ViewSettings.CollapseToLines);
        });
    }

    [TestMethod]
    public void ManualFixClearsVisibleProblems()
    {
        WithSettings(dialog =>
        {
            dialog.View.BigLineSizeText = "abc";
            Assert.IsFalse(dialog.Save());
            Assert.IsTrue(dialog.HasProblems);

            dialog.View.BigLineSizeText = "9728";

            Assert.IsFalse(dialog.HasProblems);
            Assert.IsFalse(dialog.HasAutoFixes);
            Assert.IsFalse(dialog.HasValidationMessage);
        });
    }

    private static void WithSettings(Action<SettingsViewModel> test)
    {
        var path = Path.Combine(Path.GetTempPath(), $"loggrokx-autofix-{Guid.NewGuid():N}.yaml");
        File.WriteAllText(path, "Settings:\n  ViewSettings:\n    TimelineAtTop: false\n");
        try
        {
            var settings = ApplicationSettings.LoadFromFile(path);
            var dialog = new SettingsViewModel(settings, new TimelinePlacementService(settings),
                new ThreadGroupingService(settings), new MergedFilesViewService(), new TextZoomService(settings),
                TestServices.CreateThemeService(), new Platform.WpfColorValidator(), TestServices.Desktop, new UpdateIndicatorService(settings));
            test(dialog);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
