using System.Diagnostics;
using KibboMonitor.Core.Models;

namespace KibboMonitor.Hardware.Gaming;

internal sealed class FrameAccumulator
{
    private const int MaximumSwapChains = 16;
    private readonly Lock gate = new();
    private readonly Dictionary<ulong, SwapChain> chains = [];

    public void Add(PresentSample sample, long arrival)
    {
        lock (gate)
        {
            if (!chains.TryGetValue(sample.SwapChain, out var chain))
            {
                if (chains.Count == MaximumSwapChains)
                {
                    var oldest = chains.MinBy(pair => pair.Value.LastArrival);
                    chains.Remove(oldest.Key);
                }
                chains.Add(sample.SwapChain, chain = new());
            }
            chain.Add(sample, arrival);
        }
    }

    public FrameMetrics? GetMetrics(long now, bool live)
    {
        lock (gate)
        {
            var dominant = chains.Values.MaxBy(chain => chain.Count);
            if (dominant is null)
                return null;

            foreach (var chain in chains.Values)
                chain.CleanRecent(now);

            var active = live ? chains.Values.MaxBy(chain => chain.RecentCount) : null;
            var (p95, p99) = dominant.GetPercentiles();
            return new(dominant.Count, active?.CurrentFps, active?.CurrentFrameTime,
                dominant.AverageFps, p95, p99, dominant.PercentilesEstimated);
        }
    }

    private sealed class SwapChain
    {
        private const int ReservoirSize = 16_384;
        private const int RecentLimit = 4_096;
        private readonly Queue<(PresentSample Sample, long Arrival)> recent = new();
        private readonly List<double> durations = [];
        private double totalMs;
        private double recentTotalMs;
        private double timestamp = double.NegativeInfinity;
        private double? lastFrameTime;
        private (double P95, double P99) percentiles;
        private bool needsPercentiles;

        public long Count { get; private set; }
        public long LastArrival { get; private set; }
        public int RecentCount => recent.Count;
        public double? CurrentFps => recent.Count == 0 ? null : recent.Count * 1000d / recentTotalMs;
        public double? CurrentFrameTime => recent.Count == 0 ? null : lastFrameTime;
        public double AverageFps => Count * 1000d / totalMs;
        public bool PercentilesEstimated => Count > ReservoirSize;

        public void Add(PresentSample sample, long arrival)
        {
            if (sample.TimestampSeconds <= timestamp)
                return;

            timestamp = sample.TimestampSeconds;
            LastArrival = arrival;
            lastFrameTime = sample.FrameTimeMs;
            Count++;
            totalMs += sample.FrameTimeMs;
            recent.Enqueue((sample, arrival));
            recentTotalMs += sample.FrameTimeMs;
            CleanRecent(arrival);

            if (durations.Count < ReservoirSize)
            {
                durations.Add(sample.FrameTimeMs);
                needsPercentiles = true;
                return;
            }

            var slot = Random.Shared.NextInt64(Count);
            if (slot < ReservoirSize)
            {
                durations[(int)slot] = sample.FrameTimeMs;
                needsPercentiles = true;
            }
        }

        public void CleanRecent(long now)
        {
            while (recent.TryPeek(out var oldest) &&
                (recent.Count > RecentLimit || timestamp - oldest.Sample.TimestampSeconds > 1 ||
                    Stopwatch.GetElapsedTime(oldest.Arrival, now) > TimeSpan.FromSeconds(2)))
            {
                recent.Dequeue();
                recentTotalMs -= oldest.Sample.FrameTimeMs;
            }

            if (recent.Count == 0)
                recentTotalMs = 0;
        }

        public (double P95, double P99) GetPercentiles()
        {
            if (!needsPercentiles)
                return percentiles;

            var sorted = durations.ToArray();
            Array.Sort(sorted);
            double NearestRank(double fraction) => sorted[(int)Math.Ceiling(sorted.Length * fraction) - 1];
            percentiles = (NearestRank(.95), NearestRank(.99));
            needsPercentiles = false;
            return percentiles;
        }
    }
}
