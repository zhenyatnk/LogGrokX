#nullable enable
using System;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using LogGrokX.Colors;
using LogGrokX.Controls.ListControls;
using LogGrokX.Platform;
using LogGrokX.Platform.Colors;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Wpf.Ui.Appearance;
using LogListView = LogGrokX.Controls.ListControls.ListView;
using LogPanel = LogGrokX.Controls.ListControls.VirtualizingStackPanel.VirtualizingStackPanel;

namespace LogGrokX.Tests;

[TestClass]
[DoNotParallelize]
public sealed class ListViewLifecycleTests
{
    [STATestMethod]
    public void ReloadedRowRefreshesCurrentItemAndThemeWithoutActivation()
    {
        var themeField = typeof(ApplicationThemeManager).GetField("_cachedApplicationTheme",
            BindingFlags.Static | BindingFlags.NonPublic);
        Assert.IsNotNull(themeField);
        var originalTheme = themeField.GetValue(null);
        var owner = new ItemsControl { ItemsSource = new[] { "first", "second" } };
        var row = new BaseLogListViewItem(owner) { Content = "first" };
        var rules = new ColorRuleSet(new Platform.Colors.Configuration.ColorSettings
        {
            Rules = [new Platform.Colors.Configuration.ColorRule { RegexString = "first", ForegroundColor = "Black" }]
        }, new WpfColorValidator());
        var activations = 0;
        row.ItemActivated += (_, _) => activations++;
        var window = CreateWindow(row);
        try
        {
            themeField.SetValue(null, ApplicationTheme.Light);
            ColorSettings.SetColorSettings(row, rules);
            window.Show();
            PumpLayout();
            owner.Items.MoveCurrentToPosition(0);
            Assert.IsTrue(row.IsCurrentItem);
            Assert.AreEqual(ColorsForTheme(false), row.Foreground);

            window.Content = null;
            PumpLayout();
            Assert.IsFalse(row.IsLoaded);
            owner.Items.MoveCurrentToPosition(1);
            themeField.SetValue(null, ApplicationTheme.Dark);
            Assert.IsTrue(row.IsCurrentItem);
            Assert.AreEqual(ColorsForTheme(false), row.Foreground);

            activations = 0;
            window.Content = row;
            PumpLayout();
            Assert.IsTrue(row.IsLoaded);
            Assert.IsFalse(row.IsCurrentItem);
            Assert.AreEqual(ColorsForTheme(true), row.Foreground);
            Assert.AreEqual(0, activations);

            owner.Items.MoveCurrentToPosition(0);
            Assert.IsTrue(row.IsCurrentItem);
            Assert.AreEqual(1, activations);

            owner.Items.MoveCurrentToPosition(1);
            window.Content = null;
            PumpLayout();
            owner.Items.MoveCurrentToPosition(0);
            Assert.IsFalse(row.IsCurrentItem);

            window.Content = row;
            PumpLayout();
            Assert.IsTrue(row.IsCurrentItem);
            Assert.AreEqual(1, activations);
        }
        finally
        {
            themeField.SetValue(null, originalTheme);
            window.Close();
            PumpLayout();
        }

        Brush? ColorsForTheme(bool isDark) => ColorBrushes.GetForegroundBrush(rules.Rules[0], isDark);
    }

    [STATestMethod]
    public void PanelUnsubscribesFromGrowthWhileUnloadedAndWhenReplacingItsSource()
    {
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var source = new GrowingRows { "first", "second", "third" };
        var view = new LogListView
        {
            ItemsSource = source,
            ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(LogPanel)))
        };
        var window = CreateWindow(view);
        try
        {
            window.Show();
            PumpLayout();
            var panel = FindPanel(view);
            Assert.IsNotNull(panel);
            Assert.AreEqual(2, source.GrowthListeners);
            panel.SelectAll();
            Assert.AreEqual(3, panel.SelectedCount);

            for (var i = 0; i < 2; i++)
            {
                window.Content = null;
                PumpLayout();
                Assert.IsFalse(panel.IsLoaded);
                Assert.AreEqual(1, source.GrowthListeners);
                source.Reset();
                Assert.AreEqual(1, source.GrowthListeners);
                Assert.AreEqual(0, panel.SelectedCount);

                window.Content = view;
                PumpLayout();
                Assert.AreSame(panel, FindPanel(view));
                Assert.AreEqual(2, source.GrowthListeners);
            }

            view.ItemsSource = new[] { "regular source" };
            PumpLayout();
            Assert.AreEqual(0, source.GrowthListeners);
        }
        finally
        {
            window.Close();
            PumpLayout();
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }
    }

    private static Window CreateWindow(UIElement content) => new()
    {
        Content = content,
        Width = 400,
        Height = 200,
        Left = -10000,
        Top = -10000,
        ShowActivated = false,
        ShowInTaskbar = false
    };

    private static void PumpLayout() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    private static LogPanel? FindPanel(DependencyObject parent) => parent as LogPanel ??
        Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(parent))
            .Select(i => FindPanel(VisualTreeHelper.GetChild(parent, i)))
            .FirstOrDefault(panel => panel != null);

    private sealed class GrowingRows : ObservableCollection<string>, IGrowingCollection
    {
        public event Action<int>? CollectionGrown;
        public event Action? SourceChanged;
        public int GrowthListeners => CollectionGrown?.GetInvocationList().Length ?? 0;

        public void Reset()
        {
            Items[0] = "replacement";
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
            SourceChanged?.Invoke();
        }
    }
}
