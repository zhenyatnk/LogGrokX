using System;
using LogGrokX.Data;
using LogGrokX.Filter;

namespace LogGrokX.MergedView
{
    public sealed class MergedTimeRangeFilterViewModel : RangeFilterViewModel
    {
        public MergedTimeRangeFilterViewModel() : base(new TimeIndex()) { }

        public event Action? Changed;

        public (long From, long To)? TimeRange =>
            !IsLineNumberMode && HasActiveRange ? ((long)LowerValue, (long)UpperValue) : null;

        public (int From, int To)? LineRange =>
            IsLineNumberMode && HasActiveRange ? ((int)LowerValue, (int)UpperValue) : null;

        public void Refresh(TimeIndex timeIndex, int lineCount) =>
            RefreshRange(timeIndex, lineCount, preserveRange: true);

        protected override void OnRangeChanged() => Changed?.Invoke();
        protected override void OnReset() => Changed?.Invoke();
    }
}
