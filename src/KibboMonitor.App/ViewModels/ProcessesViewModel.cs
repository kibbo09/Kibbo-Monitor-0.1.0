using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KibboMonitor.Hardware.Providers;

namespace KibboMonitor.App.ViewModels;

public sealed partial class ProcessesViewModel : ObservableObject
{
    private readonly Func<ProcessReading, bool> confirm;
    private readonly ObservableCollection<ProcessRow> processes = [];
    private DateTimeOffset? lastRead;
    private string? readError;

    public ProcessesViewModel(Func<ProcessReading, bool> confirm)
    {
        this.confirm = confirm;
        Rows = new ListCollectionView(processes) { Filter = Matches };
        Rows.SortDescriptions.Add(new(nameof(ProcessRow.Name), ListSortDirection.Ascending));
        Rows.SortDescriptions.Add(new(nameof(ProcessRow.Id), ListSortDirection.Ascending));
    }

    public ListCollectionView Rows { get; }

    [ObservableProperty] private string search = "";
    [ObservableProperty] private bool onlyMine;
    [ObservableProperty] private bool spanish;
    [ObservableProperty] private string actionStatus = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(EndCommand))]
    private ProcessRow? selected;

    public string SearchLabel => Spanish ? "Buscar por nombre, PID, usuario o ruta" : "Search by name, PID, user or path";
    public string MineLabel => Spanish ? "Solo mis procesos" : "Only my processes";
    public string EndLabel => Spanish ? "Finalizar proceso…" : "End process…";
    public string GpuHelp => Spanish
        ? "GPU muestra el motor más ocupado del proceso cuando Windows ofrece un contador válido."
        : "GPU shows the process’s busiest engine when Windows provides a valid counter.";
    public string Status => readError is not null
        ? (Spanish ? "No se pudo leer la lista. Reintentando" : "Could not read the process list. Retrying") + $" ({readError})"
        : lastRead is null
            ? (Spanish ? "Leyendo procesos…" : "Reading processes…")
            : (Spanish ? $"{Rows.Count} de {processes.Count} procesos · " : $"{Rows.Count} of {processes.Count} processes · ")
                + $"{lastRead:HH:mm:ss}";

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var monitor = await Task.Run(() => new ProcessMonitor(), cancellationToken);
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    var snapshot = await Task.Run(() => monitor.Read(cancellationToken), cancellationToken);
                    cancellationToken.ThrowIfCancellationRequested();
                    Publish(snapshot);
                    readError = null;
                    lastRead = DateTimeOffset.Now;
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    readError = exception.GetType().Name;
                }

                OnPropertyChanged(nameof(Status));
                await Task.Delay(TimeSpan.FromSeconds(3), cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception exception)
        {
            readError = exception.GetType().Name;
            OnPropertyChanged(nameof(Status));
        }
    }

    private void Publish(IReadOnlyList<ProcessReading> snapshot)
    {
        var selectedRow = Selected;
        var known = processes.ToDictionary(row => (row.Id, row.Reading.CreationFileTime));
        foreach (var reading in snapshot)
        {
            if (known.Remove((reading.Id, reading.CreationFileTime), out var row))
                row.Reading = reading;
            else
                processes.Add(new(reading));
        }

        foreach (var row in known.Values)
            processes.Remove(row);

        Rows.Refresh();
        Selected = selectedRow is not null && Rows.Contains(selectedRow) ? selectedRow : null;
        EndCommand.NotifyCanExecuteChanged();
    }

    partial void OnSearchChanged(string value) => RefreshFilter();
    partial void OnOnlyMineChanged(bool value) => RefreshFilter();
    partial void OnSpanishChanged(bool value)
    {
        OnPropertyChanged(nameof(SearchLabel));
        OnPropertyChanged(nameof(MineLabel));
        OnPropertyChanged(nameof(EndLabel));
        OnPropertyChanged(nameof(GpuHelp));
        OnPropertyChanged(nameof(Status));
        ActionStatus = "";
    }

    private bool Matches(object item)
    {
        var row = (ProcessRow)item;
        if (OnlyMine && !row.Reading.IsMine)
            return false;

        var term = Search.Trim();
        return term.Length == 0
            || row.Name.Contains(term, StringComparison.CurrentCultureIgnoreCase)
            || row.Id.ToString(CultureInfo.InvariantCulture).Contains(term, StringComparison.Ordinal)
            || row.Reading.Owner?.Contains(term, StringComparison.CurrentCultureIgnoreCase) == true
            || row.Reading.ImagePath?.Contains(term, StringComparison.CurrentCultureIgnoreCase) == true;
    }

    private void RefreshFilter()
    {
        var selectedRow = Selected;
        Rows.Refresh();
        Selected = selectedRow is not null && Rows.Contains(selectedRow) ? selectedRow : null;
        OnPropertyChanged(nameof(Status));
    }

    private bool CanEnd() => Selected?.Reading.CanEnd == true;

    [RelayCommand(CanExecute = nameof(CanEnd))]
    private async Task EndAsync()
    {
        if (Selected?.Reading is not { CanEnd: true } target || !confirm(target))
            return;

        var result = await Task.Run(() => ProcessMonitor.TryEnd(target));
        ActionStatus = result.Status switch
        {
            ProcessEndStatus.Ended => Spanish ? $"Finalizado: {target.Name} (PID {target.Id})."
                : $"Ended {target.Name} (PID {target.Id}).",
            ProcessEndStatus.Protected => Spanish ? "El proceso está protegido."
                : "The process is protected.",
            ProcessEndStatus.Changed => Spanish ? "El proceso terminó o el PID ahora corresponde a otro proceso."
                : "The process exited or the PID now refers to a different process.",
            ProcessEndStatus.AccessDenied => Spanish ? "Windows denegó el permiso para finalizar el proceso."
                : "Windows denied permission to end the process.",
            _ => (Spanish ? "Windows no pudo finalizar el proceso" : "Windows could not end the process")
                + $" ({result.ErrorCode})."
        };
    }
}

public sealed class ProcessRow(ProcessReading reading) : ObservableObject
{
    public ProcessReading Reading
    {
        get => reading;
        set
        {
            if (SetProperty(ref reading, value))
                OnPropertyChanged(string.Empty);
        }
    }

    public string Name => Reading.Name;
    public int Id => Reading.Id;
    public double? Cpu => Reading.CpuPercent;
    public double? Gpu => Reading.GpuPercent;
    public long? Memory => Reading.WorkingSetBytes;
    public TimeSpan? Uptime => Reading.RunTime;
    public string CpuLabel => Cpu.HasValue ? $"{Cpu:0.0} %" : "N/A";
    public string GpuLabel => Gpu.HasValue ? $"{Gpu:0.0} %" : "N/A";
    public string MemoryLabel => Memory.HasValue ? $"{Memory / (1024d * 1024):0.0} MiB" : "N/A";
    public string UptimeLabel => Uptime?.ToString(@"d\.hh\:mm\:ss") ?? "N/A";
    public string Owner => Reading.Owner ?? "N/A";
    public string Path => Reading.ImagePath ?? "N/A";
}
