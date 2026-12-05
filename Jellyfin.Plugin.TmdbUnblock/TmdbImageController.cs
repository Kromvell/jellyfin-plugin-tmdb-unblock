using System.Diagnostics;
using System.Text.RegularExpressions;
using MediaBrowser.Common.Net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.TmdbUnblock;

/// <summary>Serves TMDb images (picker thumbnails) through the server.</summary>
[ApiController]
[Route("TmdbUnblock")]
public class TmdbImageController : ControllerBase
{
    private const string TestPath = "/t/p/original/5N1RlfzC4kQK6ac0BhrqyjgLDJl.jpg";

    private readonly IHttpClientFactory _httpClientFactory;

    /// <summary>Initializes a new instance of the <see cref="TmdbImageController"/> class.</summary>
    /// <param name="httpClientFactory">HTTP client factory.</param>
    public TmdbImageController(IHttpClientFactory httpClientFactory)
    {
        _httpClientFactory = httpClientFactory;
    }

    /// <summary>Proxies one image from image.tmdb.org.</summary>
    /// <param name="src">Original https://image.tmdb.org/t/p/... url.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The image.</returns>
    [HttpGet("Image")]
    [AllowAnonymous]
    public async Task<IActionResult> GetImage([FromQuery] string src, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(src, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps
            || !TmdbSniHandler.IsTmdbImageHost(uri.Host)
            || !uri.AbsolutePath.StartsWith("/t/p/", StringComparison.Ordinal))
        {
            return BadRequest("Only https://image.tmdb.org/t/p/ urls are allowed.");
        }

        return await FetchAsync(uri, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Serves an image under a TMDb-like path (thumbnails in the picker).</summary>
    /// <param name="size">TMDb size segment, e.g. w342 or original.</param>
    /// <param name="file">File name.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The image.</returns>
    [HttpGet("t/p/{size}/{file}")]
    [AllowAnonymous]
    public async Task<IActionResult> GetTmdbPath(string size, string file, CancellationToken cancellationToken)
    {
        if (!Regex.IsMatch(size, "^(w|h)?[0-9]+$|^original$") || !Regex.IsMatch(file, @"^[A-Za-z0-9_\-]+\.(jpg|jpeg|png|svg)$"))
        {
            return BadRequest();
        }

        return await FetchAsync(new Uri("https://image.tmdb.org/t/p/" + size + "/" + file), cancellationToken).ConfigureAwait(false);
    }

    private async Task<IActionResult> FetchAsync(Uri uri, CancellationToken cancellationToken)
    {
        var client = _httpClientFactory.CreateClient(NamedClient.Default);
        using var resp = await client.GetAsync(uri, cancellationToken).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            return StatusCode((int)resp.StatusCode);
        }

        var bytes = await resp.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        return File(bytes, resp.Content.Headers.ContentType?.MediaType ?? "image/jpeg");
    }

    /// <summary>Downloads a large test image and reports the result.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>JSON with status, size and time.</returns>
    [HttpGet("Test")]
    [Authorize(Policy = "RequiresElevation")]
    public async Task<IActionResult> Test(CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(25));
            var client = _httpClientFactory.CreateClient(NamedClient.Default);
            using var resp = await client.GetAsync("https://image.tmdb.org" + TestPath, cts.Token).ConfigureAwait(false);
            var bytes = await resp.Content.ReadAsByteArrayAsync(cts.Token).ConfigureAwait(false);
            return Ok(new
            {
                ok = resp.IsSuccessStatusCode && bytes.Length > 100_000,
                status = (int)resp.StatusCode,
                bytes = bytes.Length,
                ms = sw.ElapsedMilliseconds,
                route = TmdbSniHandler.LastGoodRoute
            });
        }
        catch (Exception ex)
        {
            return Ok(new { ok = false, status = 0, bytes = 0, ms = sw.ElapsedMilliseconds, error = ex.GetType().Name + ": " + ex.Message });
        }
    }
}
