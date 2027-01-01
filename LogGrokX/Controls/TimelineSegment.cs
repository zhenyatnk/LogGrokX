using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace LogGrokX.Controls
{
    internal sealed class TimelineSegmentSnapshot(List<TimelineSegment> segments)
        : ReadOnlyCollection<TimelineSegment>(segments);

    public sealed class TimelineSegment
    {
        public TimelineSegment(int startLine, int endLine, string color)
        {
            StartLine = startLine;
            EndLine = endLine;
            Color = color;
        }

        public int StartLine { get; }

        public int EndLine { get; }

        public string Color { get; }
    }
}