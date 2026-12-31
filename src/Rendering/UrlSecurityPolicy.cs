using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Linq;

namespace A2UI.WinUI.Rendering;

/// <summary>Describes how a renderer uses a URL.</summary>
public enum UrlContext
{
    Media,
    Navigation,
    Embed,
    None,
}

/// <summary>Identifies the catalog value which supplied a URL.</summary>
public sealed record UrlCheckInfo
{
    public string? SurfaceId { get; init; }
    public string? CatalogId { get; init; }
    public string? ComponentType { get; init; }
    public string? ComponentId { get; init; }
    public string? PropertyName { get; init; }
    public string? FunctionName { get; init; }
}

/// <summary>Rewrites a URL after its context and host policy have allowed it.</summary>
public delegate string? UrlRewriteHook(string url, UrlContext context, UrlCheckInfo? info);

/// <summary>
/// Applies the mandatory URL baseline and a host policy. Implementations of
/// <see cref="SanitizeUrl"/> may narrow or rewrite an already baseline-checked URL.
/// </summary>
public abstract class UrlSecurityPolicy
{
    /// <summary>Contexts which opt into relative URLs.</summary>
    public virtual IReadOnlyCollection<UrlContext> AllowRelative => Array.Empty<UrlContext>();

    /// <summary>Additional media types allowed in media data URLs.</summary>
    public virtual IReadOnlyCollection<string> AllowedMediaDataTypes => Array.Empty<string>();

    /// <summary>Host URL classifications keyed by catalog, component, and top-level property.</summary>
    public virtual IReadOnlyDictionary<string, IReadOnlyDictionary<string, IReadOnlyDictionary<string, UrlContext?>>> UrlProperties =>
        UrlPropertyMapSnapshot.Empty;

    /// <summary>Returns the URL to use, or <see langword="null"/> to block it.</summary>
    public abstract string? SanitizeUrl(string url, UrlContext context, UrlCheckInfo? info = null);

    /// <summary>
    /// Runs baseline, policy, and baseline-on-change. Exceptions and invalid
    /// custom policy opt-ins fail closed.
    /// </summary>
    public string? Apply(string? url, UrlContext context, UrlCheckInfo? info = null)
    {
        if (!UrlSecurityPolicyInternals.TryGetValidatedOptIns(
                this, out var dataTypes, out var relative))
        {
            return null;
        }

        if (!UrlSecurityPolicyInternals.TryBaseline(
                url, context, dataTypes, relative, out _))
        {
            return null;
        }

        string? result;
        try
        {
            result = SanitizeUrl(url!, context, info);
        }
        catch
        {
            return null;
        }

        if (result is null)
        {
            return null;
        }

        return string.Equals(result, url, StringComparison.Ordinal)
            ? result
            : UrlSecurityPolicyInternals.TryBaseline(
                result, context, dataTypes, relative, out _)
                ? result
                : null;
    }

    /// <summary>Runs only the mandatory baseline for an already policy-resolved URL.</summary>
    internal string? ApplyBaseline(string? url, UrlContext context)
    {
        if (!UrlSecurityPolicyInternals.TryGetValidatedOptIns(this, out var dataTypes, out var relative))
            return null;
        return UrlSecurityPolicyInternals.TryBaseline(url, context, dataTypes, relative, out _)
            ? url
            : null;
    }

    /// <summary>Returns a log-safe form which omits paths, queries, fragments and payloads.</summary>
    public static string Redact(string url) => UrlSecurityPolicyInternals.Redact(url);
}

/// <summary>A policy which permits every URL allowed by the baseline.</summary>
public sealed class PermissiveUrlSecurityPolicy : UrlSecurityPolicy
{
    private readonly HashSet<string> _dataTypes;
    private readonly HashSet<UrlContext> _relative;
    private readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, IReadOnlyDictionary<string, UrlContext?>>> _urlProperties;

    public PermissiveUrlSecurityPolicy(
        IEnumerable<string>? allowedMediaDataTypes = null,
        IEnumerable<UrlContext>? allowRelative = null)
        : this(allowedMediaDataTypes, allowRelative, null) { }

    public static PermissiveUrlSecurityPolicy WithUrlProperties(
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, IReadOnlyDictionary<string, UrlContext?>>>? urlProperties,
        IEnumerable<string>? allowedMediaDataTypes = null,
        IEnumerable<UrlContext>? allowRelative = null) =>
        new(allowedMediaDataTypes, allowRelative, urlProperties);

    private PermissiveUrlSecurityPolicy(
        IEnumerable<string>? allowedMediaDataTypes,
        IEnumerable<UrlContext>? allowRelative,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, IReadOnlyDictionary<string, UrlContext?>>>? urlProperties)
    {
        UrlSecurityPolicyInternals.ValidateOptIns(
            allowedMediaDataTypes, allowRelative, out _dataTypes, out _relative);
        _urlProperties = UrlPropertyMapSnapshot.Capture(urlProperties);
    }

    public override IReadOnlyDictionary<string, IReadOnlyDictionary<string, IReadOnlyDictionary<string, UrlContext?>>> UrlProperties => _urlProperties;
    public override IReadOnlyCollection<string> AllowedMediaDataTypes => _dataTypes;
    public override IReadOnlyCollection<UrlContext> AllowRelative => _relative;

    public override string? SanitizeUrl(string url, UrlContext context, UrlCheckInfo? info = null)
    {
        return UrlSecurityPolicyInternals.TryBaseline(
                   url, context, _dataTypes, _relative, out _)
            ? url
            : null;
    }
}

internal sealed class HostEntry
{
    internal required string Host { get; init; }
    internal int? Port { get; init; }
    internal bool Wildcard { get; init; }
}

/// <summary>A fail-closed, per-context host allowlist policy.</summary>
public sealed class AllowlistUrlSecurityPolicy : UrlSecurityPolicy
{
    private readonly List<HostEntry> _media;
    private readonly List<HostEntry> _navigation;
    private readonly List<HostEntry> _embed;
    private readonly HashSet<UrlContext> _relative;
    private readonly HashSet<UrlContext> _allowHttp;
    private readonly Dictionary<UrlContext, UrlRewriteHook> _rewrite;
    private readonly HashSet<string> _dataTypes;
    private readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, IReadOnlyDictionary<string, UrlContext?>>> _urlProperties;

    public AllowlistUrlSecurityPolicy(
        IEnumerable<string>? media = null,
        IEnumerable<string>? navigation = null,
        IEnumerable<string>? embed = null,
        IEnumerable<string>? allowedMediaDataTypes = null,
        IEnumerable<UrlContext>? allowRelative = null,
        IEnumerable<UrlContext>? allowHttp = null,
        IReadOnlyDictionary<UrlContext, UrlRewriteHook>? rewrite = null)
        : this(media, navigation, embed, allowedMediaDataTypes, allowRelative, allowHttp, rewrite, null) { }

    public static AllowlistUrlSecurityPolicy WithUrlProperties(
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, IReadOnlyDictionary<string, UrlContext?>>>? urlProperties,
        IEnumerable<string>? media = null,
        IEnumerable<string>? navigation = null,
        IEnumerable<string>? embed = null,
        IEnumerable<string>? allowedMediaDataTypes = null,
        IEnumerable<UrlContext>? allowRelative = null,
        IEnumerable<UrlContext>? allowHttp = null,
        IReadOnlyDictionary<UrlContext, UrlRewriteHook>? rewrite = null) =>
        new(media, navigation, embed, allowedMediaDataTypes, allowRelative, allowHttp, rewrite, urlProperties);

    private AllowlistUrlSecurityPolicy(
        IEnumerable<string>? media,
        IEnumerable<string>? navigation,
        IEnumerable<string>? embed,
        IEnumerable<string>? allowedMediaDataTypes,
        IEnumerable<UrlContext>? allowRelative,
        IEnumerable<UrlContext>? allowHttp,
        IReadOnlyDictionary<UrlContext, UrlRewriteHook>? rewrite,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, IReadOnlyDictionary<string, UrlContext?>>>? urlProperties)
    {
        UrlSecurityPolicyInternals.ValidateOptIns(
            allowedMediaDataTypes, allowRelative, out _dataTypes, out _relative);
        _urlProperties = UrlPropertyMapSnapshot.Capture(urlProperties);
        _media = CompileHosts(media, "media");
        _navigation = CompileHosts(navigation, "navigation");
        _embed = CompileHosts(embed, "embed");

        _allowHttp = new HashSet<UrlContext>();
        if (allowHttp is not null)
        {
            foreach (var context in allowHttp)
            {
                if (context is not (UrlContext.Media or UrlContext.Navigation or UrlContext.Embed))
                {
                    throw new ArgumentException("allowHttp accepts only media, navigation, or embed.", nameof(allowHttp));
                }
                _allowHttp.Add(context);
            }
        }

        _rewrite = new Dictionary<UrlContext, UrlRewriteHook>();
        if (rewrite is not null)
        {
            foreach (var pair in rewrite)
            {
                if (pair.Key is not (UrlContext.Media or UrlContext.Navigation or UrlContext.Embed))
                {
                    throw new ArgumentException("Rewrite contexts must be media, navigation, or embed.", nameof(rewrite));
                }
                if (pair.Value is null)
                {
                    throw new ArgumentException("A rewrite delegate cannot be null.", nameof(rewrite));
                }
                _rewrite.Add(pair.Key, pair.Value);
            }
        }
    }

    public override IReadOnlyDictionary<string, IReadOnlyDictionary<string, IReadOnlyDictionary<string, UrlContext?>>> UrlProperties => _urlProperties;
    public override IReadOnlyCollection<string> AllowedMediaDataTypes => _dataTypes;
    public override IReadOnlyCollection<UrlContext> AllowRelative => _relative;
    public IReadOnlyCollection<UrlContext> AllowHttp => _allowHttp;
    public IReadOnlyDictionary<UrlContext, UrlRewriteHook> Rewrites => _rewrite;

    public override string? SanitizeUrl(string url, UrlContext context, UrlCheckInfo? info = null)
    {
        if (!UrlSecurityPolicyInternals.TryBaseline(
                url, context, _dataTypes, _relative, out var kind))
        {
            return null;
        }

        // Unlike the permissive policy, an allowlist requires an explicit
        // relative-URL opt-in even for media.
        if (kind == UrlSecurityPolicyInternals.UrlKind.Relative && !_relative.Contains(context))
        {
            return null;
        }

        if (kind == UrlSecurityPolicyInternals.UrlKind.Http)
        {
            var isHttp = url.StartsWith("http:", StringComparison.OrdinalIgnoreCase);
            if (isHttp && !_allowHttp.Contains(context))
            {
                return null;
            }

            if (!UrlSecurityPolicyInternals.TryParseHttpUrl(url, out var parsed) ||
                !Matches(HostsFor(context), parsed!))
            {
                return null;
            }
        }

        if (!_rewrite.TryGetValue(context, out var hook))
        {
            return url;
        }

        string? rewritten;
        try
        {
            rewritten = hook(url, context, info);
        }
        catch
        {
            return null;
        }

        if (rewritten is null)
        {
            return null;
        }

        // A rewrite is checked again, but is not checked against the original
        // host list. This permits a proxy host without a second policy pass.
        return string.Equals(rewritten, url, StringComparison.Ordinal) ||
               UrlSecurityPolicyInternals.TryBaseline(
                   rewritten, context, _dataTypes, _relative, out _)
            ? rewritten
            : null;
    }

    internal void AddHost(UrlContext context, string host)
    {
        if (!UrlSecurityPolicyInternals.TryParseHostEntry(host, out var entry) || entry == null)
            throw new ArgumentException("Invalid host entry.", nameof(host));
        var hosts = context switch
        {
            UrlContext.Media => _media,
            UrlContext.Navigation => _navigation,
            UrlContext.Embed => _embed,
            _ => throw new ArgumentOutOfRangeException(nameof(context)),
        };
        hosts.Add(entry);
    }

    private IEnumerable<HostEntry> HostsFor(UrlContext context) => context switch
    {
        UrlContext.Media => _media,
        UrlContext.Navigation => _navigation,
        UrlContext.Embed => _embed,
        _ => Enumerable.Empty<HostEntry>(),
    };

    private static bool Matches(IEnumerable<HostEntry> entries, UrlSecurityPolicyInternals.ParsedHttpUrl url)
    {
        foreach (var entry in entries)
        {
            if (entry.Port is not null && entry.Port.Value != url.EffectivePort)
            {
                continue;
            }

            if (entry.Wildcard)
            {
                if (url.Host.EndsWith("." + entry.Host, StringComparison.Ordinal) &&
                    url.Host.Length > entry.Host.Length + 1)
                {
                    return true;
                }
            }
            else if (string.Equals(entry.Host, url.Host, StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    private static List<HostEntry> CompileHosts(IEnumerable<string>? hosts, string context)
    {
        if (hosts is null)
        {
            return [];
        }

        var result = new List<HostEntry>();
        foreach (var entry in hosts)
        {
            if (!UrlSecurityPolicyInternals.TryParseHostEntry(entry, out var parsed))
            {
                throw new ArgumentException($"Invalid {context} host entry '{entry}'.", nameof(hosts));
            }
            result.Add(parsed!);
        }
        return result;
    }
}

internal static class UrlSecurityPolicyInternals
{
    internal enum UrlKind
    {
        None,
        Http,
        Relative,
        Data,
        Mailto,
        Tel,
    }

    internal sealed class ParsedHttpUrl
    {
        internal required string Scheme { get; init; }
        internal required string Host { get; init; }
        internal int? Port { get; init; }
        internal int EffectivePort { get; init; }
    }

    private const string TokenCharacters = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789!$%&'*+.^_`|~-";
    private static readonly HashSet<string> KnownRedactSchemes = new(StringComparer.Ordinal)
    {
        "javascript", "vbscript", "file", "blob", "ftp", "mailto", "tel",
    };

    internal static void ValidateOptIns(
        IEnumerable<string>? allowedMediaDataTypes,
        IEnumerable<UrlContext>? allowRelative,
        out HashSet<string> dataTypes,
        out HashSet<UrlContext> relative)
    {
        dataTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        relative = new HashSet<UrlContext>();
        if (allowedMediaDataTypes is not null)
        {
            foreach (var mediaType in allowedMediaDataTypes)
            {
                if (mediaType is null || !IsMediaType(mediaType))
                {
                    throw new ArgumentException("Allowed media types must be RFC 9110 type/subtype tokens.", nameof(allowedMediaDataTypes));
                }
                dataTypes.Add(mediaType);
            }
        }

        if (allowRelative is not null)
        {
            foreach (var context in allowRelative)
            {
                if (context is not (UrlContext.Media or UrlContext.Navigation))
                {
                    throw new ArgumentException("allowRelative accepts only media and navigation.", nameof(allowRelative));
                }
                relative.Add(context);
            }
        }
    }

    internal static bool TryGetValidatedOptIns(
        UrlSecurityPolicy policy,
        out HashSet<string> dataTypes,
        out HashSet<UrlContext> relative)
    {
        dataTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        relative = new HashSet<UrlContext>();
        try
        {
            var rawTypes = policy.AllowedMediaDataTypes;
            if (rawTypes is not null)
            {
                foreach (var mediaType in rawTypes)
                {
                    if (mediaType is null || !IsMediaType(mediaType))
                    {
                        return false;
                    }
                    dataTypes.Add(mediaType);
                }
            }

            var rawRelative = policy.AllowRelative;
            if (rawRelative is not null)
            {
                foreach (var context in rawRelative)
                {
                    if (context is not (UrlContext.Media or UrlContext.Navigation))
                    {
                        return false;
                    }
                    relative.Add(context);
                }
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    internal static bool TryBaseline(
        string? url,
        UrlContext context,
        IReadOnlyCollection<string> allowedMediaDataTypes,
        IReadOnlyCollection<UrlContext> allowRelative,
        out UrlKind kind)
    {
        kind = UrlKind.None;
        if (url is null || url.Length == 0 ||
            context is not (UrlContext.Media or UrlContext.Navigation or UrlContext.Embed) ||
            HasUnsafeCharacters(url))
        {
            return false;
        }

        if (!TryGetScheme(url, out var scheme))
        {
            if (url.StartsWith("//", StringComparison.Ordinal))
            {
                return false;
            }
            if (context == UrlContext.Media ||
                (context == UrlContext.Navigation && allowRelative.Contains(UrlContext.Navigation)))
            {
                kind = UrlKind.Relative;
                return true;
            }
            return false;
        }

        switch (scheme)
        {
            case "http":
            case "https":
                if (!TryParseHttpUrl(url, out _))
                {
                    return false;
                }
                kind = UrlKind.Http;
                return true;
            case "data":
                if (context != UrlContext.Media || !IsAllowedDataUrl(url, allowedMediaDataTypes))
                {
                    return false;
                }
                kind = UrlKind.Data;
                return true;
            case "mailto":
                if (context != UrlContext.Navigation) return false;
                kind = UrlKind.Mailto;
                return true;
            case "tel":
                if (context != UrlContext.Navigation) return false;
                kind = UrlKind.Tel;
                return true;
            default:
                return false;
        }
    }

    internal static string Redact(string url)
    {
        if (url is null || !TryGetScheme(url, out var scheme))
        {
            return "relative";
        }

        if (scheme == "data")
        {
            if (HasUnsafeCharacters(url) || !HasDataCommaBeforeFragment(url))
            {
                return "data:";
            }
            var mediaType = DataMediaType(url);
            return mediaType is null ? "data:" : "data:" + mediaType.ToLowerInvariant();
        }

        if (scheme is "http" or "https")
        {
            if (!HasUnsafeCharacters(url) && TryParseHttpUrl(url, out var parsed) && parsed is not null)
            {
                var defaultPort = scheme == "http" ? 80 : 443;
                var port = parsed.Port.HasValue && parsed.Port.Value != defaultPort
                    ? ":" + parsed.Port.Value.ToString(CultureInfo.InvariantCulture)
                    : string.Empty;
                var host = parsed.Host.Contains(":", StringComparison.Ordinal) ? "[" + parsed.Host + "]" : parsed.Host;
                return scheme + "://" + host + port;
            }
            return scheme + ":";
        }

        return KnownRedactSchemes.Contains(scheme) ? scheme + ":" : "other:";
    }

    internal static bool TryParseHttpUrl(string url, out ParsedHttpUrl? parsed)
    {
        parsed = null;
        int prefixLength;
        string scheme;
        if (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            scheme = "https";
            prefixLength = 8;
        }
        else if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            scheme = "http";
            prefixLength = 7;
        }
        else
        {
            return false;
        }

        if (prefixLength >= url.Length)
        {
            return false;
        }

        var authorityEnd = prefixLength;
        while (authorityEnd < url.Length && url[authorityEnd] is not ('/' or '?' or '#'))
        {
            authorityEnd++;
        }
        if (authorityEnd == prefixLength)
        {
            return false;
        }

        var authority = url.Substring(prefixLength, authorityEnd - prefixLength);
        if (authority.IndexOf('@') >= 0)
        {
            return false;
        }

        string host = string.Empty;
        string? portText = null;
        if (authority[0] == '[')
        {
            var close = authority.IndexOf(']');
            if (close < 0)
            {
                return false;
            }
            var literal = authority.Substring(1, close - 1);
            if (literal.Length == 0 || literal.IndexOf('%') >= 0 ||
                !IPAddress.TryParse(literal, out var address) ||
                address.AddressFamily != AddressFamily.InterNetworkV6)
            {
                return false;
            }
            host = FormatIPv6(address);
            var suffix = authority.Substring(close + 1);
            if (suffix.Length != 0)
            {
                if (suffix[0] != ':')
                {
                    return false;
                }
                portText = suffix.Substring(1);
            }
        }
        else
        {
            var colon = authority.IndexOf(':');
            if (colon != authority.LastIndexOf(':'))
            {
                return false;
            }
            var rawHost = colon < 0 ? authority : authority.Substring(0, colon);
            if (colon >= 0)
            {
                portText = authority.Substring(colon + 1);
            }
            if (rawHost.Length == 0 || rawHost.IndexOfAny(['[', ']']) >= 0 ||
                !TryDecodeAsciiHost(rawHost, out host))
            {
                return false;
            }
            var normalizedHost = NormalizeHostname(host);
            if (normalizedHost is null)
            {
                return false;
            }
            host = normalizedHost;
        }

        int? port = null;
        if (portText is not null && !TryParsePort(portText, out port))
        {
            return false;
        }
        var effectivePort = port ?? (scheme == "http" ? 80 : 443);
        parsed = new ParsedHttpUrl
        {
            Scheme = scheme,
            Host = host,
            Port = port,
            EffectivePort = effectivePort,
        };
        return true;
    }

    internal static bool TryParseHostEntry(string? entry, out HostEntry? parsed)
    {
        parsed = null;
        if (entry is null || entry.Length == 0 || entry.Any(c => c > 0x7e || c < 0x21))
        {
            return false;
        }
        if (entry.IndexOfAny(['/', '?', '#', '@', '%', '\\']) >= 0 ||
            entry.StartsWith('.') || entry.EndsWith('.') || entry.Contains(".:", StringComparison.Ordinal))
        {
            return false;
        }

        var wildcard = entry.StartsWith("*.", StringComparison.Ordinal);
        var hostAndPort = wildcard ? entry.Substring(2) : entry;
        if (hostAndPort.Length == 0 || hostAndPort.IndexOf('*') >= 0 ||
            (wildcard && !entry.Substring(2).StartsWith("*.", StringComparison.Ordinal) && entry.IndexOf('*') != 0))
        {
            return false;
        }
        if (!wildcard && entry.IndexOf('*') >= 0)
        {
            return false;
        }

        // Reuse the strict HTTP authority parser, with a path which is not
        // part of the entry. The preliminary character checks above ensure
        // that a URL or path cannot be smuggled into an entry.
        if (!TryParseHttpUrl("https://" + hostAndPort + "/", out var parsedUrl) || parsedUrl is null)
        {
            return false;
        }
        var host = parsedUrl.Host;
        if (wildcard)
        {
            if (host.StartsWith('[') || IsDottedDecimalIPv4(host) ||
                host.Split('.').Length < 2 || IsNumericLabel(host.Split('.')[^1]))
            {
                return false;
            }
        }

        parsed = new HostEntry
        {
            Host = host,
            Port = parsedUrl.Port,
            Wildcard = wildcard,
        };
        return true;
    }

    private static string? NormalizeHostname(string host)
    {
        if (host.Length == 0 || host.Any(c => c > 0x7e || c < 0x21) || HasForbiddenHostCharacter(host))
        {
            return null;
        }
        var name = host.Length > 1 && host.EndsWith(".", StringComparison.Ordinal)
            ? host.Substring(0, host.Length - 1)
            : host;
        if (name.Length == 0)
        {
            return null;
        }
        var labels = name.Split('.');
        if (labels.Any(label => label.Length == 0))
        {
            return null;
        }
        if (IsNumericLabel(labels[^1]) && !IsDottedDecimalIPv4(name))
        {
            return null;
        }
        return name.ToLowerInvariant();
    }

    private static bool HasForbiddenHostCharacter(string host)
    {
        foreach (var c in host)
        {
            if (c <= 0x20 || c == 0x7f || c is '#' or '%' or '/' or ':' or '<' or '>' or '?' or '@' or '[' or '\\' or ']' or '^' or '|')
            {
                return true;
            }
        }
        return false;
    }

    private static bool TryDecodeAsciiHost(string raw, out string decoded)
    {
        decoded = string.Empty;
        if (raw.Length == 0 || raw.Any(c => c > 0x7e || c < 0x21))
        {
            return false;
        }
        var bytes = new List<byte>(raw.Length);
        for (var i = 0; i < raw.Length; i++)
        {
            if (raw[i] != '%')
            {
                bytes.Add((byte)raw[i]);
                continue;
            }
            if (i + 2 >= raw.Length || !TryHex(raw[i + 1], out var high) || !TryHex(raw[i + 2], out var low))
            {
                return false;
            }
            bytes.Add((byte)((high << 4) | low));
            i += 2;
        }
        // Non-ASCII hosts are deliberately rejected rather than IDNA mapped.
        if (bytes.Any(b => b >= 0x80))
        {
            return false;
        }
        decoded = Encoding.ASCII.GetString(bytes.ToArray());
        return true;
    }

    private static bool TryHex(char c, out int value)
    {
        if (c is >= '0' and <= '9') value = c - '0';
        else if (c is >= 'a' and <= 'f') value = c - 'a' + 10;
        else if (c is >= 'A' and <= 'F') value = c - 'A' + 10;
        else
        {
            value = 0;
            return false;
        }
        return true;
    }

    private static bool TryParsePort(string text, out int? port)
    {
        port = null;
        if (text.Length == 0 || text.Length > 5 || text.Any(c => c is < '0' or > '9') ||
            (text.Length > 1 && text[0] == '0'))
        {
            return false;
        }
        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value > 65535)
        {
            return false;
        }
        port = value;
        return true;
    }

    private static bool IsDottedDecimalIPv4(string host)
    {
        var parts = host.Split('.');
        if (parts.Length != 4)
        {
            return false;
        }
        foreach (var part in parts)
        {
            if (part.Length == 0 || part.Length > 3 || part.Any(c => c is < '0' or > '9') ||
                (part.Length > 1 && part[0] == '0') ||
                !int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value > 255)
            {
                return false;
            }
        }
        return true;
    }

    private static bool IsNumericLabel(string label)
    {
        if (label.Length == 0) return false;
        if (label.All(c => c is >= '0' and <= '9')) return true;
        if (label.Length >= 2 && label[0] == '0' && (label[1] is 'x' or 'X'))
        {
            return label.Length == 2 || label.Substring(2).All(c =>
                c is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F');
        }
        return false;
    }

    private static string FormatIPv6(IPAddress address)
    {
        var bytes = address.GetAddressBytes();
        var words = new ushort[8];
        for (var i = 0; i < 8; i++)
        {
            words[i] = (ushort)((bytes[2 * i] << 8) | bytes[2 * i + 1]);
        }

        var bestStart = -1;
        var bestLength = 0;
        for (var i = 0; i < words.Length;)
        {
            if (words[i] != 0)
            {
                i++;
                continue;
            }
            var start = i;
            while (i < words.Length && words[i] == 0) i++;
            var length = i - start;
            if (length >= 2 && length > bestLength)
            {
                bestStart = start;
                bestLength = length;
            }
        }

        if (bestStart < 0)
        {
            return string.Join(':', words.Select(word => word.ToString("x", CultureInfo.InvariantCulture)));
        }
        var left = string.Join(':', words.Take(bestStart).Select(word => word.ToString("x", CultureInfo.InvariantCulture)));
        var right = string.Join(':', words.Skip(bestStart + bestLength).Select(word => word.ToString("x", CultureInfo.InvariantCulture)));
        if (left.Length == 0 && right.Length == 0) return "::";
        if (left.Length == 0) return "::" + right;
        if (right.Length == 0) return left + "::";
        return left + "::" + right;
    }

    private static bool HasUnsafeCharacters(string url)
    {
        foreach (var rune in url.EnumerateRunes())
        {
            if (rune.Value == '\\' || Rune.IsControl(rune) || Rune.IsWhiteSpace(rune) ||
                Rune.GetUnicodeCategory(rune) == UnicodeCategory.Format)
            {
                return true;
            }
        }
        return false;
    }

    private static bool TryGetScheme(string url, out string scheme)
    {
        scheme = string.Empty;
        if (url.Length == 0 || !IsAsciiLetter(url[0])) return false;
        var i = 1;
        while (i < url.Length && (IsAsciiLetter(url[i]) || (url[i] >= '0' && url[i] <= '9') ||
               url[i] is '+' or '-' or '.'))
        {
            i++;
        }
        if (i >= url.Length || url[i] != ':') return false;
        scheme = url.Substring(0, i).ToLowerInvariant();
        return true;
    }

    private static bool IsAsciiLetter(char c) => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z';

    private static bool HasDataCommaBeforeFragment(string url)
    {
        var comma = url.IndexOf(',');
        if (comma < 0) return false;
        var hash = url.IndexOf('#');
        return hash < 0 || comma < hash;
    }

    private static bool IsAllowedDataUrl(string url, IReadOnlyCollection<string> allowedMediaDataTypes)
    {
        if (!HasDataCommaBeforeFragment(url)) return false;
        var mediaType = DataMediaType(url);
        if (mediaType is null) return false;
        mediaType = mediaType.ToLowerInvariant();
        if (allowedMediaDataTypes.Any(type => string.Equals(type, mediaType, StringComparison.OrdinalIgnoreCase))) return true;
        return (mediaType.StartsWith("image/", StringComparison.Ordinal) ||
                mediaType.StartsWith("audio/", StringComparison.Ordinal) ||
                mediaType.StartsWith("video/", StringComparison.Ordinal)) &&
               !string.Equals(mediaType, "image/svg+xml", StringComparison.Ordinal);
    }

    private static string? DataMediaType(string url)
    {
        const int prefixLength = 5; // data:
        var semicolon = url.IndexOf(';', prefixLength);
        var comma = url.IndexOf(',', prefixLength);
        var end = semicolon < 0 ? comma : comma < 0 ? semicolon : Math.Min(semicolon, comma);
        if (end < 0) return null;
        var mediaType = url.Substring(prefixLength, end - prefixLength);
        return IsMediaType(mediaType) ? mediaType : null;
    }

    private static bool IsMediaType(string mediaType)
    {
        var slash = mediaType.IndexOf('/');
        if (slash <= 0 || slash != mediaType.LastIndexOf('/') || slash == mediaType.Length - 1)
        {
            return false;
        }
        return mediaType.Take(slash).Concat(mediaType.Substring(slash + 1)).All(c => TokenCharacters.IndexOf(c) >= 0);
    }
}
