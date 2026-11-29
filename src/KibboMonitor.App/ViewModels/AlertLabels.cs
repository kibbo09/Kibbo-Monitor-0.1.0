using KibboMonitor.Core.Alerts;

namespace KibboMonitor.App.ViewModels;

public sealed record AlertLabels(
    string Rule, string Enabled, string Duration, string Cooldown, string Severity, string Notify, string Save,
    string Active, string History, string NoActive, string NoHistory, string TriggeredReading, string TriggerThreshold,
    string ConditionHelp, string NotificationHelp,
    string NotificationFailed, string Loading, string LoadFailed, string Saved, string SaveFailed, string Invalid,
    string[] MetricNames, AlertSeverityOption[] SeverityOptions)
{
    public static AlertLabels English { get; } = new(
        "Rule", "Enable this rule", "Hold (seconds)", "Cooldown (seconds)", "Severity", "Windows notifications", "Save rules",
        "Active threshold crossings", "Recent alerts", "No active threshold crossings.", "No alerts recorded.",
        "Trigger value", "Threshold",
        "A threshold must hold across consecutive readings. A new alert requires recovery and an elapsed cooldown.",
        "Windows controls notification-area banners. Every eligible alert is also recorded here.",
        "Windows could not accept a notification. The alert was recorded in the app.",
        "Loading alert settings…", "Alert settings could not be read. Default rules are active.",
        "Alert rules saved.", "Changes are active, but Windows could not save the alert data.",
        "Enter a valid threshold, a hold of 0–3,600 seconds and a cooldown of 0–86,400 seconds.",
        ["CPU temperature", "GPU temperature", "Drive temperature", "CPU utilization", "GPU utilization", "Memory utilization", "Free volume space"],
        [new(AlertSeverity.Information, "Information"), new(AlertSeverity.Warning, "Warning"), new(AlertSeverity.Critical, "Critical")]);

    public static AlertLabels Spanish { get; } = new(
        "Regla", "Activar esta regla", "Duración (segundos)", "Espera entre alertas (segundos)", "Gravedad",
        "Notificaciones de Windows", "Guardar reglas", "Umbrales activos", "Alertas recientes",
        "No hay umbrales activos.", "No hay alertas registradas.", "Valor al dispararse", "Umbral",
        "El umbral debe mantenerse durante lecturas consecutivas. Una nueva alerta requiere recuperación y que transcurra la espera.",
        "Windows decide cuándo mostrar las notificaciones. Todas las alertas emitidas quedan registradas aquí.",
        "Windows no pudo aceptar una notificación. La alerta se registró en la aplicación.",
        "Cargando configuración de alertas…", "No se pudo leer la configuración de alertas. Se aplican las reglas predeterminadas.",
        "Reglas de alerta guardadas.", "Los cambios están activos, pero Windows no pudo guardar los datos de alertas.",
        "Ingresá un umbral válido, una duración de 0 a 3.600 segundos y una espera de 0 a 86.400 segundos.",
        ["Temperatura de CPU", "Temperatura de GPU", "Temperatura de unidad", "Uso de CPU", "Uso de GPU", "Uso de memoria", "Espacio libre del volumen"],
        [new(AlertSeverity.Information, "Informativa"), new(AlertSeverity.Warning, "Advertencia"), new(AlertSeverity.Critical, "Crítica")]);
}
