using System;
using LogGrokX.Data;

namespace LogGrokX.Filter
{
    public sealed class TimeRangeFilterViewModel : RangeFilterViewModel
    {
        private readonly FilterSettings _filterSettings;
        private readonly LogModelFacade _logModelFacade;

        public TimeRangeFilterViewModel(TimeIndex timeIndex, FilterSettings filterSettings,
            LogModelFacade logModelFacade) : base(timeIndex)
        {
            _filterSettings = filterSettings;
            _logModelFacade = logModelFacade;
        }

        public void Refresh() => RefreshRange(TimeIndex, _logModelFacade.LineCount, preserveRange: false);

        protected override void OnRangeChanged()
        {
            if (IsLineNumberMode)
            {
                var lineCount = _logModelFacade.LineCount;
                var lower = (int)Math.Clamp((long)LowerValue, 0, lineCount);
                var upper = (int)Math.Clamp((long)UpperValue, 0, lineCount);

                _filterSettings.ClearTimeRange();
                if (lower < upper && (lower > 0 || upper < lineCount))
                    _filterSettings.SetLineRange(lower, upper);
                else
                    _filterSettings.ClearLineRange();

                return;
            }

            var min = TimeIndex.MinTicks;
            var max = TimeIndex.MaxTicks;
            var timeLower = Math.Clamp((long)LowerValue, min, max);
            var timeUpper = Math.Clamp((long)UpperValue, min, max);

            _filterSettings.ClearLineRange();
            if (timeLower < timeUpper && (timeLower > min || timeUpper < max))
                _filterSettings.SetTimeRange(timeLower, timeUpper);
            else
                _filterSettings.ClearTimeRange();
        }

        protected override void OnReset()
        {
            _filterSettings.ClearTimeRange();
            _filterSettings.ClearLineRange();
        }
    }
}
