using System;
using System.Text.RegularExpressions;
using System.Threading;
using LogGrokX.Data;

namespace LogGrokX.TestUtilities;

internal sealed class SimulatedRegexTimeout : Regex
{
    private int _attempts;

    public SimulatedRegexTimeout() : base("sample", RegexOptions.None, UserRegex.MatchTimeout)
    {
        factory = new TimeoutRunnerFactory(this);
    }

    public int Attempts => Volatile.Read(ref _attempts);

    private sealed class TimeoutRunnerFactory(SimulatedRegexTimeout regex) : RegexRunnerFactory
    {
        protected override RegexRunner CreateInstance() => new TimeoutRunner(regex);
    }

    private sealed class TimeoutRunner(SimulatedRegexTimeout regex) : RegexRunner
    {
        protected override void InitTrackCount()
        {
        }

        protected override void Scan(ReadOnlySpan<char> text)
        {
            Interlocked.Increment(ref regex._attempts);
            throw new RegexMatchTimeoutException();
        }
    }
}
