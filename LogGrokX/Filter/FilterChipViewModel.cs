using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using LogGrokX.Data;
using LogGrokX.Localization;

namespace LogGrokX.Filter
{
    public class FilterChipViewModel : ViewModelBase
    {
        private readonly int _indexedComponentIndex;
        private readonly IFilterSettings _filterSettings;

        internal static void Refresh(ICollection<FilterChipViewModel> chips, IFilterSettings filters,
            LogMetaInformation meta, bool skipUnknownFields)
        {
            chips.Clear();
            foreach (var (index, values) in filters.Exclusions)
            {
                var excluded = values.ToList();
                if (excluded.Count == 0) continue;

                var fieldName = meta.GetFieldNameByIndexedFieldIndex(index);
                if (skipUnknownFields && string.IsNullOrEmpty(fieldName)) continue;

                chips.Add(new FilterChipViewModel(fieldName, index, excluded, filters));
            }
        }

        public FilterChipViewModel(
            string fieldName,
            int indexedComponentIndex,
            IReadOnlyCollection<string> excludedValues,
            IFilterSettings filterSettings)
        {
            FieldName = fieldName;
            _indexedComponentIndex = indexedComponentIndex;
            _filterSettings = filterSettings;

            DisplayText = excludedValues.Count == 1
                ? $"{fieldName}: {excludedValues.First()}"
                : Strings.Format("HiddenValues", fieldName, excludedValues.Count);

            RemoveCommand = new DelegateCommand(
                () => _filterSettings.SetExclusions(_indexedComponentIndex, Enumerable.Empty<string>()));
        }

        public string FieldName { get; }

        public string DisplayText { get; }

        public ICommand RemoveCommand { get; }
    }
}
