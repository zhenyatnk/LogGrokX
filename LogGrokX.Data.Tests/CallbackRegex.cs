using System;
using System.Text.RegularExpressions;
using System.Threading;

namespace LogGrokX.Data.Tests;

// Runs a callback for every matched line, so that a test controls what happens inside a search batch.
internal sealed class CallbackRegex : Regex
{
    private int _calls;

    public CallbackRegex(Func<int, bool> isMatch) : base("sample")
    {
        factory = new CallbackRunnerFactory(this, isMatch);
    }

    public int Calls => Volatile.Read(ref _calls);

    private sealed class CallbackRunnerFactory(CallbackRegex regex, Func<int, bool> isMatch) : RegexRunnerFactory
    {
        protected override RegexRunner CreateInstance() => new CallbackRunner(regex, isMatch);
    }

    private sealed class CallbackRunner(CallbackRegex regex, Func<int, bool> isMatch) : RegexRunner
    {
        protected override void InitTrackCount()
        {
        }

        protected override void Scan(ReadOnlySpan<char> text)
        {
            if (isMatch(Interlocked.Increment(ref regex._calls)))
                Capture(0, 0, text.Length);
        }
    }
}
