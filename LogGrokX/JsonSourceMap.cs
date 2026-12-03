using System;
using System.Collections.Generic;

namespace LogGrokX;

internal sealed class JsonSourceMap : StructuredSourceMap
{
    private JsonSourceMap(string source, string formatted, List<int> sourcePositions,
        List<int> formattedPositions) : base(source, formatted, sourcePositions, formattedPositions) { }

    public static bool TryCreate(string source, string formatted, out JsonSourceMap? map)
    {
        map = null;
        var formattedPositions = new List<int>();
        var sourcePositions = new List<int>();
        var sourceIndex = 0;
        var formattedIndex = 0;
        var inString = false;
        var escaped = false;

        while (true)
        {
            if (!inString)
            {
                SkipWhitespace(source, ref sourceIndex);
                SkipWhitespace(formatted, ref formattedIndex);
            }
            else
            {
                var sourceNewline = JsonEscapedNewlineLength(source, sourceIndex);
                var formattedNewline = NewlineLength(formatted, formattedIndex);
                if (sourceNewline > 0 && formattedNewline > 0)
                {
                    sourceIndex += sourceNewline;
                    formattedIndex += formattedNewline;
                    continue;
                }

                if (sourceIndex < source.Length && formattedIndex < formatted.Length &&
                    source[sourceIndex] != formatted[formattedIndex])
                {
                    if (char.IsWhiteSpace(source[sourceIndex]))
                    {
                        sourceIndex++;
                        continue;
                    }

                    if (char.IsWhiteSpace(formatted[formattedIndex]))
                    {
                        formattedIndex++;
                        continue;
                    }
                }

                if (sourceIndex < source.Length && formattedIndex + 1 < formatted.Length &&
                    source[sourceIndex] == '\'' && formatted[formattedIndex] == '\\' &&
                    formatted[formattedIndex + 1] == '"')
                {
                    sourcePositions.Add(sourceIndex);
                    formattedPositions.Add(formattedIndex);
                    sourcePositions.Add(sourceIndex);
                    formattedPositions.Add(formattedIndex + 1);
                    sourceIndex++;
                    formattedIndex += 2;
                    continue;
                }
            }

            if (sourceIndex >= source.Length || formattedIndex >= formatted.Length)
                break;
            if (source[sourceIndex] != formatted[formattedIndex])
                return false;

            sourcePositions.Add(sourceIndex);
            formattedPositions.Add(formattedIndex);

            var ch = formatted[formattedIndex];
            if (inString)
            {
                if (escaped) escaped = false;
                else if (ch == '\\') escaped = true;
                else if (ch == '"') inString = false;
            }
            else if (ch == '"')
            {
                inString = true;
            }

            sourceIndex++;
            formattedIndex++;
        }

        if (sourceIndex != source.Length || formattedIndex != formatted.Length ||
            formattedPositions.Count == 0)
            return false;

        map = new JsonSourceMap(source, formatted, sourcePositions, formattedPositions);
        return true;
    }

    public static bool TryGetSubstring(string source, string formatted, int start, int length,
        out string? result)
    {
        result = null;
        return TryCreate(source, formatted, out var map) &&
               map!.TryGetSubstring(start, length, out result);
    }

    private static int JsonEscapedNewlineLength(string text, int position)
    {
        if (position + 1 >= text.Length || text[position] != '\\')
            return 0;
        if (text[position + 1] == 'n')
            return 2;
        return text[position + 1] == 'r'
            ? position + 3 < text.Length && text[position + 2] == '\\' && text[position + 3] == 'n' ? 4 : 2
            : 0;
    }

    private static int NewlineLength(string text, int position) =>
        position < text.Length && text[position] == '\n' ? 1 :
        position + 1 < text.Length && text[position] == '\r' && text[position + 1] == '\n' ? 2 :
        position < text.Length && text[position] == '\r' ? 1 : 0;

    private static void SkipWhitespace(string text, ref int position)
    {
        while (position < text.Length && char.IsWhiteSpace(text[position]))
            position++;
    }
}
