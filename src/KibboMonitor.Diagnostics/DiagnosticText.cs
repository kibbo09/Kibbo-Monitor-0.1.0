namespace KibboMonitor.Diagnostics;

public static class DiagnosticText
{
    public static string Category(WindowsEventCategory category, bool spanish) => (category, spanish) switch
    {
        (WindowsEventCategory.UnexpectedRestart, true) => "Reinicio inesperado",
        (WindowsEventCategory.BugCheck, true) => "Pantallazo azul",
        (WindowsEventCategory.Whea, true) => "Evento de hardware WHEA",
        (WindowsEventCategory.Driver, true) => "Evento de controlador",
        (WindowsEventCategory.Storage, true) => "Evento de almacenamiento",
        (WindowsEventCategory.Critical, true) => "Evento crítico",
        (_, true) => "Error de Windows",
        (WindowsEventCategory.UnexpectedRestart, false) => "Unexpected restart",
        (WindowsEventCategory.BugCheck, false) => "Bug check",
        (WindowsEventCategory.Whea, false) => "WHEA hardware event",
        (WindowsEventCategory.Driver, false) => "Driver event",
        (WindowsEventCategory.Storage, false) => "Storage event",
        (WindowsEventCategory.Critical, false) => "Critical event",
        _ => "Windows error"
    };

    public static string Severity(byte? level, bool spanish) => (level, spanish) switch
    {
        (1, true) => "Crítico",
        (2, true) => "Error",
        (3, true) => "Advertencia",
        (4, true) => "Informativo",
        (5, true) => "Detallado",
        (1, false) => "Critical",
        (2, false) => "Error",
        (3, false) => "Warning",
        (4, false) => "Information",
        (5, false) => "Verbose",
        _ => "N/A"
    };

    public static string Recommendation(WindowsEventCategory category, bool spanish) => (category, spanish) switch
    {
        (WindowsEventCategory.UnexpectedRestart, true) => "Compará la hora con otros eventos, el historial térmico y las condiciones de alimentación. El evento por sí solo no identifica la causa.",
        (WindowsEventCategory.BugCheck, true) => "Buscá eventos cercanos al fallo. Si hay un volcado, conservá una copia y usala para investigar el código con las herramientas de depuración de Windows.",
        (WindowsEventCategory.Whea, true) => "Comprobá si se repite el mismo origen y revisá los cambios recientes de firmware, hardware o configuración.",
        (WindowsEventCategory.Driver, true) => "Revisá el dispositivo indicado, si el evento se repite y si coincide con un cambio reciente de controlador o con un síntoma.",
        (WindowsEventCategory.Storage, true) => "Si se repite, respaldá los datos y comprobá la unidad, su conexión y las lecturas SMART disponibles.",
        (_, true) => "Buscá eventos cercanos con el mismo origen y compará la hora con los síntomas observados.",
        (WindowsEventCategory.UnexpectedRestart, false) => "Compare the time with nearby events, thermal history and power conditions. The event alone does not identify the cause.",
        (WindowsEventCategory.BugCheck, false) => "Review events around the crash. If a dump exists, keep a copy and use Windows debugging tools to investigate the stop code.",
        (WindowsEventCategory.Whea, false) => "Check whether the same source recurs and review recent firmware, hardware or configuration changes.",
        (WindowsEventCategory.Driver, false) => "Check the named device, whether the event recurs and whether it coincides with a recent driver change or symptom.",
        (WindowsEventCategory.Storage, false) => "If the event repeats, back up data and check the drive, its connection and available SMART readings.",
        _ => "Look for nearby events from the same provider and compare the time with observed symptoms."
    };

    public static string Status(DiagnosticStatus status, bool spanish) => (status, spanish) switch
    {
        (DiagnosticStatus.Available, true) => "Consultado",
        (DiagnosticStatus.Partial, true) => "Lectura parcial",
        (DiagnosticStatus.AccessDenied, true) => "Acceso denegado por Windows",
        (DiagnosticStatus.Unavailable, true) => "No disponible",
        (DiagnosticStatus.Available, false) => "Read",
        (DiagnosticStatus.Partial, false) => "Partially read",
        (DiagnosticStatus.AccessDenied, false) => "Windows denied access",
        _ => "Unavailable"
    };
}
