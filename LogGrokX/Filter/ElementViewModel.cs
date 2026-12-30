using System;
using System.Threading.Tasks;
using LogGrokX.Diagnostics;

namespace LogGrokX.Filter
{
    public class ElementViewModel : ViewModelBase, IDisposable
    {
        public string Name { get; }

        public bool IsActive
        {
            get => _filterSettings[(_componentIndex, Name)];
            set
            {
                if (_filterSettings[(_componentIndex, Name)] == value) return;
                _filterSettings[(_componentIndex, Name)] = value;
                InvokePropertyChanged();
            }
        }

        public int Percent
        {
            get
            {
                if (!_isCalculating && _time.GetUtcNow() - _percentCacheTime > TimeSpan.FromSeconds(3))
                {
                    _isCalculating = true;
                    UpdateCachedPercentAsync().LogFailure("Filter value share");
                }

                return _cachedPercent;
            }
        }

        private async Task UpdateCachedPercentAsync()
        {
            try
            {
                _cachedPercent = await Task.Factory.StartNew(() => _percentGetter());
            }
            finally
            {
                _percentCacheTime = _time.GetUtcNow();
                _isCalculating = false;
            }

            InvokePropertyChanged(nameof(Percent));
        }

        private readonly Func<int> _percentGetter;
        private readonly IFilterSettings _filterSettings;
        private readonly int _componentIndex;

        private int _cachedPercent;
        private DateTimeOffset _percentCacheTime = DateTimeOffset.MinValue;
        private bool _isCalculating;
        private readonly TimeProvider _time;

        public ElementViewModel(
            string name,
            int componentIndex,
            IFilterSettings filterSettings,
            Func<int> percentGetter,
            TimeProvider? time = null)
        {
            Name = name;

            _componentIndex = componentIndex;
            _filterSettings = filterSettings;
            _filterSettings.ExclusionsChanged += OnExclusionsChanged;
            _percentGetter = percentGetter;
            _time = time ?? TimeProvider.System;
        }

        public void Dispose() => _filterSettings.ExclusionsChanged -= OnExclusionsChanged;

        private void OnExclusionsChanged() => InvokePropertyChanged(nameof(IsActive));
    }
}
