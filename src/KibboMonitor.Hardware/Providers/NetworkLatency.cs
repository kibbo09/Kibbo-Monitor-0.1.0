using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace KibboMonitor.Hardware.Providers;

public enum LatencyStatus { Success, InvalidDestination, TimedOut, Unreachable, Unavailable }

public sealed record LatencyResult(double? Milliseconds, LatencyStatus Status);

public static class NetworkLatency
{
    public static async Task<LatencyResult> MeasureAsync(string destination, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var host = destination.Trim();
        if (host.Length is 0 or > 253 || Uri.CheckHostName(host) == UriHostNameType.Unknown)
            return new(null, LatencyStatus.InvalidDestination);

        using var ping = new Ping();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var timeout = TimeSpan.FromSeconds(2);
        deadline.CancelAfter(timeout);
        try
        {
            var reply = await ping.SendPingAsync(host, timeout, cancellationToken: deadline.Token)
                .ConfigureAwait(false);
            return reply.Status switch
            {
                IPStatus.Success => new(reply.RoundtripTime, LatencyStatus.Success),
                IPStatus.TimedOut => new(null, LatencyStatus.TimedOut),
                _ => new(null, LatencyStatus.Unreachable)
            };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new(null, LatencyStatus.TimedOut);
        }
        catch (PingException exception) when (exception.InnerException is SocketException
            { SocketErrorCode: SocketError.HostNotFound or SocketError.NoData or SocketError.NetworkUnreachable })
        {
            return new(null, LatencyStatus.Unreachable);
        }
        catch (PingException)
        {
            return new(null, LatencyStatus.Unavailable);
        }
    }
}
