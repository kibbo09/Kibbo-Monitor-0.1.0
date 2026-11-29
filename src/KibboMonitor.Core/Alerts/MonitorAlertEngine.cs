using KibboMonitor.Core.Models;

namespace KibboMonitor.Core.Alerts;

/// <summary>Evaluates consecutive samples on a single caller thread.</summary>
public sealed class MonitorAlertEngine
{
    private static readonly TimeSpan MaximumSampleGap = TimeSpan.FromSeconds(45);
    private readonly Dictionary<(AlertMetric Metric, string Device), Observation> observations = [];
    private readonly Dictionary<(AlertMetric Metric, string Device), DateTimeOffset> lastNotification = [];
    private Dictionary<AlertMetric, AlertRule> rules = [];
    private DateTimeOffset? lastSample;
    private IReadOnlyList<MonitorAlert> active = [];

    public IReadOnlyList<MonitorAlert> Active => active;

    public void Configure(AlertSettings settings)
    {
        var next = AlertSettings.Normalize(settings).Rules.ToDictionary(rule => rule.Metric);
        foreach (var key in observations.Keys.Where(key =>
                     !rules.TryGetValue(key.Metric, out var previous) || previous != next[key.Metric]).ToArray())
            observations.Remove(key);
        rules = next;
        active = ObservedAlerts();
    }

    public void RestoreCooldown(IReadOnlyList<MonitorAlert> history)
    {
        foreach (var item in history)
        {
            var key = (item.Metric, item.DeviceId);
            if (!lastNotification.TryGetValue(key, out var last) || item.Timestamp > last)
                lastNotification[key] = item.Timestamp;
        }
    }

    public AlertEvaluation Read(Snapshot? snapshot)
    {
        if (snapshot is null)
        {
            observations.Clear();
            lastSample = null;
            return new(active = [], []);
        }

        var time = snapshot.Timestamp;
        if (lastSample == time)
            return new(active, []);
        if (lastSample is { } previous && (time < previous || time - previous > MaximumSampleGap))
            observations.Clear();
        lastSample = time;

        var triggered = new List<MonitorAlert>();
        var seen = new HashSet<(AlertMetric Metric, string Device)>();
        foreach (var device in snapshot.Devices)
        {
            foreach (var rule in rules.Values)
            {
                if (!rule.Enabled || AlertMeasurements.Value(device, rule.Metric) is not double value)
                    continue;

                var key = (rule.Metric, device.Id);
                if (!seen.Add(key))
                    continue;
                if (!observations.TryGetValue(key, out var state))
                    observations[key] = state = new();

                if (state.Active is not null)
                {
                    if (Recovered(rule, value))
                    {
                        state.Active = null;
                        state.Since = null;
                    }
                    continue;
                }

                if (!Exceeded(rule, value))
                {
                    state.Since = null;
                    continue;
                }

                state.Since ??= time;
                if (time - state.Since.Value < TimeSpan.FromSeconds(rule.DurationSeconds))
                    continue;

                var alert = new MonitorAlert(time, rule.Metric, rule.Severity, device.Id, device.Name, value,
                    rule.Threshold, rule.DurationSeconds);
                state.Active = alert;
                if (lastNotification.TryGetValue(key, out var last) && time >= last &&
                    time - last < TimeSpan.FromSeconds(rule.CooldownSeconds))
                    continue;

                lastNotification[key] = time;
                triggered.Add(alert);
            }
        }

        foreach (var key in observations.Keys.Where(key => !seen.Contains(key)).ToArray())
            observations.Remove(key);
        foreach (var key in lastNotification.Keys.Where(key => time - lastNotification[key] > TimeSpan.FromDays(1)).ToArray())
            lastNotification.Remove(key);
        active = ObservedAlerts();
        return new(active, triggered);
    }

    private IReadOnlyList<MonitorAlert> ObservedAlerts() => observations.Values
        .Select(state => state.Active).OfType<MonitorAlert>()
        .OrderByDescending(alert => alert.Severity).ThenBy(alert => alert.Metric)
        .ThenBy(alert => alert.DeviceId, StringComparer.Ordinal).ToArray();

    private static bool Exceeded(AlertRule rule, double value) => rule.Metric == AlertMetric.FreeVolumeSpace
        ? value <= rule.Threshold : value >= rule.Threshold;

    private static bool Recovered(AlertRule rule, double value)
    {
        // Require a clear movement away from the threshold to avoid rapid re-arming.
        return rule.Metric switch
        {
            AlertMetric.FreeVolumeSpace => value >= Math.Min(100, rule.Threshold + 2) && value > rule.Threshold,
            _ when rule.Metric.IsTemperature() => value <= rule.Threshold - 2,
            _ => value <= Math.Max(0, rule.Threshold - 3)
        };
    }

    private sealed class Observation
    {
        public DateTimeOffset? Since { get; set; }
        public MonitorAlert? Active { get; set; }
    }
}
