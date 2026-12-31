using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using LogGrokX.Controls;
using LogGrokX.Data;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Tests;

[TestClass]
public class LiveSettingsRefreshTests
{
    private static string Encode(string text) => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(text));

    private static FieldValueMapper Mapper(params (string value, string mapping)[] items) =>
        new ValueMapper(new[]
        {
            new ValueMappingList
            {
                Name = "test",
                Items = items.Select(i => new ValueMappingItem { Value = i.value, Mapping = i.mapping }).ToArray()
            }
        }).ForField(null);

    [TestMethod]
    public void PartFollowsDetectionSettingChanges()
    {
        using var monitor = new DisplaySettingsMonitor(TestServices.Inline, new SettingsMonitor());
        monitor.Settings.Publish(BinaryDetectionOptions.All);
        var part = new LinePartViewModel(1, Encode("Hello, World!"), monitor);
        var changed = new List<string>();
        ((INotifyPropertyChanged)part).PropertyChanged += (_, e) => changed.Add(e.PropertyName ?? string.Empty);

        monitor.Settings.Publish(BinaryDetectionOptions.None);

        Assert.IsFalse(part.IsBase64);
        Assert.IsFalse(part.IsPem);
        Assert.IsFalse(part.IsHex);
        CollectionAssert.Contains(changed, nameof(LinePartViewModel.IsBase64));
        CollectionAssert.Contains(changed, nameof(LinePartViewModel.TextModel));
    }

    [TestMethod]
    public void PartFollowsCollapseToLinesChangesWithoutReopening()
    {
        using var monitor = new DisplaySettingsMonitor(TestServices.Inline, new SettingsMonitor());
        var plainText = string.Join("\n", Enumerable.Range(0, 30).Select(i => $"line {i}"));
        var plain = new LinePartViewModel(1, plainText, monitor);
        var jsonlText = string.Join("\n", Enumerable.Range(0, 30).Select(i => $"{{\"v{i}\":{i}}}"));
        var jsonl = new LinePartViewModel(2, jsonlText, monitor);
        var changed = new List<string>();
        ((INotifyPropertyChanged)plain).PropertyChanged += (_, e) => changed.Add(e.PropertyName ?? string.Empty);

        monitor.Settings.Publish(text: new TextOptions(ViewSettings.ViewBigLine.Break, 9728, 5));

        Assert.AreEqual(5, plain.TextModel.CollapsibleRanges!.Single().start);
        Assert.AreEqual(25, plain.TextModel.CollapsibleRanges!.Single().length);
        Assert.IsTrue(jsonl.TextModel.CollapsibleRanges!.Any(range => range.start == 5 || range.start > 5));
        Assert.IsTrue(jsonl.TextModel.CollapsibleRanges!.Where(range => range.start + range.length == jsonl.TextModel.Count)
            .Any(range => jsonl.TextModel.GetCollapsedTextPreview(range.start, 100).ToString().Contains(">>>")));
        CollectionAssert.Contains(changed, nameof(LinePartViewModel.TextModel));

        monitor.Settings.Publish(text: new TextOptions(ViewSettings.ViewBigLine.Break, 9728, int.MaxValue));

        Assert.IsNull(plain.TextModel.CollapsibleRanges);
        Assert.IsFalse(jsonl.TextModel.CollapsibleRanges!.Any(range =>
            jsonl.TextModel.GetCollapsedTextPreview(range.start, 100).ToString().Contains(">>>")));
        Assert.IsTrue(plain.TextModel.GetDisplayedText(null).EndsWith("line 29", StringComparison.Ordinal));
    }

    [TestMethod]
    public void ExplicitDetectionSnapshotIsNotAffectedBySettingChanges()
    {
        using var monitor = new DisplaySettingsMonitor(TestServices.Inline, new SettingsMonitor());
        monitor.Settings.Publish(BinaryDetectionOptions.None);
        var part = new LinePartViewModel(1, Encode("Hello, World!"), monitor, detection: BinaryDetectionOptions.All);

        monitor.Settings.Publish(BinaryDetectionOptions.All);

        Assert.IsTrue(part.IsBase64);
    }

    [TestMethod]
    public void DisabledDetectionIsNotAffectedBySettingChanges()
    {
        using var monitor = new DisplaySettingsMonitor(TestServices.Inline, new SettingsMonitor());
        monitor.Settings.Publish(BinaryDetectionOptions.All);
        var part = new LinePartViewModel(1, Encode("Hello, World!"), monitor, detectBase64: false);

        monitor.Settings.Publish(BinaryDetectionOptions.None);

        Assert.IsFalse(part.IsBase64);
    }

    [TestMethod]
    public void DecodedStateIsClearedWhenDetectionDisablesKinds()
    {
        using var monitor = new DisplaySettingsMonitor(TestServices.Inline, new SettingsMonitor());
        monitor.Settings.Publish(BinaryDetectionOptions.All);
        var part = new LinePartViewModel(1, $"hex 48656C6C6F20776F726C64 b64 {Encode("Hello, World!")}", monitor);
        part.IsDecoded = true;
        Assert.IsTrue(part.IsDecoded);

        monitor.Settings.Publish(BinaryDetectionOptions.None);

        Assert.IsFalse(part.IsDecoded);
        Assert.IsFalse(part.IsHexDecoded);
        Assert.IsFalse(part.IsBase64Decoded);
        Assert.IsFalse(part.IsPemDecoded);
        var displayed = part.TextModel.GetDisplayedText(null);
        StringAssert.Contains(displayed, Encode("Hello, World!"));
    }

    [TestMethod]
    public void HexKindCanBeDisabledIndependently()
    {
        using var monitor = new DisplaySettingsMonitor(TestServices.Inline, new SettingsMonitor());
        monitor.Settings.Publish(BinaryDetectionOptions.All);
        var part = new LinePartViewModel(1, "48656C6C6F20776F726C64", monitor);
        Assert.IsTrue(part.IsHex);

        monitor.Settings.Publish(new BinaryDetectionOptions(true, true, false));

        Assert.IsFalse(part.IsHex);
        Assert.IsFalse(part.IsBase64);
    }

    [TestMethod]
    public void PartFollowsValueMappingChanges()
    {
        using var monitor = new DisplaySettingsMonitor(TestServices.Inline, new SettingsMonitor());
        monitor.Settings.Publish(mapper: new ValueMapper(new[]
        {
            new ValueMappingList
            {
                Name = "codes",
                Items = new[] { new ValueMappingItem { Value = "0x00001", Mapping = "type 1" } }
            }
        }));
        var part = new LinePartViewModel(1, "status 0x00001", monitor,
            valueMapperResolver: mapper => mapper.ForField(null));

        Assert.AreEqual("status 0x00001(type 1)", part.TextModel.GetDisplayedText(null));

        monitor.Settings.Publish(mapper: ValueMapper.Empty);

        Assert.AreEqual("status 0x00001", part.TextModel.GetDisplayedText(null));
        Assert.AreEqual("status 0x00001", part.OriginalText);
    }

    [TestMethod]
    public void ExplicitValueMapperIsNotAffectedByMappingChanges()
    {
        using var monitor = new DisplaySettingsMonitor(TestServices.Inline, new SettingsMonitor());
        monitor.Settings.Publish(mapper: ValueMapper.Empty);
        var part = new LinePartViewModel(1, "status 0x00001", monitor, valueMapper: Mapper(("0x00001", "type 1")));

        monitor.Settings.Publish(mapper: new ValueMapper(new[]
        {
            new ValueMappingList
            {
                Name = "other",
                Items = new[] { new ValueMappingItem { Value = "0x00001", Mapping = "other" } }
            }
        }));

        Assert.AreEqual("status 0x00001(type 1)", part.TextModel.GetDisplayedText(null));
    }

    [TestMethod]
    public void LineDisplayTextFollowsValueMappingChanges()
    {
        using var monitor = new DisplaySettingsMonitor(TestServices.Inline, new SettingsMonitor());
        var meta = new LogMetaInformation(new LogFormat
        {
            Regex = @"^(?<Level>[^\s]+)\s+(?<Message>.*)$"
        });
        var line = new LineViewModel(0, "1 code 0x00001", new RegexBasedLineParser(meta), new Selection(),
            new TransformationPerformer(Array.Empty<string>()), monitor,
            valueMappersResolver: mapper => mapper.ForFields(meta.FieldNames));

        Assert.AreEqual("1 code 0x00001", line.GetDisplayText(null));

        monitor.Settings.Publish(mapper: new ValueMapper(new[]
        {
            new ValueMappingList
            {
                Name = "codes",
                Fields = new[] { "Message" },
                Items = new[] { new ValueMappingItem { Value = "0x00001", Mapping = "type 1" } }
            }
        }));

        Assert.AreEqual("1 code 0x00001(type 1)", line.GetDisplayText(null));
        Assert.AreEqual("1", line.GetFieldText(0));
        Assert.AreEqual("code 0x00001", line.GetFieldText(1));
    }

    [TestMethod]
    public void RowLevelDecodableFollowsDetectionSettingChanges()
    {
        using var monitor = new DisplaySettingsMonitor(TestServices.Inline, new SettingsMonitor());
        monitor.Settings.Publish(BinaryDetectionOptions.All);
        var meta = new LogMetaInformation(new LogFormat
        {
            Regex = @"^(?<Message>.*)$"
        });
        var line = new LineViewModel(0, Encode("Hello, World!"), new RegexBasedLineParser(meta),
            new Selection(), new TransformationPerformer(Array.Empty<string>()), monitor);
        var changed = new List<string>();
        ((INotifyPropertyChanged)line).PropertyChanged += (_, e) => changed.Add(e.PropertyName ?? string.Empty);

        Assert.IsTrue(line.IsDecodable);
        Assert.IsTrue(line.IsBase64);

        monitor.Settings.Publish(BinaryDetectionOptions.None);

        Assert.IsFalse(line.IsDecodable);
        Assert.IsFalse(line.IsBase64);
        CollectionAssert.Contains(changed, nameof(BaseLogLineViewModel.IsDecodable));
        CollectionAssert.Contains(changed, nameof(BaseLogLineViewModel.IsBase64));
    }

    [TestMethod]
    public void PartStillNotifiesDetectionChangesAfterGarbageCollection()
    {
        using var monitor = new DisplaySettingsMonitor(TestServices.Inline, new SettingsMonitor());
        monitor.Settings.Publish(BinaryDetectionOptions.All);
        var part = new LinePartViewModel(1, Encode("Hello, World!"), monitor);
        var changed = new List<string>();
        ((INotifyPropertyChanged)part).PropertyChanged += (_, e) => changed.Add(e.PropertyName ?? string.Empty);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        monitor.Settings.Publish(BinaryDetectionOptions.None);

        CollectionAssert.Contains(changed, nameof(LinePartViewModel.IsBase64));
        Assert.IsFalse(part.IsBase64);
        GC.KeepAlive(part);
    }

    [TestMethod]
    public void PartStillNotifiesMappingChangesAfterGarbageCollection()
    {
        using var monitor = new DisplaySettingsMonitor(TestServices.Inline, new SettingsMonitor());
        monitor.Settings.Publish(mapper: ValueMapper.Empty);
        var part = new LinePartViewModel(1, "status 0x00001", monitor,
            valueMapperResolver: mapper => mapper.ForField(null));
        var changed = new List<string>();
        ((INotifyPropertyChanged)part).PropertyChanged += (_, e) => changed.Add(e.PropertyName ?? string.Empty);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        monitor.Settings.Publish(mapper: new ValueMapper(new[]
        {
            new ValueMappingList
            {
                Name = "codes",
                Items = new[] { new ValueMappingItem { Value = "0x00001", Mapping = "type 1" } }
            }
        }));

        CollectionAssert.Contains(changed, nameof(LinePartViewModel.TextModel));
        Assert.AreEqual("status 0x00001(type 1)", part.TextModel.GetDisplayedText(null));
        GC.KeepAlive(part);
    }
}
