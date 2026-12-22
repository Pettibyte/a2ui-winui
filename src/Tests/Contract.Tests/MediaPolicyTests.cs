using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using A2UI.WinUI.Rendering;
using Xunit;

namespace A2UI.Tests;

public sealed class MediaPolicyTests
{
    [Fact]
    public void ResolverCopiesExactHostsAndKeepsRuntimeApprovalsLocal()
    {
        string[] hosts = ["Images.example", "video.example"];
        using var media = new MediaResolver(new MediaPolicy { AllowedHosts = hosts });
        hosts[0] = "other.example";
        Assert.True(media.IsAllowed("https://images.example/a"));
        Assert.NotNull(media.TryResolveMediaUri("https://video.example/b"));
        Assert.False(media.IsAllowed("https://sub.images.example/a"));
        Assert.False(media.IsAllowed("https://other.example/a"));
        media.AllowHost("other.example");
        Assert.True(media.IsAllowed("https://other.example/a"));
        using var restricted = new MediaResolver();
        Assert.False(restricted.IsAllowed("https://other.example/a"));
    }

    [Theory]
    [InlineData("*.example")]
    [InlineData("https://images.example")]
    [InlineData("images.example:443")]
    [InlineData("")]
    public void InvalidHostFailsAtCreation(string host)
    {
        Assert.Throws<ArgumentException>(() => new MediaResolver(new MediaPolicy { AllowedHosts = [host] }));
    }

    [Fact]
    public void AnyPublicHttpsOnlyRelaxesHostApproval()
    {
        using var media = new MediaResolver(MediaPolicy.AnyPublicHttps);
        Assert.True(media.IsAllowed("https://images.example/a"));
        Assert.NotNull(media.TryResolveMediaUri("https://video.example/b"));
        foreach (var url in new[] { "http://images.example", "https://user@images.example", "https://localhost/",
            "https://127.0.0.1/", "https://10.0.0.1/", "https://[::1]/", "https://[fd00::1]/" })
        {
            Assert.False(media.IsAllowed(url));
            Assert.Null(media.TryResolveMediaUri(url));
        }
        const string inline = "data:image/png;base64,AA==";
        Assert.True(media.IsAllowed(inline));
        Assert.Null(media.TryResolveMediaUri(inline));
        Assert.False(media.IsAllowed("data:image/svg+xml," + new string('x', 2 * 1024 * 1024 + 1)));
    }

    [Theory]
    [InlineData(HttpStatusCode.Found, "MediaRedirectRejected")]
    [InlineData(HttpStatusCode.OK, "MediaResponseTooLarge")]
    public async Task AnyPublicHttpsKeepsImageResponseLimits(HttpStatusCode status, string reason)
    {
        var messages = new List<string>();
        using var handler = new ResponseHandler(status);
        using var media = new MediaResolver(MediaPolicy.AnyPublicHttps, (_, message) => messages.Add(message), handler);
        Assert.Null(await media.LoadImageAsync("https://images.example/a?secret"));
        Assert.Contains(messages, message => message.Contains(reason));
        Assert.DoesNotContain(messages, message => message.Contains("secret"));
    }

    private sealed class ResponseHandler(HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(status);
            response.Content.Headers.ContentLength = MediaResolver.RemoteImageMaxBytes + 1;
            return Task.FromResult(response);
        }
    }
}
