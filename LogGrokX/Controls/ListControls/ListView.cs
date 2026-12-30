using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using LogGrokX.Controls.GridView;
using LogGrokX.Controls.TextRender;
using LogGrokX.Diagnostics;
using LogGrokX.Localization;
using LogGrokX.MarkedLines;

namespace LogGrokX.Controls.ListControls
{
    public class ListView : BaseListView
    {
        private const int MaxContentBlocks = 16;
        private const int ContentBlockLength = 256;
        private const double HorizontalPadding = 16;
        private const double MinColumnWidth = 40;

        private int _previousItemCount;
        private bool _headerAdjusted;
        private bool _contentFitDone;

        private VirtualizingStackPanel.VirtualizingStackPanel? _panel;
        private (int current, int scroll)? _pendingRestorePosition;
        private DispatcherOperation? _restorePositionOperation;

        private bool? _haveExternalColumnSettings;

        private System.Windows.Controls.GridView? _settingsGridView;

        private readonly DispatcherTimer _contentFitTimer;
        private DispatcherOperation? _resetColumnsWidthOperation;

        private readonly List<(INotifyPropertyChanged Column, PropertyChangedEventHandler Handler)> _columnWidthHandlers = new();

        private System.Windows.Controls.GridView? _layoutGridView;
        private readonly List<GridViewColumn> _allColumns = new();
        private readonly HashSet<GridViewColumn> _hiddenColumns = new();
        private ColumnSettings? _subscribedColumnSettings;
        private bool _updatingColumnVisibility;

        public static readonly DependencyProperty ReadonlySelectedItemsProperty =
            DependencyProperty.Register(nameof(ReadonlySelectedItems), typeof(IEnumerable), typeof(ListView));

        public static readonly DependencyProperty ReadonlySelectedCountProperty =
            DependencyProperty.Register(nameof(ReadonlySelectedCount), typeof(long), typeof(ListView));

        public long ReadonlySelectedCount
        {
            get => (long)GetValue(ReadonlySelectedCountProperty);
            set => SetValue(ReadonlySelectedCountProperty, value);
        }

        public static readonly DependencyProperty ColumnSettingsProperty = DependencyProperty.Register(
            "ColumnSettings", typeof(ColumnSettings), typeof(ListView),
            new PropertyMetadata(default(ColumnSettings), OnColumnSettingsChanged));

        public static readonly DependencyProperty IsLoadingProperty = DependencyProperty.Register(
            nameof(IsLoading), typeof(bool), typeof(ListView), new PropertyMetadata(false, OnIsLoadingChanged));

        public ColumnSettings? ColumnSettings
        {
            get => (ColumnSettings?)GetValue(ColumnSettingsProperty);
            set => SetValue(ColumnSettingsProperty, value);
        }

        public bool IsLoading
        {
            get => (bool)GetValue(IsLoadingProperty);
            set => SetValue(IsLoadingProperty, value);
        }

        public ListViewItem GetContainerForItem() => new LogListViewItem(this);

        public ListView()
        {
            _contentFitTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(250)
            };
            _contentFitTimer.Tick += (_, _) =>
            {
                _contentFitTimer.Stop();
                TryFitColumnsToContent();
            };
            Loaded += (_, _) =>
            {
                SubscribeColumnSettings(ColumnSettings);
                if (View is System.Windows.Controls.GridView gridView)
                    ApplyColumnVisibility(gridView);
                ScheduleRemeasure(0);
                ApplyPendingRestorePosition();
                if (_pendingRestorePosition == null)
                {
                    _restorePositionOperation?.Abort();
                    _restorePositionOperation = null;
                }
            };
            IsVisibleChanged += (_, args) =>
            {
                if (args.NewValue is true)
                    ScheduleRemeasure(0);
                else
                    _contentFitTimer.Stop();
            };
            Unloaded += (_, _) =>
            {
                _contentFitTimer.Stop();
                _restorePositionOperation?.Abort();
                _restorePositionOperation = null;
                _panel = null;
                SubscribeColumnSettings(null);
            };

            CommandBindings.Add(new CommandBinding(RoutedCommands.ToggleMarks,
                (_, args) =>
                {
                    ToggleMarks();
                    args.Handled = true;
                },
                (_, args) =>
                {
                    args.CanExecute = HasSelectedItems;
                    args.Handled = true;
                }));
            ScheduleResetColumnsWidth();
        }

        public void UpdateReadonlySelectedItems(IEnumerable<int> selectedIndices, long selectedCount)
        {
            ReadonlySelectedCount = selectedCount;
            ReadonlySelectedItems = selectedIndices
                .Where(index => index < Items.Count && index >= 0)
                .Select(index => Items[index]);
        }

        private async void ToggleMarks() => await ToggleMarksAsync();

        private async Task ToggleMarksAsync()
        {
            var cancellationToken = BeginSelectionOperation("ToggleMarks");
            var bulkUpdates = new Dictionary<Selection, IDisposable>();
            var rollbackStates = new Dictionary<Selection, MarkRollbackState>();
            var changedCount = 0L;
            try
            {
                var items = GetSelectedIndices().Select(index => Items[index]).OfType<ILineMark>();
                var existsUnmarked = false;
                await BulkSelection.ProcessAsync(items, item =>
                {
                    if (item.IsMarked)
                        return;
                    RecordChangedItem(item);
                    item.IsMarked = true;
                    existsUnmarked = true;
                }, cancellationToken, BulkOperations is null ? null : BulkOperations.Report);
                if (!existsUnmarked)
                {
                    await BulkSelection.ProcessAsync(items, item =>
                    {
                        RecordChangedItem(item);
                        item.IsMarked = !item.IsMarked;
                    }, cancellationToken, BulkOperations is null ? null : BulkOperations.Report);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                await RollbackMarksAsync();
            }
            finally
            {
                foreach (var update in bulkUpdates.Values)
                    update.Dispose();
                BulkOperations?.Complete(cancellationToken);
            }

            async Task RollbackMarksAsync()
            {
                if (changedCount == 0)
                    return;
                var rollbackToken = BeginSelectionOperation("RestoreMarks", changedCount);
                var processed = 0L;
                try
                {
                    await BulkSelection.ProcessAsync(rollbackStates.Values.AsEnumerable().Reverse(), state =>
                    {
                        state.Restore();
                        processed += state.ChangedCount;
                    }, rollbackToken, _ => BulkOperations?.Report(processed));
                }
                catch (OperationCanceledException) when (rollbackToken.IsCancellationRequested)
                {
                }
                finally
                {
                    BulkOperations?.Complete(rollbackToken);
                }
            }

            void RecordChangedItem(ILineMark item)
            {
                if (item is not BaseLogLineViewModel line)
                    return;
                if (!rollbackStates.TryGetValue(line.MarkedLines, out var state))
                {
                    state = new MarkRollbackState(line.MarkedLines);
                    rollbackStates.Add(line.MarkedLines, state);
                    bulkUpdates.Add(line.MarkedLines, line.MarkedLines.BeginBulkUpdate());
                }
                state.Record(line.Index);
                changedCount++;
            }
        }

        private sealed class MarkRollbackState(Selection markedLines)
        {
            private readonly Selection.SelectionSnapshot _original = markedLines.CaptureSnapshot();
            private readonly List<(int Start, int End)> _changedRanges = new();

            public long ChangedCount { get; private set; }

            public void Record(int index)
            {
                if (_changedRanges.Count > 0 && _changedRanges[^1].End == index - 1)
                    _changedRanges[^1] = (_changedRanges[^1].Start, index);
                else
                    _changedRanges.Add((index, index));
                ChangedCount++;
            }

            public void Restore() => markedLines.Restore(_original,
                Selection.SelectionSnapshot.FromRanges(_changedRanges));
        }

        public void PrepareItemContainer(ListViewItem container, object item)
        {
            var itemContainerStyle = ItemContainerStyle;
            if (container.ReadLocalValue(FrameworkElement.StyleProperty) is Style style
                && style == itemContainerStyle
                && ReferenceEquals(System.Windows.Controls.GridView.GetColumnCollection(container),
                    (View as System.Windows.Controls.GridView)?.Columns))
                return;
            container.Content = null;
            container.Style = itemContainerStyle;
            PrepareContainerForItemOverride(container, item);
            container.Content = item;
        }

        protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
        {
            base.OnPropertyChanged(e);
            if (e.Property != ViewProperty)
                return;

            _headerAdjusted = false;
            _contentFitDone = false;
            _previousItemCount = 0;
            if (e.NewValue is System.Windows.Controls.GridView gridView)
                EnsureColumnLayout(gridView);
            ScheduleRemeasure(0);
        }

        public IEnumerable<object>? ReadonlySelectedItems
        {
            get => (GetValue(ReadonlySelectedItemsProperty) as IEnumerable)?.Cast<object>();
            set => SetValue(ReadonlySelectedItemsProperty, value);
        }

        public void NavigateTo(int lineNumber, bool center = false)
        {
            GetPanel()?.NavigateTo(lineNumber, center);
        }

        public void BringIndexIntoView(in int lineNumber)
        {
            GetPanel()?.BringIndexIntoViewPublic(lineNumber);
        }

        public void RestorePosition(int currentLineNumber, int scrollLineNumber)
        {
            _pendingRestorePosition = (currentLineNumber, scrollLineNumber);
            ApplyPendingRestorePosition();
            if (_pendingRestorePosition != null && _restorePositionOperation == null)
            {
                _restorePositionOperation = Dispatcher.BeginInvoke(new Action(() =>
                {
                    _restorePositionOperation = null;
                    ApplyPendingRestorePosition();
                }), DispatcherPriority.Loaded);
            }
        }

        private void ApplyPendingRestorePosition()
        {
            if (_pendingRestorePosition is not { } pending || GetPanel() is not { } panel)
                return;
            _pendingRestorePosition = null;
            if (pending.current >= 0)
                panel.NavigateTo(pending.current);
            if (pending.scroll >= 0)
                panel.SetVerticalOffset(pending.scroll);
        }

        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            if (e.Key == Key.A && Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && GetPanel() is { } panel)
            {
                panel.SelectAll();
                e.Handled = true;
                return;
            }
            base.OnPreviewKeyDown(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (GetPanel()?.ProcessKeyDown(e.Key) == true)
                e.Handled = true;
            else
                base.OnKeyDown(e);
        }

        protected override void OnMouseDown(MouseButtonEventArgs e)
        {
            if (GetPanel()?.ProcessMouseDown(e.ChangedButton) == true)
            {
                e.Handled = true;
            }

            base.OnMouseDown(e);
        }
        protected override void OnItemsChanged(NotifyCollectionChangedEventArgs e)
        {
            if (e.Action == NotifyCollectionChangedAction.Reset && SelectedItems.Count > 0)
                SelectedItems.Clear();
            base.OnItemsChanged(e);

            var panel = GetPanel();
            if (_previousItemCount == 0 && Items.Count > 0 && panel != null)
            {
                ScheduleResetColumnsWidth();
                _previousItemCount = Items.Count;
            }
        }

        protected override void OnItemsSourceChanged(IEnumerable? oldValue, IEnumerable? newValue)
        {
            if (oldValue is IGrowingCollection oldCollection)
                oldCollection.CollectionGrown -= ScheduleRemeasure;

            base.OnItemsSourceChanged(oldValue, newValue);

            _previousItemCount = 0;
            _headerAdjusted = false;
            _contentFitDone = false;

            if (newValue == null)
                return;

            if (newValue is IGrowingCollection growingCollection)
            {
                growingCollection.CollectionGrown += ScheduleRemeasure;
                RemeasureWhenFilledAsync().LogFailure("Column measuring");
            }

            ScheduleRemeasure(0);
        }

        protected override bool HasSelectedItems => GetPanel()?.HasSelection == true;

        protected override IEnumerable<int> GetSelectedIndices() => GetPanel()?.SelectedIndices ?? Enumerable.Empty<int>();

        protected override long GetSelectedCount() => GetPanel()?.SelectedCount ?? 0;

        protected override void OnTextInput(TextCompositionEventArgs e)
        {
            // Disable Text search
        }

        // ad hoc 
        // TODO redo columns tuning
        private async Task RemeasureWhenFilledAsync()
        {
            for (var i = 0; i < 10 && !_headerAdjusted; i++)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(200));
                if (Items.Count < 2) continue;

                ScheduleRemeasure(0);
                return;
            }
        }

        private void ScheduleRemeasure(int _)
        {
            var itemsCount = Items.Count;
            var panel = GetPanel();

            if (!_headerAdjusted && itemsCount > _previousItemCount && panel != null)
            {
                ScheduleResetColumnsWidth();
                _previousItemCount = itemsCount;

            }
            _panel?.InvalidateMeasure();
            ScheduleContentFit();
        }

        private static void OnIsLoadingChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is ListView listView && e.NewValue is false)
                listView.ScheduleContentFit();
        }

        private static void OnColumnSettingsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var listView = (ListView)d;
            listView.DetachColumnWidthHandlers();
            listView._settingsGridView = null;
            listView._haveExternalColumnSettings = null;
            listView._contentFitDone = false;
            if (listView.IsLoaded)
                listView.SubscribeColumnSettings(e.NewValue as ColumnSettings);
            if (listView.View is System.Windows.Controls.GridView gridView)
                listView.ApplyColumnVisibility(gridView);
            listView.ScheduleContentFit();
        }

        private void ScheduleContentFit()
        {
            if (_contentFitDone || IsLoading || !IsLoaded || !IsVisible)
                return;

            _contentFitTimer.Stop();
            _contentFitTimer.Start();
        }

        private void TryFitColumnsToContent()
        {
            if (_contentFitDone || IsLoading || !IsLoaded || !IsVisible)
                return;

            if (View is not System.Windows.Controls.GridView gridView || Items.Count <= 0)
                return;

            if (!EnsureColumnSettings(gridView))
            {
                _contentFitDone = true;
                StoreColumnWidths(gridView);
                return;
            }

            ResetAutoColumnWidths(gridView);
            foreach (var row in this.GetVisualChildren<GridViewRowPresenter>())
            {
                foreach (var child in row.GetVisualChildren<FrameworkElement>())
                    child.InvalidateMeasure();
                row.InvalidateMeasure();
                row.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            }
            UpdateLayout();

            if (!FitColumnsToContent(gridView))
                return;

            _contentFitDone = true;
            _headerAdjusted = true;
            StoreColumnWidths(gridView);
        }

        private bool FitColumnsToContent(System.Windows.Controls.GridView gridView)
        {
            var columns = gridView.Columns;
            var columnCount = columns.Count;

            var hasFitColumns = false;
            for (var c = 0; c < columnCount; c++)
            {
                if (columns[c] is LogGridViewColumn { FitToContent: true, ContentTextProvider: not null })
                {
                    hasFitColumns = true;
                    break;
                }
            }

            if (!hasFitColumns)
            {
                EnsureHeaderWidths(gridView);
                return true;
            }

            if (!TryGetGlyphTypeface(FontFamily, out var typeface))
                return false;

            var fontSize = FontSize;
            var widths = new double[columnCount];

            double Measure(string? text)
            {
                return string.IsNullOrEmpty(text)
                    ? 0
                    : GlyphLine.MeasureWidth(text.AsSpan(0, Math.Min(text.Length, TextView.MaxLineLength)), typeface, fontSize);
            }

            void MeasureItem(int index)
            {
                var item = Items[index];
                if (item == null)
                    return;

                for (var c = 0; c < columnCount; c++)
                {
                    if (columns[c] is not LogGridViewColumn { FitToContent: true, ContentTextProvider: { } provider })
                        continue;

                    var width = Measure(provider(item));
                    if (width > widths[c])
                        widths[c] = width;
                }
            }

            var itemCount = Items.Count;
            var sampledCount = MaxContentBlocks * ContentBlockLength;
            if (itemCount <= sampledCount)
            {
                for (var i = 0; i < itemCount; i++)
                    MeasureItem(i);
            }
            else
            {
                var blockSpan = itemCount / MaxContentBlocks;
                for (var b = 0; b < MaxContentBlocks; b++)
                {
                    var start = b * blockSpan;
                    var end = Math.Min(start + ContentBlockLength, itemCount);
                    for (var i = start; i < end; i++)
                        MeasureItem(i);
                }
            }

            var viewportWidth = double.IsFinite(ActualWidth) && ActualWidth > 0
                ? ActualWidth
                : double.PositiveInfinity;
            for (var c = 0; c < columnCount; c++)
            {
                if (columns[c] is not LogGridViewColumn { FitToContent: true, ContentTextProvider: not null })
                    continue;

                columns[c].Width = Math.Min(Math.Max(widths[c] + HorizontalPadding, MinColumnWidth), viewportWidth);
            }

            EnsureHeaderWidths(gridView);
            return true;
        }

        private void EnsureHeaderWidths(System.Windows.Controls.GridView gridView)
        {
            var headers = this.GetVisualChildren<GridViewColumnHeader>().ToArray();
            foreach (var column in gridView.Columns)
            {
                var header = headers.FirstOrDefault(item => ReferenceEquals(item.Column, column)) ?? new GridViewColumnHeader
                {
                    Content = column.Header ?? string.Empty,
                    ContentTemplate = column.HeaderTemplate ?? gridView.ColumnHeaderTemplate,
                    Style = column.HeaderContainerStyle ?? gridView.ColumnHeaderContainerStyle
                        ?? TryFindResource("UiGridViewColumnHeaderStyle") as Style
                        ?? TryFindResource(typeof(GridViewColumnHeader)) as Style
                };
                var content = header.GetVisualChildren<ContentPresenter>()
                    .FirstOrDefault(item => ReferenceEquals(item.TemplatedParent, header));
                double desiredWidth;
                if (content != null)
                {
                    content.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    desiredWidth = content.DesiredSize.Width + header.Padding.Left + header.Padding.Right
                                   + header.BorderThickness.Left + header.BorderThickness.Right;
                }
                else
                {
                    header.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    desiredWidth = header.DesiredSize.Width;
                }
                var width = double.IsNaN(column.Width) ? column.ActualWidth : column.Width;
                if (width < desiredWidth)
                    column.Width = Math.Ceiling(desiredWidth);
            }
        }

        private static bool TryGetGlyphTypeface(FontFamily? fontFamily, out GlyphTypeface typeface)
        {
            typeface = null!;
            if (fontFamily == null)
                return false;

            var candidate = new Typeface(fontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            if (!candidate.TryGetGlyphTypeface(out var glyphTypeface))
                return false;

            typeface = glyphTypeface;
            return true;
        }

        private void ScheduleResetColumnsWidth()
        {
            if (_resetColumnsWidthOperation?.Status == DispatcherOperationStatus.Pending)
                return;

            _resetColumnsWidthOperation = Dispatcher.BeginInvoke(() =>
            {
                _resetColumnsWidthOperation = null;
                if (_contentFitDone || !IsLoaded || !IsVisible ||
                    View is not System.Windows.Controls.GridView gridView || GetPanel() == null || Items.Count <= 0)
                    return;

                if (!EnsureColumnSettings(gridView))
                    return;

                ResetAutoColumnWidths(gridView);
                if (GetPanel()?.IsViewportIsCompletelyFilled ?? false)
                {
                    _headerAdjusted = true;
                }
            }, DispatcherPriority.ApplicationIdle);
        }

        private void ResetAutoColumnWidths(System.Windows.Controls.GridView view)
        {
            Trace.TraceInformation($"Reset column widths (items: {Items.Count})");
            foreach (var column in view.Columns)
            {
                column.Width = 1;
                column.ClearValue(GridViewColumn.WidthProperty);
            }
        }

        private void SubscribeColumnSettings(ColumnSettings? settings)
        {
            if (ReferenceEquals(_subscribedColumnSettings, settings))
                return;

            if (_subscribedColumnSettings != null)
                _subscribedColumnSettings.HiddenColumnsChanged -= OnHiddenColumnsChanged;

            _subscribedColumnSettings = settings;

            if (_subscribedColumnSettings != null)
                _subscribedColumnSettings.HiddenColumnsChanged += OnHiddenColumnsChanged;
        }

        private void OnHiddenColumnsChanged(object? sender, EventArgs e)
        {
            if (View is System.Windows.Controls.GridView gridView)
                ApplyColumnVisibility(gridView);
        }

        private void EnsureColumnLayout(System.Windows.Controls.GridView gridView)
        {
            if (ReferenceEquals(_layoutGridView, gridView))
                return;

            _layoutGridView = gridView;
            _allColumns.Clear();
            _allColumns.AddRange(gridView.Columns);
            _hiddenColumns.Clear();
            ApplyColumnVisibility(gridView);
        }

        private void ApplyColumnVisibility(System.Windows.Controls.GridView gridView)
        {
            if (_updatingColumnVisibility || !ReferenceEquals(gridView, _layoutGridView))
                return;

            _updatingColumnVisibility = true;
            try
            {
                foreach (var column in _hiddenColumns)
                {
                    if (!gridView.Columns.Contains(column))
                        gridView.Columns.Insert(GetInsertIndex(gridView, column), column);
                }
                _hiddenColumns.Clear();

                var settings = ColumnSettings;
                foreach (var column in _allColumns)
                {
                    if (column is not LogGridViewColumn { FieldName: { Length: > 0 } fieldName })
                        continue;
                    if (settings?.IsColumnHidden(fieldName) != true || !gridView.Columns.Contains(column))
                        continue;

                    CaptureColumnWidth(column);
                    _hiddenColumns.Add(column);
                    gridView.Columns.Remove(column);
                }
            }
            finally
            {
                _updatingColumnVisibility = false;
            }

            _panel?.InvalidateMeasure();
            ScheduleContentFit();
        }

        private static void CaptureColumnWidth(GridViewColumn column)
        {
            var width = double.IsNaN(column.Width) ? column.ActualWidth : column.Width;
            column.Width = double.IsFinite(width) && width > 0 ? width : MinColumnWidth;
        }

        private void SetColumnHidden(System.Windows.Controls.GridView gridView, string fieldName, bool hidden)
        {
            if (ColumnSettings is not { } settings)
                return;

            var column = _allColumns.OfType<LogGridViewColumn>().FirstOrDefault(candidate =>
                string.Equals(candidate.FieldName, fieldName, StringComparison.OrdinalIgnoreCase));
            if (column == null)
                return;

            if (hidden)
            {
                if (!gridView.Columns.Contains(column))
                    return;
                CaptureColumnWidth(column);
                _hiddenColumns.Add(column);
                gridView.Columns.Remove(column);
                settings.SetColumnHidden(fieldName, true);
            }
            else
            {
                if (!_hiddenColumns.Remove(column))
                    return;
                gridView.Columns.Insert(GetInsertIndex(gridView, column), column);
                settings.SetColumnHidden(fieldName, false);
            }

            _panel?.InvalidateMeasure();
        }

        private int GetInsertIndex(System.Windows.Controls.GridView gridView, GridViewColumn column)
        {
            var originalIndex = _allColumns.IndexOf(column);
            var insertIndex = 0;
            foreach (var visible in gridView.Columns)
            {
                if (_allColumns.IndexOf(visible) < originalIndex)
                    insertIndex++;
            }

            return insertIndex;
        }

        protected override void OnPreviewMouseRightButtonDown(MouseButtonEventArgs e)
        {
            if (View is System.Windows.Controls.GridView gridView &&
                FindAncestor<GridViewColumnHeader>(e.OriginalSource as DependencyObject) is { Column: { } column } header)
            {
                ShowColumnContextMenu(gridView, column, header);
                e.Handled = true;
                return;
            }

            base.OnPreviewMouseRightButtonDown(e);
        }

        private void ShowColumnContextMenu(System.Windows.Controls.GridView gridView, GridViewColumn column, GridViewColumnHeader header)
        {
            var menu = BuildColumnContextMenu(gridView, column);
            if (menu == null)
                return;

            header.ContextMenu = menu;
            menu.IsOpen = true;
        }

        internal ContextMenu? BuildColumnContextMenu(System.Windows.Controls.GridView gridView, GridViewColumn column)
        {
            if (ColumnSettings is not { } settings)
                return null;

            var menu = new ContextMenu { Placement = PlacementMode.MousePoint };
            if (column is LogGridViewColumn { FieldName: { Length: > 0 } fieldName } && gridView.Columns.Contains(column))
            {
                var hide = new MenuItem { Header = Strings.Get("HideColumn") };
                hide.Click += (_, _) => SetColumnHidden(gridView, fieldName, true);
                menu.Items.Add(hide);
            }

            var columnsMenu = new MenuItem { Header = Strings.Get("Columns"), StaysOpenOnClick = true };
            foreach (var candidate in _allColumns.OfType<LogGridViewColumn>()
                         .Where(candidate => !string.IsNullOrEmpty(candidate.FieldName)))
            {
                var name = candidate.FieldName!;
                var item = new MenuItem
                {
                    Header = name,
                    IsCheckable = true,
                    IsChecked = gridView.Columns.Contains(candidate),
                    StaysOpenOnClick = true
                };
                item.Click += (_, _) => SetColumnHidden(gridView, name, !item.IsChecked);
                columnsMenu.Items.Add(item);
            }
            menu.Items.Add(columnsMenu);

            menu.Items.Add(new Separator());
            var showAll = new MenuItem
            {
                Header = Strings.Get("ShowAllColumns"),
                IsEnabled = _hiddenColumns.Count > 0 || settings.HiddenColumns.Count > 0
            };
            showAll.Click += (_, _) => settings.ShowAllColumns();
            menu.Items.Add(showAll);

            return menu;
        }

        private static T? FindAncestor<T>(DependencyObject? source) where T : DependencyObject
        {
            while (source != null && source is not T)
                source = source is Visual or Visual3D ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source);
            return source as T;
        }

        private bool EnsureColumnSettings(System.Windows.Controls.GridView gridView)
        {
            EnsureColumnLayout(gridView);

            if (!ReferenceEquals(gridView, _settingsGridView))
            {
                DetachColumnWidthHandlers();
                _settingsGridView = gridView;
                _haveExternalColumnSettings = null;
                _contentFitDone = false;
            }

            if (_haveExternalColumnSettings == null)
            {
                var columnSettings = ColumnSettings;
                if (columnSettings?.ColumnWidths is { } storedWidths &&
                    storedWidths.Length != _allColumns.Count)
                {
                    columnSettings.ColumnWidths = null;
                }

                _haveExternalColumnSettings = _allColumns.All(column =>
                    double.IsFinite(column.Width) && column.Width > 0);

                if (columnSettings != null)
                {
                    foreach (var column in _allColumns)
                        AttachColumnWidthHandler(column);
                }
            }

            return _haveExternalColumnSettings != true;
        }

        private void AttachColumnWidthHandler(GridViewColumn column)
        {
            if (column is not INotifyPropertyChanged notifyPropertyChanged)
                return;
            if (_columnWidthHandlers.Any(entry => ReferenceEquals(entry.Column, notifyPropertyChanged)))
                return;

            var capturedGridView = _settingsGridView;
            if (capturedGridView == null)
                return;

            PropertyChangedEventHandler handler = (_, args) =>
            {
                if (args.PropertyName != "ActualWidth")
                    return;

                if (!ReferenceEquals(capturedGridView, View))
                    return;

                StoreColumnWidths(capturedGridView);
            };
            notifyPropertyChanged.PropertyChanged += handler;
            _columnWidthHandlers.Add((notifyPropertyChanged, handler));
        }

        private void StoreColumnWidths(System.Windows.Controls.GridView gridView)
        {
            if (!_contentFitDone || !IsLoaded || !IsVisible || ColumnSettings is not { } settings)
                return;

            var columns = ReferenceEquals(gridView, _layoutGridView) && _allColumns.Count > 0
                ? _allColumns
                : gridView.Columns.Cast<GridViewColumn>().ToList();
            var widths = columns.Select(column =>
                double.IsNaN(column.Width) ? column.ActualWidth : column.Width).ToArray();
            if (widths.All(width => double.IsFinite(width) && width > 0))
                settings.ColumnWidths = widths;
        }

        private void DetachColumnWidthHandlers()
        {
            foreach (var (column, handler) in _columnWidthHandlers)
                column.PropertyChanged -= handler;

            _columnWidthHandlers.Clear();
        }

        private VirtualizingStackPanel.VirtualizingStackPanel? GetPanel()
        {
            _panel ??= this.GetVisualChildren<VirtualizingStackPanel.VirtualizingStackPanel>().FirstOrDefault();
            return _panel;
        }
    }
}
