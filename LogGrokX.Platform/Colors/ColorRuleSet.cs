using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using LogGrokX.Platform;

namespace LogGrokX.Platform.Colors;

public sealed record ColorRuleDefinition(Regex Regex, string ForegroundColor, string BackgroundColor)
{
    public bool IsMatch(string text)
    {
        try
        {
            return Regex.IsMatch(text);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }
}

public class ColorRuleSet
{
    private static readonly ConcurrentDictionary<string, Regex> Regexes = new();
    private static readonly TimeSpan MatchTimeout = TimeSpan.FromSeconds(2);
    public IReadOnlyList<ColorRuleDefinition> Rules { get; }

    public ColorRuleSet(Configuration.ColorSettings configuration, IColorValidator validator)
    {
        ArgumentNullException.ThrowIfNull(validator);
        Rules = configuration.Rules.Select(rule =>
        {
            if (!validator.IsValid(rule.ForegroundColor) || !validator.IsValid(rule.BackgroundColor))
                throw new FormatException("Invalid color.");
            return new ColorRuleDefinition(Regexes.GetOrAdd(rule.RegexString,
                    pattern => new Regex(pattern, RegexOptions.Compiled, MatchTimeout)),
                rule.ForegroundColor, rule.BackgroundColor);
        }).ToArray();
    }
}
