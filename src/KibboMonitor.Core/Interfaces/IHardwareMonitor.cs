using KibboMonitor.Core.Models;

namespace KibboMonitor.Core.Interfaces;

public interface IHardwareMonitor : IDisposable
{
    Snapshot Read(CancellationToken cancellationToken);
}
