using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.TmdbUnblock;

/// <summary>
/// Sends requests to image.tmdb.org with another host name in the TLS ClientHello (SNI),
/// which avoids ISP throttling that keys on the server name. The HTTP Host header stays image.tmdb.org.
/// Several CDN addresses are raced (the first one that answers wins) and the working one is remembered.
/// </summary>
public sealed class TmdbSniHandler : DelegatingHandler
{
    private const string TmdbImageHost = "image.tmdb.org";
    private const int StaggerMs = 700;
    private static readonly TimeSpan AttemptTimeout = TimeSpan.FromSeconds(12);
    private static readonly ConcurrentDictionary<string, HttpMessageInvoker> Invokers = new();
    private static readonly object DnsLock = new();

    private static volatile Route? _lastGood;
    private static ILogger? _log;
    private static IPAddress[] _dnsCache = Array.Empty<IPAddress>();
    private static DateTime _dnsAt = DateTime.MinValue;

    /// <summary>Initializes a new instance of the <see cref="TmdbSniHandler"/> class.</summary>
    /// <param name="logger">Logger.</param>
    public TmdbSniHandler(ILogger<TmdbSniHandler> logger)
    {
        _log = logger;
    }

    /// <summary>Gets a description of the last working route, for diagnostics.</summary>
    public static string? LastGoodRoute => _lastGood is null ? null : _lastGood.Ip + " / SNI " + _lastGood.Sni;

    /// <summary>Checks whether a host is handled by this plugin.</summary>
    /// <param name="host">Host name.</param>
    /// <returns>True for image.tmdb.org.</returns>
    public static bool IsTmdbImageHost(string? host)
        => string.Equals(host, TmdbImageHost, StringComparison.OrdinalIgnoreCase);

    /// <inheritdoc />
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var cfg = Plugin.Instance?.Configuration;
        var uri = request.RequestUri;

        if (cfg is null || !cfg.Enabled || uri is null || !IsTmdbImageHost(uri.Host)
            || request.Method != HttpMethod.Get || uri.Scheme != Uri.UriSchemeHttps)
        {
            return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }

        var routes = await BuildRoutesAsync(cfg, cancellationToken).ConfigureAwait(false);
        _log?.LogDebug("TmdbUnblock: {Uri} -> {Count} routes", uri, routes.Count);
        if (routes.Count > 0)
        {
            var response = await RaceAsync(uri, request, routes, cancellationToken).ConfigureAwait(false);
            if (response is not null)
            {
                return response;
            }

            _log?.LogWarning("TmdbUnblock: all routes failed for {Uri}, falling back to a direct request", uri);
        }

        // Nothing worked: fall back to the regular request.
        return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<List<Route>> BuildRoutesAsync(PluginConfiguration cfg, CancellationToken ct)
    {
        var snis = cfg.SniList();
        var routes = new List<Route>();
        if (snis.Length == 0)
        {
            return routes;
        }

        var ips = new List<IPAddress>();
        ips.AddRange(await ResolveAsync(ct).ConfigureAwait(false));
        foreach (var text in cfg.FallbackIpList())
        {
            if (IPAddress.TryParse(text, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork)
            {
                ips.Add(ip);
            }
        }

        var distinct = ips.DistinctBy(i => i.ToString()).ToList();

        var good = _lastGood;
        if (good is not null)
        {
            routes.Add(good);
        }

        foreach (var ip in distinct)
        {
            routes.Add(new Route(ip, snis[0]));
        }

        foreach (var sni in snis.Skip(1))
        {
            foreach (var ip in distinct.Take(2))
            {
                routes.Add(new Route(ip, sni));
            }
        }

        return routes.DistinctBy(r => r.Ip + "|" + r.Sni).Take(14).ToList();
    }

    private static async Task<IPAddress[]> ResolveAsync(CancellationToken ct)
    {
        lock (DnsLock)
        {
            if (DateTime.UtcNow - _dnsAt < TimeSpan.FromMinutes(2))
            {
                return _dnsCache;
            }
        }

        try
        {
            var addrs = await Dns.GetHostAddressesAsync(TmdbImageHost, AddressFamily.InterNetwork, ct).ConfigureAwait(false);
            lock (DnsLock)
            {
                _dnsCache = addrs;
                _dnsAt = DateTime.UtcNow;
            }

            return addrs;
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException)
        {
            return _dnsCache;
        }
    }

    private static async Task<HttpResponseMessage?> RaceAsync(Uri uri, HttpRequestMessage original, List<Route> routes, CancellationToken ct)
    {
        var attempts = new List<Attempt>();
        var pending = new List<Attempt>();
        Attempt? winnerAttempt = null;
        HttpResponseMessage? winner = null;
        var next = 0;

        try
        {
            while (winner is null && (next < routes.Count || pending.Count > 0))
            {
                if (next < routes.Count)
                {
                    var started = StartAttempt(routes[next++], uri, original, ct);
                    attempts.Add(started);
                    pending.Add(started);
                }

                using var stagger = new CancellationTokenSource();
                Task? delay = next < routes.Count ? Task.Delay(StaggerMs, stagger.Token) : null;

                while (winner is null && pending.Count > 0)
                {
                    var wait = pending.Select(p => (Task)p.Task).ToList();
                    if (delay is not null)
                    {
                        wait.Add(delay);
                    }

                    var finished = await Task.WhenAny(wait).ConfigureAwait(false);
                    if (ReferenceEquals(finished, delay))
                    {
                        break;
                    }

                    var done = pending.First(p => ReferenceEquals(p.Task, finished));
                    pending.Remove(done);
                    var response = await done.Task.ConfigureAwait(false);
                    if (response is not null)
                    {
                        winner = response;
                        winnerAttempt = done;
                        _lastGood = done.Route;
                        _log?.LogDebug("TmdbUnblock: {Ip} / {Sni} answered", done.Route.Ip, done.Route.Sni);
                        break;
                    }

                    if (pending.Count == 0)
                    {
                        break;
                    }
                }

                stagger.Cancel();
            }

            return winner;
        }
        finally
        {
            foreach (var a in attempts)
            {
                if (ReferenceEquals(a, winnerAttempt))
                {
                    continue;
                }

                try
                {
                    a.Cts.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }
            }
        }
    }

    private static Attempt StartAttempt(Route route, Uri uri, HttpRequestMessage original, CancellationToken ct)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(AttemptTimeout);
        var attempt = new Attempt(route, cts);
        attempt.Task = RunAttemptAsync(attempt, uri, original);
        return attempt;
    }

    private static async Task<HttpResponseMessage?> RunAttemptAsync(Attempt attempt, Uri uri, HttpRequestMessage original)
    {
        var won = false;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            foreach (var h in original.Headers)
            {
                request.Headers.TryAddWithoutValidation(h.Key, h.Value);
            }

            var response = await GetInvoker(attempt.Route).SendAsync(request, attempt.Cts.Token).ConfigureAwait(false);
            if ((int)response.StatusCode >= 500)
            {
                response.Dispose();
                return null;
            }

            // Count the attempt as successful only when the whole body arrived: some addresses answer the
            // headers and then stall, which must make the race move on to the next address.
            try
            {
                await response.Content.LoadIntoBufferAsync(attempt.Cts.Token).ConfigureAwait(false);
            }
            catch
            {
                response.Dispose();
                throw;
            }

            attempt.Cts.CancelAfter(Timeout.InfiniteTimeSpan);
            won = true;
            return response;
        }
        catch (Exception ex)
        {
            if (!attempt.Cts.IsCancellationRequested)
            {
                _log?.LogDebug("TmdbUnblock: {Ip} / {Sni} failed: {Type}: {Message}", attempt.Route.Ip, attempt.Route.Sni, ex.GetType().Name, ex.Message);
            }

            return null;
        }
        finally
        {
            if (!won)
            {
                attempt.Cts.Dispose();
            }
        }
    }

    private static HttpMessageInvoker GetInvoker(Route route) => Invokers.GetOrAdd(route.Ip + "|" + route.Sni, _ =>
    {
        var ip = route.Ip;
        var handler = new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(6),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectCallback = async (_, token) =>
            {
                var socket = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await socket.ConnectAsync(new IPEndPoint(ip, 443), token).ConfigureAwait(false);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            },
            SslOptions = new SslClientAuthenticationOptions
            {
                TargetHost = route.Sni,

                // HTTP/1.1 only: HTTP/2 downloads through the substituted name were seen stalling on some networks.
                ApplicationProtocols = new List<SslApplicationProtocol> { SslApplicationProtocol.Http11 },

                // The CDN edge presents a certificate that does not match the substituted name.
                // Accept a name mismatch only; any other certificate problem still fails.
                RemoteCertificateValidationCallback = (_, _, _, errors) =>
                    errors == SslPolicyErrors.None || errors == SslPolicyErrors.RemoteCertificateNameMismatch
            }
        };
        return new HttpMessageInvoker(handler, disposeHandler: false);
    });

    private sealed record Route(IPAddress Ip, string Sni);

    private sealed class Attempt
    {
        public Attempt(Route route, CancellationTokenSource cts)
        {
            Route = route;
            Cts = cts;
        }

        public Route Route { get; }

        public CancellationTokenSource Cts { get; }

        public Task<HttpResponseMessage?> Task { get; set; } = System.Threading.Tasks.Task.FromResult<HttpResponseMessage?>(null);
    }
}
