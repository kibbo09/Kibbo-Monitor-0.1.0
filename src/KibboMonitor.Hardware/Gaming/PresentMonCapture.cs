using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using KibboMonitor.Core.Models;

namespace KibboMonitor.Hardware.Gaming;

public static class PresentMonCapture
{
    private static readonly TimeSpan ReportInterval = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Starts an explicitly selected PresentMon console and invokes updates on a worker thread.
    /// The returned task ends after capture exits and supplies the final aggregate.
    /// </summary>
    public static Task<FrameCaptureUpdate> CaptureAsync(string executablePath, int processId,
        DateTimeOffset processStartedAt, Action<FrameCaptureUpdate> onUpdate, CancellationToken cancellationToken) =>
        Task.Run(() => CaptureCoreAsync(executablePath, processId, processStartedAt, onUpdate, cancellationToken));

    private static async Task<FrameCaptureUpdate> CaptureCoreAsync(string executablePath, int processId,
        DateTimeOffset processStartedAt, Action<FrameCaptureUpdate> onUpdate, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
            return new(FrameCaptureState.NoFrames);
        if (!ValidateExecutable(executablePath))
            return new(FrameCaptureState.MissingExecutable);
        if (processId <= 0 || processId == Environment.ProcessId)
            return new(FrameCaptureState.TargetUnavailable);

        var sessionName = "KibboMonitor-" + Guid.NewGuid().ToString("N");
        var session = new FrameAccumulator();
        var parser = new PresentMonCsv(processId);
        var diagnostics = new PresentMonDiagnostics();
        try
        {
            using var target = Process.GetProcessById(processId);
            if (target.StartTime.ToUniversalTime() != processStartedAt.UtcDateTime || target.HasExited)
                return new(FrameCaptureState.TargetUnavailable);

            using var watcher = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var targetExit = target.WaitForExitAsync(watcher.Token);
            try
            {
                if (targetExit.IsCompleted)
                {
                    if (cancellationToken.IsCancellationRequested)
                        return new(FrameCaptureState.NoFrames);
                    await targetExit;
                    return new(FrameCaptureState.TargetUnavailable);
                }

                var arguments = CreateStartInfo(executablePath, sessionName, redirect: true);
                foreach (var value in new[]
                {
                    "--process_id", processId.ToString(CultureInfo.InvariantCulture),
                    "--output_stdout", "--no_console_stats", "--v1_metrics", "--no_track_gpu", "--no_track_input",
                    "--no_track_display", "--terminate_on_proc_exit"
                })
                    arguments.ArgumentList.Add(value);

                using var helper = Process.Start(arguments);
                if (helper is null)
                    return new(FrameCaptureState.Failed);

                using var readCancellation = new CancellationTokenSource();
                var frames = DrainFramesAsync(helper.StandardOutput, parser, session, diagnostics, readCancellation.Token);
                var errors = DrainErrorsAsync(helper.StandardError, diagnostics, readCancellation.Token);
                var helperExit = helper.WaitForExitAsync();
                bool stopped;
                try
                {
                    onUpdate(new(FrameCaptureState.WaitingForFrames));
                    stopped = await WatchAsync(helperExit, targetExit, frames, session, onUpdate, watcher.Token);
                }
                finally
                {
                    if (!helper.HasExited)
                        await StopHelperAsync(helper, executablePath, sessionName);
                    readCancellation.CancelAfter(StopTimeout);
                    await WaitForReaderAsync(frames, readCancellation.Token);
                    await WaitForReaderAsync(errors, readCancellation.Token);
                }

                var metrics = session.GetMetrics(Stopwatch.GetTimestamp(), live: false);
                int? exitCode = helper.HasExited ? helper.ExitCode : null;
                return new(ResolveStatus(stopped, exitCode, metrics, parser, diagnostics), metrics, exitCode);
            }
            finally
            {
                await watcher.CancelAsync();
            }
        }
        catch (Win32Exception error) when (error.NativeErrorCode is 5 or 740)
        {
            return new(FrameCaptureState.AccessDenied, ExitCode: error.NativeErrorCode);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException)
        {
            return new(FrameCaptureState.TargetUnavailable);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception)
        {
            return new(FrameCaptureState.Failed,
                session.GetMetrics(Stopwatch.GetTimestamp(), live: false),
                (error as Win32Exception)?.NativeErrorCode);
        }
    }

    private static bool ValidateExecutable(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) ||
            path.StartsWith(@"\\", StringComparison.Ordinal) || !File.Exists(path))
            return false;
        return Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase) &&
            Path.GetFileName(path).StartsWith("PresentMon", StringComparison.OrdinalIgnoreCase);
    }

    private static ProcessStartInfo CreateStartInfo(string path, string sessionName, bool redirect)
    {
        var start = new ProcessStartInfo
        {
            FileName = path,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = redirect,
            RedirectStandardError = redirect
        };
        start.ArgumentList.Add("--session_name");
        start.ArgumentList.Add(sessionName);
        return start;
    }

    private static async Task<bool> WatchAsync(Task helperExit, Task targetExit, Task frames,
        FrameAccumulator session, Action<FrameCaptureUpdate> onUpdate, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            using var interval = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var tick = Task.Delay(ReportInterval, interval.Token);
            var ready = await Task.WhenAny(helperExit, targetExit, frames, tick);
            if (ready != tick)
            {
                await interval.CancelAsync();
                if (ready == frames && !helperExit.IsCompleted && !targetExit.IsCompleted)
                {
                    // Let the helper publish its exit code after its output pipe closes.
                    await Task.WhenAny(helperExit, Task.Delay(ReportInterval, cancellationToken));
                }
                return cancellationToken.IsCancellationRequested || targetExit.IsCompletedSuccessfully;
            }
            if (cancellationToken.IsCancellationRequested)
                break;

            var metrics = session.GetMetrics(Stopwatch.GetTimestamp(), live: true);
            onUpdate(new(metrics?.CurrentFrameTimeMs.HasValue == true
                ? FrameCaptureState.Capturing : FrameCaptureState.WaitingForFrames, metrics));
        }

        return true;
    }

    private static async Task DrainFramesAsync(StreamReader stream, PresentMonCsv parser, FrameAccumulator session,
        PresentMonDiagnostics diagnostics, CancellationToken cancellationToken)
    {
        while (await stream.ReadLineAsync(cancellationToken) is { } line)
        {
            if (parser.TryParse(line, out var frame))
                session.Add(frame, Stopwatch.GetTimestamp());
            else if (!parser.HasHeader)
                diagnostics.Observe(line);
        }
    }

    private static async Task DrainErrorsAsync(StreamReader stream, PresentMonDiagnostics diagnostics,
        CancellationToken cancellationToken)
    {
        while (await stream.ReadLineAsync(cancellationToken) is { } line)
            diagnostics.Observe(line);
    }

    private static async Task WaitForReaderAsync(Task reader, CancellationToken cancellationToken)
    {
        try { await reader.WaitAsync(cancellationToken); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (IOException) { }
    }

    private static FrameCaptureState ResolveStatus(bool stopped, int? exitCode, FrameMetrics? metrics,
        PresentMonCsv parser, PresentMonDiagnostics diagnostics)
    {
        if (diagnostics.AccessDenied || exitCode is 5 or 740)
            return FrameCaptureState.AccessDenied;
        if (diagnostics.UnsupportedOption || parser.FoundIncompatibleHeader && !parser.HasHeader)
            return FrameCaptureState.IncompatibleOutput;
        if (!stopped && exitCode != 0)
            return FrameCaptureState.Failed;
        return metrics is null ? FrameCaptureState.NoFrames : FrameCaptureState.Completed;
    }

    private static async Task StopHelperAsync(Process helper, string executablePath, string sessionName)
    {
        try
        {
            // The unique name is ours. Ask the official console to stop only this ETW session.
            var stop = CreateStartInfo(executablePath, sessionName, redirect: true);
            stop.ArgumentList.Add("--terminate_existing_session");
            using var cleanup = Process.Start(stop);
            if (cleanup is not null)
            {
                var drainOutput = cleanup.StandardOutput.ReadToEndAsync();
                var drainError = cleanup.StandardError.ReadToEndAsync();
                using var cleanupTimeout = new CancellationTokenSource(StopTimeout);
                try
                {
                    await Task.WhenAll(cleanup.WaitForExitAsync(), drainOutput, drainError)
                        .WaitAsync(cleanupTimeout.Token);
                }
                catch (OperationCanceledException) when (cleanupTimeout.IsCancellationRequested)
                {
                    TryKill(cleanup);
                }
            }

            await helper.WaitForExitAsync().WaitAsync(StopTimeout);
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException or IOException or TimeoutException)
        {
            TryKill(helper);
        }
    }

    private static void TryKill(Process helper)
    {
        try
        {
            if (!helper.HasExited)
                helper.Kill();
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException) { }
    }

    private sealed class PresentMonDiagnostics
    {
        private volatile bool accessDenied;
        private volatile bool unsupportedOption;

        public bool AccessDenied => accessDenied;
        public bool UnsupportedOption => unsupportedOption;

        public void Observe(string line)
        {
            if (line.Contains("access denied", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("error_access_denied", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("elevation required", StringComparison.OrdinalIgnoreCase))
                accessDenied = true;
            if (line.Contains("unrecognized argument", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("unknown option", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("unknown argument", StringComparison.OrdinalIgnoreCase))
                unsupportedOption = true;
        }
    }
}
