using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using LogGrokX.Data;

namespace LogGrokX
{
    public enum StructuredTextKind
    {
        Json,
        Xml,
    }

    public static class TextOperations
    {
        private const string Ellipsis = "...";
        private const string XmlDeclarationStart = "<?xml";
        private const int MaxFailedXmlParseAttempts = 8;
        private const int MaxXmlUnclosedTagsLookup = 64;
        private static readonly JsonReaderOptions JsonRangeReaderOptions = new()
        {
            AllowTrailingCommas = true,
            CommentHandling = JsonCommentHandling.Skip,
        };
        private static readonly JsonSerializerOptions JsonStringSerializerOptions = new()
        {
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };

        public static StringRange Normalize(StringRange stringRange, ViewSettings settings)
        {
            return stringRange.Length < settings.BigLineSize
                ? stringRange
                : StringRange.FromString(Normalize(stringRange.ToString(), settings));
        }

        public static string Normalize(string source, ViewSettings settings)
        {
            return (source.Length < settings.BigLineSize ? source : FormatLongString(source.TrimEnd('\0'), settings)).TrimEnd();
        }
        private static string FormatLongString(string source, ViewSettings settings)
        {
            var lines = 
                source.Split(Environment.NewLine);

            if (lines.Length == 1 && lines[0].Length <= settings.BigLineSize)
                return source;

            var sb = new StringBuilder();

            for (var idx = 0; idx < lines.Length; idx++)
            {
                var line = lines[idx];
                if (line.Length <= settings.BigLineSize)
                {
                    sb.Append(line);
                }
                else
                {
                    if(settings.BigLine == ViewSettings.ViewBigLine.Break)
                    {
                        sb.Append(BreakLongString(line, settings));
                    }
                    else
                    {
                        sb.Append(line, 0, settings.BigLineSize);
                        sb.Append(Ellipsis);
                    }
                }
                
                if (idx != lines.Length - 1)
                    sb.Append(Environment.NewLine);
            }

            return sb.ToString();
        }

        private static string BreakLongString(string source, ViewSettings settings)
        {
            var sb = new StringBuilder();
            for (var i = 0; i <= source.Length / settings.BigLineSize; ++i)
            {
                if (i != 0 )
                    sb.Append("\n");
                if(i * settings.BigLineSize + settings.BigLineSize < source.Length)
                    sb.Append(source.AsSpan(i * settings.BigLineSize, settings.BigLineSize));
                else
                    sb.Append(source.AsSpan(i * settings.BigLineSize));
            }
            return sb.ToString();
        }

        public static IEnumerable<(int start, int length)> GetJsonRanges(string source)
        {
            var first = source.AsSpan().IndexOfAny('{', '[');
            if (first < 0)
                return Array.Empty<(int start, int length)>();

            var tail = source.AsSpan(first);
            var result = new List<(int start, int length)>();
            var utf8 = ArrayPool<byte>.Shared.Rent(Encoding.UTF8.GetByteCount(tail));
            try
            {
                var length = Encoding.UTF8.GetBytes(tail, utf8);
                var bytes = utf8.AsSpan(0, length);
                var searchOffset = 0;
                var previousEnd = 0;
                var previousEndInChars = first;
                bool? validateTokens = null;
                while (searchOffset < bytes.Length)
                {
                    var next = bytes[searchOffset..].IndexOfAny((byte)'{', (byte)'[');
                    if (next < 0)
                        break;

                    var start = searchOffset + next;
                    var candidate = bytes[start..];
                    if (!CanStartJson(candidate))
                    {
                        searchOffset = start + 1;
                        continue;
                    }

                    var checkTokens = validateTokens ??= MayContainMalformedJsonToken(candidate);
                    var isJson = TryReadJsonRange(candidate, checkTokens, out var consumed, out var range);
                    searchOffset = start + consumed;
                    if (!isJson || range.length == 0)
                        continue;

                    var rangeStart = start + range.start;
                    var startInChars = previousEndInChars + Encoding.UTF8.GetCharCount(bytes[previousEnd..rangeStart]);
                    var lengthInChars = Encoding.UTF8.GetCharCount(bytes.Slice(rangeStart, range.length));
                    result.Add((startInChars, lengthInChars));
                    previousEnd = rangeStart + range.length;
                    previousEndInChars = startInChars + lengthInChars;
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(utf8);
            }

            return result;
        }
        
        public static IEnumerable<(int start, int length)> GetBracedGroups(ReadOnlySpan<char> sourceText)
        {
            return GetGroups(sourceText, '{', '}');
        }

        private static IEnumerable<(int start, int length)> GetGroups(ReadOnlySpan<char> sourceText,
            char openBrace, char closeBrace)
        {
            List<(int, int)>? result = null;
            var offset = 0;
            var text = sourceText;

            IEnumerable<(int start, int length)> MakeResult(List<(int, int)>? resultValue)
            {
                return resultValue ?? Enumerable.Empty<(int start, int length)>();
            }

            while (text.Length > 0)
            {
                var openBraceIndex = text.IndexOf(openBrace) + offset;
                if (openBraceIndex == -1) return MakeResult(result);
                var nextBraceIndex = -1;
                var counter = 0;

                offset = openBraceIndex + 1;
                text = sourceText[offset..];
                
                while (counter >= 0)
                {
                    var localNextBraceIndex = text.IndexOfAny(openBrace, closeBrace);
                    if (localNextBraceIndex == -1) return MakeResult(result);
                    nextBraceIndex = localNextBraceIndex + offset;
                    if (sourceText[nextBraceIndex] == openBrace)
                        counter++;
                    else
                        counter--;

                    offset = nextBraceIndex + 1;
                    text = sourceText[offset..];
                }

                if (nextBraceIndex > 0)
                {
                    result ??= new List<(int, int)>(8);
                    result.Add((openBraceIndex, offset - openBraceIndex));
                }

                text = sourceText[offset..];
            }

            return MakeResult(result);
        }

        public static string FormatInlineJson(string source)
        {
            var jsonIntervals = GetJsonRanges(source).ToList();
            return jsonIntervals.Count == 0
                ? source
                : FormatInlineJson(source.AsSpan(), jsonIntervals.ToArray().AsSpan());
        }

        public static string FormatInlineJson(ReadOnlySpan<char> text,
            ReadOnlySpan<(int start, int length)> jsonIntervals)
        {
            return FormatInlineJsonCore(text, jsonIntervals, 0);
        }

        private static string FormatInlineJsonCore(ReadOnlySpan<char> text, ReadOnlySpan<(int start, int length)> jsonIntervals, 
            int startOffset, bool isFirstInterval = true)
        {
            if (jsonIntervals.Length == 0)
                return text.ToString();

            var firstStart = jsonIntervals[0].start - startOffset;
            var firstLength = jsonIntervals[0].length;
            
            StringBuilder stringBuilder = new();
            stringBuilder.Append(text[..firstStart]);
            
            if (!isFirstInterval)
                stringBuilder.Append(Environment.NewLine);

            stringBuilder.Append(FormatJsonText(text.Slice(firstStart, firstLength).ToString()));
            stringBuilder.Append(FormatInlineJsonCore(
                text[(firstStart + firstLength)..], 
                jsonIntervals[1..], firstStart + firstLength + startOffset, false));
            return stringBuilder.ToString();
        }

        public static List<(int start, int length, StructuredTextKind kind)> GetStructuredRanges(string source)
        {
            if (source.AsSpan().IndexOfAny('{', '<', '[') < 0)
                return new List<(int start, int length, StructuredTextKind kind)>();

            var candidates = GetJsonRanges(source)
                .Select(r => (r.start, r.length, kind: StructuredTextKind.Json))
                .Concat(GetXmlRanges(source).Select(r => (r.start, r.length, kind: StructuredTextKind.Xml)))
                .OrderBy(r => r.start)
                .ThenByDescending(r => r.length);

            var result = new List<(int start, int length, StructuredTextKind kind)>();
            var end = 0;
            foreach (var candidate in candidates)
            {
                if (candidate.start < end)
                    continue;

                result.Add(candidate);
                end = candidate.start + candidate.length;
            }

            return result;
        }

        public static (string text, List<(int start, int length, StructuredTextKind kind)> ranges) FormatInlineStructured(
            string source, IReadOnlyList<(int start, int length, StructuredTextKind kind)> ranges) =>
            FormatInlineStructured(source, ranges, out _);

        internal static (string text, List<(int start, int length, StructuredTextKind kind)> ranges) FormatInlineStructured(
            string source, IReadOnlyList<(int start, int length, StructuredTextKind kind)> ranges,
            out List<(int start, int length)> embeddedXmlRanges)
        {
            var builder = new StringBuilder();
            var formattedRanges = new List<(int start, int length, StructuredTextKind kind)>(ranges.Count);
            embeddedXmlRanges = new List<(int start, int length)>();
            var position = 0;
            for (var i = 0; i < ranges.Count; i++)
            {
                var (start, length, kind) = ranges[i];
                builder.Append(source, position, start - position);
                if (i != 0)
                    builder.Append(Environment.NewLine);

                var text = source.AsMemory(start, length);
                string formatted;
                if (kind == StructuredTextKind.Json)
                {
                    formatted = FormatJsonText(text, out var jsonXmlRanges);
                    embeddedXmlRanges.AddRange(jsonXmlRanges.Select(r => (builder.Length + r.start, r.length)));
                }
                else
                {
                    formatted = FormatXmlText(text.ToString());
                }
                formattedRanges.Add((builder.Length, formatted.Length, kind));
                builder.Append(formatted);
                position = start + length;
            }

            builder.Append(source, position, source.Length - position);
            return (builder.ToString(), formattedRanges);
        }

        public static IEnumerable<(int start, int length)> GetXmlRanges(string source)
        {
            if (source.IndexOf('<') < 0)
                return Enumerable.Empty<(int start, int length)>();

            var declarations = new Dictionary<int, int>();
            var elements = ScanXmlElements(source.AsSpan(), declarations);
            if (elements.Count == 0)
                return Enumerable.Empty<(int start, int length)>();

            elements.Sort(static (x, y) => x.open != y.open ? x.open.CompareTo(y.open) : y.end.CompareTo(x.end));

            List<(int start, int length)>? result = null;
            var acceptedEnd = 0;
            var failedAttempts = 0;
            foreach (var (open, _, end, hasChildren) in elements)
            {
                if (!hasChildren || open < acceptedEnd)
                    continue;

                var start = declarations.TryGetValue(open, out var declarationStart) ? declarationStart : open;
                if (TryParseXml(source.Substring(start, end - start)) == null)
                {
                    if (++failedAttempts >= MaxFailedXmlParseAttempts)
                        break;
                    continue;
                }

                result ??= new List<(int start, int length)>(2);
                result.Add((start, end - start));
                acceptedEnd = end;
            }

            return result ?? Enumerable.Empty<(int start, int length)>();
        }

        public static List<(int open, int close)> GetXmlElementRanges(ReadOnlySpan<char> xml)
        {
            var elements = ScanXmlElements(xml, null);
            var result = new List<(int open, int close)>(elements.Count);
            foreach (var (open, close, _, _) in elements)
                result.Add((open, close));
            return result;
        }

        public static string FormatInlineXml(string source)
        {
            var ranges = GetXmlRanges(source)
                .Select(r => (r.start, r.length, StructuredTextKind.Xml))
                .ToList();
            return ranges.Count == 0 ? source : FormatInlineStructured(source, ranges).text;
        }

        private static List<(int open, int close, int end, bool hasChildren)> ScanXmlElements(
            ReadOnlySpan<char> source, Dictionary<int, int>? declarations)
        {
            var result = new List<(int open, int close, int end, bool hasChildren)>();
            var openTags = new List<(int open, int nameStart, int nameLength, bool hasChildren)>();
            var position = 0;
            while (position < source.Length)
            {
                var next = source[position..].IndexOf('<');
                if (next < 0)
                    break;

                position += next;
                var rest = source[position..];
                if (rest.StartsWith("<!--") || rest.StartsWith("<![CDATA[") || rest.StartsWith("<?"))
                {
                    var terminator = rest[1] == '?' ? "?>" : rest[2] == '-' ? "-->" : "]]>";
                    var skipped = SkipPast(source, position, terminator);
                    if (skipped < 0)
                        break;

                    if (declarations != null && rest.StartsWith(XmlDeclarationStart, StringComparison.Ordinal))
                    {
                        var rootStart = skipped;
                        while (rootStart < source.Length && char.IsWhiteSpace(source[rootStart]))
                            rootStart++;
                        declarations[rootStart] = position;
                    }

                    position = skipped;
                    continue;
                }

                var isEndTag = rest.StartsWith("</");
                if (!isEndTag && !IsXmlStartTag(source, position))
                {
                    position++;
                    continue;
                }

                var tagEnd = FindXmlTagEnd(source, position);
                if (tagEnd < 0)
                {
                    position++;
                    continue;
                }

                var nameStart = position + (isEndTag ? 2 : 1);
                var nameLength = GetXmlNameLength(source, nameStart);
                if (isEndTag)
                {
                    var index = FindOpenTag(source, openTags, source.Slice(nameStart, nameLength));
                    if (index >= 0)
                    {
                        var (open, _, _, hasChildren) = openTags[index];
                        openTags.RemoveRange(index, openTags.Count - index);
                        result.Add((open, position, tagEnd + 1, hasChildren));
                    }
                }
                else
                {
                    if (openTags.Count != 0)
                        openTags[^1] = openTags[^1] with { hasChildren = true };

                    if (source[tagEnd - 1] != '/')
                        openTags.Add((position, nameStart, nameLength, false));
                }

                position = tagEnd + 1;
            }

            return result;
        }

        private static int FindOpenTag(ReadOnlySpan<char> source,
            List<(int open, int nameStart, int nameLength, bool hasChildren)> openTags, ReadOnlySpan<char> name)
        {
            var lowest = Math.Max(0, openTags.Count - MaxXmlUnclosedTagsLookup);
            for (var i = openTags.Count - 1; i >= lowest; i--)
            {
                var (_, nameStart, nameLength, _) = openTags[i];
                if (source.Slice(nameStart, nameLength).SequenceEqual(name))
                    return i;
            }

            return -1;
        }

        private static int GetXmlNameLength(ReadOnlySpan<char> source, int nameStart)
        {
            var length = 0;
            while (nameStart + length < source.Length)
            {
                var ch = source[nameStart + length];
                if (char.IsWhiteSpace(ch) || ch is '/' or '>')
                    break;
                length++;
            }

            return length;
        }

        private static bool IsXmlStartTag(ReadOnlySpan<char> source, int position)
        {
            return position + 1 < source.Length
                   && source[position] == '<'
                   && (char.IsLetter(source[position + 1]) || source[position + 1] == '_');
        }

        private static int SkipPast(ReadOnlySpan<char> source, int position, string terminator)
        {
            var index = source[position..].IndexOf(terminator);
            return index < 0 ? -1 : position + index + terminator.Length;
        }

        private static int FindXmlTagEnd(ReadOnlySpan<char> source, int position)
        {
            var quote = '\0';
            for (var i = position + 1; i < source.Length; i++)
            {
                var ch = source[i];
                if (ch == '<')
                    return -1;

                if (quote != '\0')
                {
                    if (ch == quote)
                        quote = '\0';
                }
                else if (ch is '"' or '\'')
                {
                    quote = ch;
                }
                else if (ch == '>')
                {
                    return i;
                }
            }

            return -1;
        }

        private static XDocument? TryParseXml(string xml)
        {
            try
            {
                using var reader = XmlReader.Create(new StringReader(xml),
                    new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
                var document = XDocument.Load(reader);
                return document.Root is { HasElements: true } ? document : null;
            }
            catch (XmlException)
            {
                return null;
            }
        }

        private static string FormatXmlText(string xml)
        {
            var document = TryParseXml(xml) ?? throw new InvalidOperationException();
            var parts = new List<string>();
            if (document.Declaration != null)
                parts.Add(document.Declaration.ToString());
            parts.AddRange(document.Nodes().Select(node => node.ToString()));
            return string.Join(Environment.NewLine, parts);
        }

        private static bool TryReadJsonRange(ReadOnlySpan<byte> source, bool validateTokens,
            out int consumed, out (int start, int length) range)
        {
            consumed = 1;
            range = default;
            var validationSource = validateTokens ? source : default;
            var reader = new Utf8JsonReader(source, JsonRangeReaderOptions);
            try
            {
                if (!TryReadJsonToken(validationSource, ref reader, ref consumed) ||
                    !TryReadFoldableJsonValue(validationSource, ref reader, ref consumed, out range))
                    return false;

                consumed = (int)reader.BytesConsumed;
                return true;
            }
            catch (JsonException)
            {
                return false;
            }
        }

        // Отсекает логовые метки вроде [INFO], [12:30:45] и [1..3] до запуска Utf8JsonReader,
        // чтобы не бросать JsonException на каждой такой скобке.
        private static bool CanStartJson(ReadOnlySpan<byte> text)
        {
            if (text.Length < 2)
                return false;

            var content = TrimJsonWhitespace(text[1..]);
            if (content.IsEmpty)
                return false;

            return text[0] switch
            {
                (byte)'{' => content[0] is (byte)'"' or (byte)'}' or (byte)'/',
                (byte)'[' => content[0] switch
                {
                    (byte)'"' or (byte)'{' or (byte)'[' or (byte)']' or (byte)'/' => true,
                    (byte)'t' => StartsWithJsonLiteral(content, "true"u8),
                    (byte)'f' => StartsWithJsonLiteral(content, "false"u8),
                    (byte)'n' => StartsWithJsonLiteral(content, "null"u8),
                    (byte)'-' or (>= (byte)'0' and <= (byte)'9') => StartsWithJsonNumber(content),
                    _ => false
                },
                _ => false
            };
        }

        private static ReadOnlySpan<byte> TrimJsonWhitespace(ReadOnlySpan<byte> text)
        {
            var i = 0;
            while (i < text.Length && text[i] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
                i++;
            return text[i..];
        }

        private static bool StartsWithJsonLiteral(ReadOnlySpan<byte> text, ReadOnlySpan<byte> literal) =>
            text.StartsWith(literal) && IsArrayValueEnd(text[literal.Length..]);

        private static bool StartsWithJsonNumber(ReadOnlySpan<byte> text)
        {
            var length = GetJsonNumberLength(text);
            return length != 0 && IsArrayValueEnd(text[length..]);
        }

        private static int GetJsonNumberLength(ReadOnlySpan<byte> text)
        {
            var integerStart = text[0] == (byte)'-' ? 1 : 0;
            var end = SkipDigits(text, integerStart);
            if (end == integerStart || (end - integerStart > 1 && text[integerStart] == (byte)'0'))
                return 0;

            if (end < text.Length && text[end] == (byte)'.')
            {
                var fractionStart = end + 1;
                end = SkipDigits(text, fractionStart);
                if (end == fractionStart)
                    return 0;
            }

            if (end < text.Length && text[end] is (byte)'e' or (byte)'E')
            {
                var exponentStart = end + 1;
                if (exponentStart < text.Length && text[exponentStart] is (byte)'+' or (byte)'-')
                    exponentStart++;
                end = SkipDigits(text, exponentStart);
                if (end == exponentStart)
                    return 0;
            }

            return end;
        }

        private static int SkipDigits(ReadOnlySpan<byte> text, int position)
        {
            while (position < text.Length && text[position] is >= (byte)'0' and <= (byte)'9')
                position++;
            return position;
        }

        private static bool IsArrayValueEnd(ReadOnlySpan<byte> tail)
        {
            tail = TrimJsonWhitespace(tail);
            return !tail.IsEmpty && tail[0] is (byte)',' or (byte)']' or (byte)'/';
        }

        private static bool MayContainMalformedJsonToken(ReadOnlySpan<byte> source)
        {
            for (var offset = 0; offset < source.Length;)
            {
                var next = source[offset..].IndexOfAny((byte)'.', (byte)'\\');
                if (next < 0)
                    return false;
                offset += next;

                if (source[offset] == (byte)'\\')
                {
                    if (++offset == source.Length || !IsJsonEscape(source[offset]))
                        return true;
                }
                else if (offset > 0 && IsDigit(source[offset - 1]) &&
                         (offset + 1 == source.Length || !IsDigit(source[offset + 1])))
                {
                    return true;
                }

                offset++;
            }

            return false;
        }

        private static bool IsDigit(byte value) => value is >= (byte)'0' and <= (byte)'9';

        private static bool IsJsonEscape(byte value) =>
            value is (byte)'"' or (byte)'\\' or (byte)'/' or (byte)'b' or (byte)'f' or
                (byte)'n' or (byte)'r' or (byte)'t' or (byte)'u';

        // Only a top-level single-element array is unwrapped. Arrays inside a foldable value stay intact.
        private static bool TryReadFoldableJsonValue(ReadOnlySpan<byte> validationSource, ref Utf8JsonReader reader,
            ref int recoveryOffset, out (int start, int length) range)
        {
            range = default;
            var start = (int)reader.TokenStartIndex;
            switch (reader.TokenType)
            {
                case JsonTokenType.StartObject:
                    if (!TrySkipJsonValue(validationSource, ref reader, ref recoveryOffset))
                        return false;
                    break;
                case JsonTokenType.StartArray:
                    if (!TryReadJsonToken(validationSource, ref reader, ref recoveryOffset))
                        return false;
                    if (reader.TokenType == JsonTokenType.EndArray)
                        break;

                    if (!TryReadFoldableJsonValue(validationSource, ref reader, ref recoveryOffset, out var firstElement) ||
                        !TryReadJsonToken(validationSource, ref reader, ref recoveryOffset))
                        return false;
                    if (reader.TokenType == JsonTokenType.EndArray)
                    {
                        range = firstElement;
                        return true;
                    }

                    do
                    {
                        if (!TrySkipJsonValue(validationSource, ref reader, ref recoveryOffset) ||
                            !TryReadJsonToken(validationSource, ref reader, ref recoveryOffset))
                            return false;
                    } while (reader.TokenType != JsonTokenType.EndArray);
                    break;
                default:
                    return true;
            }

            range = (start, (int)reader.BytesConsumed - start);
            return true;
        }

        private static bool TrySkipJsonValue(ReadOnlySpan<byte> validationSource, ref Utf8JsonReader reader, ref int recoveryOffset)
        {
            if (reader.TokenType is not (JsonTokenType.StartObject or JsonTokenType.StartArray))
                return true;

            var depth = reader.CurrentDepth;
            do
            {
                if (!TryReadJsonToken(validationSource, ref reader, ref recoveryOffset))
                    return false;
            } while (reader.CurrentDepth > depth);
            return true;
        }

        private static bool TryReadJsonToken(ReadOnlySpan<byte> validationSource, ref Utf8JsonReader reader,
            ref int recoveryOffset)
        {
            if ((!validationSource.IsEmpty && !CanReadJsonToken(validationSource[(int)reader.BytesConsumed..])) ||
                !reader.Read())
                return false;

            // An unterminated string can consume the opening delimiter of the next fragment.
            recoveryOffset = (int)(reader.TokenType is JsonTokenType.String or JsonTokenType.PropertyName
                ? reader.TokenStartIndex + 1
                : reader.BytesConsumed);
            return true;
        }

        private static bool CanReadJsonToken(ReadOnlySpan<byte> source)
        {
            var next = TrimJsonTrivia(source);
            if (!next.IsEmpty && next[0] == (byte)',')
                next = TrimJsonTrivia(next[1..]);
            if (next.IsEmpty)
                return false;

            if (next[0] == (byte)'"')
                return CanReadJsonString(next[1..]);

            if (next[0] == (byte)'-' || IsDigit(next[0]))
            {
                var length = GetJsonNumberLength(next);
                if (length == 0 || (length < next.Length &&
                    next[length] is not ((byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or
                        (byte)',' or (byte)']' or (byte)'}' or (byte)'/')))
                    return false;
            }

            return true;
        }

        private static bool CanReadJsonString(ReadOnlySpan<byte> text)
        {
            while (true)
            {
                var next = text.IndexOfAny((byte)'"', (byte)'\\');
                if (next < 0)
                    return false;
                if (text[next] == (byte)'"')
                    return true;
                if (next + 1 == text.Length || !IsJsonEscape(text[next + 1]))
                    return false;
                text = text[(next + 2)..];
            }
        }

        private static ReadOnlySpan<byte> TrimJsonTrivia(ReadOnlySpan<byte> text)
        {
            text = TrimJsonWhitespace(text);
            while (text.Length >= 2 && text[0] == (byte)'/')
            {
                var tail = text[2..];
                if (text[1] == (byte)'/')
                {
                    var end = tail.IndexOfAny((byte)'\r', (byte)'\n');
                    if (end < 0)
                        return default;
                    text = TrimJsonWhitespace(tail[end..]);
                }
                else if (text[1] == (byte)'*')
                {
                    var end = tail.IndexOf("*/"u8);
                    if (end < 0)
                        return default;
                    text = TrimJsonWhitespace(tail[(end + 2)..]);
                }
                else
                {
                    break;
                }
            }

            return text;
        }

        private static string FormatJsonText(string jsonString) => FormatJsonText(jsonString.AsMemory());

        private static string FormatJsonText(ReadOnlyMemory<char> json) => FormatJsonText(json, out _);

        private static string FormatJsonText(ReadOnlyMemory<char> json,
            out List<(int start, int length)> embeddedXmlRanges)
        {
            var formatted = ContainsJsonComment(json.Span)
                ? FormatJsonWithComments(json.ToString())
                : FormatJsonTextCore(json);
            return FormatXmlInsideJsonStrings(formatted, out embeddedXmlRanges);
        }

        private static string FormatXmlInsideJsonStrings(string json,
            out List<(int start, int length)> embeddedXmlRanges)
        {
            embeddedXmlRanges = new List<(int start, int length)>();
            if (json.IndexOf('<') < 0 && json.IndexOf("\\u003c", StringComparison.OrdinalIgnoreCase) < 0)
                return json;

            var bytes = Encoding.UTF8.GetBytes(json);
            var reader = new Utf8JsonReader(bytes, JsonRangeReaderOptions);
            using var result = new MemoryStream(bytes.Length);
            var position = 0;
            var outputChars = 0;
            var changed = false;
            while (reader.Read())
            {
                if (reader.TokenType != JsonTokenType.String)
                    continue;

                var value = reader.GetString();
                if (value == null)
                    continue;

                var xmlRanges = GetXmlRanges(value)
                    .Select(r => (r.start, r.length, StructuredTextKind.Xml))
                    .ToList();
                if (xmlRanges.Count == 0)
                    continue;

                var formatted = FormatInlineStructured(value, xmlRanges);
                var indentation = GetJsonIndentation(bytes, (int)reader.TokenStartIndex);
                var token = JsonSerializer.Serialize(formatted.text, JsonStringSerializerOptions);
                token = ExpandJsonLineBreaks(token, indentation);
                var tokenRanges = GetJsonTokenRanges(formatted.text, formatted.ranges, indentation);

                var start = (int)reader.TokenStartIndex;
                result.Write(bytes, position, start - position);
                outputChars += Encoding.UTF8.GetCharCount(bytes, position, start - position);
                embeddedXmlRanges.AddRange(tokenRanges.Select(r => (outputChars + r.start, r.length)));
                var replacement = Encoding.UTF8.GetBytes(token);
                result.Write(replacement, 0, replacement.Length);
                outputChars += token.Length;
                position = (int)reader.BytesConsumed;
                changed = true;
            }

            if (!changed)
                return json;

            result.Write(bytes, position, bytes.Length - position);
            return Encoding.UTF8.GetString(result.GetBuffer(), 0, (int)result.Length);
        }

        private static string GetJsonIndentation(byte[] json, int position)
        {
            var lineStart = position;
            while (lineStart > 0 && json[lineStart - 1] != (byte)'\n')
                lineStart--;

            var length = 0;
            while (lineStart + length < position && json[lineStart + length] is (byte)' ' or (byte)'\t')
                length++;
            return Encoding.UTF8.GetString(json, lineStart, length);
        }

        private static string ExpandJsonLineBreaks(string value, string indentation)
        {
            var builder = new StringBuilder(value.Length);
            for (var i = 0; i < value.Length; i++)
            {
                if (value[i] != '\\' || i + 1 == value.Length)
                {
                    builder.Append(value[i]);
                    continue;
                }

                var escape = value[++i];
                if (escape is not ('r' or 'n'))
                {
                    builder.Append('\\').Append(escape);
                    continue;
                }

                if (escape == 'r' && i + 2 < value.Length && value[i + 1] == '\\' && value[i + 2] == 'n')
                    i += 2;
                builder.Append(Environment.NewLine).Append(indentation);
            }

            return builder.ToString();
        }

        private static List<(int start, int length)> GetJsonTokenRanges(string value,
            IReadOnlyList<(int start, int length, StructuredTextKind kind)> ranges, string indentation)
        {
            var result = new List<(int start, int length)>(ranges.Count);
            foreach (var range in ranges)
            {
                var start = GetJsonTokenPosition(value, range.start, indentation);
                var end = GetJsonTokenPosition(value, range.start + range.length, indentation);
                result.Add((start, end - start));
            }
            return result;
        }

        private static int GetJsonTokenPosition(string value, int position, string indentation)
        {
            var prefix = JsonSerializer.Serialize(value.Substring(0, position), JsonStringSerializerOptions);
            return ExpandJsonLineBreaks(prefix, indentation).Length - 1;
        }

        private static string FormatJsonTextCore(ReadOnlyMemory<char> json)
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true });
            var memoryStream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(memoryStream,
                       new JsonWriterOptions { Indented = true,
                                               Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
            {
                doc.WriteTo(writer);
            }
            return Encoding.UTF8.GetString(memoryStream.GetBuffer(), 0, (int)memoryStream.Length);
        }

        private static bool ContainsJsonComment(ReadOnlySpan<char> json)
        {
            var inString = false;
            for (var i = 0; i < json.Length; i++)
            {
                var ch = json[i];
                if (inString)
                {
                    if (ch == '\\')
                    {
                        i++;
                        continue;
                    }

                    if (ch == '"')
                        inString = false;
                    continue;
                }

                if (ch == '"')
                {
                    inString = true;
                    continue;
                }

                if (ch == '/' && i + 1 < json.Length && (json[i + 1] == '*' || json[i + 1] == '/'))
                    return true;
            }

            return false;
        }

        private static string FormatJsonWithComments(string json)
        {
            var builder = new StringBuilder(json.Length + 32);
            var indent = 0;
            var inString = false;
            var i = 0;

            void NewLine()
            {
                builder.Append('\n').Append(' ', indent * 4);
            }

            while (i < json.Length)
            {
                var ch = json[i];
                if (inString)
                {
                    builder.Append(ch);
                    if (ch == '\\' && i + 1 < json.Length)
                    {
                        builder.Append(json[i + 1]);
                        i += 2;
                        continue;
                    }

                    if (ch == '"')
                        inString = false;
                    i++;
                    continue;
                }

                if (ch == '"')
                {
                    inString = true;
                    builder.Append(ch);
                    i++;
                    continue;
                }

                if (ch == '/' && i + 1 < json.Length && (json[i + 1] == '*' || json[i + 1] == '/'))
                {
                    var lineComment = json[i + 1] == '/';
                    var comment = json.AsSpan(i + 2);
                    var end = lineComment ? comment.IndexOfAny('\r', '\n') : comment.IndexOf("*/");
                    if (end < 0)
                    {
                        if (!lineComment)
                        {
                            builder.Append(json, i, json.Length - i);
                            break;
                        }

                        end = json.Length;
                    }
                    else
                    {
                        end += i + 2;
                    }

                    if (builder.Length > 0 && builder[^1] is not (' ' or '\n'))
                        builder.Append(' ');

                    if (lineComment)
                    {
                        builder.Append(json, i, end - i);
                        i = end;
                        var remaining = json.AsSpan(end).TrimStart();
                        if (!remaining.IsEmpty && remaining[0] is not ('}' or ']'))
                            NewLine();
                    }
                    else
                    {
                        builder.Append(json, i, end - i + 2);
                        i = end + 2;
                    }

                    continue;
                }

                switch (ch)
                {
                    case '{':
                    case '[':
                        builder.Append(ch);
                        indent++;
                        NewLine();
                        i++;
                        break;
                    case '}':
                    case ']':
                        indent = Math.Max(0, indent - 1);
                        if (builder.Length > 0 && builder[^1] != '\n')
                            NewLine();
                        builder.Append(ch);
                        i++;
                        break;
                    case ',':
                        builder.Append(ch);
                        NewLine();
                        i++;
                        break;
                    case ':':
                        builder.Append(": ");
                        i++;
                        break;
                    case ' ':
                    case '\t':
                    case '\r':
                    case '\n':
                        i++;
                        break;
                    default:
                        builder.Append(ch);
                        i++;
                        break;
                }
            }

            return builder.ToString();
        }

    }
}
