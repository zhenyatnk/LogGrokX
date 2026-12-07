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
        private const int ProbeBlockCount = 4;
        private const int ProbeSizeLines = 20;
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
            var fileAndMask = (fileName, logMetaInformation.XorMask);
            if (!cache.TryGetValue(fileAndMask, out var sourceLines))
            {
                sourceLines = ReadProbeLines(fileAndMask.fileName, fileAndMask.XorMask);
                cache.Add(fileAndMask, sourceLines);
            }

            return GetMatchRatio(regex, sourceLines);
        }

        private static IReadOnlyList<string> ReadProbeLines(string fileName, byte xorMask)
        {
            var logFile = new LogFile(fileName, xorMask);
            var result = new List<string>(ProbeBlockCount * ProbeSizeLines);
            var buffer = ArrayPool<byte>.Shared.Rent(ProbeSizeBytes);
            try
            {
                foreach (var offset in GetProbeOffsets(logFile))
                {
                    using var fileStream = new FileStream(fileName, FileMode.Open, FileAccess.Read,
                        FileShare.ReadWrite, 64 * 1024, FileOptions.RandomAccess);
                    fileStream.Position = offset;
                    var bytesRead = fileStream.Read(buffer.AsSpan(0, ProbeSizeBytes));
                    if (xorMask != 0)
                        for (var i = 0; i < bytesRead; i++)
                            buffer[i] ^= xorMask;

                    using var memoryStream = new MemoryStream(buffer, 0, bytesRead);
                    using var reader = new StreamReader(memoryStream, logFile.Encoding, offset == 0);
                    if (offset > 0)
                        reader.ReadLine();
                    for (var i = 0; i < ProbeSizeLines && !reader.EndOfStream; i++)
                        result.Add(reader.ReadLine()!);
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }

            return result;
        }

        private static IReadOnlyList<long> GetProbeOffsets(LogFile logFile)
        {
            if (logFile.FileSize <= ProbeSizeBytes)
                return [0];

            var codeUnitSize = logFile.Encoding.CodePage is 12000 or 12001
                ? 4
                : logFile.Encoding.CodePage is 1200 or 1201 ? 2 : 1;
            var maxOffset = logFile.FileSize - ProbeSizeBytes;
            var targetCount = (int)Math.Min(ProbeBlockCount, maxOffset / codeUnitSize + 1);
            var random = new Random(42);
            var offsets = new HashSet<long> { 0 };
            var attempts = 0;
            while (offsets.Count < targetCount && attempts++ < ProbeBlockCount * 4)
            {
                var offset = random.NextInt64(maxOffset + 1);
                offset -= offset % codeUnitSize;
                offsets.Add(offset);
            }

            for (var offset = 0L; offsets.Count < targetCount; offset += codeUnitSize)
                offsets.Add(offset);
            return offsets.OrderBy(offset => offset).ToArray();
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
