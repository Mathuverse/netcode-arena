using System.Net;
using System.Text.Json;
using Arena.Client;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;

namespace Arena.Server.Tests;

public sealed class ArenaFactory : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("Arena:MaxConnectionsPerIp", "64");
        builder.UseSetting("Arena:MaxRooms", "3");
    }

    public async Task<GameClient> ConnectAsync(string origin = "http://localhost:5173")
    {
        var ws = Server.CreateWebSocketClient();
        ws.ConfigureRequest = r => r.Headers.Origin = origin;
        var socket = await ws.ConnectAsync(new Uri(Server.BaseAddress, "ws"), CancellationToken.None);
        return new GameClient(socket);
    }

    public async Task WaitReadyAsync()
    {
        var http = CreateClient();
        for (int i = 0; i < 100; i++)
        {
            if ((await http.GetAsync("/health")).StatusCode == HttpStatusCode.OK) return;
            await Task.Delay(20);
        }

        throw new TimeoutException("server never became healthy");
    }
}

public class ServerTests : IClassFixture<ArenaFactory>
{
    private readonly ArenaFactory _f;

    public ServerTests(ArenaFactory f) => _f = f;

    private static async Task Until(Func<bool> cond, int timeoutMs = 3000)
    {
        var end = Environment.TickCount64 + timeoutMs;
        while (!cond())
        {
            if (Environment.TickCount64 > end) throw new TimeoutException("condition not met");
            await Task.Delay(10);
        }
    }

    [Fact]
    public async Task Health_is_ok_once_the_loop_ticks()
    {
        await _f.WaitReadyAsync();
        var res = await _f.CreateClient().GetAsync("/health");
        res.StatusCode.ShouldBe(HttpStatusCode.OK);
        res.Headers.GetValues("Content-Security-Policy").Single().ShouldContain("frame-ancestors 'self' https://mathuverse.dev");
    }

    [Fact]
    public async Task Two_private_room_players_share_a_room_and_see_each_other()
    {
        await _f.WaitReadyAsync();
        await using var a = await _f.ConnectAsync();
        var wa = await a.JoinAsync(new JoinMsg(JoinMode.CreatePrivate, "", "Alice", ClientFlags.LagCompensation));
        wa.IsPrivate.ShouldBeTrue();
        ClientMessages.IsValidCode(wa.RoomCode).ShouldBeTrue();

        await using var b = await _f.ConnectAsync();
        var wb = await b.JoinAsync(new JoinMsg(JoinMode.JoinPrivate, wa.RoomCode, "Bob", ClientFlags.LagCompensation));
        wb.RoomCode.ShouldBe(wa.RoomCode);
        wb.Slot.ShouldNotBe(wa.Slot);

        await Until(() => a.Roster.Count(r => !r.IsBot) == 2 && b.Roster.Count(r => !r.IsBot) == 2 && b.Latest is not null);
        a.Roster.Where(r => !r.IsBot).Select(r => r.Name).ShouldBe(["Alice", "Bob"], ignoreOrder: true);
        a.Roster.Count(r => r.IsBot).ShouldBe(4); // bots top the room up to 6 ships
        // Each always sees itself; whether it sees the other depends on distance (see RoomTests).
        b.Latest!.Entities[wb.Slot].ShouldNotBeNull();
    }

    [Fact]
    public async Task Inputs_move_the_ship_and_are_acknowledged()
    {
        await _f.WaitReadyAsync();
        await using var c = await _f.ConnectAsync();
        await c.JoinAsync(new JoinMsg(JoinMode.CreatePrivate, "", "Mover", ClientFlags.None));
        await Until(() => c.Latest is not null);
        double x0 = GameClient.ToWorld(c.Latest!.Own.X);
        double y0 = GameClient.ToWorld(c.Latest!.Own.Y);

        // Move toward the arena centre for half a second.
        sbyte mx = (sbyte)(x0 < 800 ? 127 : -127);
        for (int i = 0; i < 15; i++)
        {
            await c.SendInputAsync(mx, 0, 1, 0, false);
            await Task.Delay(33);
        }

        await Until(() => c.Latest!.AckSeq == 15);
        double moved = Math.Abs(GameClient.ToWorld(c.Latest!.Own.X) - x0);
        moved.ShouldBeGreaterThan(40);
        GameClient.ToWorld(c.Latest.Own.Y).ShouldBe(y0, 1);
    }

    [Fact]
    public async Task Snapshots_become_deltas_once_the_client_acknowledges()
    {
        await _f.WaitReadyAsync();
        await using var c = await _f.ConnectAsync();
        await c.JoinAsync(new JoinMsg(JoinMode.CreatePrivate, "", "Delta", ClientFlags.None));
        await Until(() => c.Latest is not null);
        c.Latest!.BaseTick.ShouldBe(0u);
        await c.SendInputAsync(0, 0, 1, 0, false); // carries the ack
        await Until(() => c.Latest!.BaseTick != 0);
    }

    [Fact]
    public async Task Unknown_room_code_is_refused()
    {
        await _f.WaitReadyAsync();
        await using var c = await _f.ConnectAsync();
        var ex = await Should.ThrowAsync<JoinFailedException>(() => c.JoinAsync(new JoinMsg(JoinMode.JoinPrivate, "ZZZZ", "Lost", ClientFlags.None)));
        ex.Code.ShouldBe(ErrorCode.RoomNotFound);
    }

    [Fact]
    public async Task Foreign_origins_cannot_open_the_websocket()
    {
        await Should.ThrowAsync<Exception>(() => _f.ConnectAsync(origin: "https://evil.example"));
    }

    [Fact]
    public async Task Malformed_first_message_closes_the_connection()
    {
        await _f.WaitReadyAsync();
        await using var c = await _f.ConnectAsync();
        await c.SendRawAsync(new byte[] { 0x02, 1, 2 });
        var buf = new byte[64];
        var res = await c.Socket.ReceiveAsync(buf, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(3));
        res.MessageType.ShouldBe(System.Net.WebSockets.WebSocketMessageType.Close);
    }

    [Fact]
    public async Task Ping_is_answered_outside_the_tick()
    {
        await _f.WaitReadyAsync();
        await using var c = await _f.ConnectAsync();
        await c.JoinAsync(new JoinMsg(JoinMode.CreatePrivate, "", "Pinger", ClientFlags.None));
        await c.PingAsync();
        await Until(() => c.PongsReceived == 1);
    }

    [Fact]
    public async Task Rooms_api_lists_public_rooms_only_and_metrics_report_tick_time()
    {
        await _f.WaitReadyAsync();
        await using var q = await _f.ConnectAsync();
        await q.JoinAsync(new JoinMsg(JoinMode.QuickPlay, "", "Quick", ClientFlags.None));
        var http = _f.CreateClient();
        await Until(() =>
        {
            var json = JsonDocument.Parse(http.GetStringAsync("/api/rooms").Result);
            return json.RootElement.GetProperty("rooms").EnumerateArray().Any(r => r.GetProperty("code").ValueKind == JsonValueKind.String);
        });
        var metrics = JsonDocument.Parse(await http.GetStringAsync("/metrics")).RootElement;
        metrics.GetProperty("ticks").GetInt64().ShouldBeGreaterThan(0);
        metrics.GetProperty("tickMicrosP99").GetDouble().ShouldBeGreaterThan(0);
    }
}
