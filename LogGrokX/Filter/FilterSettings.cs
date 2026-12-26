using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using LogGrokX.Data;
using LogGrokX.Data.Index;

namespace LogGrokX.Filter
{
    public class FilterSettings : IFilterSettings
    {
        private readonly Dictionary<int, HashSet<string>> _exclusions = new();
        private readonly IComponentIndexer _indexer;
        private IReadOnlyDictionary<int, IEnumerable<string>>? _exclusionsSnapshot;

        public bool HaveExclusions => _exclusions.Count != 0;

        public (long From, long To)? TimeRange { get; private set; }

        public bool HasTimeRange => TimeRange != null;

        public (int From, int To)? LineRange { get; private set; }

        public bool HasLineRange => LineRange != null;

        public event Action? ExclusionsChanged;

        public event Action? TimeRangeChanged;

        public event Action? LineRangeChanged;

        public FilterSettings(IComponentIndexer indexer, LogMetaInformation metaInformation)
        {
            _indexer = indexer;
        }

        public IReadOnlyDictionary<int, IEnumerable<string>> Exclusions =>
            _exclusionsSnapshot ??= _exclusions.Count == 0
                ? ReadOnlyDictionary<int, IEnumerable<string>>.Empty
                : new ReadOnlyDictionary<int, IEnumerable<string>>(_exclusions.ToDictionary(
                    pair => pair.Key, pair => (IEnumerable<string>)Array.AsReadOnly(pair.Value.ToArray())));

        public bool this[(int component, string value) arg]
        {
            get
            {
                if (!_exclusions.TryGetValue(arg.component, out var componentExclusions))
                    return true;
                return !componentExclusions.Contains(arg.value);
            }
            set
            {
                _exclusions.TryGetValue(arg.component, out var componentExclusions);
                if (value)
                {
                    if (componentExclusions?.Remove(arg.value) != true)
                        return;
                    if (componentExclusions.Count == 0)
                        _exclusions.Remove(arg.component);
                    OnExclusionsChanged();
                    return;
                }

                if (componentExclusions == null)
                {
                    componentExclusions = new HashSet<string>();
                    _exclusions.Add(arg.component, componentExclusions);
                }
                if (componentExclusions.Add(arg.value))
                    OnExclusionsChanged();
            }
        }

        public void AddExclusions(int indexedComponent, IEnumerable<string> componentValuesToExclude)
        {
            if (!_exclusions.TryGetValue(indexedComponent, out var currentExclusions))
            {
                currentExclusions = new HashSet<string>();
            }

            SetExclusions(indexedComponent, currentExclusions.Concat(componentValuesToExclude));
        }

        public void ExcludeAllExcept(int indexedComponent, IEnumerable<string> componentValuesToInclude)
        {
            var exclusions = _indexer.GetAllComponents(indexedComponent).Except(componentValuesToInclude);
            SetExclusions(indexedComponent, exclusions);
        }

        public void ClearAllExclusions()
        {
            _exclusions.Clear();
            OnExclusionsChanged();
        }

        public void SetExclusions(int indexedComponent, IEnumerable<string> componentValuesToExclude)
        {
            var exclusions = componentValuesToExclude.ToHashSet();
            if (exclusions.Count == 0)
                _exclusions.Remove(indexedComponent);
            else
                _exclusions[indexedComponent] = exclusions;
            OnExclusionsChanged();
        }

        private void OnExclusionsChanged()
        {
            _exclusionsSnapshot = null;
            ExclusionsChanged?.Invoke();
        }

        public void SetTimeRange(long fromTicks, long toTicks)
        {
            if (TimeRange == (fromTicks, toTicks)) return;
            TimeRange = (fromTicks, toTicks);
            TimeRangeChanged?.Invoke();
        }

        public void ClearTimeRange()
        {
            if (TimeRange == null) return;
            TimeRange = null;
            TimeRangeChanged?.Invoke();
        }

        public void SetLineRange(int fromLine, int toLine)
        {
            if (LineRange == (fromLine, toLine)) return;
            LineRange = (fromLine, toLine);
            LineRangeChanged?.Invoke();
        }

        public void ClearLineRange()
        {
            if (LineRange == null) return;
            LineRange = null;
            LineRangeChanged?.Invoke();
        }
    }
}
