using A2UI.WinUI.Hosting;
using A2UI.WinUI.Protocol;
using A2UI.WinUI.Rendering;

namespace A2UI.WinUI.Actions;

// A blocked expression is distinguishable from other argument errors at the surface boundary.
internal sealed class OpenUrlBlockedException(string address)
    : FormatException($"URL blocked: {UrlSecurityPolicy.Redact(address)}");

/// <summary>Evaluate a resolved Basic openUrl argument. The dispatcher owns activation and reporting.</summary>
internal static class OpenUrlFunction
{
    internal static ComponentActionResult Invoke(string address, UrlSecurityPolicy policy,
        UrlCheckInfo info, Uri? linkBase, Func<Uri, bool>? open, CancellationToken cancellation)
    {
        var approved = policy.Apply(address, UrlContext.Navigation, info)
            ?? throw new OpenUrlBlockedException(address);
        if (!TryLink(linkBase, approved, out var link))
            throw new SurfaceFault(FaultCode.ExpressionError, "Invalid openUrl argument.");

        cancellation.ThrowIfCancellationRequested();
        return open?.Invoke(link!) == true
            ? new(ComponentActionStatus.Succeeded)
            : new(ComponentActionStatus.Failed, Reason: DiagnosticReason.EvaluationFailed);
    }

    private static bool TryLink(Uri? baseUri, string address, out Uri? result)
    {
        result = null;
        if (string.IsNullOrWhiteSpace(address) || address.Any(char.IsControl) || address.Contains('\\')) return false;
        if (!Uri.TryCreate(address, UriKind.RelativeOrAbsolute, out var uri)) return false;
        if (!uri.IsAbsoluteUri)
        {
            if (baseUri == null) return false;
            if (!Uri.TryCreate(baseUri, address, out uri)) return false;
        }
        if (uri.IsAbsoluteUri && uri.Scheme is not ("http" or "https" or "mailto" or "tel")) return false;
        if (uri.IsAbsoluteUri && (uri.Scheme is "http" or "https") &&
            (uri.Host.Length == 0 || uri.UserInfo.Length != 0)) return false;
        result = uri;
        return true;
    }
}
