using System;
using System.Buffers;
using System.Text;
using System.Text.RegularExpressions;

namespace LogGrokX.Data.Search;

internal static class BlockSearchFilter
{
    private static readonly SearchValues<char> Metacharacters = SearchValues.Create(@"\.^$|?*+()[]{");

    internal static SearchValues<string>? Create(Regex regex, Encoding encoding)
    {
        if (!encoding.IsSingleByte && encoding.CodePage is not (65001 or 1200 or 1201 or 12000 or 12001))
            return null;

        var fragment = GetRequiredFragment(regex);
        if (fragment.Length == 0)
            return null;

        var comparison = regex.Options.HasFlag(RegexOptions.IgnoreCase)
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        return SearchValues.Create([fragment], comparison);
    }

    internal static string GetRequiredFragment(Regex regex)
    {
        if (regex.GetType() != typeof(Regex) || regex.Options.HasFlag(RegexOptions.IgnorePatternWhitespace))
            return string.Empty;

        var pattern = regex.ToString();
        if (pattern.AsSpan().ContainsAny(Metacharacters))
        {
            if (!pattern.Contains('\\'))
                return string.Empty;

            try
            {
                var literal = Regex.Unescape(pattern);
                if (Regex.Escape(literal) != pattern)
                    return string.Empty;
                pattern = literal;
            }
            catch (ArgumentException)
            {
                return string.Empty;
            }
        }

        // Regex can fold I and K to characters that OrdinalIgnoreCase does not consider equal.
        var ignoreCase = regex.Options.HasFlag(RegexOptions.IgnoreCase);
        var best = ReadOnlySpan<char>.Empty;
        var start = 0;
        for (var i = 0; i < pattern.Length; i++)
        {
            var c = pattern[i];
            if (!char.IsAscii(c) || (ignoreCase && c is 'i' or 'I' or 'k' or 'K'))
                start = i + 1;
            else if (i - start + 1 > best.Length)
                best = pattern.AsSpan(start, i - start + 1);
        }

        return best.ToString();
    }

    internal static bool CanSkip(SearchValues<string> fragment, Encoding encoding, ReadOnlySpan<byte> bytes)
    {
        // This bounds scratch space and excludes every block that may need split-line overlap.
        if (bytes.Length >= LoaderImpl.MinSplitLineSize)
            return false;

        var buffer = ArrayPool<char>.Shared.Rent(encoding.GetMaxCharCount(bytes.Length));
        try
        {
            var length = encoding.GetChars(bytes, buffer);
            return !buffer.AsSpan(0, length).ContainsAny(fragment);
        }
        finally
        {
            ArrayPool<char>.Shared.Return(buffer);
        }
    }
}
