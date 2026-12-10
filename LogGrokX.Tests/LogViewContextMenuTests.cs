#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using LogGrokX.Controls.TextRender;
using LogGrokX.Localization;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using LogStackPanel = LogGrokX.Controls.ListControls.VirtualizingStackPanel.VirtualizingStackPanel;

namespace LogGrokX.Tests;

[TestClass]
[DoNotParallelize]
public sealed class LogViewContextMenuTests
{
    [TestMethod]
    public void FilterMenuVisibilityTracksAvailabilityWithoutConversionExceptions()
    {
        RunOnSta(() =>
        {
            var item = new MenuItem { ItemsSource = new[] { "Time" } };
            var resources = new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/LogGrokX;component/Styles/LogViewContextMenu.xaml")
            };
            var style = (Style)resources["FilterContextMenuItem"];
            var exceptions = new List<Exception>();
            var threadId = Environment.CurrentManagedThreadId;
            void OnFirstChance(object? sender, FirstChanceExceptionEventArgs args)
            {
                if (Environment.CurrentManagedThreadId == threadId &&
                    args.Exception is ArgumentException or FormatException)
                    exceptions.Add(args.Exception);
            }

            AppDomain.CurrentDomain.FirstChanceException += OnFirstChance;
            try
            {
                item.Style = style;
                foreach (var canFilter in new[] { true, false, true })
                {
                    item.DataContext = new { CanFilter = canFilter };
                    FlushBindings();
                    Assert.AreEqual(0, exceptions.Count, string.Join(Environment.NewLine, exceptions));
                    Assert.AreEqual(canFilter ? Visibility.Visible : Visibility.Collapsed, item.Visibility);
                }

                item.ItemsSource = null;
                FlushBindings();
                Assert.AreEqual(Visibility.Collapsed, item.Visibility);
                Assert.AreEqual(0, exceptions.Count, string.Join(Environment.NewLine, exceptions));
            }
            finally
            {
                AppDomain.CurrentDomain.FirstChanceException -= OnFirstChance;
            }
        });
    }

    [TestMethod]
    public void SharedMenuRetargetsBetweenPanelAndTextWithoutBindingErrors()
    {
        RunOnSta(() =>
        {
            var resources = new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/LogGrokX;component/Styles/LogViewContextMenu.xaml")
            };
            var menu = (ContextMenu)resources["LogViewContextMenu"];
            menu.Placement = PlacementMode.AbsolutePoint;
            menu.HorizontalOffset = -10000;
            menu.VerticalOffset = -10000;

            var search = menu.Items.OfType<MenuItem>().Single(item => item.Command == RoutedCommands.SearchText);
            MenuItem Find(string key) =>
                menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, Strings.Get(key)));

            var decode = Find("DecodeBase64");
            var folding = Find("Folding");
            var panel = new LogStackPanel { DataContext = new object() };
            var part = new LinePartViewModel(1, "SGVsbG8sIHdvcmxkIQ==", TestServices.DisplaySettings,
                detection: BinaryDetectionOptions.All);
            var manager = new FoldingManager(new CollapsibleRegionsMachine(2, [(0, 2)], () => null),
                new TextViewSharedFoldingState(), () => []);
            var text = new TextView { DataContext = part, SelectedText = "selected", FoldingManager = manager };

            PresentationTraceSources.Refresh();
            using var output = new StringWriter();
            using var listener = new TextWriterTraceListener(output);
            var trace = PresentationTraceSources.DataBindingSource;
            var previousLevel = trace.Switch.Level;
            trace.Switch.Level = SourceLevels.Warning;
            trace.Listeners.Add(listener);
            try
            {
                void Open(FrameworkElement target)
                {
                    menu.IsOpen = false;
                    FlushBindings();
                    menu.PlacementTarget = target;
                    menu.IsOpen = true;
                    FlushBindings();
                }

                Open(panel);
                Assert.IsNull(search.CommandParameter);
                Assert.AreEqual(Visibility.Collapsed, decode.Visibility);
                Assert.AreEqual(Visibility.Collapsed, Find("DecodePem").Visibility);
                Assert.AreEqual(Visibility.Collapsed, Find("DecodeHex").Visibility);
                Assert.AreEqual(Visibility.Collapsed, Find("ResolveCallStack").Visibility);
                Assert.AreEqual(Visibility.Collapsed, Find("ShowCallStack").Visibility);
                Assert.AreEqual(Visibility.Collapsed, folding.Visibility);

                Open(text);
                Assert.AreEqual("selected", search.CommandParameter);
                Assert.AreEqual(Visibility.Visible, decode.Visibility);
                Assert.AreEqual(Visibility.Visible, folding.Visibility);
                Assert.AreSame(manager, folding.DataContext);

                decode.SetCurrentValue(MenuItem.IsCheckedProperty, true);
                FlushBindings();
                Assert.IsTrue(part.IsBase64Decoded);

                text.DataContext = new object();
                FlushBindings();
                Assert.AreEqual(Visibility.Collapsed, decode.Visibility);
                Assert.AreEqual("selected", search.CommandParameter);

                Open(panel);
                Assert.IsNull(search.CommandParameter);
                Assert.AreEqual(Visibility.Collapsed, folding.Visibility);
                listener.Flush();
                var bindingErrors = output.ToString();
                Assert.IsFalse(bindingErrors.Contains("BindingExpression path error", StringComparison.Ordinal), bindingErrors);
            }
            finally
            {
                menu.IsOpen = false;
                trace.Listeners.Remove(listener);
                trace.Switch.Level = previousLevel;
            }
        });
    }

    private static void FlushBindings() =>
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);

    private static void RunOnSta(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception exception) { error = exception; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error != null)
            throw error;
    }
}
