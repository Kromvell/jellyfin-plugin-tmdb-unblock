using System.Text.RegularExpressions;
using System.Web;
using MediaBrowser.Model.Providers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Jellyfin.Plugin.TmdbUnblock;

/// <summary>
/// Makes the stock "Search images" dialog work: thumbnails of TMDb results are routed through
/// the server, and the chosen url is mapped back to the original before Jellyfin downloads it.
/// </summary>
public sealed class RemoteImageFilter : IAsyncActionFilter
{
    private const string ProxyPath = "/TmdbUnblock/Image";
    private const string ThumbMarker = "/TmdbUnblock/t/p/";
    private const string ThumbSize = "w342";

    private static readonly Regex FileRegex = new(@"^[A-Za-z0-9_\-]+\.(jpg|jpeg|png|svg)$", RegexOptions.Compiled);

    /// <inheritdoc />
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var cfg = Plugin.Instance?.Configuration;
        var enabled = cfg is { Enabled: true, RewritePickerUrls: true };
        var request = context.HttpContext.Request;
        var path = request.Path.Value ?? string.Empty;

        var isList = enabled && HttpMethods.IsGet(request.Method)
            && path.EndsWith("/RemoteImages", StringComparison.OrdinalIgnoreCase);
        var isDownload = enabled && HttpMethods.IsPost(request.Method)
            && path.EndsWith("/RemoteImages/Download", StringComparison.OrdinalIgnoreCase);

        if (isDownload)
        {
            var key = context.ActionArguments.Keys
                .FirstOrDefault(k => string.Equals(k, "imageUrl", StringComparison.OrdinalIgnoreCase));
            if (key is not null && context.ActionArguments[key] is string given)
            {
                var original = Unwrap(given);
                if (original is not null)
                {
                    context.ActionArguments[key] = original;
                }
            }
        }

        var executed = await next().ConfigureAwait(false);

        if (isList && executed.Result is ObjectResult obj && obj.Value is RemoteImageResult result && result.Images is not null)
        {
            var baseUrl = !string.IsNullOrWhiteSpace(cfg!.ImageBaseUrl)
                ? cfg.ImageBaseUrl.Trim().TrimEnd('/')
                : request.Scheme + "://" + request.Host.Value + request.PathBase.Value;

            foreach (var image in result.Images)
            {
                if (!Uri.TryCreate(image.Url, UriKind.Absolute, out var uri) || !TmdbSniHandler.IsTmdbImageHost(uri.Host))
                {
                    continue;
                }

                var file = uri.AbsolutePath[(uri.AbsolutePath.LastIndexOf('/') + 1)..];
                image.Url = FileRegex.IsMatch(file)
                    ? baseUrl + ThumbMarker + ThumbSize + "/" + file
                    : baseUrl + ProxyPath + "?src=" + Uri.EscapeDataString(image.Url!);
            }
        }
    }

    private static string? Unwrap(string value)
    {
        var i = value.IndexOf(ThumbMarker, StringComparison.OrdinalIgnoreCase);
        if (i >= 0)
        {
            var rest = value[(i + ThumbMarker.Length)..];
            var slash = rest.IndexOf('/', StringComparison.Ordinal);
            if (slash <= 0)
            {
                return null;
            }

            var file = rest[(slash + 1)..];
            var qm = file.IndexOf('?', StringComparison.Ordinal);
            if (qm >= 0)
            {
                file = file[..qm];
            }

            return FileRegex.IsMatch(file) ? "https://image.tmdb.org/t/p/original/" + file : null;
        }

        var q = value.IndexOf('?', StringComparison.Ordinal);
        if (q < 0 || !value.AsSpan(0, q).EndsWith(ProxyPath, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var src = HttpUtility.ParseQueryString(value[(q + 1)..])["src"];
        return Uri.TryCreate(src, UriKind.Absolute, out var uri) && TmdbSniHandler.IsTmdbImageHost(uri.Host)
            ? uri.ToString()
            : null;
    }
}