using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using LogGrokX.Data;

namespace LogGrokX
{
    internal static class LogMetaInformationProvider
    {
        private const int ProbeSizeLines = 256;
        private const int ProbeSizeBytes = 1024 * 1024;
        private const double DetectThreshold = 0.05;

        public static LogMetaInformation GetLogMetaInformation(string fileName,
            IEnumerable<LogFormat> logFormats)
        {
            var metas = logFormats
                .Select(m => new LogMetaInformation(m));   

            Dictionary<(string fileName, byte mask), IReadOnlyList<string>> cache = new();
            var bestFitter = metas
                .Select(meta => (meta, ratio: GetRatio(meta, fileName, cache)))
                .OrderByDescending(m => m.ratio)
                .Where(m => m.ratio > DetectThreshold)
                .Select(m => m.meta)
                .FirstOrDefault();

            return bestFitter ?? LogMetaInformation.CreateTextFileMetaInformation();                
        }

        private static double GetRatio(LogMetaInformation logMetaInformation, string fileName, 
            Dictionary<(string fileName, byte mask), IReadOnlyList<string>> cache)
        {
            var regex = new Regex(logMetaInformation.LineRegex, RegexOptions.None, UserRegex.MatchTimeout);

            IEnumerable<string> ReadLines(string file, byte xorMask)
            {
                var logFile = new LogFile(file, xorMask);
                using var fileStream =  logFile.OpenForSequentialRead();
                var buffer = ArrayPool<byte>.Shared.Rent(ProbeSizeBytes);
                try
                {
                    var bytesRead = fileStream.Read(buffer.AsSpan(0, ProbeSizeBytes));
                    using var memoryStream = new MemoryStream(buffer, 0, bytesRead);
                    using var streamReader = new StreamReader(memoryStream);
                    while (!streamReader.EndOfStream)
                        yield return streamReader.ReadLine()!;
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }
            }

            var fileAndMask = (fileName, logMetaInformation.XorMask);
            if (!cache.TryGetValue(fileAndMask, out var sourceLines))
            {
                sourceLines = ReadLines(fileAndMask.fileName, fileAndMask.XorMask).Take(ProbeSizeLines).ToList();
                cache.Add(fileAndMask, sourceLines);
            }

            return GetMatchRatio(regex, sourceLines);
        }

        internal static double GetMatchRatio(Regex regex, IReadOnlyList<string> sourceLines)
        {
            if (sourceLines.Count == 0)
                return 0;

            var matched = 0;
            try
            {
                foreach (var line in sourceLines)
                    if (regex.IsMatch(line))
                        matched++;
            }
            catch (RegexMatchTimeoutException)
            {
                return 0;
            }

            return (double)matched / sourceLines.Count;
        }
    }
}
