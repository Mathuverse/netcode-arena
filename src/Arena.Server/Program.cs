using System.Threading.RateLimiting;
using Arena.Server;
using Microsoft.Extensions.Options;

if (args is ["healthcheck", ..]) return await ClientIp.HealthcheckAsync(args.Length > 1 ? args[1] : "http://127.0.0.1:8080/health");

var builder = WebApplication.CreateBuilder(args);
builder.Services.Configure<ArenaOptions>(builder.Configuration.GetSection(ArenaOptions.Section));
builder.Services.AddSingleton<GameLoop>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<GameLoop>());
builder.Services.AddSingleton<ConnectionHandler>();
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy("api", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ClientIp.Of(ctx, ctx.RequestServices.GetRequiredService<IOptions<ArenaOptions>>().Value),
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 120, Window = TimeSpan.FromMinutes(1) }));
});
builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = 1024); // no endpoint takes a body

var app = builder.Build();
var opt = app.Services.GetRequiredService<IOptions<ArenaOptions>>().Value;

app.Use(async (ctx, next) =>
{
    var h = ctx.Response.Headers;
    h.XContentTypeOptions = "nosniff";
    h["Referrer-Policy"] = "strict-origin-when-cross-origin";
    h["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
    h["Cross-Origin-Opener-Policy"] = "same-origin";
    h.ContentSecurityPolicy =
        "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data:; font-src 'self'; " +
        "connect-src 'self'; object-src 'none'; base-uri 'none'; form-action 'none'; " +
        $"frame-ancestors 'self' {opt.PortfolioOrigin}";
    await next();
});

app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(20) });
app.UseRateLimiter();

app.Map("/ws", (HttpContext ctx, ConnectionHandler handler) => handler.HandleAsync(ctx));

// 200 only once the game loop is really ticking (the portfolio's wake-up polling relies on it).
app.MapMethods("/health", ["GET", "HEAD"], (GameLoop loop) => loop.IsReady ? Results.Text("ok") : Results.StatusCode(503));

// Sablier counts HTTP requests, not open WebSockets: the client calls this every 60 s while playing.
app.MapGet("/api/keepalive", () => Results.NoContent()).RequireRateLimiting("api");

app.MapGet("/api/rooms", (GameLoop loop, ConnectionHandler handler) => Results.Json(new
{
    rooms = loop.RoomList,
    connections = handler.Connections,
    maxRooms = opt.MaxRooms,
})).RequireRateLimiting("api");

app.MapGet("/metrics", (GameLoop loop) => Results.Json(loop.Metrics.Report())).RequireRateLimiting("api");

app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = c =>
    {
        // Vite puts a content hash in asset names: cache those for a year, never the HTML.
        c.Context.Response.Headers.CacheControl = c.File.Name.EndsWith(".html", StringComparison.Ordinal)
            ? "no-cache"
            : "public, max-age=31536000, immutable";
    },
});

app.Run();
return 0;

public partial class Program;
