using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Threading;
using LogGrokX.Localization;

namespace LogGrokX.MarkedLines
{
    public class MarkedLinesViewModel : ViewModelBase, IDisposable
    {
        private ObservableCollection<MarkedLineViewModel> _markedLines = new();
        private Dictionary<DocumentViewModel, int> _firstLineByDocument = new();
        private readonly ObservableCollection<DocumentViewModel> _documents;
        private readonly HashSet<DocumentViewModel> _alreadySubscribed = new();
        private bool _disposed;
        private bool _isClearing;
        private int _updateDepth;
        private int _updateVersion;
        
        public BulkOperationService BulkOperations { get; }

        public ObservableCollection<MarkedLineViewModel> MarkedLines => _markedLines;

        public DelegateCommand ItemActivatedCommand { get; }

        public DelegateCommand ClearDocumentMarksCommand { get; }

        public bool HaveMarkedLines => _markedLines.Count != 0;
        
        public IEnumerable? SelectedItems
        {
            get;
            set;
        }

        public MarkedLinesViewModel(ObservableCollection<DocumentViewModel> documents, BulkOperationService bulkOperations)
        {
            BulkOperations = bulkOperations ?? throw new ArgumentNullException(nameof(bulkOperations));
            _documents = documents;
            SubscribeToNewDocumentChanges(_documents);

            _documents.CollectionChanged += OnDocumentsCollectionChanged;

            ItemActivatedCommand = new DelegateCommand(
                o =>
                {
                    if (_isClearing || _updateDepth != 0 || o is not MarkedLineViewModel item) return;
                    NavigationRequested?.Invoke(item.Document, item.Index);
                });
            ClearDocumentMarksCommand = DelegateCommand.Create<DocumentViewModel>(ClearDocumentMarkedLines);
            
            UpdateLinesCollection();
        }
        
        public event Action<DocumentViewModel, int>? NavigationRequested;

        private void OnDocumentsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            SubscribeToNewDocumentChanges(_documents);
            UpdateLinesCollection();
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;
            _updateVersion++;
            BulkOperations.Cancel(this);
            _documents.CollectionChanged -= OnDocumentsCollectionChanged;
            foreach (var document in _alreadySubscribed)
                document.MarkedLinesChanged -= UpdateLinesCollection;
            _alreadySubscribed.Clear();
        }

        private void SubscribeToNewDocumentChanges(ObservableCollection<DocumentViewModel> documents)
        {
            var newDocuments = new HashSet<DocumentViewModel>(documents);
            foreach (var document in _alreadySubscribed.ToArray())
            {
                if (newDocuments.Contains(document))
                    continue;

                document.MarkedLinesChanged -= UpdateLinesCollection;
                _alreadySubscribed.Remove(document);
            }

            foreach (var documentViewModel in documents)
            {
                if (_alreadySubscribed.Add(documentViewModel))
                    documentViewModel.MarkedLinesChanged += UpdateLinesCollection;
            }
        }

        private void ClearDocumentMarkedLines(DocumentViewModel document)
        {
            if (_disposed || _isClearing || !_documents.Contains(document))
                return;
            _isClearing = true;
            _updateVersion++;
            BulkOperations.Cancel(this);
            try
            {
                document.MarkedLines.Clear();
            }
            finally
            {
                _isClearing = false;
                UpdateLinesCollection();
            }
        }

        private async void UpdateLinesCollection()
        {
            if (_disposed || _isClearing)
                return;
            _updateDepth++;
            var version = ++_updateVersion;
            var cancellationToken = BulkOperations.Begin(Strings.Get("UpdateMarkedLines"),
                _documents.Sum(document => document.MarkedLines.Count), this);
            try
            {
                var existingLines = _markedLines;
                var existingStarts = _firstLineByDocument;
                var updatedLines = new List<MarkedLineViewModel>();
                var updatedStarts = new Dictionary<DocumentViewModel, int>();
                var buffer = new (int, string)[1];
                DocumentViewModel? previousDocument = null;
                var existingIndex = existingLines.Count;
                await BulkSelection.ProcessAsync(_documents.SelectMany(
                    document => document.LoadedMarkedLineNumbers.Select(line => (document, line))), item =>
                {
                    if (version != _updateVersion)
                        throw new OperationCanceledException();
                    var (document, lineNumber) = item;
                    if (document != previousDocument)
                    {
                        previousDocument = document;
                        existingIndex = existingStarts.GetValueOrDefault(document, existingLines.Count);
                    }

                    while (existingIndex < existingLines.Count &&
                           existingLines[existingIndex].Document == document && existingLines[existingIndex].Index < lineNumber)
                        existingIndex++;

                    MarkedLineViewModel line;
                    if (existingIndex < existingLines.Count && existingLines[existingIndex].Document == document &&
                        existingLines[existingIndex].Index == lineNumber)
                        line = existingLines[existingIndex++];
                    else if (document.TryGetTransformedLine(lineNumber, buffer, out var text))
                        line = new MarkedLineViewModel(document, lineNumber, text);
                    else
                        return;

                    if (updatedLines.Count == 0 || updatedLines[^1].Document != document)
                        updatedStarts.TryAdd(document, updatedLines.Count);
                    updatedLines.Add(line);
                }, cancellationToken, BulkOperations.Report);

                if (version != _updateVersion)
                    return;
                PublishLines(updatedLines, updatedStarts);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
            finally
            {
                _updateDepth--;
                BulkOperations.Complete(cancellationToken);
            }
        }

        private void PublishLines(List<MarkedLineViewModel> updatedLines,
            Dictionary<DocumentViewModel, int> updatedStarts)
        {
            var previousCount = _markedLines.Count;
            var commonCount = Math.Min(previousCount, updatedLines.Count);
            var firstChanged = 0;
            while (firstChanged < commonCount && ReferenceEquals(_markedLines[firstChanged], updatedLines[firstChanged]))
                firstChanged++;

            var countChange = updatedLines.Count - previousCount;
            if (countChange == 0 && firstChanged == commonCount)
                return;

            var singleEdit = countChange is -1 or 1;
            if (singleEdit)
            {
                var previousOffset = countChange < 0 ? 1 : 0;
                var updatedOffset = countChange > 0 ? 1 : 0;
                for (var index = firstChanged; index < commonCount; index++)
                {
                    if (ReferenceEquals(_markedLines[index + previousOffset], updatedLines[index + updatedOffset]))
                        continue;
                    singleEdit = false;
                    break;
                }
            }

            _firstLineByDocument = updatedStarts;
            if (!singleEdit)
            {
                _markedLines = new ObservableCollection<MarkedLineViewModel>(updatedLines);
                InvokePropertyChanged(nameof(MarkedLines));
            }
            else if (countChange > 0)
            {
                _markedLines.Insert(firstChanged, updatedLines[firstChanged]);
            }
            else
            {
                _markedLines.RemoveAt(firstChanged);
            }

            if ((previousCount == 0) != (updatedLines.Count == 0))
                InvokePropertyChanged(nameof(HaveMarkedLines));
        }
    }
}
