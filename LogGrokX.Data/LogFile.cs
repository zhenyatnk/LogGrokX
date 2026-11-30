using System;
using System.IO;
using System.Text;

using UtfUnknown;

namespace LogGrokX.Data
{
    public class LogFile
    {
        private readonly Lazy<Encoding> _encoding;
        private readonly byte _xorMask;

        public LogFile(string filePath, byte xorMask)
        {
            _xorMask = xorMask;
            FilePath = filePath;
            using (var stream = OpenFileForSequentialRead(FilePath))
                FileSize = stream.Length;
            _encoding= new Lazy<Encoding>(DetectEncoding);
        }

        public string FilePath { get;  }

        public long FileSize { get; }

        public Encoding Encoding => _encoding.Value;

        public Stream OpenForSequentialRead() => OpenFileForSequentialRead(FilePath);

        public Stream Open() => OpenFile(FilePath);

        private readonly Encoding[] _unicodeEncodings = new[]
        {
            Encoding.UTF32, Encoding.UTF8, Encoding.Unicode,
            Encoding.BigEndianUnicode
        };

        private Encoding DetectEncoding()
        {
            var buffer = new byte[8192];
            int length;
            using (var stream = OpenForSequentialRead())
                length = stream.Read(buffer, 0, buffer.Length);
            var span = buffer.AsSpan(0, length);

            // try to find BOM
            foreach (var unicodeEncoding in _unicodeEncodings)
            {
                if (span.StartsWith(unicodeEncoding.Preamble))
                    return unicodeEncoding;
            }
            
            // try to detect BOM-less utf-16 by crlfs 
            var crlf = "\r\n";
            var crlfUnicode = Encoding.Unicode.GetBytes(crlf);
            var crlfBigEndianUnicode = Encoding.BigEndianUnicode.GetBytes(crlf);

            var haveUnicodeCrlf = false;
            var haveBigEndianUnicodeCrlf = false;
            for (var i = 0; i <= span.Length - crlfUnicode.Length; i += sizeof(char))
            {
                var candidate = span.Slice(i, crlfUnicode.Length);
                haveUnicodeCrlf |= candidate.SequenceEqual(crlfUnicode);
                haveBigEndianUnicodeCrlf |= candidate.SequenceEqual(crlfBigEndianUnicode);
            }
            if (haveUnicodeCrlf && !haveBigEndianUnicodeCrlf) 
                return Encoding.Unicode;
            if (!haveUnicodeCrlf && haveBigEndianUnicodeCrlf) 
                return Encoding.BigEndianUnicode;
            
            // try to detect BOM-less utf-16 by nulls distribution
            var evenNullCount = 0;
            var oddNullCount = 0;
            for (var i = 0; i < length / 2; i++)
            {
                if (buffer[i*2] == 0) evenNullCount++;
                if (buffer[i*2 + 1] == 0) oddNullCount++;
            }

            var possibleUnicodeCharPercent = length == 0 ? 0 : oddNullCount * 2 * 100 / length;
            var possibleBigEndianCharPercent = length == 0 ? 0 : evenNullCount * 2 * 100 / length;
            if (possibleUnicodeCharPercent > 70 && possibleBigEndianCharPercent < 10)
            {
                return Encoding.Unicode;
            }
            
            if (possibleBigEndianCharPercent > 70 && possibleUnicodeCharPercent < 10)
            {
                return Encoding.BigEndianUnicode;
            }

            var detectResult = CharsetDetector.DetectFromBytes(buffer, 0, length);
            var detectedEncoding = detectResult?.Detected?.Encoding ?? Encoding.UTF8;
            
            return detectedEncoding != Encoding.ASCII ? detectedEncoding : Encoding.UTF8;
        }
        
        private Stream OpenFileForSequentialRead(string fileName)
        {
            const int bufferSize = 64 * 1024;
            var fileStream = new FileStream(fileName,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite,
                bufferSize,
                FileOptions.SequentialScan);

            return _xorMask == 0 ? fileStream : new MaskedStream(fileStream, _xorMask);
        }

        private Stream OpenFile(string fileName)
        {
            var fileStream = new FileStream(fileName,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite,
                bufferSize: 1,
                FileOptions.RandomAccess);
            
            return _xorMask == 0 ? fileStream : new MaskedStream(fileStream, _xorMask);
        }
    }
}
