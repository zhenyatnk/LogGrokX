#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Threading;
using LogGrokX.Data;
using LogGrokX.Data.Tests;
using LogGrokX.MergedView;
using LogGrokX.Platform;
using LogGrokX.Search;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Tests;

[TestClass]
public class MergedComponentIndexerTests
{
    [STATestMethod(UseSTASynchronizationContext = true)]
    public async Task AggregatesCountsAcrossDifferentFieldOrdersAndIndexConfigurations()
    {
        using var left = new Source("INFO net one\nINFO net two\nDEBUG fs three\n",
            @"^(?<Level>\w+) (?<Component>\w+) (?<Message>.*)$", ["Level", "Component"], 0);
        using var right = new Source("net INFO remote four\nnet WARN remote five\n",
            @"^(?<component>\w+) (?<Severity>\w+) (?<Host>\w+) (?<Message>.*)$", ["Severity", "Host"], 1);
        await left.WaitForLoadAsync(3);
        await right.WaitForLoadAsync(2);

        var sources = new[] { left.Item, right.Item };
        var schema = MergedSchema.Build(sources);
        schema.ApplyTo(sources);
        using var indexer = new MergedComponentIndexer(schema);
        indexer.UpdateSources(sources);
        var severity = schema.MetaInformation.GetIndexedFieldIndexByName("Severity");
        var component = schema.MetaInformation.GetIndexedFieldIndexByName("Component");
        var host = schema.MetaInformation.GetIndexedFieldIndexByName("Host");

        CollectionAssert.AreEquivalent(new[] { "DEBUG", "INFO", "WARN" }, indexer.GetAllComponents(severity).ToArray());
        Assert.AreEqual(3, indexer.GetIndexCountForComponent(severity, "INFO"));
        Assert.AreEqual(1, indexer.GetIndexCountForComponent(severity, "WARN"));
        Assert.AreEqual(0, indexer.GetIndexCountForComponent(severity, "info"));
        CollectionAssert.AreEquivalent(new[] { "net", "fs" }, indexer.GetAllComponents(component).ToArray());
        Assert.AreEqual(2, indexer.GetIndexCountForComponent(component, "net"));
        CollectionAssert.AreEqual(new[] { "remote" }, indexer.GetAllComponents(host).ToArray());
        Assert.AreEqual(2, indexer.GetIndexCountForComponent(host, "remote"));
        Assert.IsFalse(indexer.GetAllComponents(-1).Any());
        Assert.AreEqual(0, indexer.GetIndexCountForComponent(schema.MetaInformation.IndexedFieldNumbers.Length, "INFO"));

        indexer.UpdateSources([right.Item]);
        Assert.AreEqual(1, indexer.GetIndexCountForComponent(severity, "INFO"));
        Assert.IsFalse(indexer.GetAllComponents(component).Any());
    }

    [STATestMethod(UseSTASynchronizationContext = true)]
    public async Task SourceChangesAndDisposeDetachHandlersAndIgnoreUnmappedFields()
    {
        using var left = new Source("INFO first\n", @"^(?<Level>\w+) (?<Message>.*)$", ["Level"], 0);
        using var right = new Source("WARN east second\n", @"^(?<Severity>\w+) (?<Zone>\w+) (?<Message>.*)$",
            ["Severity", "Zone"], 1);
        await left.WaitForLoadAsync(1);
        await right.WaitForLoadAsync(1);

        var schema = MergedSchema.Build([left.Item]);
        var replacement = new MergedDocumentItem(left.Item.Document, left.Item.ColorIndex);
        schema.ApplyTo([left.Item, replacement, right.Item]);
        using var indexer = new MergedComponentIndexer(schema);
        var added = new List<(int Field, string Value)>();
        indexer.ComponentAdded += (field, value) => added.Add((field, value));

        indexer.UpdateSources([left.Item]);
        indexer.UpdateSources([replacement, right.Item]);
        left.AddIndexedLine("DEBUG third", 1);
        right.AddIndexedLine("ERROR west fourth", 1);
        CollectionAssert.AreEqual(new[] { (0, "DEBUG"), (0, "ERROR") }, added.ToArray());

        indexer.UpdateSources([right.Item]);
        left.AddIndexedLine("TRACE removed", 2);
        right.AddIndexedLine("FATAL west fifth", 2);
        CollectionAssert.AreEqual(new[] { (0, "DEBUG"), (0, "ERROR"), (0, "FATAL") }, added.ToArray());

        indexer.Dispose();
        indexer.Dispose();
        right.AddIndexedLine("PANIC north disposed", 3);
        Assert.AreEqual(3, added.Count);
        Assert.IsFalse(indexer.GetAllComponents(0).Any());
        Assert.AreEqual(0, indexer.GetIndexCountForComponent(0, "FATAL"));
    }

    private sealed class Source : IDisposable
    {
        private readonly DocumentContainer _container;
        private readonly ApplicationSettings _settings = new(TestEnvironment.NewPath("appsettings.yaml"));

        public Source(string content, string regex, string[] indexedFields, int colorIndex)
        {
            var path = TestHelpers.WriteTempFile(content);
            var profile = new ProfileSettings
            {
                Name = "test", InheritLegacySettings = false,
                LogFormats = [new LogFormat { Regex = regex, IndexedFields = indexedFields }]
            };
            var dispatcher = new WpfUiDispatcher(Dispatcher.CurrentDispatcher);
            _container = new DocumentContainer(path, profile, _settings, TestServices.CreateAutocompleteCache(),
                TestServices.CreateSavedSearchStore(), new TimelinePlacementService(_settings), new ThreadGroupingService(_settings),
                dispatcher, TestServices.Desktop, TestServices.Dialogs, new WpfColorValidator(),
                TestServices.DisplaySettings, new BulkOperationService(dispatcher));
            Item = new MergedDocumentItem(_container.GetDocumentViewModel(), colorIndex);
        }

        public MergedDocumentItem Item { get; }

        public async Task WaitForLoadAsync(int expectedLines)
        {
            var log = Item.Document.LogViewModel;
            var started = Stopwatch.GetTimestamp();
            while ((log.IsLoading || log.Lines.Count != expectedLines) &&
                   Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(10))
                await Task.Delay(10);
            Assert.IsFalse(log.IsLoading);
            Assert.AreEqual(expectedLines, log.Lines.Count);
        }

        public void AddIndexedLine(string line, int index) => Item.Document.Indexer.Add(
            TestHelpers.CreateIndexKey(Item.Document.MetaInformation, line, out _), index);

        public void Dispose()
        {
            Item.Document.CloseFile();
            _container.Dispose();
            _settings.Dispose();
            File.Delete(Item.Document.DocumentId);
        }
    }
}
