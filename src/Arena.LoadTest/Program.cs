// Headless load tester: N simulated players over real WebSockets, each sending inputs at 30 Hz
// (random walk, sweeping aim, firing in bursts). After a warm-up it measures for a fixed time, then
// reads the server's /metrics (tick time over the last minute, bandwidth, CPU, memory).
//
//   dotnet run -c Release --project src/Arena.LoadTest -- --url http://localhost:5080 --players 50 --seconds 60
using System.Diagnostics;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text.Json;
using Arena.Client;
using Arena.Protocol;

var opts = Args.Parse(args);
var baseUri = new Uri(opts.Url);
var wsUri = new UriBuilder(baseUri) { Scheme = baseUri.Scheme == "https" ? "wss" : "ws", Path = "/ws" }.Uri;
using var http = new HttpClient { BaseAddress = baseUri };

Console.WriteLine($"Connecting {opts.Players} players to {wsUri} ...");
var clients = new List<GameClient>();
for (int i = 0; i < opts.Players; i++)
{
    var ws = new ClientWebSocket();
    await ws.ConnectAsync(wsUri, CancellationToken.None);
    var c = new GameClient(ws);
    await c.JoinAsync(new JoinMsg(JoinMode.QuickPlay, "", $"Load {i + 1}", ClientFlags.LagCompensation));
    clients.Add(c);
}

var rooms = clients.Select(c => c.Welcome.RoomCode).Distinct().Count();
Console.WriteLine($"{clients.Count} joined, {rooms} rooms. Warm-up {opts.Warmup} s, then measuring {opts.Seconds} s.");

using var cts = new CancellationTokenSource();
var driver = Task.Run(() => DriveAsync(clients, cts.Token));
await Task.Delay(TimeSpan.FromSeconds(opts.Warmup));

var m0 = await Metrics();
long bytes0 = clients.Sum(c => Interlocked.Read(ref c.BytesReceived));
long snaps0 = clients.Sum(c => Interlocked.Read(ref c.SnapshotsReceived));
var sw = Stopwatch.StartNew();
var serverBw = new List<double>();
while (sw.Elapsed.TotalSeconds < opts.Seconds)
{
    await Task.Delay(1000);
    serverBw.Add((await Metrics()).GetProperty("bytesPerClientPerSecond").GetDouble());
}

double secs = sw.Elapsed.TotalSeconds;
var m1 = await Metrics();
long bytes1 = clients.Sum(c => Interlocked.Read(ref c.BytesReceived));
long snaps1 = clients.Sum(c => Interlocked.Read(ref c.SnapshotsReceived));
cts.Cancel();
await driver;

double cpu = (m1.GetProperty("cpuSeconds").GetDouble() - m0.GetProperty("cpuSeconds").GetDouble()) / secs * 100;
var result = new
{
    players = clients.Count,
    rooms,
    seconds = Math.Round(secs, 1),
    tickMicrosP50 = m1.GetProperty("tickMicrosP50").GetDouble(),
    tickMicrosP99 = m1.GetProperty("tickMicrosP99").GetDouble(),
    tickMicrosMax = m1.GetProperty("tickMicrosMax").GetDouble(),
    tickWindowTicks = m1.GetProperty("windowTicks").GetInt32(),
    overruns = m1.GetProperty("overruns").GetInt64() - m0.GetProperty("overruns").GetInt64(),
    serverBytesPerPlayerPerSecond = Math.Round(serverBw.Average()),
    clientPayloadBytesPerPlayerPerSecond = Math.Round((bytes1 - bytes0) / (double)clients.Count / secs),
    snapshotsPerPlayerPerSecond = Math.Round((snaps1 - snaps0) / (double)clients.Count / secs, 1),
    serverCpuPercentOfOneCore = Math.Round(cpu, 1),
    serverWorkingSetMb = m1.GetProperty("workingSetMb").GetDouble(),
    serverManagedHeapMb = m1.GetProperty("managedHeapMb").GetDouble(),
};
Console.WriteLine(JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
if (opts.Out is { } path)
{
    await File.AppendAllTextAsync(path, JsonSerializer.Serialize(result) + "\n");
}

foreach (var c in clients) await c.DisposeAsync();
return;

async Task<JsonElement> Metrics() => await http.GetFromJsonAsync<JsonElement>("/metrics");

static async Task DriveAsync(List<GameClient> clients, CancellationToken ct)
{
    var rng = new Random(42);
    var state = clients.Select(_ => (mx: (sbyte)0, my: (sbyte)0, hold: 0, angle: rng.NextDouble() * Math.PI * 2)).ToArray();
    using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(1000.0 / 30));
    int tick = 0;
    while (await timer.WaitForNextTickAsync(ct).AsTask().ContinueWith(t => !t.IsCanceled && t.Result))
    {
        tick++;
        var sends = new Task[clients.Count];
        for (int i = 0; i < clients.Count; i++)
        {
            var s = state[i];
            if (--s.hold <= 0)
            {
                s = ((sbyte)rng.Next(-127, 128), (sbyte)rng.Next(-127, 128), 10 + rng.Next(50), s.angle);
            }

            s.angle += 0.08;
            state[i] = s;
            bool fire = (tick / 15 + i) % 3 == 0;
            sends[i] = clients[i].SendInputAsync(s.mx, s.my, (short)(Math.Cos(s.angle) * 30000), (short)(Math.Sin(s.angle) * 30000), fire, ct);
            if (tick % 30 == i % 30) _ = clients[i].PingAsync(ct);
        }

        try
        {
            await Task.WhenAll(sends);
        }
        catch (Exception) when (ct.IsCancellationRequested)
        {
            break;
        }
    }
}

sealed record Args(string Url, int Players, int Seconds, int Warmup, string? Out)
{
    public static Args Parse(string[] a)
    {
        string Get(string name, string def) { int i = Array.IndexOf(a, name); return i >= 0 && i + 1 < a.Length ? a[i + 1] : def; }
        return new Args(Get("--url", "http://localhost:5080"), int.Parse(Get("--players", "8")), int.Parse(Get("--seconds", "60")),
            int.Parse(Get("--warmup", "10")), a.Contains("--out") ? Get("--out", "") : null);
    }
}
