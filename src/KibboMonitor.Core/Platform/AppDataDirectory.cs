namespace KibboMonitor.Core.Platform;

public static class AppDataDirectory
{
    public const string PortableMarkerName = "KibboMonitor.portable";

    public static string Resolve()
    {
        var programDirectory = AppContext.BaseDirectory;
        if (File.Exists(Path.Combine(programDirectory, PortableMarkerName)))
            return Path.Combine(programDirectory, "Data");

        var localData = Environment.GetEnvironmentVariable("LOCALAPPDATA");
        if (string.IsNullOrWhiteSpace(localData))
            localData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.GetFullPath(Path.Combine(localData, "KibboMonitor"));
    }
}
