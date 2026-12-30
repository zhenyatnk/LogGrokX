#nullable enable
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LogGrokX.Controls;
using LogGrokX.Data.Symbols;
using LogGrokX.Localization;
using LogGrokX.Platform;
using LogGrokX.Search;
using LogGrokX.Settings;
using LogGrokX.Symbols;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Tests;

[TestClass]
[DoNotParallelize]
public sealed class WindowTests
{
    [TestMethod]
    public void SettingsProblemsNavigateToTheirFields() => RunWithSettings((window, settings, app) =>
    {
        var profile = settings.SelectedProfile;
        settings.LogFormats.Clear();
        settings.LogFormats.Add(new LogFormatViewModel { Regex = "(", XorMask = "zz" });
        settings.LogFormats.Add(new LogFormatViewModel { Regex = "(?<Level>.*)", IndexedFields = "level", Transformations = "(" });
        settings.ColorRules.Clear();
        settings.ColorRules.Add(new ColorRuleViewModel { RegexString = "(" });
        settings.ColorRules.Add(new ColorRuleViewModel { RegexString = "a", ForegroundColor = "nope" });
        settings.ColorRules.Add(new ColorRuleViewModel { RegexString = "b", BackgroundColor = "nope" });
        settings.AddValueMappingCommand.Execute(null);
        settings.SelectedValueMapping!.Items.Add(new ValueMappingItemViewModel { Mapping = "no value" });
        settings.View.BigLineSizeText = "0";
        settings.View.CollapseToLinesText = "0";
        settings.Debug.MaxDumpsCountText = "x";
        profile.Name = string.Empty;
        WpfTest.Click(FindButton(window, Strings.Get("Save")));
        WpfTest.Flush();
        Assert.IsTrue(window.IsVisible, "Invalid settings must not close the window.");

        var focused = new Dictionary<SettingsField, object>();
        foreach (var problem in settings.Problems)
        {
            settings.NavigateTo(problem);
            WpfTest.Flush();
            focused.TryAdd(problem.Field, FocusManager.GetFocusedElement(window));
        }

        CollectionAssert.IsSubsetOf(new[]
        {
            SettingsField.BigLineSize, SettingsField.CollapseToLines, SettingsField.MaxDumpsCount, SettingsField.ProfileName,
            SettingsField.LogFormatRegex, SettingsField.IndexedFields, SettingsField.Transformations, SettingsField.XorMask,
            SettingsField.ColorRegex, SettingsField.ForegroundColor, SettingsField.BackgroundColor, SettingsField.MappingValue
        }, focused.Keys);
        Assert.AreSame(window.BigLineSizeBox, focused[SettingsField.BigLineSize]);
        Assert.AreSame(window.CollapseToLinesBox, focused[SettingsField.CollapseToLines]);
        Assert.AreSame(window.MaxDumpsCountBox, focused[SettingsField.MaxDumpsCount]);
        Assert.AreSame(window.ProfileNameBox, focused[SettingsField.ProfileName]);
        foreach (var field in new[] { SettingsField.LogFormatRegex, SettingsField.IndexedFields, SettingsField.Transformations, SettingsField.XorMask })
            Assert.AreEqual(field, ((FrameworkElement)focused[field]).Tag);
        Assert.AreSame(window.ValueMappingsTab, window.SettingsTabs.SelectedItem);
        Assert.AreSame(settings.SelectedValueMapping.Items[0], window.MappingItemsGrid.SelectedItem);
    });

    [TestMethod]
    public void ProblemRowsNavigateAndApplyTheirFix() => RunWithSettings((window, settings, _) =>
    {
        settings.View.BigLineSizeText = "-1";
        settings.Debug.MaxDumpsCountText = "0";
        WpfTest.Click(FindButton(window, Strings.Get("Save")));
        WpfTest.Flush();

        var link = window.GetVisualChildren<TextBlock>().SelectMany(text => text.Inlines).OfType<Hyperlink>()
            .First(item => item.DataContext is SettingsProblem { Field: SettingsField.MaxDumpsCount });
        link.RaiseEvent(new RoutedEventArgs(Hyperlink.ClickEvent, link));
        WpfTest.Flush();
        Assert.AreSame(window.DebugTab, window.SettingsTabs.SelectedItem);

        WpfTest.Click(WpfTest.Find<ButtonBase>(window, button =>
            button.DataContext is SettingsProblem { Field: SettingsField.BigLineSize } && Equals(button.Content, Strings.Get("Fix"))));
        WpfTest.Flush();
        Assert.AreNotEqual("-1", settings.View.BigLineSizeText);
        Assert.AreEqual(1, settings.Problems.Count);
        Assert.AreSame(window.ViewTab, window.SettingsTabs.SelectedItem);
    });

    [TestMethod]
    public void FixAndSaveClosesTheWindow() => RunWithSettings((window, settings, _) =>
    {
        settings.View.BigLineSizeText = "-1";
        WpfTest.Click(FindButton(window, Strings.Get("Save")));
        WpfTest.Flush();

        WpfTest.Click(WpfTest.Find<ButtonBase>(window, button => button.IsVisible &&
            (Equals(button.Content, Strings.Get("FixAndSave")) || Texts(button).Contains(Strings.Get("FixAndSave")))));

        Assert.IsFalse(window.IsVisible);
        Assert.IsTrue(File.Exists(settings.SettingsFileName));
    });

    [TestMethod]
    public void CancelRestoresTheAccentColor() => RunWithSettings((window, settings, app) =>
    {
        var initial = settings.View.AccentColor;
        settings.View.AccentColor = settings.View.AccentColorOptions.First(option => option.Value != initial).Value;

        WpfTest.Click(FindButton(window, Strings.Get("Cancel")));

        Assert.IsFalse(window.IsVisible);
        Assert.AreEqual(initial, settings.View.AccentColor);
    });

    [TestMethod]
    public void SettingsWindowShowsEveryTab() => RunWithSettings((window, settings, _) =>
    {
        settings.AddValueMappingCommand.Execute(null);
        foreach (var tab in window.SettingsTabs.Items.Cast<TabItem>())
        {
            window.SettingsTabs.SelectedItem = tab;
            WpfTest.Flush();
            var content = (FrameworkElement)tab.Content;
            Assert.IsTrue(content.IsVisible && content.ActualHeight > 0, $"{tab.Header}");
        }
    });

    [TestMethod]
    public void SavedSearchesAreEditedInTheirWindow() => WpfTest.RunWithApplication(_ =>
    {
        var store = TestServices.CreateSavedSearchStore();
        store.AddOrUpdate("second", new SearchPattern("two", false, false));
        store.AddOrUpdate("first", new SearchPattern("one", false, false));
        var window = WpfTest.ShowOffscreen(new SavedSearchesWindow(store));
        var model = (SavedSearchesViewModel)window.DataContext;

        window.SavedSearchesList.SelectedItem = model.SavedSearches[1];
        Assert.AreEqual("second", model.EditName);
        model.EditPattern = "changed";
        model.SaveCommand.Execute(null);
        WpfTest.Flush();
        Assert.AreEqual("changed", store.Items[1].Pattern);

        model.AddCommand.Execute(null);
        WpfTest.Flush();
        Assert.AreSame(window.EditNameBox, FocusManager.GetFocusedElement(window));
        model.CancelEditCommand.Execute(null);
        WpfTest.Click(WpfTest.Find<Button>(window, button => button.IsCancel));
        Assert.IsFalse(window.IsVisible);
    });

    [TestMethod]
    public void UnsavedSearchChangesNeedConfirmation() => WpfTest.RunWithApplication(application =>
    {
        var store = TestServices.CreateSavedSearchStore();
        store.AddOrUpdate("second", new SearchPattern("two", false, false));
        store.AddOrUpdate("first", new SearchPattern("one", false, false));
        var window = WpfTest.ShowOffscreen(new SavedSearchesWindow(store));
        var model = (SavedSearchesViewModel)window.DataContext;
        window.SavedSearchesList.SelectedItem = model.SavedSearches[0];
        model.EditPattern = "changed";

        AnswerConfirmation(application, confirm: false);
        window.SavedSearchesList.SelectedItem = model.SavedSearches[1];
        WpfTest.Flush();
        Assert.AreSame(model.SavedSearches[0], window.SavedSearchesList.SelectedItem);

        AnswerConfirmation(application, confirm: false);
        window.Close();
        Assert.IsTrue(window.IsVisible);

        AnswerConfirmation(application, confirm: true);
        window.Close();
        Assert.IsFalse(window.IsVisible);
        Assert.AreEqual("one", store.Items[0].Pattern);
    });

    [TestMethod]
    public void SupportAndReleaseWindowsUseTheirCommands() => WpfTest.RunWithApplication(_ =>
    {
        var desktop = new RecordingDesktop();
        var support = WpfTest.ShowOffscreen(new SupportWindow(new SupportViewModel(TestServices.Updates, desktop)));
        var model = (SupportViewModel)support.DataContext;
        model.OpenIssuesCommand.Execute(null);
        model.OpenReleasesCommand.Execute(null);
        model.OpenRepositoryCommand.Execute(null);
        model.CopyDiagnosticsCommand.Execute(null);
        model.CheckForUpdatesCommand.Execute(null);
        WpfTest.Flush();
        Assert.AreEqual(3, desktop.Urls.Count);
        StringAssert.Contains(desktop.Clipboard, model.RuntimeVersion);
        Assert.IsTrue(model.CanCheckForUpdates);
        WpfTest.Click(FindButton(support, Strings.Get("Close")));
        Assert.IsFalse(support.IsVisible);

        var whatsNew = new WhatsNewViewModel(new PendingRelease("9.9", "Notes", "https://example.com/release"), desktop);
        var whatsNewWindow = WpfTest.ShowOffscreen(new WhatsNewWindow(whatsNew));
        whatsNew.OpenReleasePageCommand.Execute(null);
        Assert.AreEqual("https://example.com/release", desktop.Urls.Last());
        whatsNew.CloseCommand.Execute(null);
        Assert.IsFalse(whatsNewWindow.IsVisible);
    });

    [TestMethod]
    public void UpdatePresenterShowsTheReleaseUntilItIsPostponed() => WpfTest.RunWithApplication(application =>
    {
        var owner = WpfTest.Host(new Border());
        application.MainWindow = owner;
        var closed = 0;
        var release = new ReleaseInfo("v9.9", "https://example.com/release", "Notes", new Dictionary<string, string>());

        new WpfUpdatePresenter(new RecordingDesktop()).ShowUpdate(TestServices.Updates, release, () => closed++);
        var window = application.Windows.OfType<UpdateWindow>().Single();
        WpfTest.Flush();
        Assert.AreSame(owner, window.Owner);
        ((UpdateViewModel)window.DataContext).LaterCommand.Execute(null);

        Assert.AreEqual(1, closed);
    });

    [TestMethod]
    public void DialogsAreOwnedByTheMainWindow() => WpfTest.RunWithApplication(application =>
    {
        using var app = new TestServices.TestApp();
        var owner = WpfTest.Host(new Border());
        application.MainWindow = owner;
        var dialogs = new WpfAppDialogs(() => app.Resolve<SettingsViewModel>(),
            () => new SupportViewModel(TestServices.Updates, new RecordingDesktop()), TestServices.CreateSavedSearchStore());

        ShowAndClose<SettingsWindow>(dialogs.ShowSettings);
        ShowAndClose<SupportWindow>(dialogs.ShowSupport);
        ShowAndClose<SavedSearchesWindow>(dialogs.ShowSavedSearches);

        void ShowAndClose<T>(Action show) where T : Window
        {
            var shown = false;
            OnWindow<T>(application, window =>
            {
                shown = ReferenceEquals(window.Owner, owner);
                window.Close();
            });
            show();
            Assert.IsTrue(shown, typeof(T).Name);
        }
    });

    [TestMethod]
    public void CallStackWindowShowsHighlightedSource() => WpfTest.RunWithApplication(application =>
    {
        var directory = Directory.CreateDirectory(TestEnvironment.NewPath("symbols")).FullName;
        File.WriteAllBytes(Path.Combine(directory, "test_.pdb"), [1]);
        File.WriteAllLines(Path.Combine(directory, "main.cpp"), CppSource);
        var settings = new SettingsMonitor();
        settings.Publish(symbols: new SymbolOptions(true, directory, directory, Path.Combine(directory, "cache"), false));
        using var client = new HttpClient();
        var dispatcher = new WpfUiDispatcher(Dispatcher.CurrentDispatcher);
        var desktop = new RecordingDesktop();
        using var service = new CallStackSymbolService(new Reader(), new WpfCallStackPresenter(), desktop, dispatcher,
            client, settings, new SymbolDownloadMonitor(dispatcher));

        service.ShowCallStack("0# test_.dll!10\n1# test_.dll!20\n");
        var window = application.Windows.OfType<CallStackWindow>().Single();
        window.Left = window.Top = -20000;
        var model = (CallStackViewModel)window.DataContext;
        WpfTest.PumpUntil(() => !model.IsResolving);
        Assert.IsFalse(string.IsNullOrEmpty(model.Status));
        Assert.AreEqual(directory, model.SymbolPath);
        Assert.AreEqual("Run+0x5", model.Frames[0].Function);
        model.ShowSourceCommand.Execute(model.Frames[0]);
        WpfTest.PumpUntil(() => model.CurrentSourceLine != null);
        WpfTest.Flush();

        Assert.IsTrue(model.HasSourceFile);
        Assert.AreEqual(120, model.CurrentSourceLine!.Number);
        var scroll = WpfTest.Find<ScrollViewer>(window.SourceList);
        Assert.IsTrue(scroll.VerticalOffset > 60, $"Offset {scroll.VerticalOffset}");
        scroll.ScrollToTop();
        WpfTest.Flush();
        var colors = window.SourceList.GetVisualChildren<SourceCodeTextBlock>().SelectMany(line => line.Inlines)
            .Select(run => ((SolidColorBrush)run.Foreground).Color).Distinct().Count();
        Assert.IsTrue(colors >= 6, $"{colors} colors");

        model.CopyCommand.Execute(null);
        StringAssert.Contains(desktop.Clipboard, "Run+0x5");
        model.OpenSourceCommand.Execute(null);
        Assert.AreEqual(model.SourcePath, desktop.Paths.Single());
        model.RefreshCommand.Execute(null);
        WpfTest.PumpUntil(() => !model.IsResolving);
        settings.Publish(symbols: settings.Current.Symbols with { Enabled = false });
        model.RefreshCommand.Execute(null);
        WpfTest.PumpUntil(() => !model.IsResolving);
        WpfTest.Click(FindButton(window, Strings.Get("Close")));
        Assert.IsFalse(window.IsVisible);
    });

    [TestMethod]
    public void SourceColorsFollowTheTheme() => WpfTest.Run(() =>
    {
        var line = "return 1;";
        var block = new SourceCodeTextBlock { Code = line, Foreground = Brushes.Black };
        Assert.AreEqual(1, block.Inlines.Count);
        block.Tokens = CppSyntax.Tokenize([line])[0];
        var light = block.Inlines.First().Foreground;

        block.Foreground = Brushes.White;

        Assert.AreNotSame(light, block.Inlines.First().Foreground);
        block.Code = "ret";
        Assert.AreEqual(0, block.Inlines.Count, "Tokens of another text must not be applied.");
    });

    private static readonly string[] CppSource =
        new[]
        {
            "#include <vector> // comment", "/* block", "   continues */ int value = 0x1F + 1.5e-3 + 0x1p-2;",
            "const char* text = u8\"a\\\"b\"; auto raw = R\"x(first", "second)x\"; char c = '\\n';",
            "static_assert(sizeof(DWORD) == 4, L\"size\"); float f = .5f; #define X", "  # define VALUE 1 \\", "  + 2"
        }.Concat(Enumerable.Range(0, 200).Select(i => $"int line{i} = {i};")).ToArray();

    private static void RunWithSettings(Action<SettingsWindow, SettingsViewModel, TestServices.TestApp> action) =>
        WpfTest.RunWithApplication(_ =>
        {
            using var app = new TestServices.TestApp();
            var settings = app.Resolve<SettingsViewModel>();
            var window = WpfTest.ShowOffscreen(new SettingsWindow(settings));
            action(window, settings, app);
        });

    private static ButtonBase FindButton(DependencyObject root, string text) =>
        WpfTest.Find<ButtonBase>(root, button => button.IsVisible && (Equals(button.Content, text) || Texts(button).Contains(text)));

    private static IEnumerable<string> Texts(DependencyObject root) =>
        root.GetVisualChildren<TextBlock>().Select(block => block.Text);

    private static void AnswerConfirmation(Application application, bool confirm) =>
        OnWindow<ConfirmationWindow>(application, window =>
            WpfTest.Click(confirm ? window.ConfirmButton : window.CancelButton));

    private static void OnWindow<T>(Application application, Action<T> action) where T : Window
    {
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(10) };
        timer.Tick += (_, _) =>
        {
            if (application.Windows.OfType<T>().FirstOrDefault(window => window.IsLoaded) is not { } window)
                return;
            timer.Stop();
            action(window);
        };
        timer.Start();
    }

    private sealed class Reader : ISymbolReader
    {
        public SymbolInfo? Resolve(string pdbPath, ulong offset) =>
            offset == 0x10 ? new SymbolInfo("Run", 5, @"C:\src\main.cpp", 120) : null;

        public void Reset() { }
    }

    private sealed class RecordingDesktop : IDesktopService
    {
        public List<string> Urls { get; } = [];
        public List<string> Paths { get; } = [];
        public string Clipboard { get; private set; } = string.Empty;
        public void OpenUrl(string url) => Urls.Add(url);
        public void OpenPath(string path) => Paths.Add(path);
        public void RevealFile(string path) => Paths.Add(path);
        public void SetClipboardText(string text) => Clipboard = text;
    }
}
