using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace LogGrokX.Data.Search;

// A Regex caches a single runner, so concurrent matches on one instance allocate a new runner every time.
// Copies are expensive to compile: share the pool between all files of one search.
public sealed class RegexPool
{
    private readonly ConcurrentBag<Regex> _idle = new();

    public RegexPool(Regex regex)
    {
        Regex = regex;
        _idle.Add(regex);
    }

    public Regex Regex { get; }

    internal int IdleCount => _idle.Count;

    public Regex Rent()
    {
        if (_idle.TryTake(out var regex))
            return regex;

        return Regex.GetType() == typeof(Regex)
            ? new Regex(Regex.ToString(), Regex.Options, Regex.MatchTimeout)
            : Regex;
    }

    public void Return(Regex regex) => _idle.Add(regex);
}
