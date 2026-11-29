using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using KibboMonitor.Core.Models;
using Microsoft.Win32.SafeHandles;

namespace KibboMonitor.Hardware.Gaming;

/// <summary>Identifies live targets using Windows process metadata and Steam's local library files.</summary>
public sealed class GameDetector
{
    private const uint QueryLimitedInformation = 0x1000;
    private static readonly int InteractiveSession = CurrentSession();
    private static readonly string WindowsDirectory =
        Path.TrimEndingDirectorySeparator(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) + Path.DirectorySeparatorChar;
    private IReadOnlyList<SteamGame> games = [];
    private long? catalogRefresh;
    private string? previousSteamRoot;

    public GameScan Scan(GameCandidate? tracked, CancellationToken cancellationToken)
    {
        var foreground = GetForegroundWindow();
        _ = GetWindowThreadProcessId(foreground, out var foregroundPid);
        var trackedRunning = tracked is not null && IsTrackingTargetAlive(tracked);
        var processes = Process.GetProcesses();
        try
        {
            var steamRoot = FindRunningSteam(processes, cancellationToken);
            var now = Stopwatch.GetTimestamp();
            if (catalogRefresh is not { } last || Stopwatch.GetElapsedTime(last, now) >= TimeSpan.FromMinutes(1) ||
                !string.Equals(steamRoot, previousSteamRoot, StringComparison.OrdinalIgnoreCase))
            {
                var roots = SteamLibrary.FindSteamRoots();
                if (steamRoot is not null)
                    roots = roots.Append(steamRoot);
                games = SteamLibrary.ReadInstalledGames(roots, cancellationToken);
                catalogRefresh = now;
                previousSteamRoot = steamRoot;
            }

            var candidates = new List<GameCandidate>();
            foreach (var process in processes)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var candidate = ReadWindow(process, foregroundPid);
                    if (candidate is not null)
                        candidates.Add(candidate);
                }
                catch (Exception error) when (error is InvalidOperationException or Win32Exception or ArgumentException)
                {
                    // The target may have exited between enumeration and metadata reads.
                }
            }

            return new(steamRoot is not null, candidates.OrderByDescending(game => game.IsSteamGame)
                .ThenByDescending(game => game.IsForeground).ThenBy(game => game.Name, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(game => game.ProcessId).ToArray(), trackedRunning);
        }
        finally
        {
            foreach (var process in processes)
                process.Dispose();
        }
    }

    public static bool IsTrackingTargetAlive(GameCandidate target)
    {
        using var handle = OpenProcess(QueryLimitedInformation, false, target.ProcessId);
        return TryGetStart(handle, out var start) && start == target.ProcessStartedAt;
    }

    private GameCandidate? ReadWindow(Process process, uint foregroundPid)
    {
        if (process.Id == Environment.ProcessId || process.Id <= 4 || process.SessionId != InteractiveSession ||
            SteamLibrary.IsLauncher(process.ProcessName) || process.MainWindowHandle == 0)
            return null;

        using var handle = OpenProcess(QueryLimitedInformation, false, process.Id);
        if (!TryGetStart(handle, out var started) || ReadPath(handle) is not { } path ||
            path.StartsWith(WindowsDirectory, StringComparison.OrdinalIgnoreCase))
            return null;

        var executable = Path.GetFileName(path);
        var match = SteamLibrary.MatchExecutable(path, games);
        var name = match?.Name ?? Path.GetFileNameWithoutExtension(path);
        return new(process.Id, started, name, executable, match is not null,
            foregroundPid == (uint)process.Id);
    }

    private static string? FindRunningSteam(Process[] processes, CancellationToken cancellationToken)
    {
        foreach (var process in processes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (process.SessionId != InteractiveSession || !process.ProcessName.Equals("steam", StringComparison.OrdinalIgnoreCase))
                    continue;
                using var handle = OpenProcess(QueryLimitedInformation, false, process.Id);
                if (ReadPath(handle) is { } path && Path.GetFileName(path).Equals("steam.exe", StringComparison.OrdinalIgnoreCase))
                    return Path.GetDirectoryName(path);
            }
            catch (Exception error) when (error is InvalidOperationException or Win32Exception) { }
        }
        return null;
    }

    private static int CurrentSession()
    {
        using var process = Process.GetCurrentProcess();
        return process.SessionId;
    }

    private static bool TryGetStart(SafeProcessHandle handle, out DateTimeOffset started)
    {
        started = default;
        if (handle.IsInvalid || !GetProcessTimes(handle, out var created, out var exit, out _, out _) ||
            created <= 0 || exit != 0)
            return false;
        started = DateTimeOffset.FromFileTime(created).ToUniversalTime();
        return true;
    }

    private static string? ReadPath(SafeProcessHandle process)
    {
        if (process.IsInvalid)
            return null;
        var buffer = new StringBuilder(512);
        uint length = (uint)buffer.Capacity;
        if (QueryFullProcessImageName(process, 0, buffer, ref length))
            return buffer.ToString();
        if (Marshal.GetLastWin32Error() != 122)
            return null;
        buffer = new StringBuilder(32768);
        length = (uint)buffer.Capacity;
        return QueryFullProcessImageName(process, 0, buffer, ref length) ? buffer.ToString() : null;
    }

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access,
        [MarshalAs(UnmanagedType.Bool)] bool inherit, int processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessTimes(SafeProcessHandle process, out long creation,
        out long exit, out long kernel, out long user);

    [DllImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", CharSet = CharSet.Unicode,
        ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags,
        StringBuilder imageName, ref uint length);
}
