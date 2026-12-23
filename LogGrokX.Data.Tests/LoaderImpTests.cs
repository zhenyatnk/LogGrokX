using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace LogGrokX.Data.Tests
{
    [TestClass]
    public class LoaderImpTests
    {
        private readonly byte[] _cr = Encoding.UTF8.GetBytes("\r");
        private readonly byte[] _lf = Encoding.UTF8.GetBytes("\n");

        private int CrlfLength => _cr.Length + _lf.Length;
        private const int BufferSize = 256;

        [TestMethod]
        [DataRow(1200, BufferSize, BufferSize)]
        [DataRow(1200, 5, 5)]
        [DataRow(1201, BufferSize, 3)]
        [DataRow(12000, BufferSize, 5)]
        [DataRow(12001, 7, 7)]
        [DataRow(65001, BufferSize, 3)]
        public void KeepsLineOffsetsAcrossBufferBoundaries(int codePage, int bufferSize, int maxRead)
        {
            var encoding = Encoding.GetEncoding(codePage);
            var first = new string('x', BufferSize / 2 - 1) + "\u0A41\r\n";
            string[] lines = [first, "b\n", "last"];
            var data = encoding.GetBytes(string.Concat(lines));
            using var stream = new ShortReadStream(data, maxRead);
            var consumer = new RecordingConsumer(encoding);

            var loader = new LoaderImpl(bufferSize, consumer);
            loader.Load(stream, encoding.GetBytes("\r"), encoding.GetBytes("\n"), CancellationToken.None);

            var firstLength = encoding.GetByteCount(first);
            CollectionAssert.AreEqual(lines, consumer.Lines);
            CollectionAssert.AreEqual(new long[] { 0, firstLength, firstLength + encoding.GetByteCount("b\n") },
                consumer.Offsets);
            Assert.AreEqual(data.LongLength, consumer.TotalBytesRead);
        }

        [TestMethod]
        public void CheckEmptyStreamHasNoLines()
        {
            var lineIndex = DoLoad(Array.Empty<byte>());

            Assert.AreEqual(0, lineIndex.LineStarts.Count);
        }

        [TestMethod]
        public void CheckNoCrlfsInBuffer()
        {
            CheckLines(BufferSize);
        }

        [TestMethod]
        public void CheckNoCrlfsAndNoLinesInBuffer()
        {
            CheckLines(BufferSize, true);
        }
        
        [TestMethod]
        public void CheckNoCrlfsInBuffer25()
        {
            CheckLines((int)(BufferSize * 2.5));
        }
        
        [TestMethod]
        public void CheckNoCrlfsAndNoLinesInBuffer25()
        {
            CheckLines((int)(BufferSize * 2.5), true);
        }

        [TestMethod]
        public void CheckCrllfsAtTheEnd()
        {
            CheckLines(BufferSize, BufferSize - CrlfLength);
        }
        
        [TestMethod]
        public void CheckCrllfsAtTheEndWithHeader()
        {
            CheckLines(BufferSize, true, BufferSize - CrlfLength);
        }

        [TestMethod]
        public void CheckLineBetweenBuffers()
        {
            CheckLines(BufferSize * 2,
                    BufferSize / 2,
                    BufferSize / 2 + BufferSize);
        }

        [TestMethod]
        public void CheckLineBetweenBuffersWithHeader()
        {
            CheckLines(BufferSize * 2, true,
                BufferSize / 2,
                BufferSize / 2 + BufferSize);
        }

        [TestMethod]
        public void CheckLongLine()
        {
            CheckLines(BufferSize * 10);
        }
        
        [TestMethod]
        public void CheckLongHeader()
        {
            CheckLines(BufferSize * 10, true);
        }

        [TestMethod]
        public void CheckCrLfOnBorder()
        {
            CheckLines(BufferSize * 2, BufferSize - CrlfLength / 2);
        }
        
        [TestMethod]
        public void CheckCrLfOnBorderWithHeader()
        {
            CheckLines(BufferSize * 2, true, BufferSize - CrlfLength / 2);
        }

        [TestMethod]
        public void CheckShortLinesAfterLong()
        {
            var (crlfPositions, bufferSize) = CreateShortLinesAfterLong();

            CheckLines(bufferSize, crlfPositions);
        }
        
        [TestMethod]
        public void CheckShortLinesAfterLongWithHeader()
        {
            var (crlfPositions, bufferSize) = CreateShortLinesAfterLong();

            CheckLines(bufferSize, true, crlfPositions);
        }

        private static (int[] crlfPositions, int bufferSize) CreateShortLinesAfterLong()
        {
            int position;
            var crlfPositions = new[]
            {
                position = BufferSize + BufferSize / 2,
                position += BufferSize / 3,
                position += BufferSize / 3,
                position += BufferSize / 4,
                position += BufferSize / 4,
                position += BufferSize / 4,
                position += BufferSize / 4,
                position += BufferSize / 4,
                position += BufferSize / 4,
                position += BufferSize / 4,
                position += BufferSize / 4,
                position += BufferSize / 4,
                position += BufferSize / 5,
                position += BufferSize / 5,
                position += BufferSize / 5,
                position += BufferSize / 5,
                position += BufferSize / 5,
                position += BufferSize / 5,
                position += BufferSize / 5,
                position += BufferSize / 5,
                position += BufferSize / 5,
                position += BufferSize / 5,
                position += BufferSize / 5,
                position += BufferSize / 5,
                position += BufferSize / 5,
                position += BufferSize / 5,
                position + BufferSize / 5
            };

            var bufferSize = (crlfPositions.Last() / BufferSize + 1) * BufferSize;
            return (crlfPositions, bufferSize);
        }

        private void CheckLines(int bufferSize, params int[] crlfPositions)
        {
            CheckLines(bufferSize, false, crlfPositions);
        }

        private void CheckLines(int bufferSize, bool haveHeader, params int[] crlfPositions)
        {
            Array.Sort(crlfPositions);
            var buffer = new byte[bufferSize];
            foreach (var crlfPosition in crlfPositions)
            {
                AddCrlf(buffer, crlfPosition);
            }

            if (haveHeader)
            {
                buffer[0] = 1;
            }
            
            var lineIndex = DoLoad(buffer);
            var lineStarts = lineIndex.LineStarts;

            bool haveLastLine = !crlfPositions.Any(position => position == bufferSize - CrlfLength);
            var supposedLineStartsCount = crlfPositions.Length + (haveLastLine ? 1 : 0) - (haveHeader ? 1 : 0);

            Assert.AreEqual(supposedLineStartsCount, lineStarts.Count);

            if (supposedLineStartsCount == 0)
                return;

            if (!haveHeader)
            {
                Assert.AreEqual(0, lineStarts[0]);
                for (var idx = 0; idx < crlfPositions.Length - (haveLastLine ? 0 : 1); idx++)
                {
                    Assert.AreEqual(crlfPositions[idx] + CrlfLength, lineStarts[idx + 1]);
                }
            }
            else
            {
                Assert.AreEqual(crlfPositions[0] + CrlfLength, lineStarts[0]);
                for (var idx = 1; idx < crlfPositions.Length - (haveLastLine ? 0 : 1); idx++)
                {
                    Assert.AreEqual(crlfPositions[idx] + CrlfLength, lineStarts[idx]);
                }
            }
        }

        private void AddCrlf(byte[] buffer, int position)
        {
            _cr.CopyTo(buffer, position);
            _lf.CopyTo(buffer, position + _cr.Length);
        }

        private LineIndexMock DoLoad(byte[] buffer)
        {
            var lineIndex = new LineIndexMock();
            var dataConsumer = new LineDataConsumerMock(lineIndex);
            var loader = new LoaderImpl(BufferSize, dataConsumer);
            var stream = new MemoryStream(buffer);
            var token = new CancellationToken();
            loader.Load(stream, _cr.AsSpan(), _lf.AsSpan(), token);
            return lineIndex;
        }

        private sealed class ShortReadStream(byte[] data, int maxRead) : MemoryStream(data)
        {
            public override int Read(Span<byte> buffer) => base.Read(buffer[..Math.Min(buffer.Length, maxRead)]);
        }

        private sealed class RecordingConsumer(Encoding encoding) : ILineDataConsumer
        {
            public List<string> Lines { get; } = new();
            public List<long> Offsets { get; } = new();
            public long TotalBytesRead { get; private set; } = -1;

            public void AddLineData(long offset, Span<byte> lineData)
            {
                Lines.Add(encoding.GetString(lineData));
                Offsets.Add(offset);
            }

            public void CompleteAdding(long totalBytesRead, Exception? error = null) => TotalBytesRead = totalBytesRead;
        }
    }
}
