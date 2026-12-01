namespace Arena.Server;

public sealed class ArenaOptions
{
    public const string Section = "Arena";

    /// <summary>Rooms at once. 10 × 8 players keeps the homelab container well under its 384 MB limit.</summary>
    public int MaxRooms { get; set; } = 10;

    public int MaxPlayersPerRoom { get; set; } = 8;

    /// <summary>Bots top a room up to this many ships while at least one human is in it. 0 = no bots.</summary>
    public int BotFill { get; set; } = 6;

    /// <summary>WebSocket connections from one IP address. The load tester raises this.</summary>
    public int MaxConnectionsPerIp { get; set; } = 8;

    /// <summary>Entities farther than this from the player are not sent (area of interest).</summary>
    public double InterestRadius { get; set; } = 950;

    /// <summary>Origins allowed to open the WebSocket and to frame the page.</summary>
    public string[] AllowedOrigins { get; set; } = ["https://arena.mathuverse.dev", "https://mathuverse.dev"];

    public string PortfolioOrigin { get; set; } = "https://mathuverse.dev";

    /// <summary>Use Cloudflare's Cf-Connecting-IP header as the client address (homelab only).</summary>
    public bool TrustCloudflareIpHeader { get; set; }

    /// <summary>Accept WebSocket connections from any localhost origin (Vite dev server, tests).</summary>
    public bool AllowLocalhostOrigins { get; set; } = true;
}
