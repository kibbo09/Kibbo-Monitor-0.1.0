using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace KibboMonitor.Hardware.Providers;

public sealed record ProcessReading(
    int Id, string Name, long? CreationFileTime, double? CpuPercent, long? WorkingSetBytes,
    double? GpuPercent, string? Owner, string? ImagePath, TimeSpan? RunTime, bool IsMine, bool CanEnd);

public enum ProcessEndStatus { Ended, Protected, Changed, AccessDenied, Failed }

public sealed record ProcessEndResult(ProcessEndStatus Status, int? ErrorCode = null);

/// <summary>Reads local processes. A single background writer owns sampling and its deltas.</summary>
public sealed class ProcessMonitor : IDisposable
{
    private const uint QueryLimitedInformation = 0x1000;
    private const uint Terminate = 0x0001;
    private const uint TokenQuery = 0x0008;
    private static readonly uint LogicalProcessorCount = Math.Max(1, GetActiveProcessorCount(ushort.MaxValue));
    private static readonly string? CurrentUser = ReadCurrentUser();
    private static readonly uint? CurrentSession = ReadSession(Environment.ProcessId);
    private static readonly string WindowsDirectory = Path.TrimEndingDirectorySeparator(
        Environment.GetFolderPath(Environment.SpecialFolder.Windows)) + Path.DirectorySeparatorChar;

    private readonly ProcessGpuCounters gpu = new();
    private Dictionary<int, ProcessBaseline> previous = [];

    public IReadOnlyList<ProcessReading> Read(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var gpuReadings = gpu.Read();
        var processes = Process.GetProcesses();
        var next = new Dictionary<int, ProcessBaseline>(processes.Length);
        var readings = new List<ProcessReading>(processes.Length);
        try
        {
            foreach (var process in processes)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var reading = ReadProcess(process, next, gpuReadings);
                if (reading is not null)
                    readings.Add(reading);
            }

            previous = next;
            return readings;
        }
        finally
        {
            foreach (var process in processes)
                process.Dispose();
        }
    }

    private ProcessReading? ReadProcess(Process process, Dictionary<int, ProcessBaseline> next,
        IReadOnlyDictionary<int, double> gpuReadings)
    {
        int pid = process.Id;
        string name;
        try { name = process.ProcessName; }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception)
        {
            return null;
        }

        long? memory = null;
        try { memory = process.WorkingSet64; }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception) { }

        using var handle = OpenProcess(QueryLimitedInformation, false, pid);
        if (handle.IsInvalid || !GetProcessTimes(handle, out var created, out _, out var kernel, out var user))
            return new(pid, name, null, null, memory, null, null, null, null, false, false);

        var now = Stopwatch.GetTimestamp();
        var cpuTicks = kernel + user;
        bool sameProcess = previous.TryGetValue(pid, out var last) && last.Created == created;
        var details = sameProcess ? last!.Details : ReadDetails(handle, pid);
        double? cpu = null;
        double? gpuPercent = null;
        if (sameProcess)
        {
            var elapsed = Stopwatch.GetElapsedTime(last!.SampleTick, now).Ticks;
            if (elapsed > 0 && cpuTicks >= last.CpuTicks)
                cpu = Math.Clamp((cpuTicks - last.CpuTicks) * 100d / elapsed / LogicalProcessorCount, 0, 100);
            if (gpuReadings.TryGetValue(pid, out var utilization))
                gpuPercent = utilization;
        }

        next.Add(pid, new(created, cpuTicks, now, details));
        var uptime = DateTimeOffset.UtcNow - DateTimeOffset.FromFileTime(created);
        var imageName = details.Path is null ? name : Path.GetFileNameWithoutExtension(details.Path);
        return new(pid, imageName, created, cpu, memory, gpuPercent, details.Owner, details.Path,
            uptime >= TimeSpan.Zero ? uptime : null, details.IsMine, details.CanEnd);
    }

    public static ProcessEndResult TryEnd(ProcessReading target)
    {
        if (!target.CanEnd || target.CreationFileTime is null || target.Id <= 4 || target.Id == Environment.ProcessId)
            return new(ProcessEndStatus.Protected);

        using var handle = OpenProcess(QueryLimitedInformation | Terminate, false, target.Id);
        if (handle.IsInvalid)
            return FromLastError();

        if (!GetProcessTimes(handle, out var created, out _, out _, out _))
            return FromLastError();
        if (created != target.CreationFileTime)
            return new(ProcessEndStatus.Changed);

        // The same handle is used from the creation-time check through termination.
        if (!ReadDetails(handle, target.Id, includeOwnerName: false).CanEnd)
            return new(ProcessEndStatus.Protected);

        return TerminateProcess(handle, 1) ? new(ProcessEndStatus.Ended) : FromLastError();
    }

    private static ProcessEndResult FromLastError()
    {
        int error = Marshal.GetLastWin32Error();
        return new(error switch
        {
            5 => ProcessEndStatus.AccessDenied,
            87 => ProcessEndStatus.Changed,
            _ => ProcessEndStatus.Failed
        }, error);
    }

    private static ProcessDetails ReadDetails(SafeProcessHandle process, int pid, bool includeOwnerName = true)
    {
        string? path = ReadPath(process);
        string? owner = null;
        bool isMine = false;
        if (OpenProcessToken(process, TokenQuery, out var token))
        {
            using (token)
            {
                try
                {
                    using var identity = new WindowsIdentity(token.DangerousGetHandle());
                    var sid = identity.User?.Value;
                    isMine = sid is not null && string.Equals(sid, CurrentUser, StringComparison.Ordinal);
                    if (includeOwnerName)
                    {
                        try { owner = identity.Name; }
                        catch (Exception exception) when (exception is IdentityNotMappedException or
                            UnauthorizedAccessException or SecurityException or Win32Exception)
                        { owner = sid; }
                    }
                }
                catch (Exception exception) when (exception is UnauthorizedAccessException or SecurityException or Win32Exception) { }
            }
        }

        bool canEnd = pid > 4 && pid != Environment.ProcessId && isMine
            && CurrentSession is > 0 && ReadSession(pid) == CurrentSession
            && path is not null && !path.StartsWith(WindowsDirectory, StringComparison.OrdinalIgnoreCase)
            && IsProcessCritical(process, out var critical) && !critical;
        return new(path, owner, isMine, canEnd);
    }

    private static string? ReadPath(SafeProcessHandle process)
    {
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

    private static string? ReadCurrentUser()
    {
        try
        {
            using var user = WindowsIdentity.GetCurrent();
            return user.User?.Value;
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or SecurityException or Win32Exception)
        {
            return null;
        }
    }

    private static uint? ReadSession(int pid) =>
        ProcessIdToSessionId((uint)pid, out var session) ? session : null;

    public void Dispose() => gpu.Dispose();

    private sealed record ProcessBaseline(long Created, long CpuTicks, long SampleTick, ProcessDetails Details);
    private sealed record ProcessDetails(string? Path, string? Owner, bool IsMine, bool CanEnd);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessTimes(SafeProcessHandle process, out long creation,
        out long exit, out long kernel, out long user);

    [DllImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", CharSet = CharSet.Unicode, ExactSpelling = true,
        SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags,
        StringBuilder imageName, ref uint length);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ProcessIdToSessionId(uint pid, out uint session);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsProcessCritical(SafeProcessHandle process, [MarshalAs(UnmanagedType.Bool)] out bool critical);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateProcess(SafeProcessHandle process, uint exitCode);

    [DllImport("kernel32.dll")]
    private static extern uint GetActiveProcessorCount(ushort group);
}
