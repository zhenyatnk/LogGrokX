using LogGrokX.Platform.Colors;
using System;
using System.Diagnostics;
using LogGrokX.Platform;
using DryIoc;
using LogGrokX.Controls;
using LogGrokX.Controls.ListControls;
using LogGrokX.Controls.TextRender;
using LogGrokX.Data;
using LogGrokX.Data.Index;
using LogGrokX.Filter;
using LogGrokX.Search;
using LogGrokX.Settings;

namespace LogGrokX
{
    public sealed class DocumentContainer : IDisposable
    {
        private enum ParserType
        {
            Full,
            OnlyIndexed
        }

        private enum GridViewType
        {
            FilteringGirdViewType,
            NotFilteringGridViewType
        }

        private sealed record Source(string FileName, ProfileSettings Profile);
        private readonly IResolverContext _scope;

        private DocumentContainer(IResolverContext root, string fileName, ProfileSettings profile)
        {
            _scope = root.OpenScope();
            try
            {
                _scope.Use(new Source(fileName, profile));
                _ = _scope.Resolve<Loader>();
                Trace.TraceInformation($"Start loading {fileName}");
            }
            catch
            {
                _scope.Dispose();
                throw;
            }
        }

        public DocumentViewModel GetDocumentViewModel() => _scope.Resolve<DocumentViewModel>();

        public void Dispose() => _scope.Dispose();

        internal static void Register(IRegistrator root)
        {
            root.RegisterDelegate<Func<string, ProfileSettings, DocumentContainer>>(
                r => (file, profile) => new DocumentContainer(r, file, profile), Reuse.Singleton);

            root.Register<StringPool>(Reuse.Scoped);
            root.Register<LogModelFacade>(Reuse.Scoped,
                made: Parameters.Of.Type<ILineParser>(serviceKey: ParserType.Full));
            root.Register<Loader>(Reuse.Scoped);
            root.Register<ILineDataConsumer, LineProcessor>(Reuse.Scoped,
                made: Parameters.Of.Type<ILineParser>(serviceKey: ParserType.OnlyIndexed));
            root.Register<ParsedBufferConsumer>(Reuse.Scoped);
            root.RegisterDelegate(c => new LogFile(c.Resolve<Source>().FileName,
                c.Resolve<LogMetaInformation>().XorMask), Reuse.Scoped);
            root.RegisterDelegate(c =>
            {
                var source = c.Resolve<Source>();
                return LogMetaInformationProvider.GetLogMetaInformation(source.FileName,
                    LogFormatValidation.GetValidFormats(source.Profile));
            }, Reuse.Scoped);
            root.Register<LineIndex>(Reuse.Scoped);
            root.RegisterMapping<ILineIndex, LineIndex>();
            root.Register<TimeIndex>(Reuse.Scoped);
            root.Register<Indexer>(Reuse.Scoped);
            root.RegisterMapping<IComponentIndexer, Indexer>();
            root.Register<LineProvider>(Reuse.Scoped);

            root.RegisterDelegate<ILineParser>(
                r => new RegexBasedLineParser(r.Resolve<LogMetaInformation>(), true),
                Reuse.Scoped, serviceKey: ParserType.OnlyIndexed);
            root.RegisterDelegate<ILineParser>(
                r => new RegexBasedLineParser(r.Resolve<LogMetaInformation>()),
                Reuse.Scoped, serviceKey: ParserType.Full);

            root.RegisterDelegate(c => new ColorRuleSet(
                c.Resolve<Source>().Profile.ColorSettings ?? new Platform.Colors.Configuration.ColorSettings(),
                c.Resolve<IColorValidator>()), Reuse.Scoped);
            root.RegisterDelegate(c => c.Resolve<ApplicationSettings>()
                .GetColumnSettings(c.Resolve<LogMetaInformation>().LineRegex), Reuse.Scoped);
            root.Register<LogViewModel>(Reuse.Scoped,
                made: Parameters.Of
                    .Type<ILineParser>(serviceKey: ParserType.Full)
                    .Type<LogGridModel>(serviceKey: GridViewType.FilteringGirdViewType));
            root.Register<LogHeaderCollection>(Reuse.Scoped);
            root.Register<LineViewModelCollectionProvider>(Reuse.Scoped,
                made: Parameters.Of.Type<ILineParser>(serviceKey: ParserType.Full));
            root.Register<FilterSettings>(Reuse.Scoped);
            root.Register<TimeRangeFilterViewModel>(Reuse.Scoped);
            root.Register<TextViewSharedFoldingState>(Reuse.Scoped);
            root.Register<DocumentViewModel>(Reuse.Scoped);
            root.Register<SearchViewModel>(Reuse.Scoped);
            root.Register<Selection>(Reuse.Scoped);
            root.RegisterDelegate(c =>
                new TransformationPerformer(c.Resolve<LogMetaInformation>().Transformations), Reuse.Scoped);

            root.RegisterDelegate<Func<string, FilterViewModel>>(
                r => fieldName => new FilterViewModel(fieldName, r.Resolve<FilterSettings>(),
                    r.Resolve<Indexer>(), r.Resolve<LogMetaInformation>(), r.Resolve<IUiDispatcher>()), Reuse.Scoped);

            root.RegisterDelegate<Func<SearchPattern, ISearchDocument>>(r =>
                pattern => new SearchDocumentViewModel(r.Resolve<LogModelFacade>(), r.Resolve<FilterSettings>(),
                    r.Resolve<LogGridModel>(GridViewType.NotFilteringGridViewType), pattern, r.Resolve<Selection>(),
                    r.Resolve<ColumnSettings>(), r.Resolve<TransformationPerformer>(), r.Resolve<TimeIndex>(),
                    r.Resolve<TextViewSharedFoldingState>(), r.Resolve<DisplaySettingsMonitor>(),
                    r.Resolve<BulkOperationService>()), Reuse.Scoped);

            root.RegisterDelegate(
                r => new LogGridModel(r.Resolve<LogMetaInformation>(),
                    r.Resolve<ColumnSettings>(), r.Resolve<Func<string, FilterViewModel>>()), Reuse.Scoped,
                serviceKey: GridViewType.FilteringGirdViewType);
            root.RegisterDelegate(
                r => new LogGridModel(r.Resolve<LogMetaInformation>(), r.Resolve<ColumnSettings>()), Reuse.Scoped,
                serviceKey: GridViewType.NotFilteringGridViewType);
        }
    }
}
