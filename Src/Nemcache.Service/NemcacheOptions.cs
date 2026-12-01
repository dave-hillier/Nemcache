namespace Nemcache.Service;

/// <summary>
/// Settings bound from the <c>Nemcache</c> configuration section. Any configuration source the
/// generic host reads can supply them: <c>appsettings.json</c>, environment variables
/// (e.g. <c>Nemcache__Port=11211</c>) or the command line (e.g. <c>--Nemcache:Port 11211</c>).
/// </summary>
internal sealed class NemcacheOptions
{
    public const string SectionName = "Nemcache";

    /// <summary>Maximum cache size in bytes.</summary>
    public ulong Capacity { get; set; } = 4UL * 1024 * 1024 * 1024;

    /// <summary>TCP port for the memcache protocol.</summary>
    public int Port { get; set; } = 11222;

    /// <summary>Base URL for the HTTP REST, static file and WebSocket endpoints.</summary>
    public string HttpPrefix { get; set; } = "http://localhost:8222/";

    /// <summary>Use the Bitcask store instead of the stream log for persistence.</summary>
    public bool UseBitcask { get; set; }

    public string StaticFileRoot { get; set; } = Path.Combine("client", "dist");

    /// <summary>File extension to content type map for the static file handler.</summary>
    public Dictionary<string, string> StaticFileTypes { get; set; } = new(StringComparer.OrdinalIgnoreCase)
    {
        [".html"] = "text/html",
        [".js"] = "application/javascript",
        [".css"] = "text/css",
    };
}
