using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using KibboMonitor.Core.Platform;

namespace KibboMonitor.Diagnostics;

public static class DiagnosticReportExporter
{
    private static readonly string[] AppDataFiles = ["alerts.json", "gaming-sessions.json", "overlay.json"];
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static Task ExportAsync(DiagnosticScan scan, IReadOnlyList<DiagnosticFinding> findings,
        bool spanish, DiagnosticReportFormat format, string path, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        var full = Path.GetFullPath(path);
        var requiredExtension = format switch
        {
            DiagnosticReportFormat.Text => ".txt",
            DiagnosticReportFormat.Json => ".json",
            DiagnosticReportFormat.Html => ".html",
            _ => throw new ArgumentOutOfRangeException(nameof(format))
        };
        if (!string.Equals(Path.GetExtension(full), requiredExtension, StringComparison.OrdinalIgnoreCase))
            throw new IOException("The export extension does not match the report format.");

        var parent = Path.GetDirectoryName(full)!;
        if (string.Equals(parent, AppDataDirectory.Resolve(), StringComparison.OrdinalIgnoreCase) &&
            AppDataFiles.Contains(Path.GetFileName(full), StringComparer.OrdinalIgnoreCase))
            throw new IOException("The destination is a Kibbo Monitor data file.");

        var temporary = Path.Combine(parent, ".kibbo-diagnostic-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                bufferSize: 4096, useAsync: true))
            {
                if (format == DiagnosticReportFormat.Json)
                {
                    var report = new
                    {
                        SchemaVersion = 1,
                        OperatingSystem = Environment.OSVersion.VersionString,
                        Scan = scan,
                        Findings = findings,
                        EventRecommendations = scan.EventLog.Events.Select(item => item.Category).Distinct()
                            .ToDictionary(category => category.ToString(), category => DiagnosticText.Recommendation(category, spanish))
                    };
                    await JsonSerializer.SerializeAsync(stream, report, Json, cancellationToken);
                }
                else
                {
                    var report = BuildText(scan, findings, spanish, format == DiagnosticReportFormat.Html, cancellationToken);
                    await using var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true);
                    await writer.WriteAsync(report.AsMemory(), cancellationToken);
                    await writer.FlushAsync(cancellationToken);
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, full, overwrite: true);
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        }
    }, cancellationToken);

    private static string BuildText(DiagnosticScan scan, IReadOnlyList<DiagnosticFinding> findings,
        bool spanish, bool html, CancellationToken cancellationToken)
    {
        var content = new StringBuilder();
        string Language(string es, string en) => spanish ? es : en;
        if (html)
        {
            content.Append("<!doctype html><html lang=\"").Append(spanish ? "es" : "en")
                .AppendLine("\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">" +
                    "<title>Kibbo Monitor</title><style>body{margin:2rem auto;padding:0 1rem;max-width:75rem;font:16px system-ui,sans-serif}" +
                    "h2{border-bottom:1px solid #aab;padding-bottom:.4rem}p{white-space:pre-wrap;overflow-wrap:anywhere}</style></head><body>");
        }

        Heading(1, Language("Informe técnico de Kibbo Monitor", "Kibbo Monitor technical report"));
        Paragraph(scan.CapturedUtc.ToString("O", CultureInfo.InvariantCulture));
        Paragraph(Environment.OSVersion.VersionString);
        Heading(2, Language("Eventos del registro System de Windows", "Windows System event log"));
        Paragraph($"{DiagnosticText.Status(scan.EventLog.Status, spanish)} · {scan.Days} {Language("días", "days")} · {scan.EventLog.Events.Count} {Language("eventos", "events")}");
        if (scan.EventLog.Limited)
            Paragraph(Language("Se alcanzó el límite de eventos del informe.", "The report reached the event limit."));
        foreach (var item in scan.EventLog.Events)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var date = item.Timestamp?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) ?? "N/A";
            Heading(3, $"{DiagnosticText.Category(item.Category, spanish)} · {DiagnosticText.Severity(item.Level, spanish)} · ID {item.EventId}");
            Paragraph($"{date} · {item.Provider} · {Language("Registro", "Record")} {item.RecordId?.ToString(CultureInfo.InvariantCulture) ?? "N/A"}");
            if (item.BugCheckCode is { } code)
                Paragraph($"{Language("Código de detención", "Stop code")} {code}");
            Paragraph(item.Description ?? Language("El mensaje del proveedor no está disponible.", "The provider message is unavailable."));
            Paragraph(DiagnosticText.Recommendation(item.Category, spanish));
        }

        Heading(2, Language("Minidumps", "Minidumps"));
        Paragraph($"{DiagnosticText.Status(scan.Minidumps.Status, spanish)} · {scan.Minidumps.Files.Count} {Language("archivos", "files")}");
        if (scan.Minidumps.Limited)
            Paragraph(Language("Se alcanzó el límite del inventario.", "The inventory reached its limit."));
        foreach (var file in scan.Minidumps.Files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Paragraph($"{file.Name} · {file.LastWriteUtc:O} · {file.Bytes} bytes");
        }

        Heading(2, Language("Lecturas del equipo", "System readings"));
        if (findings.Count == 0)
            Paragraph(Language("No hay alertas activas ni advertencias SMART en los datos disponibles.",
                "The available readings show no active alerts or SMART warnings."));
        foreach (var finding in findings)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Heading(3, $"{finding.Severity} · {finding.Title}");
            Paragraph(finding.Detail);
            Paragraph(finding.Recommendation);
        }
        if (html)
            content.AppendLine("</body></html>");
        return content.ToString();

        void Heading(int level, string value)
        {
            if (html)
                content.Append("<h").Append(level).Append('>').Append(WebUtility.HtmlEncode(value))
                    .Append("</h").Append(level).AppendLine(">");
            else
                content.AppendLine().AppendLine(value);
        }

        void Paragraph(string value)
        {
            if (html)
                content.Append("<p>").Append(WebUtility.HtmlEncode(value)).AppendLine("</p>");
            else
                content.AppendLine(value);
        }
    }
}
