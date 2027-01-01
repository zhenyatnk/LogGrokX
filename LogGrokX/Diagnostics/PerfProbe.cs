using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace LogGrokX.Diagnostics;

public static class PerfProbe
{
    public static readonly bool Enabled =
        Environment.GetEnvironmentVariable("LOGGROKX_PERF") == "1";

    private const double BytesPerMb = 1024.0 * 1024.0;
    private static readonly Logger Log = Logger.Get("PerfProbe");

    [ThreadStatic]
    private static Counters? _counters;

    public static void Start()
    {
        if (!Enabled || _counters != null)
            return;

        var tier = RenderCapability.Tier >> 16;
        Log.Info("perf env: renderTier={0} renderMode={1} wheelLines={2}",
            tier, RenderOptions.ProcessRenderMode, SystemParameters.WheelScrollLines);

        var counters = _counters = new Counters();
        CompositionTarget.Rendering += counters.OnRendering;

        var timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(
                double.TryParse(Environment.GetEnvironmentVariable("LOGGROKX_PERF_INTERVAL"), out var sec) ? sec : 1)
        };
        timer.Tick += (_, _) =>
        {
            var snapshot = counters.TakeSnapshot();
            Task.Run(snapshot.Report).LogFailure(nameof(PerfProbe));
        };
        timer.Start();

        new Thread(() => PingLoop(counters)) { IsBackground = true, Name = "PerfProbePing" }.Start();
    }

    private static void PingLoop(Counters counters)
    {
        var dispatcher = counters.Dispatcher;
        try
        {
            while (!dispatcher.HasShutdownStarted)
            {
                Thread.Sleep(15);
                var start = Stopwatch.GetTimestamp();
                dispatcher.Invoke(() => counters.Ping.Add(Stopwatch.GetTimestamp() - start), DispatcherPriority.Send);
            }
        }
        catch (OperationCanceledException) when (dispatcher.HasShutdownStarted)
        {
        }
    }

    public static void RecordMeasure(long startTimestamp)
    {
        if (!Enabled) return;
        _counters?.Measure.Add(Stopwatch.GetTimestamp() - startTimestamp);
    }

    public static void RecordArrange(long startTimestamp)
    {
        if (!Enabled) return;
        _counters?.Arrange.Add(Stopwatch.GetTimestamp() - startTimestamp);
    }

    public static void RecordRender(long startTimestamp)
    {
        if (!Enabled) return;
        _counters?.Render.Add(Stopwatch.GetTimestamp() - startTimestamp);
    }

    public static void RecordTextMeasure(long startTimestamp)
    {
        if (!Enabled) return;
        _counters?.TextMeasure.Add(Stopwatch.GetTimestamp() - startTimestamp);
    }

    public static void RecordElement(long startTimestamp)
    {
        if (!Enabled) return;
        _counters?.Element.Add(Stopwatch.GetTimestamp() - startTimestamp);
    }

    public static void RecordScroll(long startTimestamp)
    {
        if (!Enabled) return;
        _counters?.Scroll.Add(Stopwatch.GetTimestamp() - startTimestamp);
    }

    public static void RecordElementAlloc(long bytes)
    {
        if (!Enabled) return;
        if (_counters is { } counters)
            counters.ElementAllocBytes += bytes;
    }

    public static long AllocMark() => Enabled ? GC.GetAllocatedBytesForCurrentThread() : 0;

    public static void RecordAlloc(string site, long bytes)
    {
        if (!Enabled) return;
        _counters?.RecordAlloc(site, bytes);
    }

    public static void RecordAlloc(string site, long start, long end)
    {
        if (!Enabled) return;
        _counters?.RecordAlloc(site, end - start);
    }

    internal struct Timing
    {
        public int Count { get; private set; }
        private long _total;
        private long _max;
        public readonly double TotalMs => _total * 1000.0 / Stopwatch.Frequency;
        public readonly double MaxMs => _max * 1000.0 / Stopwatch.Frequency;
        public readonly double AverageMs => Count > 0 ? TotalMs / Count : 0;

        public void Add(long elapsed)
        {
            _total += elapsed;
            _max = Math.Max(_max, elapsed);
            Count++;
        }
    }

    internal sealed class Counters : DispatcherObject
    {
        private long _lastFrameTimestamp;
        private Timing _frame;
        internal Timing Ping;
        internal Timing Scroll;
        internal Timing Measure;
        internal Timing Arrange;
        internal Timing Render;
        internal Timing TextMeasure;
        internal Timing Element;
        internal long ElementAllocBytes;
        private Dictionary<string, long> _allocSites = new();
        private MemoryTotals _baseline = MemoryTotals.Read();

        internal void OnRendering(object? sender, EventArgs e)
        {
            var now = Stopwatch.GetTimestamp();
            if (_lastFrameTimestamp != 0)
            {
                var elapsed = now - _lastFrameTimestamp;
                _frame.Add(elapsed);
                if (elapsed > Stopwatch.Frequency * 0.05)
                    Log.Info($"perf hitch {elapsed * 1000.0 / Stopwatch.Frequency:F0}ms at {DateTime.Now:HH:mm:ss.fff}");
            }

            _lastFrameTimestamp = now;
        }

        internal void RecordAlloc(string site, long bytes)
        {
            _allocSites.TryGetValue(site, out var existing);
            _allocSites[site] = existing + bytes;
        }

        internal Snapshot TakeSnapshot()
        {
            VerifyAccess();
            var now = MemoryTotals.Read();
            var snapshot = new Snapshot(_frame, Ping, Scroll, Measure, Arrange, Render, TextMeasure, Element,
                now.Since(_baseline), ElementAllocBytes, _allocSites);
            _baseline = now;
            _frame = Ping = Scroll = Measure = Arrange = Render = TextMeasure = Element = default;
            ElementAllocBytes = 0;
            _allocSites = new();
            return snapshot;
        }
    }

    internal readonly record struct MemoryTotals(int Gen0, int Gen1, int Gen2, TimeSpan Pause, long Bytes, long UiBytes)
    {
        internal static MemoryTotals Read() => new(GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2),
            GC.GetTotalPauseDuration(), GC.GetTotalAllocatedBytes(false), GC.GetAllocatedBytesForCurrentThread());

        internal MemoryTotals Since(MemoryTotals start) => new(Gen0 - start.Gen0, Gen1 - start.Gen1, Gen2 - start.Gen2,
            Pause - start.Pause, Bytes - start.Bytes, UiBytes - start.UiBytes);
    }

    internal sealed record Snapshot(Timing Frame, Timing Ping, Timing Scroll, Timing Measure, Timing Arrange,
        Timing Render, Timing TextMeasure, Timing Element, MemoryTotals Memory, long ElementAllocBytes,
        IReadOnlyDictionary<string, long> AllocSites)
    {
        internal void Report()
        {
            Log.Info(
                "perf frame={0:F1}ms avg/{1:F1}ms max/{2} n | ping={3:F2}ms avg/{4:F2}ms max/{5} n | scroll={6:F2}ms avg/{7:F2}ms max/{8} n | gc={9}/{10}/{11} pause={12:F1}ms alloc={13:F1}MB ui={14:F2}MB el={15:F2}MB | measure={16:F2}ms/{17} | arrange={18:F2}ms/{19} | render={20:F2}ms/{21} | textMeasure={22:F2}ms/{23} | element={24:F2}ms/{25}",
                Frame.AverageMs, Frame.MaxMs, Frame.Count,
                Ping.AverageMs, Ping.MaxMs, Ping.Count,
                Scroll.AverageMs, Scroll.MaxMs, Scroll.Count,
                Memory.Gen0, Memory.Gen1, Memory.Gen2, Memory.Pause.TotalMilliseconds,
                Memory.Bytes / BytesPerMb, Memory.UiBytes / BytesPerMb, ElementAllocBytes / BytesPerMb,
                Measure.TotalMs, Measure.Count, Arrange.TotalMs, Arrange.Count, Render.TotalMs, Render.Count,
                TextMeasure.TotalMs, TextMeasure.Count, Element.TotalMs, Element.Count);

            if (AllocSites.Count == 0)
                return;

            var sites = new StringBuilder("perf alloc sites: ");
            foreach (var pair in AllocSites)
                sites.Append(pair.Key).Append('=').Append(pair.Value / BytesPerMb).Append("MB ");
            Log.Info(sites.ToString());
        }
    }
}
