using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace KibboMonitor.Diagnostics;

public static class WindowsEventClassifier
{
    private static readonly string[] KernelPower = ["Microsoft-Windows-Kernel-Power", "Kernel-Power"];
    private static readonly string[] EventLog = ["EventLog"];
    private static readonly string[] BugCheck = ["Microsoft-Windows-WER-SystemErrorReporting", "WER-SystemErrorReporting", "BugCheck", "Save Dump"];
    private static readonly string[] Whea = ["Microsoft-Windows-WHEA-Logger", "WHEA-Logger"];
    private static readonly string[] KernelPnp = ["Microsoft-Windows-Kernel-PnP", "Kernel-PnP"];
    private static readonly string[] Display = ["Display"];
    private static readonly string[] Driver = ["Microsoft-Windows-DriverFrameworks-UserMode", "nvlddmkm", "amdkmdag", "amdwddmg", "igfx", "igdkmd64"];
    private static readonly string[] Service = ["Service Control Manager"];
    private static readonly string[] Storage = ["disk", "Ntfs", "Microsoft-Windows-Ntfs", "Microsoft-Windows-StorPort", "storahci", "stornvme", "iaStorA", "iaStorAC", "iaStorVD", "volmgr"];

    public static WindowsEventCategory? Classify(string provider, int eventId, byte? level)
    {
        static bool Matches(string source, string[] choices) => choices.Contains(source, StringComparer.OrdinalIgnoreCase);
        var warningOrError = level is >= 1 and <= 3;
        if (eventId == 41 && Matches(provider, KernelPower) || eventId == 6008 && Matches(provider, EventLog))
            return WindowsEventCategory.UnexpectedRestart;
        if (eventId == 1001 && Matches(provider, BugCheck))
            return WindowsEventCategory.BugCheck;
        if (warningOrError && Matches(provider, Whea))
            return WindowsEventCategory.Whea;
        if (eventId == 219 && Matches(provider, KernelPnp) || eventId == 4101 && Matches(provider, Display) ||
            eventId == 7026 && Matches(provider, Service) || warningOrError && Matches(provider, Driver))
            return WindowsEventCategory.Driver;
        if (warningOrError && Matches(provider, Storage))
            return WindowsEventCategory.Storage;
        return level switch { 1 => WindowsEventCategory.Critical, 2 => WindowsEventCategory.SystemError, _ => null };
    }

    public static string? ParseBugCheckCode(string eventXml, WindowsEventCategory category)
    {
        if (category is not (WindowsEventCategory.BugCheck or WindowsEventCategory.UnexpectedRestart))
            return null;

        try
        {
            var root = XElement.Parse(eventXml);
            var ns = root.Name.Namespace;
            var values = root.Element(ns + "EventData")?.Elements(ns + "Data");
            if (values is null)
                return null;

            if (category == WindowsEventCategory.UnexpectedRestart)
            {
                var code = values.FirstOrDefault(item => string.Equals((string?)item.Attribute("Name"),
                    "BugcheckCode", StringComparison.OrdinalIgnoreCase));
                return uint.TryParse(code?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var decimalCode)
                    && decimalCode != 0 ? $"0x{decimalCode:X8}" : null;
            }

            var data = values.FirstOrDefault(item => string.Equals((string?)item.Attribute("Name"),
                "param1", StringComparison.OrdinalIgnoreCase)) ?? values.FirstOrDefault();
            var field = data?.Value.TrimStart();
            if (field is null || !field.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                return null;
            var digits = field.AsSpan(2);
            var length = 0;
            while (length < digits.Length && char.IsAsciiHexDigit(digits[length]))
                length++;
            return length <= 8 && uint.TryParse(digits[..length], NumberStyles.AllowHexSpecifier,
                CultureInfo.InvariantCulture, out var hexCode) && hexCode != 0 ? $"0x{hexCode:X8}" : null;
        }
        catch (XmlException) { return null; }
    }

    internal static string Query(int days)
    {
        var milliseconds = TimeSpan.FromDays(days).TotalMilliseconds.ToString("0", CultureInfo.InvariantCulture);
        var conditions = new List<string> { "(Level=1 or Level=2)" };
        Add(KernelPower, "EventID=41");
        Add(EventLog, "EventID=6008");
        Add(BugCheck, "EventID=1001");
        Add(Whea, "Level=3");
        Add(KernelPnp, "EventID=219");
        Add(Display, "EventID=4101");
        Add(Driver, "Level=3");
        Add(Service, "EventID=7026");
        Add(Storage, "Level=3");
        var query = new XElement("QueryList", new XElement("Query", new XAttribute("Id", "0"), new XAttribute("Path", "System"),
            conditions.Select(condition => new XElement("Select", new XAttribute("Path", "System"),
                $"*[System[({condition}) and TimeCreated[timediff(@SystemTime) <= {milliseconds}]]]"))));
        return query.ToString(SaveOptions.DisableFormatting);

        void Add(string[] providers, string constraint) =>
            conditions.Add($"({string.Join(" or ", providers.Select(provider => $"Provider[@Name='{provider}']"))}) and {constraint}");
    }
}
