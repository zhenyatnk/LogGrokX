using System;
using System.Buffers;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using LogGrokX.Data;
using LogGrokX.Data.Index;

namespace LogGrokX;

public class TextModel : IReadOnlyList<StringRange>
{
    private const int DefaultCollapseToLines = 20;

    private readonly List<StringRange>? _textLines;
    private readonly StringRange? _sourceText;
    // Reference to the original (not truncated by BigLineSize) text used for copying.
    // Only a reference is kept; lines are re-tokenized on demand to avoid extra memory.
    private readonly string? _plainSource;
    private readonly Dictionary<int, StringRange>? _substitutions;
    private Dictionary<int, StringRange>? _previewSubstitutions;
    private readonly string? _originalStructuredSource;
    private string? _formattedStructuredText;
    private List<(int start, int length, StructuredTextKind kind)>? _originalStructuredRanges;
    private List<(int start, int length, StructuredTextKind kind)>? _formattedStructuredRanges;
    private Dictionary<int, (int start, int length)>? _indexedCollapsibleRanges;
    private Dictionary<int, StringRange>? _collapsedTextCache;
    private Dictionary<int, IReadOnlyList<(int collapsedStart, int formattedStart, int length)>>? _collapsedSegments;
    private Regex? _highlightRegex;
    private IReadOnlyList<(int start, int length, bool isWildcard)>? _originalHighlightRanges;

    public int UniqueId { get; }

    internal int CollapseLimit { get; }

    public List<(int start, int length)>? CollapsibleRanges { get; }

    public StringRange GetCollapsedTextSubstitution(int index)
    {
        if (_textLines is not { } textLines || CollapsibleRanges is not { } collapsibleRanges)
        {
            throw new InvalidOperationException();
        }

        if (_substitutions?.TryGetValue(index, out var result) ?? false)
        {
            return result;
        }

        if (_collapsedTextCache?.TryGetValue(index, out var cached) ?? false)
        {
            return cached;
        }

        _indexedCollapsibleRanges ??= collapsibleRanges.ToDictionary(
            static kv => kv.start, static kv => kv);

        var isTail = _previewSubstitutions?.ContainsKey(index) ?? false;
        var (start, length) = _indexedCollapsibleRanges[index];
        var end = Math.Min(start + length, textLines.Count);
        var builder = new StringBuilder();
        List<(int collapsedStart, int formattedStart, int length)>? segments =
            _originalStructuredSource == null ? null : new();
        for (var i = start; i < end; i++)
        {
            var lineRange = textLines[i];
            var line = lineRange.Span;
            var trimmed = i == start ? line.TrimEnd() : line.Trim();
            var leadingLength = i == start ? 0 : line.Length - line.TrimStart().Length;
            segments?.Add((builder.Length, lineRange.Start + leadingLength, trimmed.Length));
            if (isTail && i > start)
                builder.Append(Environment.NewLine);
            builder.Append(isTail ? line.TrimEnd() : trimmed);
        }

        var collapsedText = StringRange.FromString(builder.ToString());
        _collapsedTextCache ??= new Dictionary<int, StringRange>();
        _collapsedTextCache[index] = collapsedText;
        if (segments != null)
        {
            _collapsedSegments ??= new Dictionary<int, IReadOnlyList<(int collapsedStart, int formattedStart, int length)>>();
            _collapsedSegments[index] = segments;
        }
        return collapsedText;
    }

    public StringRange GetCollapsedTextPreview(int index, int maxLength)
    {
        if (maxLength <= 0)
            return StringRange.Empty;
        if (_textLines is not { } textLines || CollapsibleRanges is not { } collapsibleRanges)
            throw new InvalidOperationException();

        if (_previewSubstitutions?.TryGetValue(index, out var previewSubstitution) ?? false)
            return LimitPreview(previewSubstitution, maxLength);
        if (_substitutions?.TryGetValue(index, out var substitution) ?? false)
            return LimitPreview(substitution, maxLength);
        if (_collapsedTextCache?.TryGetValue(index, out var cached) ?? false)
            return LimitPreview(cached, maxLength);

        _indexedCollapsibleRanges ??= collapsibleRanges.ToDictionary(
            static kv => kv.start, static kv => kv);
        var (start, length) = _indexedCollapsibleRanges[index];
        var end = Math.Min(start + length, textLines.Count);
        var builder = new StringBuilder(Math.Min(maxLength + 1, 1024));
        for (var i = start; i < end && builder.Length <= maxLength; i++)
        {
            var line = textLines[i].Span;
            var trimmed = i == start ? line.TrimEnd() : line.Trim();
            var remaining = maxLength + 1 - builder.Length;
            builder.Append(trimmed[..Math.Min(trimmed.Length, remaining)]);
        }

        return LimitPreview(StringRange.FromString(builder.ToString()), maxLength);
    }

    private static StringRange LimitPreview(StringRange text, int maxLength)
    {
        if (text.Length <= maxLength)
            return text;
        var result = maxLength >= 3
            ? text.Span[..(maxLength - 3)].ToString() + "..."
            : new string('.', maxLength);
        return StringRange.FromString(result);
    }

    internal bool TryGetOriginalText(int lineIndex, int start, int length, bool isCollapsed,
        out string? text)
    {
        text = null;
        if (_originalStructuredSource == null || _formattedStructuredText == null ||
            _originalStructuredRanges == null || _formattedStructuredRanges == null || _textLines == null ||
            start < 0 || length <= 0 ||
            isCollapsed && (_previewSubstitutions?.ContainsKey(lineIndex) ?? false))
            return false;

        int formattedStart;
        int formattedEnd;
        if (isCollapsed)
        {
            if (GetCollapsedTextSubstitution(lineIndex).IsEmpty ||
                _collapsedSegments?.TryGetValue(lineIndex, out var segments) != true ||
                !TryGetCollapsedRange(segments!, start, length, out formattedStart, out formattedEnd))
                return false;
        }
        else
        {
            if ((uint)lineIndex >= (uint)_textLines.Count || start > _textLines[lineIndex].Length - length)
                return false;
            formattedStart = _textLines[lineIndex].Start + start;
            formattedEnd = formattedStart + length;
        }

        for (var i = 0; i < _formattedStructuredRanges.Count; i++)
        {
            var formattedRange = _formattedStructuredRanges[i];
            if (formattedStart < formattedRange.start || formattedEnd > formattedRange.start + formattedRange.length)
                continue;

            var originalRange = _originalStructuredRanges[i];
            var originalText = _originalStructuredSource.Substring(originalRange.start, originalRange.length);
            var formattedText = _formattedStructuredText.Substring(formattedRange.start, formattedRange.length);
            return StructuredSourceMap.TryCreate(originalRange.kind, originalText, formattedText, out var map) &&
                   map!.TryGetSubstring(formattedStart - formattedRange.start,
                       formattedEnd - formattedStart, out text);
        }

        return false;
    }

    private static bool TryGetCollapsedRange(
        IReadOnlyList<(int collapsedStart, int formattedStart, int length)> segments,
        int start, int length, out int formattedStart, out int formattedEnd)
    {
        formattedStart = 0;
        formattedEnd = 0;
        var haveStart = false;
        var haveEnd = false;
        var end = start + length - 1;
        foreach (var (collapsedStart, segmentFormattedStart, segmentLength) in segments)
        {
            var collapsedEnd = collapsedStart + segmentLength;
            if (!haveStart && start >= collapsedStart && start < collapsedEnd)
            {
                formattedStart = segmentFormattedStart + start - collapsedStart;
                haveStart = true;
            }

            if (end >= collapsedStart && end < collapsedEnd)
            {
                formattedEnd = segmentFormattedStart + end - collapsedStart + 1;
                haveEnd = true;
            }
        }

        return haveStart && haveEnd;
    }

    internal IReadOnlyList<(int start, int length, bool isWildcard)> GetOriginalHighlightRanges(int lineIndex,
        bool isCollapsed, Regex regex)
    {
        if (_originalStructuredSource == null || _formattedStructuredText == null ||
            _originalStructuredRanges == null || _formattedStructuredRanges == null || _textLines == null ||
            (uint)lineIndex >= (uint)_textLines.Count ||
            isCollapsed && (_previewSubstitutions?.ContainsKey(lineIndex) ?? false))
            return Array.Empty<(int start, int length, bool isWildcard)>();

        if (!ReferenceEquals(regex, _highlightRegex))
        {
            _highlightRegex = regex;
            _originalHighlightRanges = BuildOriginalHighlightRanges(regex);
        }

        var result = new List<(int start, int length, bool isWildcard)>();
        if (isCollapsed)
        {
            if (GetCollapsedTextSubstitution(lineIndex).IsEmpty ||
                _collapsedSegments?.TryGetValue(lineIndex, out var segments) != true)
                return result;

            foreach (var range in _originalHighlightRanges!)
                foreach (var (collapsedStart, formattedStart, segmentLength) in segments!)
                {
                    var start = Math.Max(range.start, formattedStart);
                    var end = Math.Min(range.start + range.length, formattedStart + segmentLength);
                    if (end > start)
                        result.Add((collapsedStart + start - formattedStart, end - start, range.isWildcard));
                }
        }
        else
        {
            var line = _textLines[lineIndex];
            foreach (var range in _originalHighlightRanges!)
            {
                var start = Math.Max(range.start, line.Start);
                var end = Math.Min(range.start + range.length, line.End);
                if (end > start)
                    result.Add((start - line.Start, end - start, range.isWildcard));
            }
        }

        return result;
    }

    private IReadOnlyList<(int start, int length, bool isWildcard)> BuildOriginalHighlightRanges(Regex regex)
    {
        var result = new List<(int start, int length, bool isWildcard)>();
        var maps = new StructuredSourceMap?[_originalStructuredRanges!.Count];
        for (var i = 0; i < maps.Length; i++)
        {
            var originalRange = _originalStructuredRanges[i];
            var formattedRange = _formattedStructuredRanges![i];
            StructuredSourceMap.TryCreate(originalRange.kind,
                _originalStructuredSource!.Substring(originalRange.start, originalRange.length),
                _formattedStructuredText!.Substring(formattedRange.start, formattedRange.length),
                out maps[i]);
        }

        var highlightPattern = SearchHighlightPattern.For(regex);
        try
        {
            foreach (Match match in regex.Matches(_originalStructuredSource!))
            {
                if (match.Length == 0 || MapSourceRange(maps, match.Index, match.Length) is not { } wholeRange)
                    continue;

                var wildcardRanges = new List<(int start, int length)>();
                if (highlightPattern.GetWildcardRanges(match) is { } sourceWildcards)
                    foreach (var wildcard in sourceWildcards)
                        if (MapSourceRange(maps, match.Index + wildcard.start, wildcard.length) is { } formattedWildcard)
                            wildcardRanges.Add(formattedWildcard);

                foreach (var range in SearchHighlightPattern.Subtract(wholeRange, wildcardRanges))
                    result.Add((range.start, range.length, false));
                foreach (var range in wildcardRanges)
                    result.Add((range.start, range.length, true));
            }
        }
        catch (RegexMatchTimeoutException)
        {
        }

        return result;
    }

    private (int start, int length)? MapSourceRange(StructuredSourceMap?[] maps, int sourceStart, int sourceLength)
    {
        var sourceEnd = sourceStart + sourceLength;
        var first = -1;
        var last = -1;
        for (var i = 0; i < _originalStructuredRanges!.Count; i++)
        {
            var range = _originalStructuredRanges[i];
            if (sourceStart >= range.start + range.length || sourceEnd <= range.start)
                continue;
            if (first < 0) first = i;
            last = i;
        }

        if (first < 0) return null;
        for (var i = first; i <= last; i++)
            if (maps[i] == null)
                return null;

        var formattedStart = 0;
        var formattedEnd = 0;
        var firstRange = _originalStructuredRanges[first];
        if (sourceStart < firstRange.start)
            formattedStart = MapPlainSourcePosition(sourceStart);
        else if (!TryGetFormattedStructuredRange(maps, first, sourceStart - firstRange.start,
                     Math.Min(sourceEnd, firstRange.start + firstRange.length) - sourceStart,
                     out formattedStart, out _))
            return null;

        var lastRange = _originalStructuredRanges[last];
        if (sourceEnd > lastRange.start + lastRange.length)
            formattedEnd = MapPlainSourcePosition(sourceEnd);
        else
        {
            var start = Math.Max(sourceStart, lastRange.start);
            if (!TryGetFormattedStructuredRange(maps, last, start - lastRange.start, sourceEnd - start,
                    out _, out formattedEnd))
                return null;
        }

        return formattedEnd > formattedStart ? (formattedStart, formattedEnd - formattedStart) : null;
    }

    private bool TryGetFormattedStructuredRange(StructuredSourceMap?[] maps, int index, int sourceStart, int sourceLength,
        out int formattedStart, out int formattedEnd)
    {
        formattedStart = 0;
        formattedEnd = 0;
        if (maps[index]?.TryGetFormattedRange(sourceStart, sourceLength, out var start, out var length) != true)
            return false;
        var formattedRange = _formattedStructuredRanges![index];
        formattedStart = formattedRange.start + start;
        formattedEnd = formattedStart + length;
        return true;
    }

    private int MapPlainSourcePosition(int sourcePosition)
    {
        var offset = 0;
        for (var i = 0; i < _originalStructuredRanges!.Count; i++)
        {
            var originalRange = _originalStructuredRanges[i];
            if (sourcePosition < originalRange.start)
                return sourcePosition + offset;
            var formattedRange = _formattedStructuredRanges![i];
            offset = formattedRange.start + formattedRange.length - originalRange.start - originalRange.length;
        }

        return sourcePosition + offset;
    }

    public IEnumerator<StringRange> GetEnumerator()
    {
        for (var i = 0; i < Count; i++)
        {
            yield return this[i];
        }
    }

    IEnumerator IEnumerable.GetEnumerator()
    {
        return GetEnumerator();
    }

    public int Count => _textLines?.Count ?? 1;

    public StringRange this[int index]
    {
        get
        {
            var textLines = _textLines;

            if (textLines == null)
            {
                return (index, _sourceText) switch
                {
                    (0, { } value) => value,
                    _ => throw new InvalidOperationException(),
                };
            }

            return textLines[index];
        }
    }

    public TextModel(int uniqueId, string source) : this(uniqueId, source, false, TextOptions.Default) { }

    internal TextModel(int uniqueId, string source, bool enableOriginalTextSearch, TextOptions viewSettings)
    {
        var collapseLimit = viewSettings.CollapseToLines > 0
            ? viewSettings.CollapseToLines
            : DefaultCollapseToLines;
        CollapseLimit = collapseLimit;
        UniqueId = uniqueId;
        var structuredRanges = TextOperations.GetStructuredRanges(source);
        if (structuredRanges.Count != 0)
        {
            if (enableOriginalTextSearch)
                _originalStructuredSource = source;
            (_textLines, CollapsibleRanges) = GetStructuredProperties(source, structuredRanges, collapseLimit);
            return;
        }

        _sourceText = StringRange.FromString(TextOperations.Normalize(source, viewSettings));
        _plainSource = source;
        if (source.Length >= viewSettings.BigLineSize || !StringRange.FromString(source).IsSingleLine())
        {
            var normalizationSettings = viewSettings;
            var sourceLineCount = 0;
            var textLines = source.Tokenize()
                .SelectMany(line =>
                {
                    sourceLineCount++;
                    return TextOperations.Normalize(line, normalizationSettings).Tokenize();
                })
                .ToList();
            if (textLines.Count > 1)
            {
                _textLines = textLines;
            }

            if (sourceLineCount - 1 > collapseLimit)
            {
                var linesToCollapse = textLines.Count - collapseLimit;
                if (linesToCollapse > 0)
                {
                    CollapsibleRanges = new List<(int start, int length)>
                    {
                        (collapseLimit, linesToCollapse)
                    };

                    _substitutions = new Dictionary<int, StringRange>()
                    {
                        { collapseLimit, StringRange.FromString(Localization.Strings.Format("MoreLines", linesToCollapse)) }
                    };
                }
            }
        }
    }

    private (List<StringRange> textLines, List<(int start, int length)> collapsibleRanges)
        GetStructuredProperties(string source, List<(int start, int length, StructuredTextKind kind)> structuredRanges,
            int collapseLimit)
    {
        var (text, formattedRanges) = TextOperations.FormatInlineStructured(source, structuredRanges,
            out var embeddedXmlRanges);
        if (_originalStructuredSource != null)
        {
            _formattedStructuredText = text;
            _originalStructuredRanges = structuredRanges;
            _formattedStructuredRanges = formattedRanges;
        }
        var (lines, ranges) = GetCollapsibleRanges(text, formattedRanges, embeddedXmlRanges);
        if (structuredRanges.Count > 1)
            AddStructuredTail(lines, formattedRanges, ranges, collapseLimit);
        return (lines, ranges);
    }

    private void AddStructuredTail(List<StringRange> lines,
        List<(int start, int length, StructuredTextKind kind)> formattedRanges,
        List<(int start, int length)> ranges, int collapseLimit)
    {
        var lineCount = lines.Count;
        if (lineCount - 1 <= collapseLimit)
            return;

        var hiddenIntervals = ranges
            .Where(range => range.length > 1)
            .Select(range => (start: range.start + 1, end: range.start + range.length - 1))
            .OrderBy(interval => interval.start)
            .ToList();
        var mergedHidden = new List<(int start, int end)>();
        foreach (var interval in hiddenIntervals)
        {
            if (mergedHidden.Count > 0 && interval.start <= mergedHidden[^1].end + 1)
            {
                var last = mergedHidden[^1];
                mergedHidden[^1] = (last.start, Math.Max(last.end, interval.end));
            }
            else
            {
                mergedHidden.Add(interval);
            }
        }

        var hiddenCount = mergedHidden.Sum(interval => interval.end - interval.start + 1);
        var visibleCount = lineCount - hiddenCount;
        if (visibleCount - 1 <= collapseLimit)
            return;

        int GetLineNumber(int position)
        {
            var found = lines.BinarySearch(position, static (range, p) => range.Start.CompareTo(p));
            return found >= 0 ? found : ~found - 1;
        }

        var tailStart = -1;
        var hiddenIndex = 0;
        var hiddenBeforePrevious = 0;
        foreach (var (start, _, _) in formattedRanges)
        {
            var startLine = GetLineNumber(start);
            while (hiddenIndex < mergedHidden.Count && mergedHidden[hiddenIndex].end < startLine)
            {
                var (hiddenStart, hiddenEnd) = mergedHidden[hiddenIndex];
                hiddenBeforePrevious += hiddenEnd - hiddenStart + 1;
                hiddenIndex++;
            }

            var hiddenBefore = hiddenBeforePrevious;
            if (hiddenIndex < mergedHidden.Count && mergedHidden[hiddenIndex].start < startLine)
                hiddenBefore += Math.Min(startLine, mergedHidden[hiddenIndex].end + 1) -
                                mergedHidden[hiddenIndex].start;
            var visiblePosition = startLine - hiddenBefore;
            if (visiblePosition >= collapseLimit)
            {
                tailStart = startLine;
                break;
            }
        }

        if (tailStart < 0)
            return;
        var tailLength = lineCount - tailStart;
        if (tailLength < 2)
            return;

        var existingIndex = ranges.FindIndex(range => range.start == tailStart);
        if (existingIndex >= 0)
        {
            if (ranges[existingIndex].length > tailLength)
                return;
            ranges[existingIndex] = (tailStart, tailLength);
        }
        else
        {
            ranges.Add((tailStart, tailLength));
        }

        _previewSubstitutions ??= new Dictionary<int, StringRange>();
        _previewSubstitutions[tailStart] = StringRange.FromString(Localization.Strings.Format("MoreLines", tailLength));
    }

    private static readonly SearchValues<char> StructuredScanChars = SearchValues.Create("{}[]\"/");

    private static (List<StringRange> textLines, List<(int start, int length)> ranges)
        GetCollapsibleRanges(string source, List<(int start, int length, StructuredTextKind kind)> structuredRanges,
            IReadOnlyList<(int start, int length)> embeddedXmlRanges)
    {
        var lines = source.Tokenize().ToList();
        var lengthsByStart = new Dictionary<int, int>();

        int GetLineNumber(int position)
        {
            var found = lines.BinarySearch(position, (s, p) => s.Start.CompareTo(p));
            return found >= 0 ? found : ~found - 1;
        }

        void AddInterval(int start, int length)
        {
            var startLine = GetLineNumber(start);
            var endLine = GetLineNumber(start + length);
            var lengthLines = endLine - startLine + 1;
            if (lengthLines > 1 && lengthLines > lengthsByStart.GetValueOrDefault(startLine))
                lengthsByStart[startLine] = lengthLines;
        }

        var bracesStack = new Stack<(char brace, int position)>();

        int PopChar(char ch)
        {
            if (!bracesStack.TryPeek(out var prev) || prev.brace != ch)
                return -1;

            bracesStack.Pop();
            return prev.position;
        }

        foreach (var (offset, length) in embeddedXmlRanges)
            foreach (var (open, close) in TextOperations.GetXmlElementRanges(source.AsSpan(offset, length)))
                AddInterval(open + offset, close - open);

        foreach (var (offset, length, kind) in structuredRanges)
        {
            var span = source.AsSpan(offset, length);

            if (kind == StructuredTextKind.Xml)
            {
                foreach (var (open, close) in TextOperations.GetXmlElementRanges(span))
                    AddInterval(open + offset, close - open);
                continue;
            }

            bracesStack.Clear();
            var position = 0;
            while (position < length)
            {
                var next = span[position..].IndexOfAny(StructuredScanChars);
                if (next < 0)
                    break;
                position += next;
                var current = span[position];

                if (current == '"')
                {
                    position = SkipString(span, position);
                    continue;
                }

                if (current == '/' && position + 1 < length)
                {
                    if (span[position + 1] == '/')
                    {
                        position = SkipLineComment(span, position);
                        continue;
                    }

                    if (span[position + 1] == '*')
                    {
                        position = SkipBlockComment(span, position);
                        continue;
                    }
                }

                switch (current)
                {
                    case '{':
                    case '[':
                        bracesStack.Push((current, position));
                        break;
                    case '}':
                    case ']':
                        var start = PopChar(current == ']' ? '[' : '{');
                        if (start >= 0)
                            AddInterval(start + offset, position - start);
                        break;
                }

                position++;
            }
        }

        return (lines, lengthsByStart.Select(static range => (range.Key, range.Value)).ToList());

        static int SkipString(ReadOnlySpan<char> span, int position)
        {
            position++;
            while (position < span.Length)
            {
                var next = span[position..].IndexOfAny('"', '\\');
                if (next < 0)
                    break;

                position += next;
                if (span[position] == '"')
                    return position + 1;

                position += 2;
            }

            return span.Length;
        }

        static int SkipLineComment(ReadOnlySpan<char> span, int position)
        {
            var newline = span[position..].IndexOfAny('\r', '\n');
            return newline < 0 ? span.Length : position + newline;
        }

        static int SkipBlockComment(ReadOnlySpan<char> span, int position)
        {
            var end = span[(position + 2)..].IndexOf("*/");
            return end < 0 ? span.Length : position + 2 + end + 2;
        }
    }

    public string GetDisplayedText(IReadOnlySet<int>? collapsedLines)
    {
        if (_textLines == null)
            return _plainSource != null
                ? TrimLine(_plainSource)
                : (_sourceText?.ToString() ?? string.Empty).TrimEnd();

        // Plain multi-line text: the only collapsible range is the "More N lines >>>" tail,
        // which must not affect copying, so the whole original text is returned.
        if (_plainSource != null)
            return string.Join(Environment.NewLine,
                _plainSource.Tokenize().Select(l => TrimLine(l.ToString()))).TrimEnd();

        var collapsedRanges = CollapsibleRanges == null || collapsedLines == null
            ? null
            : CollapsibleRanges.Where(r => collapsedLines.Contains(r.start))
                .ToDictionary(r => r.start, r => r.length);

        var builder = new StringBuilder();
        for (var i = 0; i < _textLines.Count; i++)
        {
            if (collapsedRanges != null && collapsedRanges.TryGetValue(i, out var length))
            {
                var substitution = GetCollapsedTextSubstitution(i);
                builder.Append(substitution.IsEmpty
                    ? _textLines[i].ToString().TrimEnd().TrimEnd('{') + "{...}"
                    : substitution.ToString());
                i += length - 1;
            }
            else
            {
                builder.Append(_textLines[i].ToString());
            }

            if (i < _textLines.Count - 1)
                builder.Append(Environment.NewLine);
        }

        return builder.ToString().TrimEnd();
    }

    private static string TrimLine(string line) => line.TrimEnd('\0').TrimEnd();

    public override string ToString()
    {
        return _sourceText?.ToString() ?? "<null>";
    }
}
