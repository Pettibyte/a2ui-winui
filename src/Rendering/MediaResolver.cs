using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;

namespace A2UI.WinUI.Rendering;

/// <summary>
/// Enforces the Windows embedding application's media policy on resolved URLs.
/// Only images use the bounded HTTP client. Windows handles native playback.
/// </summary>
public sealed class MediaResolver : IDisposable
{
    private readonly Action<A2UILogLevel, string>? _logger;
    private readonly HashSet<string> _hostAllowlist = new(StringComparer.OrdinalIgnoreCase);
    private readonly bool _allowAnyHost;
    private readonly bool _legacyMediaPolicy;
    private readonly HttpClient _http;
    public UrlSecurityPolicy UrlPolicy { get; }
    private bool _disposed;
    /// <summary>Maximum concurrent SVG decodes; further SVG loads queue for a slot for up to <see cref="SvgRenderTimeout"/>.</summary>
    internal const int SvgDecodeConcurrency = 3;
    private static readonly SemaphoreSlim s_svgDecodeSemaphore = new(SvgDecodeConcurrency, SvgDecodeConcurrency);
    private const long DataUrlMaxBytes = 2L * 1024 * 1024;
    /// <summary>Hard cap on remote image bytes. Sized to dwarf realistic UI imagery while still preventing OOM from a hostile/compromised allowlisted host.</summary>
    internal const long RemoteImageMaxBytes = 8L * 1024 * 1024;
    /// <summary>Bound on SVG SetSourceAsync. SVG render time isn't bounded by the byte cap (a 1 MiB path expression can be pathologically expensive), so cap wall time here.</summary>
    internal static readonly TimeSpan SvgRenderTimeout = TimeSpan.FromSeconds(8);

    public MediaResolver(Action<A2UILogLevel, string>? logger = null) : this(default, logger, null) { }

    public MediaResolver(MediaPolicy policy, Action<A2UILogLevel, string>? logger = null)
        : this(policy, logger, null) { }

    public static MediaResolver Create(UrlSecurityPolicy policy, Action<A2UILogLevel, string>? logger = null) =>
        new(policy, logger, null, false);

    internal static MediaResolver Create(UrlSecurityPolicy policy, Action<A2UILogLevel, string>? logger,
        HttpMessageHandler? handler) => new(policy, logger, handler, false);

    // Tests can replace the transport without changing URL authorization.
    internal MediaResolver(Action<A2UILogLevel, string>? logger, HttpMessageHandler? handler)
        : this(default, logger, handler) { }

    internal MediaResolver(MediaPolicy policy, Action<A2UILogLevel, string>? logger, HttpMessageHandler? handler)
        : this(MapPolicy(policy), logger, handler, true)
    {
        _allowAnyHost = policy.AllowAnyHost;
        foreach (var host in policy.AllowedHosts)
        {
            if (_allowAnyHost)
                throw new ArgumentException("Specify exact media hosts or AnyPublicHttps, not both.", nameof(policy));
            if (Uri.CheckHostName(host) == UriHostNameType.Unknown)
                throw new ArgumentException("Each media host must be a host name or IP address.", nameof(policy));
            _hostAllowlist.Add(Uri.CheckHostName(host) == UriHostNameType.IPv6
                ? $"[{IPAddress.Parse(host)}]" : host);
        }
    }

    private MediaResolver(UrlSecurityPolicy policy, Action<A2UILogLevel, string>? logger,
        HttpMessageHandler? handler, bool legacyMediaPolicy)
    {
        UrlPolicy = policy ?? throw new ArgumentNullException(nameof(policy));
        _legacyMediaPolicy = legacyMediaPolicy;
        _logger = logger;
        _http = handler != null
            ? new HttpClient(handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(15) }
            : new HttpClient(BuildSafeHandler(logger), disposeHandler: true) { Timeout = TimeSpan.FromSeconds(15) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("A2UI.WinUI MediaResolver");
    }

    private static UrlSecurityPolicy MapPolicy(MediaPolicy policy) => new LegacyMediaPolicy(policy);

    // Legacy MediaPolicy governed media only. Keep its navigation behavior while
    // exposing the same policy to the new resolution and openUrl paths.
    private sealed class LegacyMediaPolicy : UrlSecurityPolicy
    {
        private readonly UrlSecurityPolicy _media;
        private readonly PermissiveUrlSecurityPolicy _other =
            new(allowRelative: [UrlContext.Navigation]);

        internal LegacyMediaPolicy(MediaPolicy policy)
        {
            _media = policy.AllowAnyHost
                ? new PermissiveUrlSecurityPolicy()
                : new AllowlistUrlSecurityPolicy(media: policy.AllowedHosts);
        }

        public override IReadOnlyCollection<UrlContext> AllowRelative => [UrlContext.Navigation];

        internal void AddMediaHost(string host)
        {
            if (_media is AllowlistUrlSecurityPolicy allowlist) allowlist.AddHost(UrlContext.Media, host);
        }

        public override string? SanitizeUrl(string url, UrlContext context, UrlCheckInfo? info = null) =>
            context == UrlContext.Media ? _media.SanitizeUrl(url, context, info) : _other.SanitizeUrl(url, context, info);
    }

    /// <summary>
    /// Builds a SocketsHttpHandler whose ConnectCallback resolves DNS once and
    /// rejects the connection if any resolved address is private/loopback/
    /// link-local/multicast. Defends against DNS rebinding (TOCTOU between
    /// allowlist hostname check and the actual TCP connect: a hostile DNS
    /// server could otherwise return an internal IP for an allowlisted name).
    /// </summary>
    private static SocketsHttpHandler BuildSafeHandler(Action<A2UILogLevel, string>? logger)
    {
        return new SocketsHttpHandler
        {
            // The ConnectCallback validates IP addresses, but auto-redirect
            // would let an allowlisted host respond with a 30x to a hostname
            // we never validated against the allowlist. Disable redirects
            // entirely — a broken image is preferable to an SSRF window.
            AllowAutoRedirect = false,
            // A proxy would resolve the origin outside the pinned connection.
            UseProxy = false,
            // Limit reuse of an already validated connection.
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            ConnectCallback = async (ctx, ct) =>
            {
                var addresses = await Dns.GetHostAddressesAsync(ctx.DnsEndPoint.Host, ct).ConfigureAwait(false);
                if (addresses.Length == 0)
                    throw new HttpRequestException($"DNS returned no addresses for '{ctx.DnsEndPoint.Host}'");
                // Reject the entire connection if ANY resolved address is
                // unsafe — DNS round-robin must not let a partially-internal
                // record slip through.
                foreach (var ip in addresses)
                {
                    if (!MediaAddressPolicy.IsPublicAddress(ip))
                    {
                        logger?.Invoke(A2UILogLevel.Warning, "[A2UI] Image blocked: MediaAddressNotPublic");
                        throw new HttpRequestException($"Refusing to connect to non-public address {ip} for host '{ctx.DnsEndPoint.Host}'");
                    }
                }
                // Connect to the resolved IP directly so the TCP target matches
                // exactly what we validated (no second DNS lookup downstream).
                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await socket.ConnectAsync(addresses[0], ctx.DnsEndPoint.Port, ct).ConfigureAwait(false);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            },
        };
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        // disposeHandler:true on the production path means HttpClient.Dispose
        // also tears down the SocketsHttpHandler and its connection pool.
        // The test seam path (handler:null overload above) uses
        // disposeHandler:false, so the test owns the handler lifecycle.
        try { _http.Dispose(); } catch (Exception) { _logger?.Invoke(A2UILogLevel.Debug, "[A2UI] MediaResolver dispose"); }
    }

    public void AllowHost(string host)
    {
        if (string.IsNullOrWhiteSpace(host)) return;
        if (UrlPolicy is LegacyMediaPolicy legacy) legacy.AddMediaHost(host);
        else if (UrlPolicy is AllowlistUrlSecurityPolicy allowlist) allowlist.AddHost(UrlContext.Media, host);
        else if (UrlPolicy is not PermissiveUrlSecurityPolicy) _hostAllowlist.Add(host);
        _hostAllowlist.Add(host);
    }

    /// <summary>Checks URL policy only. Image connections also validate DNS answers.</summary>
    public bool IsAllowed(string url) => Rejection(url, image: true, out _, out _) == null;

    private string? Rejection(string url, bool image, out Uri? uri, out string? approved, bool policyApplied = false)
    {
        uri = null;
        approved = null;
        if (string.IsNullOrWhiteSpace(url)) return "MediaUrlInvalid";
        if (_legacyMediaPolicy && Uri.TryCreate(url, UriKind.Absolute, out var original) &&
            original.Scheme == Uri.UriSchemeHttps && !_allowAnyHost && !_hostAllowlist.Contains(original.Host))
            return "MediaHostNotAllowed. Configure MediaPolicy.AllowedHosts for trusted hosts.";
        if (policyApplied)
        {
            approved = UrlPolicy.ApplyBaseline(url, UrlContext.Media);
        }
        else approved = UrlPolicy.Apply(url, UrlContext.Media);
        if (approved == null) return "MediaUrlBlocked";
        if (image && approved.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
            return IsSafeDataImage(approved) ? null : "MediaDataImageRejected";
        if (!Uri.TryCreate(approved, UriKind.Absolute, out uri)) return "MediaUrlInvalid";
        if (uri.Scheme != Uri.UriSchemeHttps) return "MediaSchemeNotAllowed";
        if (!string.IsNullOrEmpty(uri.UserInfo)) return "MediaCredentialsNotAllowed";
        if (_legacyMediaPolicy && !_allowAnyHost && !_hostAllowlist.Contains(uri.Host))
            return "MediaHostNotAllowed. Configure MediaPolicy.AllowedHosts for trusted hosts.";
        if (uri.IsLoopback || (IPAddress.TryParse(uri.Host, out var ip) && !MediaAddressPolicy.IsPublicAddress(ip)))
            return "MediaAddressNotPublic";
        return null;
    }

    private static string MediaType(string header)
    {
        var end = header.IndexOf(';');
        return end < 0 ? header : header[..end];
    }

    private static bool IsSafeDataImage(string url)
    {
        var comma = url.IndexOf(',');
        if (comma < 0) return false;
        var header = url.Substring(5, comma - 5).ToLowerInvariant();
        if (MediaType(header) is not ("image/png" or "image/jpeg" or "image/webp" or "image/svg+xml"))
            return false;
        // SVG data: URLs are commonly transmitted as percent-encoded UTF-8 (utf8 / charset=utf-8) rather than base64.
        // The size cap still applies — measure against the worst-case decoded size of the payload portion.
        bool isBase64 = header.Contains(";base64");
        var encoded = url.Length - comma - 1;
        long decoded = isBase64
            ? ComputeBase64DecodedLength(url, comma + 1, encoded)
            : encoded; // percent-encoded text decodes to at most `encoded` bytes
        return decoded <= DataUrlMaxBytes;
    }

    private static long ComputeBase64DecodedLength(string url, int start, int encodedLen)
    {
        if (encodedLen <= 0) return 0;
        // Strip trailing whitespace and base64 padding for a precise upper bound.
        int padding = 0;
        int end = start + encodedLen - 1;
        while (end >= start && (url[end] == '=' || char.IsWhiteSpace(url[end])))
        {
            if (url[end] == '=') padding++;
            end--;
        }
        long realChars = end - start + 1 + padding;
        return realChars / 4 * 3 - padding;
    }

    public Task<ImageSource?> LoadImageAsync(string url) => LoadImageAsync(url, CancellationToken.None);

    public Task<ImageSource?> LoadImageAsync(string url, CancellationToken cancellationToken) =>
        LoadImageAsync(url, cancellationToken, policyApplied: false);

    internal Task<ImageSource?> LoadResolvedImageAsync(string url, CancellationToken cancellationToken) =>
        LoadImageAsync(url, cancellationToken, policyApplied: true);

    private async Task<ImageSource?> LoadImageAsync(string url, CancellationToken cancellationToken, bool policyApplied)
    {
        if (Rejection(url, image: true, out _, out var approved, policyApplied) is { } reason)
        {
            _logger?.Invoke(A2UILogLevel.Warning, $"[A2UI] Image blocked: {reason}");
            return null;
        }
        url = approved!;
        try
        {
            byte[] bytes;
            bool decodeSvg;
            if (url.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
            {
                if (!TryDecodeDataUrl(url, out bytes, out decodeSvg))
                {
                    _logger?.Invoke(A2UILogLevel.Warning, "[A2UI] data: image decode failed");
                    return null;
                }
                // Only the exact, policy-approved SVG data type may select the SVG decoder.
                if (!decodeSvg && LooksLikeSvg(bytes))
                {
                    _logger?.Invoke(A2UILogLevel.Warning, "[A2UI] Image blocked: MediaDataImageTypeMismatch");
                    return null;
                }
                if (bytes.LongLength > DataUrlMaxBytes)
                {
                    _logger?.Invoke(A2UILogLevel.Warning, $"[A2UI] data: image exceeds cap ({bytes.LongLength} > {DataUrlMaxBytes})");
                    return null;
                }
            }
            else
            {
                // Native image sources must be created on the calling UI thread.
                var fetched = await FetchBoundedAsync(url, cancellationToken);
                if (fetched is null) return null;
                bytes = fetched.Value.Bytes;
                var ct = fetched.Value.ContentType;
                // Keep signature detection for remote images with incorrect server metadata.
                decodeSvg = string.Equals(ct, "image/svg+xml", StringComparison.OrdinalIgnoreCase) || LooksLikeSvg(bytes);
            }

            if (decodeSvg)
                return await SvgFromBytesAsync(bytes, cancellationToken).ConfigureAwait(false);
            return await BitmapFromBytes(bytes).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception)
        {
            _logger?.Invoke(A2UILogLevel.Warning, "[A2UI] Image fetch failed");
            return null;
        }
    }

    private static bool TryDecodeDataUrl(string url, out byte[] bytes, out bool mimeIsSvg)
    {
        bytes = Array.Empty<byte>();
        mimeIsSvg = false;
        var comma = url.IndexOf(',');
        if (comma < 0) return false;
        var header = url.Substring(5, comma - 5);
        mimeIsSvg = MediaType(header).Equals("image/svg+xml", StringComparison.OrdinalIgnoreCase);
        var payload = url.Substring(comma + 1);
        if (header.Contains(";base64", StringComparison.OrdinalIgnoreCase))
        {
            try { bytes = Convert.FromBase64String(payload); }
            catch (FormatException) { return false; }
        }
        else
        {
            // RFC 2397 percent-encoding: SVG data: URLs commonly use this form (smaller than base64 for text).
            try { bytes = System.Text.Encoding.UTF8.GetBytes(Uri.UnescapeDataString(payload)); }
            catch (UriFormatException) { return false; }
        }
        return true;
    }

    private async Task<(byte[] Bytes, string? ContentType)?> FetchBoundedAsync(string url, CancellationToken cancellationToken)
    {
        // ResponseHeadersRead lets us reject by Content-Length before buffering the body.
        using var resp = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            _logger?.Invoke(A2UILogLevel.Warning, (int)resp.StatusCode is >= 300 and < 400
                ? "[A2UI] Image blocked: MediaRedirectRejected"
                : $"[A2UI] Image fetch HTTP {(int)resp.StatusCode}");
            return null;
        }
        var contentLength = resp.Content.Headers.ContentLength;
        if (contentLength is long cl && cl > RemoteImageMaxBytes)
        {
            _logger?.Invoke(A2UILogLevel.Warning, $"[A2UI] MediaResponseTooLarge: Image rejected by Content-Length ({cl} > {RemoteImageMaxBytes})");
            return null;
        }

        // Stream body into a capped buffer. Servers may lie about Content-Length
        // or use chunked encoding without it, so enforce again on the read side.
        using var stream = await resp.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var ms = new MemoryStream(capacity: contentLength is long c ? (int)Math.Min(c, RemoteImageMaxBytes) : 64 * 1024);
        var buffer = new byte[16 * 1024];
        long total = 0;
        while (true)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken).ConfigureAwait(false);
            if (read <= 0) break;
            total += read;
            if (total > RemoteImageMaxBytes)
            {
                _logger?.Invoke(A2UILogLevel.Warning, $"[A2UI] MediaResponseTooLarge: Image stream exceeded cap ({total} > {RemoteImageMaxBytes})");
                return null;
            }
            ms.Write(buffer, 0, read);
        }
        return (ms.ToArray(), resp.Content.Headers.ContentType?.MediaType);
    }

    public Uri? AsUri(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) ? u : null;

    /// <summary>
    /// Windows resolves playback hosts independently. Only literal addresses and
    /// known loopback names can be checked here. Prefer explicit host approval.
    /// </summary>
    public Uri? TryResolveMediaUri(string url) => ResolveMediaUri(url, policyApplied: false);

    internal Uri? TryResolveResolvedMediaUri(string url) => ResolveMediaUri(url, policyApplied: true);

    private Uri? ResolveMediaUri(string url, bool policyApplied)
    {
        var reason = Rejection(url, image: false, out var uri, out _, policyApplied);
        if (reason == null) return uri;
        _logger?.Invoke(A2UILogLevel.Warning, $"[A2UI] Media blocked: {reason}");
        return null;
    }

    private static async Task<BitmapImage> BitmapFromBytes(byte[] bytes)
    {
        var bmp = new BitmapImage();
        using var ms = new InMemoryRandomAccessStream();
        using (var w = new DataWriter(ms))
        {
            w.WriteBytes(bytes);
            await w.StoreAsync();
            await w.FlushAsync();
            w.DetachStream();
        }
        ms.Seek(0);
        await bmp.SetSourceAsync(ms);
        return bmp;
    }

    /// <summary>
    /// Decode SVG bytes through D2D's static SVG 1.1 subset (no scripts, no SMIL, no &lt;foreignObject&gt;,
    /// no external fetches — that's our trust model). Three pieces of defense-in-depth on top:
    ///   - DOCTYPE pre-strip in case D2D's XML parser would resolve external entities (XXE / billion-laughs).
    ///   - Pre-decode budget (<see cref="SvgGeometryBudget"/>) on path data and element count,
    ///     because D2D's parse of pathological input can block the UI thread past the wall-clock
    ///     timeout.
    ///   - Wall-clock timeout because a 1 MiB SVG can hold pathologically expensive geometry.
    /// </summary>
    private async Task<ImageSource?> SvgFromBytesAsync(byte[] bytes, CancellationToken cancellationToken)
    {
        if (!SvgGeometryBudget.TryPrepareSvgForDecode(bytes, out var sanitized, out var rejection))
        {
            _logger?.Invoke(A2UILogLevel.Warning, $"[A2UI] SVG rejected before decode: {rejection}");
            return null;
        }

        bytes = sanitized;

        if (!await s_svgDecodeSemaphore.WaitAsync(SvgRenderTimeout, cancellationToken))
        {
            _logger?.Invoke(A2UILogLevel.Warning, "[A2UI] SVG decode queue saturated");
            return null;
        }

        try
        {
            var svg = new SvgImageSource();
            using var ms = new InMemoryRandomAccessStream();
            using (var w = new DataWriter(ms))
            {
                w.WriteBytes(bytes);
                await w.StoreAsync();
                await w.FlushAsync();
                w.DetachStream();
            }
            ms.Seek(0);

            using var renderTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            renderTimeout.CancelAfter(SvgRenderTimeout);
            SvgImageSourceLoadStatus status;
            try
            {
                status = await svg.SetSourceAsync(ms).AsTask().WaitAsync(renderTimeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                _logger?.Invoke(A2UILogLevel.Warning, "[A2UI] SVG decode timed out");
                return null;
            }
            if (status != SvgImageSourceLoadStatus.Success)
            {
                _logger?.Invoke(A2UILogLevel.Warning, $"[A2UI] SVG decode failed: {status}");
                return null;
            }
            return svg;
        }
        finally
        {
            s_svgDecodeSemaphore.Release();
        }
    }

    /// <summary>Cheap content sniff for SVG bytes after BOM and leading whitespace.</summary>
    internal static bool LooksLikeSvg(byte[] bytes)
    {
        if (bytes == null || bytes.Length == 0) return false;
        int i = 0;
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) i = 3;
        while (i < bytes.Length && (bytes[i] == 0x20 || bytes[i] == 0x09 || bytes[i] == 0x0A || bytes[i] == 0x0D)) i++;
        int max = Math.Min(bytes.Length - i, 256);
        if (max <= 0) return false;
        var head = System.Text.Encoding.UTF8.GetString(bytes, i, max);
        return head.StartsWith("<?xml", StringComparison.Ordinal)
            || head.StartsWith("<svg", StringComparison.OrdinalIgnoreCase)
            || head.StartsWith("<!DOCTYPE", StringComparison.OrdinalIgnoreCase);
    }

}
