using System.Security;

namespace KibboMonitor.Diagnostics;

public static class MinidumpCatalog
{
    private const int MaxFiles = 100;
    private const int ScanLimit = 4096;

    public static MinidumpInventory Read(IEnumerable<string> paths, bool configurationIncomplete, CancellationToken cancellationToken)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = new PriorityQueue<MinidumpFile, DateTimeOffset>();
        var scanned = 0;
        var limited = false;
        var allowed = false;
        var denied = false;
        var unavailable = configurationIncomplete;
        foreach (var path in paths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal) ||
                    new DriveInfo(Path.GetPathRoot(path)!).DriveType == DriveType.Network)
                {
                    unavailable = true;
                    continue;
                }
                var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
                if (!seen.Add(full))
                    continue;
                if ((File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
                {
                    unavailable = true;
                    continue;
                }
                foreach (var file in new DirectoryInfo(full).EnumerateFiles("*.dmp",
                    new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false }))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (++scanned > ScanLimit)
                    {
                        limited = true;
                        break;
                    }
                    try
                    {
                        if (!file.Exists)
                            continue;
                        var item = new MinidumpFile(file.Name, file.LastWriteTimeUtc, file.Length);
                        files.Enqueue(item, item.LastWriteUtc);
                        if (files.Count > MaxFiles)
                        {
                            files.Dequeue();
                            limited = true;
                        }
                    }
                    catch (IOException) { unavailable = true; }
                    catch (Exception error) when (error is UnauthorizedAccessException or SecurityException) { denied = true; }
                }
                allowed = true;
            }
            catch (Exception error) when (error is DirectoryNotFoundException or FileNotFoundException)
            {
                allowed = true;
            }
            catch (Exception error) when (error is UnauthorizedAccessException or SecurityException) { denied = true; }
            catch (Exception error) when (error is IOException or ArgumentException or NotSupportedException) { unavailable = true; }
            if (scanned > ScanLimit)
                break;
        }
        var status = (allowed || files.Count != 0) && (denied || unavailable) ? DiagnosticStatus.Partial
            : denied ? DiagnosticStatus.AccessDenied
            : !allowed || unavailable ? DiagnosticStatus.Unavailable
            : DiagnosticStatus.Available;
        return new(status, files.UnorderedItems.Select(item => item.Element)
            .OrderByDescending(item => item.LastWriteUtc).ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray(), limited);
    }
}
