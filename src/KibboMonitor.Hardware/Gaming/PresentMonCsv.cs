using System.Globalization;

namespace KibboMonitor.Hardware.Gaming;

internal sealed class PresentMonCsv(int targetPid)
{
    private int columnCount;
    private int processId;
    private int swapChain;
    private int time;
    private double timeScale;
    private int frameTime;

    public bool HasHeader { get; private set; }
    public bool FoundIncompatibleHeader { get; private set; }

    public bool TryParse(string line, out PresentSample sample)
    {
        sample = default;
        var text = line.AsSpan().Trim().TrimStart('\uFEFF');
        if (text.StartsWith("Application,", StringComparison.OrdinalIgnoreCase) ||
            text.StartsWith("\"Application\",", StringComparison.OrdinalIgnoreCase))
        {
            ReadHeader(text.ToString());
            return false;
        }
        if (!HasHeader || text.Length == 0)
            return false;

        var pid = 0;
        var address = 0UL;
        var seconds = double.NaN;
        var milliseconds = double.NaN;
        var fields = new CsvFields(text);
        var index = 0;
        while (fields.TryRead(out var field))
        {
            if (index == processId && !int.TryParse(field, NumberStyles.None, CultureInfo.InvariantCulture, out pid))
                return false;
            if (index == swapChain)
            {
                if (field.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                    field = field[2..];
                if (!ulong.TryParse(field, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out address))
                    return false;
            }
            if (index == time && !double.TryParse(field, NumberStyles.Float, CultureInfo.InvariantCulture, out seconds))
                return false;
            if (index == frameTime && !double.TryParse(field, NumberStyles.Float, CultureInfo.InvariantCulture, out milliseconds))
                return false;
            index++;
        }

        if (index != columnCount || fields.Malformed || pid != targetPid || address == 0 ||
            !double.IsFinite(seconds) || seconds < 0 || !double.IsFinite(milliseconds) || milliseconds <= 0 ||
            !double.IsFinite(1000 / milliseconds))
            return false;

        sample = new(address, seconds * timeScale, milliseconds);
        return true;
    }

    private void ReadHeader(string line)
    {
        var columns = line.Split(',').Select(value => value.Trim().Trim('"')).ToArray();
        int Column(string name) => Array.FindIndex(columns, column => column.Equals(name, StringComparison.OrdinalIgnoreCase));
        processId = Column("ProcessID");
        swapChain = Column("SwapChainAddress");
        frameTime = Column("MsBetweenPresents");
        time = Column("TimeInSeconds");
        timeScale = 1;
        if (time < 0)
        {
            time = Column("TimeInMs");
            timeScale = .001;
        }

        columnCount = columns.Length;
        HasHeader = processId >= 0 && swapChain >= 0 && time >= 0 && frameTime >= 0;
        FoundIncompatibleHeader |= !HasHeader;
    }

    private ref struct CsvFields(ReadOnlySpan<char> text)
    {
        private ReadOnlySpan<char> remaining = text;
        private bool finished;
        public bool Malformed { get; private set; }

        public bool TryRead(out ReadOnlySpan<char> field)
        {
            field = default;
            if (finished)
                return false;

            if (!remaining.IsEmpty && remaining[0] == '"')
            {
                for (var position = 1; position < remaining.Length; position++)
                {
                    if (remaining[position] != '"')
                        continue;
                    if (position + 1 < remaining.Length && remaining[position + 1] == '"')
                    {
                        position++;
                        continue;
                    }
                    if (position + 1 == remaining.Length || remaining[position + 1] == ',')
                    {
                        field = remaining[1..position];
                        Advance(position + 1);
                        return true;
                    }
                    break;
                }
                finished = Malformed = true;
                return false;
            }

            var comma = remaining.IndexOf(',');
            var end = comma >= 0 ? comma : remaining.Length;
            field = remaining[..end].Trim();
            Advance(end);
            return true;
        }

        private void Advance(int delimiter)
        {
            finished = delimiter == remaining.Length;
            if (!finished)
                remaining = remaining[(delimiter + 1)..];
        }
    }
}

internal readonly record struct PresentSample(ulong SwapChain, double TimestampSeconds, double FrameTimeMs);
