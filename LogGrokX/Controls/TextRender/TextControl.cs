using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using LogGrokX.Data;
using LogGrokX.Diagnostics;

namespace LogGrokX.Controls.TextRender;

public class TextControl : Control
{
    private readonly TextView _textView;
    private Point? _startSelectionPoint;
    private bool _altClickAppended;
    private Rect? _altHoverBounds;
    private double[]? _lineOffsets;
    private Window? _window;
    private ScrollViewer? _scrollViewer;

    public static readonly DependencyProperty TextLinesProperty = DependencyProperty.Register(
        "TextLines", typeof(IList<(GlyphLine glyphLine, bool isCollapsible)>),
        typeof(TextControl), new FrameworkPropertyMetadata(
            default(IList<(GlyphLine textLine, bool isCollapsible)>?),
            FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender,
            static (d, _) => ((TextControl)d).OnTextLinesChanged()));

    public IList<(GlyphLine glyphLine, bool isCollapsible)>? TextLines
    {
        get => (IList<(GlyphLine, bool)>?)GetValue(TextLinesProperty);
        set => SetValue(TextLinesProperty, value);
    }

    internal Rect? AltHoverBounds => _altHoverBounds;
    internal double[]? LineOffsets => _lineOffsets;

    public TextControl(TextView textView)
    {
        _textView = textView;
        Unloaded += OnUnloaded;
    }

    internal void OnTextLinesChanged()
    {
        ClearAltHover();
        _cachedStringRanges = null;
        _cachedRegex = null;
        _cachedClippingRect = null;
        _cachedGeometry = null;
        _cachedWildcardGeometry = null;

        var textLines = TextLines;
        if (textLines == null)
        {
            _lineOffsets = null;
            return;
        }

        _lineOffsets = new double[textLines.Count + 1];
        for (var i = 0; i < textLines.Count; i++)
            _lineOffsets[i + 1] = _lineOffsets[i] + textLines[i].glyphLine.AdvanceHeight;
    }

    internal static (int first, int last) GetVisibleLineRange(double[]? offsets, Rect? clippingRect, int lineCount)
    {
        if (lineCount <= 0 || clippingRect is { IsEmpty: true })
            return (0, 0);
        if (clippingRect == null || offsets == null || offsets.Length < lineCount + 1)
            return (0, lineCount);

        var clip = clippingRect.Value;
        var top = Math.Min(clip.Top, clip.Bottom);
        var bottom = Math.Max(clip.Top, clip.Bottom);

        int LowerBound(double value)
        {
            var low = 0;
            var high = offsets.Length;
            while (low < high)
            {
                var mid = low + (high - low) / 2;
                if (offsets[mid] < value)
                    low = mid + 1;
                else
                    high = mid;
            }
            return low;
        }

        int UpperBound(double value)
        {
            var low = 0;
            var high = offsets.Length;
            while (low < high)
            {
                var mid = low + (high - low) / 2;
                if (offsets[mid] <= value)
                    low = mid + 1;
                else
                    high = mid;
            }
            return low;
        }

        var first = Math.Clamp(LowerBound(top) - 1, 0, lineCount - 1);
        var last = Math.Clamp(UpperBound(bottom), first + 1, lineCount);
        return (first, last);
    }

    protected override Size MeasureOverride(Size constraint)
    {
        var textLines = TextLines;
        if (textLines == null) return new Size(0, 0);
        var height = 0.0;
        var width = 0.0;
        foreach (var textLine in textLines)
        {
            height += textLine.glyphLine.AdvanceHeight;
            width = Math.Max(width, textLine.glyphLine.Size.Width
                                    + GetHorizontalOffset(textLine));
        }

        return new Size(width, height);
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        var perfStart = Stopwatch.GetTimestamp();
        var allocStart = PerfProbe.AllocMark();
        var textLines = TextLines;
        if (textLines == null)
        {
            PerfProbe.RecordRender(perfStart);
            return;
        }

        var clippingRect = _textView.GetClippingRect();
        var (highlightGeometries, wildcardGeometries) =
            GetHighlightGeometrySet(textLines, TextView.GetHighlightRegex(_textView), clippingRect);

        if (wildcardGeometries != null)
        {
            var wildcardBrush = _textView.WildcardHighlightBrush;
            drawingContext.DrawGeometry(wildcardBrush,
                new Pen(wildcardBrush, 0),
                wildcardGeometries);
        }

        if (highlightGeometries != null)
        {
            var highlightBrush = _textView.HighlightBrush;
            drawingContext.DrawGeometry(highlightBrush,
                new Pen(highlightBrush, 0),
                highlightGeometries);
        }

        var selectionGeometries = GetSelectionGeometries(textLines, clippingRect);
        if (selectionGeometries != null)
        {
            var selectionBrush = _textView.SelectionBrush;
            if (selectionBrush != null)
                drawingContext.DrawGeometry(selectionBrush,
                    null,
                    selectionGeometries);
        }

        if (_altHoverBounds is { } altHoverBounds && _textView.SelectionBrush is { } altHoverBrush)
        {
            drawingContext.DrawGeometry(altHoverBrush,
                null,
                GeometryFromRect(altHoverBounds));
        }

        var (firstLine, lastLine) = GetVisibleLineRange(_lineOffsets, clippingRect, textLines.Count);
        var verticalPosition = _lineOffsets?[firstLine] ?? 0.0;
        var pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var foreground = Foreground;
        for (var lineIndex = firstLine; lineIndex < lastLine; lineIndex++)
        {
            var textLine = textLines[lineIndex];
            var lineHeight = textLine.glyphLine.AdvanceHeight;
            if (IsLineVisible(clippingRect, verticalPosition, lineHeight))
            {
                textLine.glyphLine.Render(
                    new Point(GetHorizontalOffset(textLine),
                        Math.Round(verticalPosition * pixelsPerDip, MidpointRounding.ToEven) / pixelsPerDip),
                    foreground, drawingContext);
            }
            verticalPosition += lineHeight;
        }

        PerfProbe.RecordAlloc("textRender", allocStart, PerfProbe.AllocMark());
        PerfProbe.RecordRender(perfStart);
    }

    private static bool IsLineVisible(Rect? clippingRect, double verticalPosition, double height) =>
        clippingRect is not { } clip ||
        verticalPosition + height >= clip.Top && verticalPosition <= clip.Bottom;

    private double GetHorizontalOffset(bool isCollapsible)
    {
        return isCollapsible || TextView.GetUseFixedFoldingGutter(_textView)
            ? TextView.ExpanderMargin
            : 0.0;
    }

    private double GetHorizontalOffset((GlyphLine glyphLine, bool isCollapsible) textLine)
    {
        return GetHorizontalOffset(textLine.isCollapsible);
    }

    private List<StringRange>? _cachedStringRanges;
    private Regex? _cachedRegex;
    private Rect? _cachedClippingRect;
    private Geometry? _cachedGeometry;
    private Geometry? _cachedWildcardGeometry;

    internal Geometry? GetHighlightGeometries(IList<(GlyphLine glyphLine, bool isCollapsible)>? text, Regex? regex,
        Rect? clippingRect = null) =>
        GetHighlightGeometrySet(text, regex, clippingRect).bright;

    private (Geometry? bright, Geometry? wildcard) GetHighlightGeometrySet(
        IList<(GlyphLine glyphLine, bool isCollapsible)>? text, Regex? regex, Rect? clippingRect = null)
    {
        if (text == null || regex == null)
        {
            _cachedStringRanges = null;
            _cachedRegex = null;
            _cachedClippingRect = null;
            _cachedGeometry = null;
            _cachedWildcardGeometry = null;
            return (null, null);
        }

        bool CanUseCachedGeometry(IList<(GlyphLine glyphLine, bool isCollapsible)> text, Regex regex)
        {
            if (regex != _cachedRegex || clippingRect != _cachedClippingRect)
                return false;

            if (text.Count != _cachedStringRanges?.Count)
                return false;

            return !_cachedStringRanges.Where((t, i) => !text[i].glyphLine.Text.Equals(t)).Any();
        }

        if (CanUseCachedGeometry(text, regex))
            return (_cachedGeometry, _cachedWildcardGeometry);

        (_cachedGeometry, _cachedWildcardGeometry) = GetDrawingGeometriesUncached(text, regex, clippingRect);
        _cachedRegex = regex;
        _cachedClippingRect = clippingRect;
        _cachedStringRanges?.Clear();
        _cachedStringRanges ??= new List<StringRange>(text.Count);
        foreach (var (glyphLine, _) in text)
        {
            _cachedStringRanges.Add(glyphLine.Text);
        }

        return (_cachedGeometry, _cachedWildcardGeometry);
    }

    private (Geometry? bright, Geometry? wildcard) GetDrawingGeometriesUncached(
        IList<(GlyphLine glyphLine, bool isCollapsible)>? textLines, Regex? regex, Rect? clippingRect)
    {
        if (textLines == null || regex == null || textLines.Count == 0)
            return (null, null);

        var accumulatedGeometry = new GeometryGroup { FillRule = FillRule.Nonzero };
        var wildcardGeometry = new GeometryGroup { FillRule = FillRule.Nonzero };

        var y = 0.0;
        for (var lineIndex = 0; lineIndex < textLines.Count; lineIndex++)
        {
            var textLine = textLines[lineIndex];
            var glyphLine = textLine.glyphLine;
            var lineHeight = glyphLine.Size.Height;
            if (!IsLineVisible(clippingRect, y, lineHeight))
            {
                y += lineHeight;
                continue;
            }
            var line = glyphLine.Text.ToString();
            var ranges = _textView.GetHighlightRanges(lineIndex, line, regex);
            foreach (var (start, length, isWildcard) in ranges)
            {
                var startPoint = GetHorizontalOffset(textLine);
                var rect = glyphLine.GetTextBounds(new Point(startPoint, y), start, length);
                var geometry = GeometryFromRect(rect);
                (isWildcard ? wildcardGeometry : accumulatedGeometry).Children.Add(geometry);
            }

            y += lineHeight;
        }

        return (accumulatedGeometry, wildcardGeometry);
    }

    private Geometry GeometryFromRect(Rect rect) => new RectangleGeometry(
        Rect.Inflate(rect, new Size(2, 2)), 3, 3);

    private Geometry? GetSelectionGeometries(IList<(GlyphLine glyphLine, bool isCollapsible)>? textLines,
        Rect? clippingRect)
    {
        if (textLines == null) return null;

        GeometryGroup? accumulatedGeometry = null; // = new GeometryGroup {FillRule = FillRule.Nonzero};

        var (firstLine, lastLine) = GetVisibleLineRange(_lineOffsets, clippingRect, textLines.Count);
        var verticalOffset = _lineOffsets?[firstLine] ?? 0.0;

        for (var lineIndex = firstLine; lineIndex < lastLine; lineIndex++)
        {
            var (glyphLine, isCollapsible) = textLines[lineIndex];
            var lineHeight = glyphLine.AdvanceHeight;
            if (!IsLineVisible(clippingRect, verticalOffset, lineHeight))
            {
                verticalOffset += lineHeight;
                continue;
            }
            var selection = glyphLine.Selection;
            if (selection.HasValue)
            {
                var (start, length) = selection.Value;
                accumulatedGeometry ??= new GeometryGroup { FillRule = FillRule.Nonzero };

                var rect = glyphLine.GetTextBounds(new Point(GetHorizontalOffset(isCollapsible), verticalOffset), start,
                    length);
                var geometry = GeometryFromRect(rect);

                accumulatedGeometry.Children.Add(geometry);
            }

            verticalOffset += lineHeight;
        }

        return accumulatedGeometry;
    }

    #region Selection support

    internal void CancelSelection()
    {
        _startSelectionPoint = null;
        _altClickAppended = false;
        if (IsMouseCaptured)
        {
            ReleaseMouseCapture();
            UpdateCursor();
        }

        if (!string.IsNullOrEmpty(_textView.SelectedText))
            _textView.SelectedText = string.Empty;
    }

    private void UpdateSelection(IList<(GlyphLine glyphLine, bool isCollapsible)>? textLines,
        Point startSelectionPoint, Point endSelectionPoint)
    {
        if (textLines == null ||
            textLines.Count == 0)
        {
            return;
        }

        var textPosition1 = GetTextPosition(startSelectionPoint, textLines);
        var textPosition2 = GetTextPosition(endSelectionPoint, textLines);
        var (upperPosition, lowerPosition) =
            textPosition1.lineNumber < textPosition2.lineNumber
                ? (textPosition1, textPosition2)
                : (textPosition2, textPosition1);

        var selectionChanged = false;
        for (var currentLine = 0; currentLine < textLines.Count; currentLine++)
        {
            var glyphLine = textLines[currentLine].glyphLine;

            if (currentLine < upperPosition.lineNumber || currentLine > lowerPosition.lineNumber)
            {
                selectionChanged |= glyphLine.ResetSelection();
                continue;
            }

            var leftPosition = currentLine == upperPosition.lineNumber
                ? upperPosition.textPosition
                : 0;

            var rightPosition = currentLine == lowerPosition.lineNumber
                ? lowerPosition.textPosition
                : glyphLine.Text.Length;

            if (leftPosition == rightPosition)
                selectionChanged |= glyphLine.ResetSelection();
            else
                selectionChanged |= glyphLine.SetSelection(Math.Min(leftPosition, rightPosition),
                    Math.Abs(rightPosition - leftPosition));
        }

        if (!selectionChanged) return;

        InvalidateVisual();
    }

    private static int GetLineByVerticalPosition(double verticalPosition,
        IList<(GlyphLine glyphLine, bool isCollapsible)> lines)
    {
        if (verticalPosition < 0)
            return 0;
        var currentVerticalOffset = 0.0;
        for (var i = 0; i < lines.Count; i++)
        {
            var height = lines[i].glyphLine.AdvanceHeight;
            if (verticalPosition >= currentVerticalOffset
                && verticalPosition < currentVerticalOffset + height)
            {
                return i;
            }

            currentVerticalOffset += height;
        }

        return lines.Count - 1;
    }

    private (int lineNumber, int textPosition) GetTextPosition(Point point,
        IList<(GlyphLine glyphLine, bool isCollapsible)> lines)
    {
        var y = GetLineByVerticalPosition(point.Y, lines);
        var (glyphLine, isCollapsible) = lines[y];
        var x = glyphLine.GetNearestTextPosition(point.X - GetHorizontalOffset(isCollapsible));
        return (y, x);
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        Focus();
        if (e.ChangedButton == MouseButton.Left)
        {
            if (HandleAltClick(e.GetPosition(this), e.ClickCount, Keyboard.Modifiers))
            {
                e.Handled = true;
                return;
            }

            if (e.ClickCount == 1)
            {
                _startSelectionPoint = e.GetPosition(this);
            }

            if (e.ClickCount == 2 && TextLines is { } textLines)
            {
                _startSelectionPoint = null;
                var point = e.GetPosition(this);
                SelectWordUnderPoint(point, textLines);
            }
        }

        base.OnMouseDown(e);
    }

    internal bool HandleAltClick(Point point, int clickCount, ModifierKeys modifiers)
    {
        if (modifiers != ModifierKeys.Alt)
        {
            _altClickAppended = false;
            return false;
        }

        _startSelectionPoint = null;
        if (TextLines is { Count: > 0 } && (clickCount == 1 || !_altClickAppended))
            AppendTermUnderPointToSearch(point);
        _altClickAppended = true;
        return true;
    }

    private void SelectWordUnderPoint(Point point, IList<(GlyphLine glyphLine, bool isCollapsible)> textLines)
    {
        var (lineNumber, position) = GetTextPosition(point, textLines);
        var (line, _) = textLines[lineNumber];
        var (start, length) = GetWordSelectionRange(line.Text, position);
        line.SetSelection(start, length);
        InvalidateVisual();
        _textView.SelectedText = line.Text.Span.Slice(start, length).ToString();
    }

    private void AppendTermUnderPointToSearch(Point point)
    {
        if (GetTermTextAtPoint(point) is not { } term) return;
        if (RoutedCommands.AppendToSearch.CanExecute(term, this))
            RoutedCommands.AppendToSearch.Execute(term, this);
    }

    internal string? GetTermTextAtPoint(Point point)
    {
        if (TextLines is not { Count: > 0 } textLines ||
            GetTermRangeAtPoint(point, textLines) is not var (lineNumber, start, length))
            return null;

        var line = textLines[lineNumber].glyphLine;
        var displayedTerm = line.Text.Span.Slice(start, length).ToString();
        return _textView.GetOriginalTerm(lineNumber, start, length) ?? displayedTerm;
    }

    private (int lineNumber, int start, int length)? GetTermRangeAtPoint(Point point,
        IList<(GlyphLine glyphLine, bool isCollapsible)> textLines)
    {
        var (lineNumber, _) = GetTextPosition(point, textLines);
        var (line, isCollapsible) = textLines[lineNumber];
        var position = line.GetCharacterIndexAtPosition(point.X - GetHorizontalOffset(isCollapsible));
        if (position < 0) return null;
        if (SearchTermExtractor.GetTermRange(line.Text.Span, position) is not var (start, length)) return null;
        return (lineNumber, start, length);
    }

    internal void UpdateAltHover(Point point, ModifierKeys modifiers)
    {
        Rect? altHoverBounds = null;
        if (modifiers == ModifierKeys.Alt && TextLines is { Count: > 0 } textLines &&
            GetTermRangeAtPoint(point, textLines) is var (lineNumber, start, length))
        {
            var verticalPosition = 0.0;
            for (var i = 0; i < lineNumber; i++)
                verticalPosition += textLines[i].glyphLine.AdvanceHeight;

            var (line, isCollapsible) = textLines[lineNumber];
            altHoverBounds = line.GetTextBounds(
                new Point(GetHorizontalOffset(isCollapsible), verticalPosition), start, length);
        }

        SetAltHoverBounds(altHoverBounds);
    }

    internal void ClearAltHover() => SetAltHoverBounds(null);

    private void SetAltHoverBounds(Rect? bounds)
    {
        if (_altHoverBounds == bounds) return;
        _altHoverBounds = bounds;
        InvalidateVisual();
    }

    private static (int start, int length) GetWordSelectionRange(StringRange lineText, int position)
    {
        var span = lineText.Span;
        var left = position;

        bool IsWordPart(char ch) => ch == '_' || char.IsLetterOrDigit(ch);

        while (left > 0 && IsWordPart(span[left - 1]))
        {
            left--;
        }

        if (position >= span.Length)
            return (left, span.Length - left);

        var right = position;
        while (right < span.Length - 1 && IsWordPart(span[right + 1]))
        {
            right++;
        }

        return (left, right - left + 1);
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        var startSelectionPoint = _startSelectionPoint;
        if (startSelectionPoint.HasValue)
        {
            _startSelectionPoint = null;
            ReleaseMouseCapture();
            UpdateCursor();
            var endPosition = e.GetPosition(this);
            var textLines = TextLines;
            UpdateSelection(textLines, startSelectionPoint.Value, endPosition);
            if (textLines != null)
                _textView.SelectedText = string.Join("\r\n",
                    textLines
                        .Where(line => line.glyphLine.Selection != null)
                        .Select(line =>
                        {
                            var str = line.glyphLine.Text.ToString();
                            var (start, length) = line.glyphLine.Selection ?? (0, 0);
                            return str.Substring(start, length);
                        }));
        }

        base.OnMouseUp(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_startSelectionPoint.HasValue && TextLines is { } textLines && textLines.Count != 0)
        {
            if (!IsMouseCaptured)
            {
                CaptureMouse();
            }

            if (!IsFocused)
            {
                Focus();
            }

            if (_startSelectionPoint is { } start)
                UpdateSelection(textLines, start, e.GetPosition(this));
        }

        UpdateAltHover(e.GetPosition(this), Keyboard.Modifiers);
        UpdateCursor();
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        if (!IsMouseCaptured)
        {
            _startSelectionPoint = null;
        }

        ClearAltHover();
        DetachHoverEvents();
        UpdateCursor();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseEnter(MouseEventArgs e)
    {
        AttachHoverEvents();
        UpdateAltHover(e.GetPosition(this), Keyboard.Modifiers);
        UpdateCursor();
        base.OnMouseEnter(e);
    }

    private void AttachHoverEvents()
    {
        DetachHoverEvents();

        _window = Window.GetWindow(this);
        if (_window != null)
        {
            _window.PreviewKeyDown += OnWindowPreviewKey;
            _window.PreviewKeyUp += OnWindowPreviewKey;
            _window.Deactivated += OnWindowDeactivated;
        }

        DependencyObject? parent = VisualTreeHelper.GetParent(this);
        while (parent != null)
        {
            if (parent is ScrollViewer scrollViewer)
            {
                _scrollViewer = scrollViewer;
                _scrollViewer.ScrollChanged += OnScrollChanged;
                break;
            }

            parent = VisualTreeHelper.GetParent(parent);
        }
    }

    private void DetachHoverEvents()
    {
        if (_window != null)
        {
            _window.PreviewKeyDown -= OnWindowPreviewKey;
            _window.PreviewKeyUp -= OnWindowPreviewKey;
            _window.Deactivated -= OnWindowDeactivated;
            _window = null;
        }

        if (_scrollViewer != null)
        {
            _scrollViewer.ScrollChanged -= OnScrollChanged;
            _scrollViewer = null;
        }
    }

    private void OnWindowPreviewKey(object sender, KeyEventArgs e) =>
        UpdateAltHover(Mouse.GetPosition(this), Keyboard.Modifiers);

    private void OnWindowDeactivated(object? sender, EventArgs e) => ClearAltHover();

    private void OnScrollChanged(object sender, ScrollChangedEventArgs e) => ClearAltHover();

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        ClearAltHover();
        DetachHoverEvents();
    }

    private void UpdateCursor()
    {
        if ((IsFocused && IsMouseOver) || IsMouseCaptured)
            Mouse.OverrideCursor = Cursors.IBeam;
        else if (Mouse.OverrideCursor != null)
            Mouse.OverrideCursor = null;
    }

    protected override void OnLostFocus(RoutedEventArgs e)
    {
        if (TextLines is { } textLines)
        {
            foreach (var (line, _) in textLines)
            {
                line.ResetSelection();
            }

            InvalidateVisual();
        }

        base.OnLostFocus(e);
    }

    #endregion
}