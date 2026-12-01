namespace Arena.Server;

public static class ClientIp
{
    /// <summary>
    /// The visitor's address. Behind Cloudflare and Traefik every request comes from Traefik, so when
    /// <see cref="ArenaOptions.TrustCloudflareIpHeader"/> is on (only in the homelab, where the
    /// container is reachable from Traefik alone) the Cf-Connecting-IP header is used instead.
    /// </summary>
    public static string Of(HttpContext ctx, ArenaOptions opt)
    {
        if (opt.TrustCloudflareIpHeader && ctx.Request.Headers["Cf-Connecting-IP"] is [{ Length: > 0 and < 64 } ip])
        {
            return ip;
        }

        return ctx.Connection.RemoteIpAddress?.ToString() ?? "?";
    }

    /// <summary>`dotnet Arena.Server.dll healthcheck`: for the image HEALTHCHECK (no curl in the image).</summary>
    public static async Task<int> HealthcheckAsync(string url)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
            using var res = await http.GetAsync(url);
            return res.IsSuccessStatusCode ? 0 : 1;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            return 1;
        }
    }
}
