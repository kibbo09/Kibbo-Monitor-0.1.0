using System.Diagnostics.Eventing.Reader;
using System.Security;
using Microsoft.Win32;

namespace KibboMonitor.Diagnostics;

public sealed class WindowsDiagnosticsReader
{
    public const int EventLimit = 250;
    private const string CrashControl = @"SYSTEM\CurrentControlSet\Control\CrashControl";
    private static readonly TimeSpan EventReadTimeout = TimeSpan.FromSeconds(3);

    public Task<DiagnosticScan> ScanAsync(int days, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(days, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(days, 30);
        return Task.Run(() =>
        {
            var captured = DateTimeOffset.UtcNow;
            var events = ReadEvents(days, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            var dumps = ReadSystemDumps(cancellationToken);
            return new DiagnosticScan(captured, days, events, dumps);
        }, cancellationToken);
    }

    private static DiagnosticEventLog ReadEvents(int days, CancellationToken cancellationToken)
    {
        var events = new List<WindowsDiagnosticEvent>();
        var partial = false;
        try
        {
            var query = new EventLogQuery("System", PathType.LogName, WindowsEventClassifier.Query(days))
            {
                ReverseDirection = true
            };
            using var reader = new EventLogReader(query) { BatchSize = 32 };
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var entry = reader.ReadEvent(EventReadTimeout);
                if (entry is null)
                    break;
                try
                {
                    var provider = entry.ProviderName ?? "";
                    var id = entry.Id;
                    var level = entry.Level;
                    if (WindowsEventClassifier.Classify(provider, id, level) is not { } category)
                        continue;
                    if (events.Count == EventLimit)
                        return new(partial ? DiagnosticStatus.Partial : DiagnosticStatus.Available, events, Limited: true);

                    string? code = null;
                    if (category == WindowsEventCategory.BugCheck || category == WindowsEventCategory.UnexpectedRestart && id == 41)
                        code = WindowsEventClassifier.ParseBugCheckCode(entry.ToXml(), category);

                    events.Add(new(entry.TimeCreated is DateTime time ? new DateTimeOffset(time) : null,
                        entry.RecordId, id, provider, level, category, code, Description(entry)));
                }
                catch (Exception error) when (error is EventLogException or UnauthorizedAccessException or SecurityException)
                {
                    partial = true;
                }
            }
        }
        catch (Exception error) when (error is UnauthorizedAccessException or SecurityException)
        {
            return new(events.Count > 0 ? DiagnosticStatus.Partial : DiagnosticStatus.AccessDenied, events);
        }
        catch (EventLogException error)
        {
            var status = error.HResult == unchecked((int)0x80070005)
                ? DiagnosticStatus.AccessDenied : DiagnosticStatus.Unavailable;
            return new(events.Count > 0 ? DiagnosticStatus.Partial : status, events);
        }

        return new(partial ? DiagnosticStatus.Partial : DiagnosticStatus.Available, events);
    }

    private static string? Description(EventRecord entry)
    {
        try
        {
            var description = entry.FormatDescription()?.Trim();
            if (description is { Length: > 4096 })
                description = description[..4096] + "…";
            return description;
        }
        catch (Exception error) when (error is EventLogException or UnauthorizedAccessException or SecurityException)
        {
            return null;
        }
    }

    private static MinidumpInventory ReadSystemDumps(CancellationToken cancellationToken)
    {
        var windowsDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var paths = new List<string>();
        if (!string.IsNullOrWhiteSpace(windowsDirectory))
            paths.Add(Path.Combine(windowsDirectory, "Minidump"));

        var registryIssue = false;
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(CrashControl);
            if (key?.GetValue("MinidumpDir") is string configured && !string.IsNullOrWhiteSpace(configured))
                paths.Add(Environment.ExpandEnvironmentVariables(configured));
        }
        catch (Exception error) when (error is UnauthorizedAccessException or SecurityException or IOException)
        {
            registryIssue = true;
        }
        return MinidumpCatalog.Read(paths, registryIssue, cancellationToken);
    }
}
