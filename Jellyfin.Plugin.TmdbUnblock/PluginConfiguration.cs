using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.TmdbUnblock;

/// <summary>Plugin settings.</summary>
public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>Gets or sets a value indicating whether image.tmdb.org requests use a substituted SNI.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether picker thumbnails are served through the server.</summary>
    public bool RewritePickerUrls { get; set; } = true;

    /// <summary>Gets or sets the comma separated list of names put into the TLS handshake instead of image.tmdb.org.</summary>
    public string SniNames { get; set; } = "www.microsoft.com,www.apple.com,www.cloudflare.com";

    /// <summary>Gets or sets extra CDN addresses tried besides the ones DNS returns (comma separated).</summary>
    public string FallbackIps { get; set; } = "143.244.56.50,143.244.56.52,143.244.56.55,185.93.2.245,185.93.2.246";

    /// <summary>Gets or sets the server address used in thumbnail links (empty = taken from the request).</summary>
    public string ImageBaseUrl { get; set; } = string.Empty;

    /// <summary>Returns the parsed fallback address list.</summary>
    /// <returns>Address strings.</returns>
    public string[] FallbackIpList() => FallbackIps
        .Split(new[] { ',', ';', '\n', '\r', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>Returns the parsed SNI list.</summary>
    /// <returns>Names to try, in order.</returns>
    public string[] SniList() => SniNames
        .Split(new[] { ',', ';', '\n', '\r', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
