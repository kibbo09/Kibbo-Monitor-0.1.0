namespace KibboMonitor.Core.Models;

public enum FrameCaptureState
{
    WaitingForFrames,
    Capturing,
    NoFrames,
    Completed,
    MissingExecutable,
    TargetUnavailable,
    IncompatibleOutput,
    AccessDenied,
    Failed
}

/// <summary>Cadence of Present() calls, where frametime is the time between presentations.</summary>
public sealed record FrameMetrics(long FrameCount, double? CurrentFps, double? CurrentFrameTimeMs,
    double AverageFps, double P95FrameTimeMs, double P99FrameTimeMs, bool PercentilesEstimated);

public sealed record FrameCaptureUpdate(FrameCaptureState State, FrameMetrics? Metrics = null, int? ExitCode = null);
