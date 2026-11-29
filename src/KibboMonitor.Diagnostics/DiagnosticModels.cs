namespace KibboMonitor.Diagnostics;

public enum DiagnosticStatus { Available, Partial, AccessDenied, Unavailable }
public enum WindowsEventCategory { Critical, SystemError, UnexpectedRestart, BugCheck, Whea, Driver, Storage }
public enum DiagnosticReportFormat { Text, Json, Html }

public sealed record WindowsDiagnosticEvent(
    DateTimeOffset? Timestamp, long? RecordId, int EventId, string Provider, byte? Level,
    WindowsEventCategory Category, string? BugCheckCode, string? Description);

public sealed record DiagnosticEventLog(
    DiagnosticStatus Status, IReadOnlyList<WindowsDiagnosticEvent> Events, bool Limited = false);

public sealed record MinidumpFile(string Name, DateTimeOffset LastWriteUtc, long Bytes);
public sealed record MinidumpInventory(
    DiagnosticStatus Status, IReadOnlyList<MinidumpFile> Files, bool Limited = false);

public sealed record DiagnosticScan(
    DateTimeOffset CapturedUtc, int Days, DiagnosticEventLog EventLog, MinidumpInventory Minidumps);

public sealed record DiagnosticFinding(string Category, string Title, string Detail, string Recommendation, string Severity);
