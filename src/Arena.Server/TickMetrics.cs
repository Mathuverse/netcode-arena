namespace Arena.Server;

/// <summary>
/// Server tick cost and bandwidth, written by the tick thread and read by /metrics.
/// Tick time is wall-clock time for the whole tick (all rooms: inputs, simulation, snapshot encoding).
/// </summary>
public sealed class TickMetrics
{
    private const int Window = 30 * 60; // last minute of ticks
    private readonly double[] _micros = new double[Window];
    private readonly Lock _lock = new();
    private long _lastBytes;
    private long _lastBytesTick;
    private double _bytesPerClientPerSecond;
    private int _clients;
    private int _rooms;

    public long Ticks { get; private set; }
    public long Overruns { get; set; }

    internal void Record(double micros, IReadOnlyList<Room> rooms)
    {
        lock (_lock)
        {
            _micros[Ticks % Window] = micros;
            Ticks++;
            if (Ticks % 30 != 0) return;

            // Once a second: bandwidth per connected human over the last second.
            long bytes = 0;
            int clients = 0;
            foreach (var r in rooms)
            {
                bytes += r.BytesSent;
                clients += r.Humans;
            }

            long delta = bytes - _lastBytes;
            long ticks = Ticks - _lastBytesTick;
            _bytesPerClientPerSecond = clients == 0 || delta < 0 ? 0 : delta / (double)clients * 30.0 / ticks;
            _lastBytes = bytes;
            _lastBytesTick = Ticks;
            _clients = clients;
            _rooms = rooms.Count;
        }
    }

    public MetricsReport Report()
    {
        lock (_lock)
        {
            int n = (int)Math.Min(Ticks, Window);
            var sorted = _micros.AsSpan(0, n).ToArray();
            Array.Sort(sorted);
            double P(double q) => n == 0 ? 0 : sorted[Math.Min(n - 1, (int)Math.Ceiling(q * n) - 1)];
            using var proc = System.Diagnostics.Process.GetCurrentProcess();
            return new MetricsReport(
                Ticks, n, P(0.5), P(0.99), n == 0 ? 0 : sorted[^1], Overruns, _rooms, _clients, Math.Round(_bytesPerClientPerSecond),
                Math.Round(proc.WorkingSet64 / 1048576.0, 1), Math.Round(GC.GetTotalMemory(false) / 1048576.0, 1),
                Math.Round(proc.TotalProcessorTime.TotalSeconds, 2), Environment.ProcessorCount);
        }
    }
}

public sealed record MetricsReport(
    long Ticks, int WindowTicks, double TickMicrosP50, double TickMicrosP99, double TickMicrosMax,
    long Overruns, int Rooms, int Clients, double BytesPerClientPerSecond,
    double WorkingSetMb, double ManagedHeapMb, double CpuSeconds, int Cpus);
