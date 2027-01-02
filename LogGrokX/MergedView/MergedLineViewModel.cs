using System;
using System.Collections.Generic;
using LogGrokX.Controls.TextRender;
using LogGrokX.Data;

namespace LogGrokX.MergedView
{
    public sealed class MergedLineViewModel : BaseLogLineViewModel, IThreadGroupedItem
    {
        private readonly string _transformedText;
        private readonly bool _readUnavailable;
        private ParseResult? _parseResult;
        private LinePartViewModel?[]? _parts;
        private LinePartViewModel? _text;
        private readonly DecodedPartsState? _decodedParts;

        public MergedLineViewModel(MergedDocumentItem source, MergedLineRef line, string? text, int mergedIndex = -1,
            DecodedPartsState? decodedParts = null)
            : base(line.LineNumber, source.Document.MarkedLines, source.Document.DisplaySettings)
        {
            Source = source;
            _decodedParts = decodedParts;
            MergedIndex = mergedIndex;

            _readUnavailable = text == null;
            _transformedText = text ?? string.Empty;
            TimeText = line.Ticks >= 0 ? TimestampParser.Format(line.Ticks) : string.Empty;
        }

        public MergedDocumentItem Source { get; }

        public int MergedIndex { get; }

        public string SourceTitle => Source.Title;

        public string BackgroundColor => Source.RowColor;

        // The grid shows the fields. The whole line is only copied, so it is not formatted for every row.
        public LinePartViewModel Text => _text ??= CreateText();

        public string TimeText { get; }
        internal override bool IsReadUnavailable => _readUnavailable || Source.Document.HasFileReadError;

        public LinePartViewModel this[int mergedFieldIndex] => GetFieldPart(mergedFieldIndex);

        protected override IEnumerable<LinePartViewModel> GetDecodableParts()
        {
            for (var i = 0; i < Source.MergedFieldCount; i++)
                if (CanHaveDecodeAction(GetComponentSpan(i)))
                    yield return GetFieldPart(i);
        }

        public ReadOnlySpan<char> GetComponentSpan(int mergedFieldIndex)
        {
            var sourceFieldIndex = Source.GetSourceFieldIndex(mergedFieldIndex);
            if (_readUnavailable || sourceFieldIndex < 0)
                return ReadOnlySpan<char>.Empty;

            var parseResult = Parse();
            if (sourceFieldIndex >= parseResult.ComponentCount)
                return ReadOnlySpan<char>.Empty;

            var lineMeta = parseResult.Get().ParsedLineComponents;
            var start = lineMeta.ComponentStart(sourceFieldIndex);
            var length = lineMeta.ComponentLength(sourceFieldIndex);

            if (start < 0 || length < 0 || start + length > _transformedText.Length)
                return ReadOnlySpan<char>.Empty;

            return _transformedText.AsSpan(start, length);
        }

        public override string GetFieldText(int fieldIndex) => GetComponentSpan(fieldIndex).ToString();

        public bool HasSameThread(IThreadGroupedItem? other, int threadFieldIndex)
        {
            if (other is not MergedLineViewModel otherLine || !Source.HasSameSource(otherLine.Source))
                return false;

            return GetComponentSpan(threadFieldIndex)
                .SequenceEqual(otherLine.GetComponentSpan(threadFieldIndex));
        }

        public override string ToString() => _transformedText;

        public override string GetDisplayText(TextViewSharedFoldingState? foldingState)
        {
            var state = Source.Document.FoldingState;
            var textModel = Text.TextModel;
            if (textModel.CollapsibleRanges == null)
                return textModel.GetDisplayedText(null);

            var collapsedLines = state[textModel.UniqueId]
                                 ?? state.GetDefaultSettings(textModel.CollapsibleRanges, textModel.Count);

            return textModel.GetDisplayedText(collapsedLines);
        }

        private LinePartViewModel CreateText()
        {
            var componentIndex = _readUnavailable ? 0 : DocumentViewModel.GetFoldingComponentIndex(_transformedText, Parse());
            var uniqueId = HashCode.Combine(
                Index,
                Source.Document.DocumentId.GetHashCode(StringComparison.Ordinal),
                Source.ColorIndex,
                componentIndex);

            return new LinePartViewModel(uniqueId, _transformedText, DisplaySettings,
                valueMapperResolver: mapper => mapper.ForField(null));
        }

        private ParseResult Parse() => _parseResult ??= Source.Document.LineParser.Parse(_transformedText);

        private LinePartViewModel GetFieldPart(int mergedFieldIndex)
        {
            _parts ??= new LinePartViewModel?[Source.MergedFieldCount];
            if (mergedFieldIndex >= 0 && mergedFieldIndex < _parts.Length && _parts[mergedFieldIndex] is { } cached)
                return cached;

            var sourceFieldIndex = Source.GetSourceFieldIndex(mergedFieldIndex);
            string text;
            if (_readUnavailable || sourceFieldIndex < 0)
            {
                text = string.Empty;
            }
            else
            {
                var parseResult = Parse();
                var lineMeta = parseResult.Get().ParsedLineComponents;
                var start = lineMeta.ComponentStart(sourceFieldIndex);
                var length = lineMeta.ComponentLength(sourceFieldIndex);
                text = start < 0 || length <= 0 || start + length > _transformedText.Length
                    ? string.Empty
                    : _transformedText.Substring(start, length);
            }

            var uniqueId = sourceFieldIndex >= 0
                ? HashCode.Combine(Index, sourceFieldIndex)
                : HashCode.Combine(Index, -1, mergedFieldIndex);
            var fieldNames = Source.FieldNames;
            LinePartViewModel part;
            if (sourceFieldIndex >= 0 && sourceFieldIndex < fieldNames.Length)
            {
                part = new LinePartViewModel(uniqueId, text, DisplaySettings,
                    valueMapperResolver: mapper => mapper.ForField(fieldNames[sourceFieldIndex]),
                    decodedState: _decodedParts?.For(Source.Document, Index, sourceFieldIndex));
            }
            else
            {
                part = new LinePartViewModel(uniqueId, text, DisplaySettings);
            }
            if (mergedFieldIndex >= 0 && mergedFieldIndex < _parts.Length)
                _parts[mergedFieldIndex] = part;

            return part;
        }
    }
}
