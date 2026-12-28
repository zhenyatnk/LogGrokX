#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using LogGrokX.Controls;
using LogGrokX.Controls.FilterPopup;
using LogGrokX.Data;
using LogGrokX.Diagnostics;
using LogGrokX.Localization;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Tests;

[TestClass]
[DoNotParallelize]
public sealed class ControlBehaviorTests
{
    [TestMethod]
    public void TextFilterKeepsMatchingItems() => WpfTest.Run(() =>
    {
        var list = new ListBox { ItemsSource = new List<Item> { new("Kernel"), new("Network"), new(null) } };
        ItemsFilteringBehavior.SetFilteredProperty(list, nameof(Item.Name));

        ItemsFilteringBehavior.SetTextFilter(list, "NET");
        Assert.AreEqual("Network", ((Item)list.Items[0]!).Name);
        Assert.AreEqual(1, list.Items.Count);
        ItemsFilteringBehavior.SetTextFilter(list, " ");
        Assert.AreEqual(3, list.Items.Count);
        Assert.AreEqual(" ", ItemsFilteringBehavior.GetTextFilter(list));

        var view = new ListBox { ItemsSource = new ListCollectionView(new List<Item> { new("Kernel"), new("Network") }) };
        ItemsFilteringBehavior.SetFilteredProperty(view, "Missing");
        ItemsFilteringBehavior.SetTextFilter(view, "NET");
        Assert.AreEqual(2, view.Items.Count);
    });

    [TestMethod]
    public void FieldMenuShowsValuesOfASingleLine() => WpfTest.Run(() =>
    {
        var meta = new LogMetaInformation(new LogFormat
        {
            Regex = @"(?<Time>\S+) (?<Level>\S+) (?<Thread>\S+) (?<Component>\S+) (?<Message>.*)",
            IndexedFields = ["Level", "Thread", "Component"]
        });
        object? executed = null;
        var command = new DelegateCommand(parameter => executed = parameter);
        var converter = new MetaInfoToMenuItemsConverterExtension();
        var line = new[] { "2026", "ERROR", "T1", "Kernel", "text" };

        var single = Convert(meta, command, new object[] { line });
        Assert.AreEqual(3, single.Length);
        Assert.AreEqual("ERROR", single[0].Header);
        Assert.AreEqual("Level: {0}", single[0].HeaderStringFormat);
        single[1].Command.Execute(null);
        Assert.AreEqual(2, executed);

        var several = Convert(command, meta, new object[] { line, line });
        CollectionAssert.AreEqual(new[] { "Level", "Thread", "Component" }, several.Select(item => item.Header).ToArray());
        Assert.IsNull(converter.Convert([meta, command, Array.Empty<object>()], typeof(IEnumerable), null!, CultureInfo.InvariantCulture));
        Assert.IsNull(converter.Convert([meta, meta, new object[] { line }], typeof(IEnumerable), null!, CultureInfo.InvariantCulture));
        Assert.IsNull(converter.Convert([meta], typeof(IEnumerable), null!, CultureInfo.InvariantCulture));

        MenuItem[] Convert(object first, object second, object[] lines) =>
            ((IEnumerable<MenuItem>)converter.Convert([first, second, lines], typeof(IEnumerable), null!, CultureInfo.InvariantCulture)!).ToArray();
    });

    [TestMethod]
    public void RoutedCommandsReachTheViewModel() => WpfTest.Run(() =>
    {
        object? executed = null;
        var target = new Border { Focusable = true };
        var root = new RootDocumentControl { Content = target };
        WpfTest.Host(root);
        Assert.IsFalse(RoutedCommands.SearchText.CanExecute("text", target));

        root.SearchTextCommand = root.AppendToSearchCommand = new DelegateCommand(parameter => executed = parameter);
        Assert.IsFalse(RoutedCommands.SearchText.CanExecute(string.Empty, target));
        RoutedCommands.SearchText.Execute("text", target);
        Assert.AreEqual("text", executed);
        RoutedCommands.AppendToSearch.Execute("more", target);
        Assert.AreEqual("more", executed);

        RoutedCommandBehavior.SetRoutedCommandToCommandBinding(target, new RoutedCommandToCommandBinding(ApplicationCommands.Copy,
            new DelegateCommand(parameter => executed = parameter, parameter => parameter != null)));
        Assert.IsFalse(ApplicationCommands.Copy.CanExecute(null, target));
        ApplicationCommands.Copy.Execute("copy", target);
        Assert.AreEqual("copy", executed);
    });

    [TestMethod]
    public void ResizablePopupFollowsItsThumb() => WpfTest.Run(() =>
    {
        var popup = new ResizablePopup { Width = 200, Height = 100, MinWidth = 150, MinHeight = 80 };
        var thumb = new Thumb { Name = "PART_Thumb" };
        popup.Child = new Border { Child = thumb };

        popup.RaiseEvent(new DragStartedEventArgs(0, 0) { Source = thumb });
        popup.RaiseEvent(new DragDeltaEventArgs(30, 40) { Source = thumb });
        Assert.AreEqual(new Size(230, 140), new Size(popup.Width, popup.Height));
        popup.RaiseEvent(new DragDeltaEventArgs(-500, -500) { Source = thumb });
        popup.RaiseEvent(new DragCompletedEventArgs(0, 0, false) { Source = thumb });
        Assert.AreEqual(new Size(150, 80), new Size(popup.Width, popup.Height));
        Assert.AreEqual(1, popup.CustomPopupPlacementCallback(new Size(1, 1), new Size(1, 1), new Point()).Length);
    });

    [TestMethod]
    [DataRow(0L, "DurationMilliseconds", 0, null, 0)]
    [DataRow(250 * TimeSpan.TicksPerMillisecond, "DurationMilliseconds", 250, null, 0)]
    [DataRow(2 * TimeSpan.TicksPerMinute, "DurationMinutes", 2, null, 0)]
    [DataRow(125 * TimeSpan.TicksPerMinute, "DurationHours", 2, "DurationMinutes", 5)]
    [DataRow(51 * TimeSpan.TicksPerHour, "DurationDays", 2, "DurationHours", 3)]
    public void DurationShowsTwoLargestUnits(long ticks, string unit, int value, string? restUnit, int rest)
    {
        var expected = Strings.Format(unit, value) + (restUnit == null ? string.Empty : " " + Strings.Format(restUnit, rest));

        Assert.AreEqual(expected, DurationFormatter.Format(ticks));
    }

    [TestMethod]
    public void TypedCommandRejectsOtherParameters()
    {
        var values = new List<int>();
        var command = DelegateCommand.Create<int>(values.Add, value => value > 1);

        Assert.IsTrue(command.CanExecute(2));
        Assert.IsFalse(command.CanExecute(1));
        Assert.IsFalse(command.CanExecute("2"));
        command.Execute(2);
        CollectionAssert.AreEqual(new[] { 2 }, values);
        Assert.ThrowsExactly<InvalidOperationException>(() => command.Execute("2"));
        Assert.ThrowsExactly<InvalidOperationException>(() => DelegateCommand.Create<int>(values.Add).Execute("2"));
    }

    [TestMethod]
    public void VirtualCollectionIsReadOnly()
    {
        ItemViewModel first = new LogHeaderViewModel("first", TestServices.DisplaySettings), second = new LogHeaderViewModel("second", TestServices.DisplaySettings);
        var lines = new GrowingLogLinesCollection([first], [second]);
        IList list = lines;

        CollectionAssert.AreEqual(new[] { first, second }, lines.Select(line => line).ToArray());
        Assert.IsTrue(lines.IsReadOnly);
        Assert.IsFalse(list.IsFixedSize);
        Assert.IsTrue(lines.Contains(second));
        Assert.IsTrue(list.Contains(second));
        foreach (var change in new Action[]
                 {
                     () => lines.Add(first), () => list.Add(first), lines.Clear, () => lines.Insert(0, first), () => list.Insert(0, first),
                     () => lines.Remove(first), () => list.Remove(first), () => lines.RemoveAt(0), () => lines[0] = first, () => list[0] = first
                 })
            Assert.ThrowsExactly<NotSupportedException>(change);
    }

    [TestMethod]
    public void TraceMessagesReachTheLog()
    {
        var target = new NLog.Targets.MemoryTarget { Layout = "${level}:${message}" };
        var configuration = NLog.LogManager.Configuration;
        var temporary = new NLog.Config.LoggingConfiguration();
        temporary.AddRuleForAllLevels(target);
        NLog.LogManager.Configuration = temporary;
        using var listener = new LoggerToTraceListenerAdapter();
        try
        {
            foreach (var type in new[] { TraceEventType.Critical, TraceEventType.Error, TraceEventType.Warning, TraceEventType.Information, TraceEventType.Verbose, TraceEventType.Start })
                listener.TraceEvent(null, "test", type, 0, type.ToString());
            listener.TraceEvent(null, "test", TraceEventType.Error, 0, null);
            listener.Write("two ");
            listener.WriteLine("parts");
            listener.Fail("failed");
            listener.Filter = new EventTypeFilter(SourceLevels.Off);
            listener.TraceEvent(null, "test", TraceEventType.Error, 0, "filtered");
        }
        finally
        {
            NLog.LogManager.Configuration = configuration;
        }

        CollectionAssert.IsSubsetOf(new[]
        {
            "Error:Critical", "Error:Error", "Warn:Warning", "Info:Information", "Debug:Verbose", "Info:Start",
            "Error:<null message>", "Info:two parts", "Error:failed"
        }, target.Logs.ToArray(), string.Join(Environment.NewLine, target.Logs));
        Assert.IsFalse(target.Logs.Any(message => message.Contains("filtered", StringComparison.Ordinal)));
    }

    private sealed record Item(string? Name);
}
