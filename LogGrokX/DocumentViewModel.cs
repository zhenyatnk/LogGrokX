using LogGrokX.Platform.Colors;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using LogGrokX.Colors;
using LogGrokX.Controls;
using LogGrokX.Controls.TextRender;
using LogGrokX.Data;
using LogGrokX.Diagnostics;
using LogGrokX.Localization;
using LogGrokX.Platform;
using LogGrokX.Data.Index;
using LogGrokX.Data.Search;
using LogGrokX.Search;

namespace LogGrokX
{
    public class DocumentViewModel : ViewModelBase, IDisposable
    {
        private static readonly Logger Logger = Logger.Get(nameof(DocumentViewModel));
        private readonly IDesktopService _desktop;
        private readonly IUiDispatcher _dispatcher;
        private readonly Selection _markedLines;
        private bool _isCurrentDocument;
        private readonly LineProvider _lineProvider;
        private readonly ILineParser _lineParser;
        private readonly TransformationPerformer _transformationPerformer;
        private readonly LogModelFacade _logModelFacade;
        private readonly TimeIndex _timeIndex;
        private Stream _fileHolder;
        private readonly CancellationTokenSource _closing = new();
        private volatile bool _isClosed;
        private int _lastPublishedLineCount;
        private Action? _restorePositionAfterLoading;

        public DocumentViewModel(
            LineProvider lineProvider,
            LogModelFacade logModelFacade,
            LogViewModel logViewModel,
            SearchViewModel searchViewModel,
            Selection markedLines,
            ColorRuleSet colorSettings,
            TransformationPerformer transformationPerformer,
            TextViewSharedFoldingState foldingState,
            TimeIndex timeIndex, IDesktopService desktop, IUiDispatcher dispatcher, DisplaySettingsMonitor displaySettings)
        {
            DisplaySettings = displaySettings ?? throw new ArgumentNullException(nameof(displaySettings));
            _desktop = desktop ?? throw new ArgumentNullException(nameof(desktop));
            _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
            var logFileFilePath = logModelFacade.LogFile.FilePath;

            Title =
                Path.GetFileName(logFileFilePath)
                    ?? throw new InvalidOperationException($"Invalid path: {logFileFilePath}");

            LogViewModel = logViewModel;
            SearchViewModel = searchViewModel;
            ColorSettings = colorSettings;
            FoldingState = foldingState;

            SearchViewModel.CurrentLineChanged += lineNumber => NavigateTo(lineNumber);
            SearchViewModel.CurrentSearchChanged += regex => LogViewModel.HighlightRegex = regex;
            SearchViewModel.PropertyChanged += OnSearchViewModelPropertyChanged;
            LogViewModel.SetSearchMatches(SearchViewModel.CurrentMatchBuckets);
            LogViewModel.SetSearchMatchLine(SearchViewModel.CurrentMatchLine);
            LogViewModel.SetSearchSelectedLines(SearchViewModel.CurrentSelectedMatchLines);

            _markedLines = markedLines;
            _transformationPerformer = transformationPerformer;
            _lineProvider = lineProvider;
            _lineParser = logModelFacade.LineParser;
            _logModelFacade = logModelFacade;
            _timeIndex = timeIndex;
            _markedLines.Changed += () => MarkedLinesChanged?.Invoke();
            _fileHolder = logModelFacade.LogFile.Open();
            LogViewModel.Lines.CollectionGrown += OnLinesGrown;

            CopyPathToClipboardCommand =
                new DelegateCommand(() => _desktop.SetClipboardText(logFileFilePath));

            CopyFilenameToClipboardCommand = new DelegateCommand(() => _desktop.SetClipboardText(Path.GetFileName(logFileFilePath)));

            OpenContainingFolderCommand = new DelegateCommand(() => _desktop.RevealFile(logFileFilePath));
            FindNextCommand = new DelegateCommand(() => SearchViewModel.FindNext(GetSearchAnchor()));
            FindPreviousCommand = new DelegateCommand(() => SearchViewModel.FindPrevious(GetSearchAnchor()));
            DocumentId = logFileFilePath;
            _lineProvider.ReadFailed += OnReadFailed;
            LogViewModel.LoadingCompleted += OnLoadingCompleted;
        }

        private int GetSearchAnchor()
        {
            var selectionLine = LogViewModel.CurrentOriginalLine;
            if (selectionLine >= 0)
                return selectionLine;

            return SearchViewModel.CurrentMatchLine;
        }

        internal DisplaySettingsMonitor DisplaySettings { get; }

        public string DocumentId { get; }

        public event Action? MarkedLinesChanged;

        private void OnLinesGrown(int _)
        {
            var count = _lineProvider.Count;
            var haveNewMarkedLines = _markedLines.Intersects(_lastPublishedLineCount, count - 1);
            _lastPublishedLineCount = count;
            if (haveNewMarkedLines)
                MarkedLinesChanged?.Invoke();
        }

        public ICommand CopyPathToClipboardCommand { get; }

        public ICommand CopyFilenameToClipboardCommand { get; }

        public ICommand OpenContainingFolderCommand { get; }

        public ICommand FindNextCommand { get; }

        public ICommand FindPreviousCommand { get; }

        public void NavigateTo(int lineNumber)
        {
            LogViewModel.NavigateTo(lineNumber, true);
        }

        public UpdateRestartDocument CaptureRestartState()
        {
            SearchViewModel.CommitPendingSearchPattern();
            var currentSearch = SearchViewModel.CurrentDocument;
            return new UpdateRestartDocument(DocumentId)
            {
                Searches = SearchViewModel.Documents.Select(document => new UpdateRestartSearch(
                    document.SearchPattern.Pattern, document.SearchPattern.IsCaseSensitive, document.SearchPattern.UseRegex)).ToArray(),
                CurrentSearchIndex = currentSearch == null ? -1 : SearchViewModel.Documents.IndexOf(currentSearch),
                MarkedLines = MarkedLines.Snapshot().ToArray(),
                CurrentLine = LogViewModel.CurrentOriginalLine,
                ScrollPosition = LogViewModel.ScrollPosition
            };
        }

        public void RestoreRestartState(UpdateRestartDocument state)
        {
            SearchViewModel.RestoreSearches(state.Searches, state.CurrentSearchIndex);
            using (MarkedLines.BeginBulkUpdate())
            {
                foreach (var line in state.MarkedLines.Where(line => line >= 0))
                    MarkedLines.Add(line);
            }

            if (!LogViewModel.IsLoading)
            {
                LogViewModel.RestorePosition(state.CurrentLine, state.ScrollPosition);
                return;
            }

            _restorePositionAfterLoading = () =>
            {
                LogViewModel.LoadingCompleted -= _restorePositionAfterLoading;
                _restorePositionAfterLoading = null;
                LogViewModel.RestorePosition(state.CurrentLine, state.ScrollPosition);
            };
            LogViewModel.LoadingCompleted += _restorePositionAfterLoading;
        }

        private void OnSearchViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(SearchViewModel.CurrentMatchBuckets))
                LogViewModel.SetSearchMatches(SearchViewModel.CurrentMatchBuckets);

            if (e.PropertyName == nameof(SearchViewModel.CurrentMatchLine))
                LogViewModel.SetSearchMatchLine(SearchViewModel.CurrentMatchLine);

            if (e.PropertyName == nameof(SearchViewModel.CurrentSelectedMatchLines))
                LogViewModel.SetSearchSelectedLines(SearchViewModel.CurrentSelectedMatchLines);
        }

        public IEnumerable<(int number, string text)> MarkedLineViewModels
        {
            get
            {
                var lines = new (int, string)[1];
                foreach (var lineNumber in LoadedMarkedLineNumbers)
                {
                    if (!TryGetTransformedLine(lineNumber, lines, out var text))
                        yield break;
                    yield return (lineNumber, text);
                }
            }
        }

        internal Selection.SelectionSnapshot LoadedMarkedLineNumbers =>
            _isClosed ? default : _markedLines.CaptureSnapshot(0, _lineProvider.Count - 1);

        public Selection MarkedLines => _markedLines;

        public string Title { get; }

        public LogViewModel LogViewModel { get; }

        public SearchViewModel SearchViewModel { get; }

        public LogMetaInformation MetaInformation => _logModelFacade.MetaInformation;

        public Indexer Indexer => _logModelFacade.Indexer;

        internal ILineParser LineParser => _lineParser;

        public ColorRuleSet ColorSettings { get; private set; }

        public void SetColorSettings(ColorRuleSet settings)
        {
            if (ReferenceEquals(ColorSettings, settings))
                return;
            ColorSettings = settings;
            InvokePropertyChanged(nameof(ColorSettings));
        }

        public TextViewSharedFoldingState FoldingState { get; }

        public TimeIndex TimeIndex => _timeIndex;

        public bool HasTime => _timeIndex.HasTime;

        public int LineCount => _logModelFacade.LineCount;

        public bool IsFileEmpty => _logModelFacade.LogFile.FileSize == 0;
        public bool HasFileReadError => _lineProvider.HasReadError;

        public bool HasLoadError => _logModelFacade.LoadError != null;

        public string? LoadErrorMessage => _logModelFacade.LoadError is { } error
            ? Strings.Format(LineCount == 0 ? "LogLoadFailedEmpty" : "LogLoadFailed", error.Message)
            : null;

        private void OnLoadingCompleted()
        {
            if (_logModelFacade.LoadError is not { } error)
                return;

            Logger.Error("Loading of '{0}' stopped after {1} lines: {2}", DocumentId, LineCount, error);
            InvokePropertyChanged(nameof(HasLoadError));
            InvokePropertyChanged(nameof(LoadErrorMessage));
        }

        private void OnReadFailed(IOException error)
        {
            Logger.Error("Failed to read indexed lines from '{0}': {1}", DocumentId, error);
            _dispatcher.Post(() =>
            {
                if (!_isClosed)
                    InvokePropertyChanged(nameof(HasFileReadError));
            });
        }

        public string GetTransformedLine(int lineNumber)
        {
            var lines = new (int, string)[1];
            TryGetTransformedLine(lineNumber, lines, out var text);
            return text;
        }

        internal bool TryGetTransformedLine(int lineNumber, Span<(int, string)> buffer, out string text)
        {
            if (TryFetchLines(lineNumber, buffer[..1]))
            {
                text = _transformationPerformer.Transform(buffer[0].Item2);
                return true;
            }

            text = string.Empty;
            return false;
        }

        internal bool TryGetTransformedLines(int start, Span<(int, string)> lines)
        {
            if (!TryFetchLines(start, lines))
                return false;

            foreach (ref var line in lines)
                line.Item2 = _transformationPerformer.Transform(line.Item2);
            return true;
        }

        internal long GetLinesSize(int start, int count) => _isClosed ? 0 : _lineProvider.GetSize(start, count);

        private bool TryFetchLines(int start, Span<(int, string)> lines)
        {
            if (_isClosed)
                return false;

            try
            {
                return _lineProvider.TryFetchForDisplay(start, lines);
            }
            catch (ObjectDisposedException) when (_isClosed)
            {
                return false;
            }
        }

        public IReadOnlyList<int> FindMatchingLines(Regex regex, CancellationToken cancellationToken) =>
            FindMatchingLinesAsync(new RegexPool(regex), LineCount, cancellationToken).GetAwaiter().GetResult();

        internal async Task<int[]> FindMatchingLinesAsync(RegexPool regexPool, int snapshotCount, CancellationToken cancellationToken)
        {
            CancellationTokenSource linked;
            Task<int[]> search;
            lock (_closing)
            {
                if (_isClosed)
                    return [];

                linked = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token, cancellationToken);
                search = Data.Search.Search.FindMatchingLinesAsync(_logModelFacade, regexPool, snapshotCount, linked.Token);
            }

            try
            {
                return await search.ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (_isClosed && !cancellationToken.IsCancellationRequested)
            {
                return [];
            }
            finally
            {
                linked.Dispose();
            }
        }

        public int GetFoldingComponentIndex(string transformedText) =>
            GetFoldingComponentIndex(transformedText, _lineParser.Parse(transformedText));

        internal static int GetFoldingComponentIndex(string transformedText, ParseResult parseResult)
        {
            var lineMeta = parseResult.Get().ParsedLineComponents;
            for (var i = 0; i < parseResult.ComponentCount; i++)
            {
                var length = lineMeta.ComponentLength(i);
                if (length <= 0)
                    continue;

                var componentText = transformedText.Substring(lineMeta.ComponentStart(i), length);
                if (TextOperations.GetStructuredRanges(componentText).Count != 0)
                    return i;
            }

            return 0;
        }

        public bool IsCurrentDocument
        {
            get => _isCurrentDocument;
            set => SetAndRaiseIfChanged(ref _isCurrentDocument, value);
        }

        public void Dispose() => CloseFile();

        public void CloseFile()
        {
            lock (_closing)
            {
                if (_isClosed)
                    return;

                _isClosed = true;
            }

            _closing.Cancel();
            _closing.Dispose();
            _lineProvider.ReadFailed -= OnReadFailed;
            LogViewModel.LoadingCompleted -= OnLoadingCompleted;
            if (_restorePositionAfterLoading != null)
            {
                LogViewModel.LoadingCompleted -= _restorePositionAfterLoading;
                _restorePositionAfterLoading = null;
            }
            LogViewModel.Lines.CollectionGrown -= OnLinesGrown;
            SearchViewModel.Dispose();
            if (!_logModelFacade.WaitForSearches(SearchStopTimeout))
                System.Diagnostics.Trace.TraceWarning($"Searches in {DocumentId} did not stop within {SearchStopTimeout}.");
            _fileHolder.Dispose();
        }

        // Больше таймаута сопоставления регулярного выражения, чтобы отменённый поиск успел выйти из текущей строки.
        private static readonly TimeSpan SearchStopTimeout = UserRegex.MatchTimeout + TimeSpan.FromSeconds(1);
    }
}
