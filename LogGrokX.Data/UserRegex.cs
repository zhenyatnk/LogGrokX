using System;

namespace LogGrokX.Data;

public static class UserRegex
{
    public static TimeSpan MatchTimeout { get; } = TimeSpan.FromSeconds(2);
}
