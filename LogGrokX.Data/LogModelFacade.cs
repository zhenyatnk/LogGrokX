using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using LogGrokX.Data.Index;
using LogGrokX.Data.Virtualization;

namespace LogGrokX.Data
{
    public class LogModelFacade
    {
        private readonly LineProvider _lineProvider;

        public LogModelFacade(
            LogFile logFile,
            LineIndex lineIndex,
            LineProvider lineProvider,
            ILineParser lineParser,
            Indexer indexer,
            LogMetaInformation metaInformation)
        {
            LogFile = logFile;
            LineIndex = lineIndex;
            _lineProvider = lineProvider;
            LineParser = lineParser;
            Indexer = indexer;
            MetaInformation = metaInformation;
        }

        public LogMetaInformation MetaInformation { get; }

        public Indexer Indexer { get; }

        public ILineParser LineParser { get; }
        
        public IItemProvider<(int, string)> LineProvider => _lineProvider;
        public IItemProvider<(int, string)> DisplayLines => _lineProvider.DisplayLines;
        public bool HasReadError => _lineProvider.HasReadError;
        
        internal LineIndex LineIndex { get; }

        public double LoadProgress
        {
            get
            {
                if (LineIndex.Count == 0)
                    return 0;
                if (LineIndex.IsFinished)
                    return 100;
                
                var (lastLineOffset, _) = LineIndex.GetLine(LineIndex.Count - 1);
                return (double) lastLineOffset / LogFile.FileSize * 100.0;
            }
        }
        
        public LogFile LogFile { get; }

        public int LineCount => LineIndex.Count;

        public bool IsLoaded => LineIndex.IsFinished;

        public Exception? LoadError => LineIndex.Error;

        // Поиск читает файл собственным потоком и после отмены завершается асинхронно.
        // Закрытие документа дожидается этих задач, чтобы файл освобождался сразу.
        internal void TrackSearch(Task search)
        {
            lock (_runningSearches)
                _runningSearches.Add(search);

            search.ContinueWith(completed =>
            {
                lock (_runningSearches)
                    _runningSearches.Remove(completed);
            }, TaskScheduler.Default);
        }

        public bool WaitForSearches(TimeSpan timeout)
        {
            Task[] searches;
            lock (_runningSearches)
                searches = _runningSearches.ToArray();

            return searches.Length == 0 || Task.WaitAll(searches, timeout);
        }

        private readonly HashSet<Task> _runningSearches = new();
    }
}
