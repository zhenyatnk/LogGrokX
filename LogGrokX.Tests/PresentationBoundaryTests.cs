#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml.Linq;
using AvalonDock;
using AvalonDock.Layout;
using AvalonDock.Themes;
using AvalonDock.Themes.VS2013.Themes;
using LogGrokX.Controls;
using LogGrokX.Controls.GridView;
using LogGrokX.Controls.ListControls;
using LogGrokX.Controls.TextRender;
using LogGrokX.Data;
using LogGrokX.MarkedLines;
using LogGrokX.Platform;
using LogGrokX.Search;
using LogGrokX.Theming;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Tests;

[TestClass]
[DoNotParallelize]
public sealed class PresentationBoundaryTests
{
    [TestMethod]
    public void SavedSearchViewsFilterIndependentlyWithoutResettingSelectionOnInsert()
    {
        RunOnSta(() =>
        {
            var first = Saved("first");
            var second = Saved("second");
            var items = new ObservableCollection<SavedSearchPattern> { first, second };
            var firstSource = new SavedSearchCollectionViewSource { Source = items, FilterText = "first" };
            var secondSource = new SavedSearchCollectionViewSource { Source = items, FilterText = "second" };
            Assert.AreSame(first, firstSource.View.Cast<SavedSearchPattern>().Single());
            Assert.AreSame(second, secondSource.View.Cast<SavedSearchPattern>().Single());
            secondSource.View.MoveCurrentTo(second);
            var resets = 0;
            secondSource.View.CollectionChanged += (_, e) => { if (e.Action == NotifyCollectionChangedAction.Reset) resets++; };
            items.Insert(0, Saved("another first"));
            items.Remove(first);

            Assert.AreEqual(0, resets);
            Assert.AreSame(second, secondSource.View.CurrentItem);
            Assert.AreEqual(1, firstSource.View.Cast<object>().Count());
            Assert.AreEqual(1, secondSource.View.Cast<object>().Count());
        });
    }

    [TestMethod]
    public void SavedSearchViewResourceFollowsDataContextAndFilterBinding()
    {
        RunOnSta(() =>
        {
            var store = TestServices.CreateSavedSearchStore();
            store.Items.Clear();
            store.Items.Add(Saved("first"));
            store.Items.Add(Saved("second"));
            using var model = new SearchViewModel(_ => throw new InvalidOperationException(),
                TestServices.CreateAutocompleteCache(), store, new WpfUiDispatcher(Dispatcher.CurrentDispatcher), TestServices.Dialogs);
            var grid = (Grid)XamlReader.Parse("""
                <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                      xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                      xmlns:controls="clr-namespace:LogGrokX.Controls;assembly=LogGrokX">
                    <Grid.Resources>
                        <controls:SavedSearchCollectionViewSource x:Key="Filtered"
                            Source="{Binding SavedSearches}" FilterText="{Binding SavedSearchFilter}" />
                    </Grid.Resources>
                    <ListBox ItemsSource="{Binding Source={StaticResource Filtered}}" />
                </Grid>
                """);
            grid.DataContext = model;
            var window = CreateWindow(grid);
            try
            {
                window.Show();
                window.UpdateLayout();
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
                var list = (ListBox)grid.Children[0];
                Assert.AreEqual(2, list.Items.Count);
                model.SavedSearchFilter = "second";
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
                Assert.AreEqual(1, list.Items.Count);
                Assert.AreEqual("second", ((SavedSearchPattern)list.Items[0]).Name);
            }
            finally { window.Close(); }
        });
    }

    [TestMethod]
    public void SharedSavedSearchStoreDoesNotRetainUndisposedViewModel()
    {
        var store = TestServices.CreateSavedSearchStore();
        var reference = CreateWeakSearch(store);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.IsFalse(reference.IsAlive);
        GC.KeepAlive(store);
    }

    [TestMethod]
    public void MergedGridReusesSourceTemplateOnItsUiThread()
    {
        RunOnSta(() =>
        {
            var meta = new LogMetaInformation(new LogFormat { Regex = "^(?<Message>.*)$" });
            using var model = new LogGridModel(meta, new ColumnSettings(), hasSourceColumn: true);
            var converter = new LogGridViewConverter();
            var first = (System.Windows.Controls.GridView)converter.Convert(model, typeof(ViewBase), null!, CultureInfo.InvariantCulture);
            var second = (System.Windows.Controls.GridView)converter.Convert(model, typeof(ViewBase), null!, CultureInfo.InvariantCulture);
            Assert.AreNotSame(first, second);
            Assert.AreSame(first.Columns[1].CellTemplate, second.Columns[1].CellTemplate);
        });
    }

    [TestMethod]
    public void DockAccentUpdatesBothExistingThemesWithoutRecreatingThem()
    {
        RunOnSta(() =>
        {
            var light = (DictionaryTheme)DockThemes.GetTheme(false);
            var dark = (DictionaryTheme)DockThemes.GetTheme(true);
            var originals = new[] { light, dark }.Select(theme => (theme, resources: theme.ThemeResourceDictionary.Keys
                .Cast<object>().ToDictionary(key => key, key => theme.ThemeResourceDictionary[key]))).ToArray();
            try
            {
                var accent = Color.FromRgb(0xd1, 0x34, 0x38);
                DockThemes.ApplyAccentColor(accent);
                var converter = new DockThemeConverter();
                Assert.AreSame(light, converter.Convert(false, typeof(Theme), null!, CultureInfo.InvariantCulture));
                Assert.AreSame(dark, converter.Convert(true, typeof(Theme), null!, CultureInfo.InvariantCulture));
                foreach (var theme in new[] { light, dark })
                    Assert.AreEqual(accent, ((SolidColorBrush)theme.ThemeResourceDictionary[ResourceKeys.DocumentWellTabSelectedActiveBackground]).Color);
            }
            finally
            {
                foreach (var (theme, resources) in originals)
                {
                    foreach (var key in theme.ThemeResourceDictionary.Keys.Cast<object>().Except(resources.Keys).ToArray())
                        theme.ThemeResourceDictionary.Remove(key);
                    foreach (var (key, value) in resources) theme.ThemeResourceDictionary[key] = value;
                }
            }
        });
    }

    [TestMethod]
    public void MarkedLinesTemplateUsesFixedFoldingGutter()
    {
        var root = LoadMarkedTemplate().Root!;
        XNamespace textRender = "clr-namespace:LogGrokX.Controls.TextRender";
        var wholeText = root.Descendants(textRender + "TextView")
            .Single(view => view.Attribute("TextModel")?.Value == "{Binding Text.TextModel, Mode=OneWay}");

        Assert.AreEqual("True", wholeText.Attribute(textRender + "TextView.UseFixedFoldingGutter")?.Value);
    }

    [TestMethod]
    public void MarkedLinesEnabledGutterAppliesToPlainText()
    {
        RunOnSta(() => WithMessageGutter(true, () =>
        {
            var view = CreateMarkedTextView(new TextModel(50, "plain"));
            AssertMarkedTextWidth(view, TextView.ExpanderMargin);
        }));
    }

    [TestMethod]
    public void MarkedLinesEnabledGutterAppliesToStructuredText()
    {
        RunOnSta(() => WithMessageGutter(true, () =>
        {
            var view = CreateMarkedTextView(new TextModel(51, "{\"a\":{\"b\":1}}"));
            AssertMarkedTextWidth(view, TextView.ExpanderMargin);
        }));
    }

    [TestMethod]
    public void MarkedLinesDisabledGutterRestoresLegacyOffsets()
    {
        RunOnSta(() => WithMessageGutter(false, () =>
        {
            var plain = CreateMarkedTextView(new TextModel(52, "plain"));
            var structured = CreateMarkedTextView(new TextModel(53, "{\"a\":{\"b\":1}}"));

            AssertMarkedTextWidth(plain, 0);
            AssertMarkedTextWidth(structured, TextView.ExpanderMargin);
        }));
    }

    [TestMethod]
    public void MarkedLinesSettingChangeUpdatesExistingTextView()
    {
        RunOnSta(() => WithMessageGutter(false, () =>
        {
            var view = CreateMarkedTextView(new TextModel(54, "plain"));
            var control = (TextControl)VisualTreeHelper.GetChild(view, 0);
            var regex = new Regex("plain");
            var initialBounds = control.GetHighlightGeometries(control.TextLines, regex)!.Bounds;

            FoldingLayoutOptions.Instance.UseMessageGutter = true;
            var updatedBounds = control.GetHighlightGeometries(control.TextLines, regex)!.Bounds;

            Assert.IsFalse(view.IsMeasureValid);
            Assert.AreEqual(initialBounds.X + TextView.ExpanderMargin, updatedBounds.X, 0.001);
        }));
    }

    [TestMethod]
    public void MarkedLinesTemplateGroupsRowsByDocumentAndUpdatesGroups()
    {
        RunOnSta(() =>
        {
            var directory = Path.Combine(Path.GetTempPath(), "loggrokx-grouping-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                var settingsPath = Path.Combine(directory, "settings.yaml");
                File.WriteAllText(settingsPath, "Settings:\n  LogFormats:\n    - Regex: '^(?<Message>.*)$'\n");
                using var testApp = new TestServices.TestApp(ApplicationSettings.LoadFromFile(settingsPath));
                var model = testApp.Main;
                for (var i = 0; i < 2; i++)
                {
                    var path = Path.Combine(directory, $"source-{i}.log");
                    File.WriteAllText(path, "message\n");
                    model.AddDocument(path);
                }
                WaitFor(() => model.Documents.All(document => !document.LogViewModel.IsLoading));
                foreach (var document in model.Documents) document.MarkedLines.Add(0);
                Assert.AreEqual(2, model.MarkedLinesViewModel.MarkedLines.Count);

                var resources = LoadMarkedResources();
                var host = new ContentControl
                {
                    Content = model.MarkedLinesViewModel,
                    ContentTemplate = (DataTemplate)resources[new DataTemplateKey(typeof(MarkedLinesViewModel))]
                };
                var window = CreateWindow(host);
                window.Resources.MergedDictionaries.Add(resources);
                try
                {
                    window.Show();
                    window.UpdateLayout();
                    var list = host.GetVisualChildren<MarkedLinesListView>().Single();
                    Assert.IsTrue(VirtualizingPanel.GetIsVirtualizingWhenGrouping(list),
                        "The grouped marked-lines list must virtualize items, otherwise opening the pane realizes every row.");
                    Assert.IsTrue(ScrollViewer.GetCanContentScroll(list),
                        "Grouped virtualization requires content scrolling.");
                    Assert.AreEqual(2, list.Items.Count);
                    Assert.AreEqual(2, list.Items.Groups!.Count);
                    CollectionAssert.AreEquivalent(model.Documents.ToArray(), list.Items.Groups.Cast<CollectionViewGroup>().Select(group => group.Name).ToArray());
                    var textViews = list.GetVisualChildren<TextView>().ToArray();
                    Assert.AreEqual(4, textViews.Length);
                    Assert.IsTrue(textViews.All(view => ReferenceEquals(list, view.Tag)));
                    var clearButtons = host.GetVisualChildren<Button>()
                        .Where(button => ReferenceEquals(button.Command, list.ClearDocumentMarksCommand)).ToArray();
                    Assert.AreEqual(2, clearButtons.Length);
                    CollectionAssert.AreEquivalent(model.Documents.ToArray(), clearButtons.Select(button => button.CommandParameter).ToArray());
                    Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
                    var navigationCount = 0;
                    model.MarkedLinesViewModel.NavigationRequested += (_, _) => navigationCount++;
                    list.Items.MoveCurrentToPosition(1);
                    Assert.AreEqual(1, navigationCount);
                    list.Items.MoveCurrentToPosition(0);
                    Assert.AreEqual(2, navigationCount);
                    navigationCount = 0;
                    Keyboard.Focus(clearButtons[0]);
                    Assert.AreSame(clearButtons[0], Keyboard.FocusedElement);
                    list.ClearDocumentMarksCommand.Execute(clearButtons[0].CommandParameter);
                    Assert.IsFalse(list.IsKeyboardFocusWithin);
                    window.UpdateLayout();
                    Assert.AreEqual(1, list.Items.Count);
                    Assert.AreEqual(1, list.Items.Groups.Count);
                    Assert.AreEqual(0, navigationCount, "Removing the current marked row must not activate another row.");
                }
                finally { window.Close(); }
            }
            finally
            {
                foreach (var path in Directory.GetFiles(directory)) File.Delete(path);
                Directory.Delete(directory);
            }
        });
    }

    [TestMethod]
    public void DockedMarkedLinesKeepTheirRowsWhileSelectingAndChangingOneMark()
    {
        RunOnSta(() =>
        {
            var directory = Path.Combine(Path.GetTempPath(), "loggrokx-docked-marks-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                var settingsPath = Path.Combine(directory, "settings.yaml");
                File.WriteAllText(settingsPath, "Settings:\n  LogFormats:\n    - Regex: '^(?<Message>.*)$'\n");
                using var testApp = new TestServices.TestApp(ApplicationSettings.LoadFromFile(settingsPath));
                var model = testApp.Main;
                var path = Path.Combine(directory, "lines.log");
                File.WriteAllLines(path, ["first", "middle", "last"]);
                model.AddDocument(path);
                var document = model.Documents.Single();
                WaitFor(() => !document.LogViewModel.IsLoading);
                using (document.MarkedLines.BeginBulkUpdate())
                {
                    document.MarkedLines.Add(0);
                    document.MarkedLines.Add(2);
                }

                var marked = model.MarkedLinesViewModel;
                var resources = LoadMarkedResources();
                var host = new ContentControl
                {
                    Content = marked,
                    ContentTemplate = (DataTemplate)resources[new DataTemplateKey(typeof(MarkedLinesViewModel))]
                };
                var panel = new LayoutAnchorable { Title = "Marked lines", Content = host };
                var layout = new LayoutPanel(new LayoutDocumentPane());
                layout.Children.Add(new LayoutAnchorablePane(panel));
                var dock = new DockingManager
                {
                    Theme = new Vs2013LightTheme(),
                    Layout = new LayoutRoot { RootPanel = layout }
                };
                var window = CreateWindow(dock);
                window.Resources.MergedDictionaries.Add(resources);
                try
                {
                    window.Show();
                    window.UpdateLayout();
                    Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
                    Assert.IsFalse(panel.IsAutoHidden);
                    var list = host.GetVisualChildren<MarkedLinesListView>().Single();
                    var collection = marked.MarkedLines;
                    var source = list.ItemsSource;
                    var group = list.Items.Groups!.Cast<CollectionViewGroup>().Single();
                    var first = collection[0];
                    var last = collection[1];
                    var firstContainer = ContainerFor(first);
                    var lastContainer = ContainerFor(last);
                    var changes = new List<NotifyCollectionChangedEventArgs>();
                    ((INotifyCollectionChanged)list.Items).CollectionChanged += (_, change) => changes.Add(change);

                    document.LogViewModel.CurrentItemIndex = 1;
                    list.Items.MoveCurrentToPosition(1);
                    window.UpdateLayout();
                    Assert.AreSame(last, list.SelectedItem);
                    Assert.AreEqual(0, changes.Count, "Moving the selection must not refresh the collection.");

                    document.MarkedLines.Add(1);
                    window.UpdateLayout();
                    Assert.AreSame(collection, marked.MarkedLines);
                    Assert.AreSame(source, list.ItemsSource);
                    Assert.AreSame(group, list.Items.Groups!.Cast<CollectionViewGroup>().Single());
                    Assert.AreSame(last, list.SelectedItem);
                    Assert.AreSame(firstContainer, ContainerFor(first));
                    Assert.AreSame(lastContainer, ContainerFor(last));
                    var add = changes.Single();
                    Assert.AreEqual(NotifyCollectionChangedAction.Add, add.Action);
                    Assert.AreEqual(1, add.NewStartingIndex);
                    Assert.AreEqual(1, ((MarkedLineViewModel)add.NewItems![0]!).Index);

                    changes.Clear();
                    document.MarkedLines.Remove(1);
                    window.UpdateLayout();
                    Assert.AreSame(collection, marked.MarkedLines);
                    Assert.AreSame(last, list.SelectedItem);
                    Assert.AreSame(firstContainer, ContainerFor(first));
                    Assert.AreSame(lastContainer, ContainerFor(last));
                    var remove = changes.Single();
                    Assert.AreEqual(NotifyCollectionChangedAction.Remove, remove.Action);
                    Assert.AreEqual(1, remove.OldStartingIndex);

                    BaseLogListViewItem ContainerFor(MarkedLineViewModel item) =>
                        list.GetVisualChildren<BaseLogListViewItem>().Single(row => ReferenceEquals(row.Content, item));
                }
                finally { window.Close(); }
            }
            finally
            {
                foreach (var path in Directory.GetFiles(directory)) File.Delete(path);
                Directory.Delete(directory);
            }
        });
    }

    [TestMethod]
    public void MinimapReusesMarkerDrawingAndUpdatesItWhenMarksChange()
    {
        RunOnSta(() =>
        {
            var markers = new ObservableCollection<int> { 2 };
            var minimap = new RenderableMinimap { ItemCount = 10, Markers = markers };
            var first = minimap.RenderMarkers(100);

            Assert.AreSame(first, minimap.RenderMarkers(100));
            markers.Add(8);
            var updated = minimap.RenderMarkers(100);
            Assert.AreNotSame(first, updated);
            Assert.AreEqual(2, updated.Children.Count);
            Assert.AreNotSame(updated, minimap.RenderMarkers(200));
        });
    }

    [TestMethod]
    public void MinimapCoalescesDenseOpaqueMarkerRanges()
    {
        RunOnSta(() =>
        {
            var ranges = Selection.SelectionSnapshot.FromRanges([(0, 4_999), (5_001, 9_999)]);
            var minimap = new RenderableMinimap { ItemCount = 10_000 };
            BindingOperations.SetBinding(minimap, LogMinimapControl.MarkersProperty,
                new Binding("Markers") { Source = new { Markers = ranges } });
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.DataBind);

            var drawing = minimap.RenderMarkers(500);
            Assert.AreEqual(1, drawing.Children.Count);
            Assert.AreEqual(new Rect(0, 0, 500, 30), drawing.Bounds);
            Assert.AreEqual(9_999, minimap.Markers!.Cast<int>().Count());
        });
    }

    [TestMethod]
    public void CancellingMarkedLinesUpdateKeepsOriginalCollection()
    {
        RunOnSta(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            var directory = Path.Combine(Path.GetTempPath(), "loggrokx-cancel-update-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                var settingsPath = Path.Combine(directory, "settings.yaml");
                File.WriteAllText(settingsPath, "Settings:\n  LogFormats:\n    - Regex: '^(?<Message>.*)$'\n");
                using var testApp = new TestServices.TestApp(ApplicationSettings.LoadFromFile(settingsPath));
                var model = testApp.Main;
                var path = Path.Combine(directory, "source.log");
                File.WriteAllLines(path, Enumerable.Range(0, 300).Select(index => $"line {index}"));
                model.AddDocument(path);
                var document = model.CurrentDocument!;
                WaitFor(() => !document.LogViewModel.IsLoading);
                var dispatcher = Dispatcher.CurrentDispatcher;
                var publishedOnDispatcher = false;
                model.MarkedLinesViewModel.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(MarkedLinesViewModel.MarkedLines))
                        publishedOnDispatcher = dispatcher.CheckAccess();
                };
                document.MarkedLines.SetRange(0, 299);
                WaitFor(() => model.MarkedLinesViewModel.MarkedLines.Count == 300 && !model.BulkOperations.IsActive);
                Assert.IsTrue(publishedOnDispatcher);
                var originalCollection = model.MarkedLinesViewModel.MarkedLines;
                var originalItems = originalCollection.ToArray();

                document.MarkedLines.SetRange(100, 399);
                WaitFor(() => model.BulkOperations.IsActive && model.BulkOperations.Processed >= 128);
                model.BulkOperations.CancelCommand.Execute(null);
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);

                Assert.AreSame(originalCollection, model.MarkedLinesViewModel.MarkedLines);
                CollectionAssert.AreEqual(originalItems, originalCollection.ToArray());
            }
            finally
            {
                foreach (var path in Directory.GetFiles(directory)) File.Delete(path);
                Directory.Delete(directory);
            }
        });
    }

    [TestMethod]
    public void EarlierDocumentMarksDoNotRecreateLaterDocumentRows()
    {
        RunOnSta(() =>
        {
            var directory = Path.Combine(Path.GetTempPath(), "loggrokx-reuse-marks-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                var settingsPath = Path.Combine(directory, "settings.yaml");
                File.WriteAllText(settingsPath, "Settings:\n  LogFormats:\n    - Regex: '^(?<Message>.*)$'\n");
                using var testApp = new TestServices.TestApp(ApplicationSettings.LoadFromFile(settingsPath));
                var model = testApp.Main;
                foreach (var name in new[] { "first.log", "second.log" })
                {
                    var path = Path.Combine(directory, name);
                    File.WriteAllText(path, "line\n");
                    model.AddDocument(path);
                }

                WaitFor(() => model.Documents.All(document => !document.LogViewModel.IsLoading));
                var first = model.Documents[0];
                var second = model.Documents[1];
                second.MarkedLines.Set(0);
                WaitFor(() => model.MarkedLinesViewModel.MarkedLines.Count == 1);
                var existing = model.MarkedLinesViewModel.MarkedLines[0];

                first.MarkedLines.Set(0);
                WaitFor(() => model.MarkedLinesViewModel.MarkedLines.Count == 2);

                Assert.AreSame(first, model.MarkedLinesViewModel.MarkedLines[0].Document);
                Assert.AreSame(existing, model.MarkedLinesViewModel.MarkedLines[1]);
            }
            finally
            {
                foreach (var path in Directory.GetFiles(directory)) File.Delete(path);
                Directory.Delete(directory);
            }
        });
    }

    [TestMethod]
    public void CurrentChangeAndExplicitInputActivateLogRow()
    {
        RunOnSta(() =>
        {
            var list = new MarkedLinesListView();
            var item = new BaseLogListViewItem(list) { Content = new object() };
            var activations = 0;
            item.ItemActivated += (_, _) => activations++;

            var window = CreateWindow(item);
            try
            {
                window.Show();
                item.IsCurrentItem = true;
                Assert.AreEqual(1, activations);

                item.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                {
                    RoutedEvent = UIElement.PreviewMouseDownEvent
                });
                item.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(item)!, 0, Key.Enter)
                {
                    RoutedEvent = UIElement.KeyDownEvent
                });

                Assert.AreEqual(3, activations);
            }
            finally { window.Close(); }
        });
    }

    [TestMethod]
    public void ClearDocumentMarksCommandClearsOnlyItsDocument()
    {
        RunOnSta(() =>
        {
            var directory = Path.Combine(Path.GetTempPath(), "loggrokx-clear-marks-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                var settingsPath = Path.Combine(directory, "settings.yaml");
                File.WriteAllText(settingsPath, "Settings:\n  LogFormats:\n    - Regex: '^(?<Message>.*)$'\n");
                using var testApp = new TestServices.TestApp(ApplicationSettings.LoadFromFile(settingsPath));
                var model = testApp.Main;
                for (var i = 0; i < 2; i++)
                {
                    var path = Path.Combine(directory, $"source-{i}.log");
                    File.WriteAllText(path, "message\n");
                    model.AddDocument(path);
                }
                WaitFor(() => model.Documents.All(document => !document.LogViewModel.IsLoading));
                foreach (var document in model.Documents)
                    document.MarkedLines.Add(0);
                WaitFor(() => model.MarkedLinesViewModel.MarkedLines.Count == 2);

                model.MarkedLinesViewModel.ClearDocumentMarksCommand.Execute(model.Documents[0]);

                Assert.AreEqual(0, model.Documents[0].MarkedLines.Count);
                Assert.AreEqual(1, model.Documents[1].MarkedLines.Count);
                WaitFor(() => model.MarkedLinesViewModel.MarkedLines.Count == 1);
                Assert.AreSame(model.Documents[1], model.MarkedLinesViewModel.MarkedLines.Single().Document);

                model.MarkedLinesViewModel.ClearDocumentMarksCommand.Execute(model.Documents[1]);

                Assert.AreEqual(0, model.Documents[1].MarkedLines.Count);
                Assert.IsFalse(model.MarkedLinesViewModel.HaveMarkedLines);
                Assert.AreEqual(0, model.MarkedLinesViewModel.MarkedLines.Count);
            }
            finally
            {
                foreach (var path in Directory.GetFiles(directory)) File.Delete(path);
                Directory.Delete(directory);
            }
        });
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CreateWeakSearch(SavedSearchPatternStore store) =>
        new(new SearchViewModel(_ => throw new InvalidOperationException(), TestServices.CreateAutocompleteCache(), store,
            TestServices.Inline, TestServices.Dialogs));

    [TestMethod]
    public void ClearingMarksReleasesRowsWhileTheirDocumentStaysOpen()
    {
        RunOnSta(() =>
        {
            var path = Path.GetTempFileName();
            try
            {
                File.WriteAllText(path, "marked message\n");
                using var testApp = new TestServices.TestApp(new ApplicationSettings(TestEnvironment.NewPath("appsettings.yaml")));
                var model = testApp.Main;
                model.AddDocument(path);
                var document = model.CurrentDocument!;
                WaitFor(() => !document.LogViewModel.IsLoading);

                var clearedRows = new[]
                {
                    MarkAndClearRow(model.MarkedLinesViewModel, document),
                    MarkAndClearRow(model.MarkedLinesViewModel, document),
                    MarkAndClearRow(model.MarkedLinesViewModel, document)
                };

                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();

                Assert.AreEqual(0, clearedRows.Count(row => row.IsAlive));
                Assert.AreSame(document, model.CurrentDocument);
            }
            finally
            {
                File.Delete(path);
            }
        });
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference MarkAndClearRow(MarkedLinesViewModel markedLines, DocumentViewModel document)
    {
        document.MarkedLines.Add(0);
        WaitFor(() => markedLines.MarkedLines.Count == 1);
        var row = new WeakReference(markedLines.MarkedLines[0]);
        markedLines.ClearDocumentMarksCommand.Execute(document);
        WaitFor(() => markedLines.MarkedLines.Count == 0);
        return row;
    }

    private static SavedSearchPattern Saved(string name) => SavedSearchPattern.FromSearchPattern(name, new SearchPattern(name, false, false));

    private static void WithMessageGutter(bool enabled, Action action)
    {
        ApplicationSettings.Instance();
        var previous = FoldingLayoutOptions.Instance.UseMessageGutter;
        try
        {
            FoldingLayoutOptions.Instance.UseMessageGutter = enabled;
            action();
        }
        finally
        {
            FoldingLayoutOptions.Instance.UseMessageGutter = previous;
        }
    }

    private static TextView CreateMarkedTextView(TextModel model)
    {
        var template = LoadMarkedTextTemplate();
        var view = (TextView)template.LoadContent();
        view.DataContext = new
        {
            Text = new { TextModel = model },
            Document = new { FoldingState = new TextViewSharedFoldingState() }
        };
        view.TextModel = model;
        var infinite = new Size(double.PositiveInfinity, double.PositiveInfinity);
        view.Measure(infinite);
        view.Arrange(new Rect(view.DesiredSize));
        return view;
    }

    private static void AssertMarkedTextWidth(TextView view, double expectedMargin)
    {
        var control = (TextControl)VisualTreeHelper.GetChild(view, 0);
        var textWidth = control.TextLines!.Max(line => line.glyphLine.Size.Width);
        Assert.AreEqual(textWidth + expectedMargin, control.DesiredSize.Width, 0.001);
    }

    private static XDocument LoadMarkedTemplate()
    {
        var path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..",
            "LogGrokX", "Styles", "MarkedLinesViewTemplate.xaml"));
        return XDocument.Load(path);
    }

    private static DataTemplate LoadMarkedTextTemplate()
    {
        var root = LoadMarkedTemplate().Root!;
        XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace textRender = "clr-namespace:LogGrokX.Controls.TextRender";
        var template = root.Descendants(presentation + "DataTemplate")
            .Single(element => element.Elements(textRender + "TextView").Any());
        foreach (var element in template.Descendants().Where(element =>
                     element.Name.NamespaceName.StartsWith("clr-namespace:LogGrokX", StringComparison.Ordinal)))
            element.Name = XName.Get(element.Name.LocalName, element.Name.NamespaceName + ";assembly=LogGrokX");
        foreach (var attribute in template.Descendants().Attributes().Where(attribute =>
                     attribute.Name.NamespaceName.StartsWith("clr-namespace:LogGrokX", StringComparison.Ordinal)).ToArray())
        {
            attribute.Parent!.SetAttributeValue(XName.Get(attribute.Name.LocalName,
                attribute.Name.NamespaceName + ";assembly=LogGrokX"), attribute.Value);
            attribute.Remove();
        }
        foreach (var attribute in root.Attributes().Where(attribute => attribute.IsNamespaceDeclaration &&
                     attribute.Value.StartsWith("clr-namespace:LogGrokX", StringComparison.Ordinal)))
            attribute.Value += ";assembly=LogGrokX";
        template.Add(root.Attributes().Where(attribute => attribute.IsNamespaceDeclaration));
        return (DataTemplate)XamlReader.Parse(template.ToString());
    }

    private static ResourceDictionary LoadMarkedResources()
    {
        var appResources = ProfileColumnSizingTests.LoadAppResources();
        var root = LoadMarkedTemplate().Root!;
        XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        root.Elements(presentation + "DataTemplate").First().AddBeforeSelf(
            new XElement(presentation + "FontFamily", new XAttribute(x + "Key", "JetBrainsMono"), "Consolas"));
        foreach (var element in root.Descendants().Where(element => element.Name.NamespaceName.StartsWith("clr-namespace:LogGrokX", StringComparison.Ordinal)))
            element.Name = XName.Get(element.Name.LocalName, element.Name.NamespaceName + ";assembly=LogGrokX");
        foreach (var attribute in root.Descendants().Attributes().Where(attribute => attribute.Name.NamespaceName.StartsWith("clr-namespace:LogGrokX", StringComparison.Ordinal)).ToArray())
        {
            attribute.Parent!.SetAttributeValue(XName.Get(attribute.Name.LocalName, attribute.Name.NamespaceName + ";assembly=LogGrokX"), attribute.Value);
            attribute.Remove();
        }
        foreach (var attribute in root.Attributes().Where(attribute => attribute.IsNamespaceDeclaration &&
                     attribute.Value.StartsWith("clr-namespace:LogGrokX", StringComparison.Ordinal)))
            attribute.Value += ";assembly=LogGrokX";
        var context = new ParserContext { BaseUri = new Uri("pack://application:,,,/LogGrokX;component/Styles/MarkedLinesViewTemplate.xaml") };
        var resources = (ResourceDictionary)XamlReader.Parse(root.ToString(), context);
        resources.MergedDictionaries.Insert(0, appResources);
        return resources;
    }

    private static Window CreateWindow(object content) => new()
    {
        Content = content,
        Width = 640,
        Height = 320,
        Left = -10000,
        Top = -10000,
        ShowActivated = false,
        ShowInTaskbar = false
    };

    private static void WaitFor(Func<bool> ready)
    {
        var started = DateTime.UtcNow;
        while (!ready())
        {
            if (DateTime.UtcNow - started > TimeSpan.FromSeconds(10)) Assert.Fail("Loading did not finish.");
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(10), DispatcherPriority.Background,
                (_, _) => frame.Continue = false, Dispatcher.CurrentDispatcher);
            Dispatcher.PushFrame(frame);
            timer.Stop();
        }
    }

    private sealed class RenderableMinimap : LogMinimapControl
    {
        public DrawingGroup RenderMarkers(double width)
        {
            var size = new Size(width, 30);
            Measure(size);
            Arrange(new Rect(size));
            var drawing = new DrawingGroup();
            using (var context = drawing.Open())
                OnRender(context);
            return drawing.Children.OfType<DrawingGroup>().Single();
        }
    }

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
