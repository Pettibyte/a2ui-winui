using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using A2UI.WinUI.Rendering;
using Xunit;

namespace A2UI.Tests;

public sealed class UrlSecurityPolicyTests
{
    [Fact]
    public void AdditionalPropertiesAppliesIndependentlyAcrossAllOfBranches()
    {
        var schema = JsonNode.Parse("""
            {"properties":{"options":{"allOf":[
              {"properties":{"src":{"type":"string"}}},
              {"additionalProperties":{"type":"string","x-a2ui-url-context":"media"}}
            ]}}}
            """)!.AsObject();
        var plan = UrlResolutionPlan.Create(schema, new(), "options")!;
        var policy = new AllowlistUrlSecurityPolicy(media: ["allowed.example"]);
        var checks = 0;
        var rejected = new List<string>();
        var result = plan.Apply(new JsonObject
        {
            ["src"] = "https://blocked.example/a",
            ["other"] = "https://allowed.example/b",
        }, (url, context) => { checks++; return policy.Apply(url, context); },
            (_, redacted) => rejected.Add(redacted));
        Assert.Equal(2, checks);
        Assert.Equal("https://blocked.example", Assert.Single(rejected));
        Assert.True(result!.AsObject().ContainsKey("src"));
        Assert.Null(result["src"]);
        Assert.Equal("https://allowed.example/b", (string?)result["other"]);
    }

    [Fact]
    public void PermissiveBaselineMatchesDirectPolicyCases()
    {
        var policy = new PermissiveUrlSecurityPolicy();
        CheckCases(policy,
            ("https://example.org/\U000E0001", UrlContext.Media, null),
            ("https://example.org/\U0001F600", UrlContext.Media, "https://example.org/\U0001F600"),
            ("https://cdn.example.com/a.png", UrlContext.Media, "https://cdn.example.com/a.png"),
            ("http://cdn.example.com/a.png", UrlContext.Media, "http://cdn.example.com/a.png"),
            ("HTTPS://CDN.EXAMPLE.COM/a.png", UrlContext.Media, "HTTPS://CDN.EXAMPLE.COM/a.png"),
            ("https://cdn.example.com:0/a.png", UrlContext.Media, "https://cdn.example.com:0/a.png"),
            ("data:image/png;base64,iVBORw0KGgo=", UrlContext.Media, "data:image/png;base64,iVBORw0KGgo="),
            ("DATA:IMAGE/JPEG;base64,/9j/4AAQ", UrlContext.Media, "DATA:IMAGE/JPEG;base64,/9j/4AAQ"),
            ("data:audio/mpeg;base64,SUQz", UrlContext.Media, "data:audio/mpeg;base64,SUQz"),
            ("data:video/mp4;base64,AAAAIGZ0eXA=", UrlContext.Media, "data:video/mp4;base64,AAAAIGZ0eXA="),
            ("images/a.png", UrlContext.Media, "images/a.png"),
            ("/images/a.png", UrlContext.Media, "/images/a.png"),
            ("../images/a.png?v=2", UrlContext.Media, "../images/a.png?v=2"),
            ("data:image/svg+xml;base64,PHN2Zz4=", UrlContext.Media, null),
            ("data:image/svg+xml;charset=utf-8,PHN2Zz4=", UrlContext.Media, null),
            ("data:image/svg+xml,%3Csvg%3E%3C/svg%3E", UrlContext.Media, null),
            ("DATA:IMAGE/SVG+XML;base64,PHN2Zz4=", UrlContext.Media, null),
            ("data:image/png", UrlContext.Media, null),
            ("data:image/png;base64", UrlContext.Media, null),
            ("data:image/png;charset=utf-8#frag,x", UrlContext.Media, null),
            ("data:image/png#foo,x", UrlContext.Media, null),
            ("data:image/a/b,x", UrlContext.Media, null),
            ("data:text/html,%3Cscript%3Ealert(1)%3C/script%3E", UrlContext.Media, null),
            ("data:,hello", UrlContext.Media, null),
            ("data:application/octet-stream;base64,AAAA", UrlContext.Media, null));
    }

    [Fact]
    public void BaselineRejectsSchemesUnsafeCharactersAndAmbiguousAuthorities()
    {
        var policy = new PermissiveUrlSecurityPolicy();
        CheckCases(policy,
            ("javascript:alert(1)", UrlContext.Media, null),
            ("javascript:alert(1)", UrlContext.Navigation, null),
            ("javascript:alert(1)", UrlContext.Embed, null),
            ("JaVaScRiPt:alert(1)", UrlContext.Navigation, null),
            ("vbscript:msgbox(1)", UrlContext.Navigation, null),
            ("file:///etc/passwd", UrlContext.Media, null),
            ("blob:https://example.com/0b6e2f5c", UrlContext.Media, null),
            ("ftp://files.example.com/a.png", UrlContext.Media, null),
            ("intent://scan/#Intent;scheme=zxing;end", UrlContext.Navigation, null),
            ("https://example.com:8080\u00a0/a.png", UrlContext.Media, null),
            ("\u00a0https://cdn.example.com/a.png", UrlContext.Media, null),
            ("\ufeffhttps://cdn.example.com/a.png", UrlContext.Media, null),
            ("\ufeffjavascript:alert(1)", UrlContext.Media, null),
            ("\u0085https://cdn.example.com/a.png", UrlContext.Media, null),
            ("https://cdn.example.com/a.png\u009f", UrlContext.Media, null),
            (" javascript:alert(1)", UrlContext.Media, null),
            ("\u0001javascript:alert(1)", UrlContext.Media, null),
            ("\u0001https://cdn.example.com/a.png", UrlContext.Media, null),
            ("java\tscript:alert(1)", UrlContext.Media, null),
            ("java\nscript:alert(1)", UrlContext.Media, null),
            ("ht\ttps://evil.example/", UrlContext.Media, null),
            (" https://cdn.example.com/a.png", UrlContext.Media, null),
            ("https://cdn.example.com/a.png\n", UrlContext.Media, null),
            ("https://cdn.example.com/a b.png", UrlContext.Media, null),
            ("https://cdn.example.com/a.png\u007f", UrlContext.Media, null),
            ("https://cdn.example.com/a\u200b.png", UrlContext.Media, null),
            ("https://cdn.example.com/\u202ea.png", UrlContext.Media, null),
            ("", UrlContext.Media, null),
            ("https:evil.example/a.png", UrlContext.Media, null),
            ("https:/evil.example/a.png", UrlContext.Media, null),
            ("http:evil.example", UrlContext.Navigation, null),
            ("https:evil.example", UrlContext.Embed, null),
            ("https:///evil.example/a.png", UrlContext.Media, null),
            ("https:\\\\evil.example/a.png", UrlContext.Media, null),
            ("https://cdn.example.com\\@evil.example/a.png", UrlContext.Media, null),
            ("/\\evil.example/a.png", UrlContext.Media, null),
            ("\\\\evil.example\\a.png", UrlContext.Media, null),
            ("//evil.example/a.png", UrlContext.Media, null),
            ("//evil.example/page", UrlContext.Navigation, null),
            ("https://user@example.com:8443/a?b#c", UrlContext.Navigation, null),
            ("https://user:secret@10.0.0.255:8080/page", UrlContext.Navigation, null),
            ("https://good.example@evil.example/a.png", UrlContext.Media, null));
    }

    [Fact]
    public void BaselineRejectsMalformedHostsPortsAndNumericHosts()
    {
        var policy = new PermissiveUrlSecurityPolicy();
        CheckCases(policy,
            ("https://cdn.example.com:0443/a.png", UrlContext.Media, null),
            ("https://cdn.example.com:/a.png", UrlContext.Media, null),
            ("https://ex<ample.com/a.png", UrlContext.Media, null),
            ("https://ex|ample.com/a.png", UrlContext.Media, null),
            ("https://ex%ZZample.com/a.png", UrlContext.Media, null),
            ("https://[:::1]/a.png", UrlContext.Media, null),
            ("https://cdn.example.com:65536/a.png", UrlContext.Media, null),
            ("https://[fe80::1%25eth0]/a.png", UrlContext.Media, null),
            ("https://%5B::1%5D/a.png", UrlContext.Media, null),
            ("https://cdn.example.com%2F.evil.example/a.png", UrlContext.Media, null),
            ("https://example%00.com/a.png", UrlContext.Media, null),
            ("https://.example.com/a.png", UrlContext.Media, null),
            ("https://a..b.example.com/a.png", UrlContext.Media, null),
            ("https://example.com../a.png", UrlContext.Media, null),
            ("https://cdn.example.com%40evil.example/a.png", UrlContext.Media, null),
            ("https://evil.example%23.cdn.example.com/a.png", UrlContext.Media, null),
            ("https://evil.example%3F.cdn.example.com/a.png", UrlContext.Media, null),
            ("https://a%3Ab.example.com/a.png", UrlContext.Media, null),
            ("https://a%25b.example.com/a.png", UrlContext.Media, null),
            ("https://a%5Cb.example.com/a.png", UrlContext.Media, null),
            ("https://ex>ample.com/a.png", UrlContext.Media, null),
            ("https://ex^ample.com/a.png", UrlContext.Media, null),
            ("https://127.0.0.1/a.png", UrlContext.Media, "https://127.0.0.1/a.png"),
            ("https://10.0.0.255:8080/page", UrlContext.Navigation, "https://10.0.0.255:8080/page"),
            ("https://127.1/a.png", UrlContext.Media, null),
            ("https://0x7f.0.0.1/a.png", UrlContext.Media, null),
            ("https://0177.0.0.1/a.png", UrlContext.Media, null),
            ("https://08.0.0.1/a.png", UrlContext.Media, null),
            ("https://2130706433/a.png", UrlContext.Media, null),
            ("https://256.0.0.1/a.png", UrlContext.Media, null),
            ("https://1.2.3.4.5/a.png", UrlContext.Media, null),
            ("https://foo.0x10/a.png", UrlContext.Media, null),
            ("https://foo.0X10/a.png", UrlContext.Media, null),
            ("https://example.123/page", UrlContext.Navigation, null),
            ("https://127.1./a.png", UrlContext.Media, null),
            ("https://127.0.0.1./a.png", UrlContext.Media, "https://127.0.0.1./a.png"),
            ("https://127%2E1/a.png", UrlContext.Media, null),
            ("https://%31%32%37.1/a.png", UrlContext.Media, null),
            ("https://0x/a.png", UrlContext.Media, null),
            ("https://1.2.3.04/a.png", UrlContext.Media, null),
            ("https://good.example@127.1:443/a.png", UrlContext.Media, null),
            ("https://u@x:p@127.1/a.png", UrlContext.Media, null),
            ("https://u@x:p@fa%C3%9F.de/a.png", UrlContext.Media, null),
            ("https://a.1b/a.png", UrlContext.Media, "https://a.1b/a.png"),
            ("https://fa\u00df.de/a.png", UrlContext.Media, null),
            ("https://b%C3%BCcher.example/page", UrlContext.Navigation, null),
            ("https://\uff11\uff12\uff17.\uff11/a.png", UrlContext.Media, null),
            ("https://127\uff0e1/a.png", UrlContext.Media, null),
            ("https://127\u30021/a.png", UrlContext.Media, null),
            ("https://127.1\u00ad/a.png", UrlContext.Media, null));
    }

    [Fact]
    public void ContextsAndBaselineOptInsMatchDirectPolicyCases()
    {
        CheckCases(new PermissiveUrlSecurityPolicy(),
            ("./a:b.png", UrlContext.Media, "./a:b.png"),
            ("a:b", UrlContext.Media, null),
            ("https://example.com/page", UrlContext.Navigation, "https://example.com/page"),
            ("mailto:help@example.com", UrlContext.Navigation, "mailto:help@example.com"),
            ("MAILTO:help@example.com", UrlContext.Navigation, "MAILTO:help@example.com"),
            ("tel:+1-555-0100", UrlContext.Navigation, "tel:+1-555-0100"),
            ("/help", UrlContext.Navigation, null),
            ("data:image/png;base64,iVBORw0KGgo=", UrlContext.Navigation, null),
            ("mailto:help@example.com", UrlContext.Media, null),
            ("tel:+1-555-0100", UrlContext.Media, null),
            ("tel:+1-555-0100", UrlContext.Embed, null),
            ("https://apps.example.com/app", UrlContext.Embed, "https://apps.example.com/app"),
            ("/embedded/app", UrlContext.Embed, null),
            ("data:text/html,%3Ch1%3Ehi%3C/h1%3E", UrlContext.Embed, null),
            ("data:image/png;base64,iVBORw0KGgo=", UrlContext.Embed, null),
            ("mailto:help@example.com", UrlContext.Embed, null));

        CheckCases(new PermissiveUrlSecurityPolicy(
                allowedMediaDataTypes: ["IMAGE/SVG+XML", "application/pdf"]),
            ("data:image/svg+xml;base64,PHN2Zz4=", UrlContext.Media, "data:image/svg+xml;base64,PHN2Zz4="),
            ("data:application/pdf;base64,JVBERi0=", UrlContext.Media, "data:application/pdf;base64,JVBERi0="),
            ("data:image/svg+xml;base64,PHN2Zz4=", UrlContext.Navigation, null),
            ("data:image/svg+xml;base64,PHN2Zz4=", UrlContext.Embed, null));
        CheckCases(new PermissiveUrlSecurityPolicy(allowRelative: [UrlContext.Navigation]),
            ("/help", UrlContext.Navigation, "/help"),
            ("/embed", UrlContext.Embed, null));
        CheckCases(new AllowlistUrlSecurityPolicy(
                media: ["cdn.example.com"], allowedMediaDataTypes: ["image/svg+xml"]),
            ("data:image/svg+xml;charset=utf-8,PHN2Zz4=", UrlContext.Media, "data:image/svg+xml;charset=utf-8,PHN2Zz4="),
            ("https://cdn.example.com/a.png", UrlContext.Media, "https://cdn.example.com/a.png"),
            ("https://evil.example/a.png", UrlContext.Media, null));
        CheckCases(new AllowlistUrlSecurityPolicy(
                media: ["cdn.example.com"], navigation: ["docs.example.com"],
                allowRelative: [UrlContext.Navigation]),
            ("/help", UrlContext.Navigation, "/help"),
            ("/images/logo.png", UrlContext.Media, null),
            ("/frame", UrlContext.Embed, null));
    }

    [Fact]
    public void AllowlistMatchesExactWildcardIpAndPortEntries()
    {
        CheckCases(new AllowlistUrlSecurityPolicy(media: ["cdn.example.com"]),
            ("https://cdn.example.com/a.png", UrlContext.Media, "https://cdn.example.com/a.png"),
            ("https://CDN.Example.COM/a.png", UrlContext.Media, "https://CDN.Example.COM/a.png"),
            ("https://cdn.example.com./a.png", UrlContext.Media, "https://cdn.example.com./a.png"),
            ("https://cdn.example.com:8443/a.png", UrlContext.Media, "https://cdn.example.com:8443/a.png"),
            ("https://evil.example/a.png", UrlContext.Media, null),
            ("https://cdn.example.com.evil.example/a.png", UrlContext.Media, null),
            ("https://img.cdn.example.com/a.png", UrlContext.Media, null),
            ("https://cdn.example.com@evil.example/a.png", UrlContext.Media, null),
            ("https://cdn.example.com:443@evil.example/a.png", UrlContext.Media, null),
            ("https://evil.example#@cdn.example.com/a.png", UrlContext.Media, null),
            ("https://evil.example?@cdn.example.com/a.png", UrlContext.Media, null),
            ("https://any.example.org/page", UrlContext.Navigation, null),
            ("https://any.example.org/app", UrlContext.Embed, null));

        CheckCases(new AllowlistUrlSecurityPolicy(media: ["fass.de", "xn--fa-hia.de", "[::1]", "127.0.0.1"]),
            ("https://fass.de/a.png", UrlContext.Media, "https://fass.de/a.png"),
            ("https://xn--fa-hia.de/a.png", UrlContext.Media, "https://xn--fa-hia.de/a.png"),
            ("https://fa\u00df.de/a.png", UrlContext.Media, null),
            ("https://FA\u00df.de/a.png", UrlContext.Media, null),
            ("https://fass%2Ede/a.png", UrlContext.Media, "https://fass%2Ede/a.png"),
            ("https://127.0.0.1/a.png", UrlContext.Media, "https://127.0.0.1/a.png"),
            ("https://[::1]/a.png", UrlContext.Media, "https://[::1]/a.png"),
            ("https://[0:0::1]/a.png", UrlContext.Media, "https://[0:0::1]/a.png"),
            ("https://[::2]/a.png", UrlContext.Media, null));

        CheckCases(new AllowlistUrlSecurityPolicy(media: ["*.example.com"]),
            ("https://a.example.com/x.png", UrlContext.Media, "https://a.example.com/x.png"),
            ("https://a.b.example.com/x.png", UrlContext.Media, "https://a.b.example.com/x.png"),
            ("https://A.EXAMPLE.COM/x.png", UrlContext.Media, "https://A.EXAMPLE.COM/x.png"),
            ("https://example.com/x.png", UrlContext.Media, null),
            ("https://evil-example.com/x.png", UrlContext.Media, null),
            ("https://aexample.com/x.png", UrlContext.Media, null),
            ("https://example.com.evil.com/x.png", UrlContext.Media, null),
            ("https://evil.example%23.example.com/x.png", UrlContext.Media, null),
            ("https://evil.example%40a.example.com/x.png", UrlContext.Media, null));
    }

    [Fact]
    public void AllowlistPortsHttpRelativeAndFailClosedRulesMatch()
    {
        CheckCases(new AllowlistUrlSecurityPolicy(
                media: ["localhost:8080", "cdn.example.com", "secure.example.com:443"],
                allowHttp: [UrlContext.Media]),
            ("http://localhost:8080/a.png", UrlContext.Media, "http://localhost:8080/a.png"),
            ("http://LOCALHOST:8080/a.png", UrlContext.Media, "http://LOCALHOST:8080/a.png"),
            ("http://localhost:9090/a.png", UrlContext.Media, null),
            ("http://localhost/a.png", UrlContext.Media, null),
            ("https://cdn.example.com:444/a.png", UrlContext.Media, "https://cdn.example.com:444/a.png"),
            ("https://secure.example.com/a.png", UrlContext.Media, "https://secure.example.com/a.png"),
            ("https://secure.example.com:443/a.png", UrlContext.Media, "https://secure.example.com:443/a.png"),
            ("http://secure.example.com/a.png", UrlContext.Media, null),
            ("https://secure.example.com:8443/a.png", UrlContext.Media, null));

        CheckCases(new AllowlistUrlSecurityPolicy(
                media: ["CDN.Example.com", "*.example.org:8443", "[::1]:8443", "127.0.0.1:8080"]),
            ("https://cdn.example.com/a.png", UrlContext.Media, "https://cdn.example.com/a.png"),
            ("https://a.example.org:8443/a.png", UrlContext.Media, "https://a.example.org:8443/a.png"),
            ("https://a.example.org/a.png", UrlContext.Media, null),
            ("https://example.org:8443/a.png", UrlContext.Media, null),
            ("https://[::1]:8443/a.png", UrlContext.Media, "https://[::1]:8443/a.png"),
            ("https://[0:0::1]:8443/a.png", UrlContext.Media, "https://[0:0::1]:8443/a.png"),
            ("https://[::1]/a.png", UrlContext.Media, null),
            ("https://127.0.0.1:8080/a.png", UrlContext.Media, "https://127.0.0.1:8080/a.png"),
            ("https://127.0.0.1/a.png", UrlContext.Media, null));

        CheckCases(new AllowlistUrlSecurityPolicy(
                media: ["cdn.example.com"], navigation: ["example.com"], embed: ["apps.example.com"],
                allowHttp: [UrlContext.Navigation]),
            ("https://cdn.example.com/a.png", UrlContext.Media, "https://cdn.example.com/a.png"),
            ("http://cdn.example.com/a.png", UrlContext.Media, null),
            ("http://example.com/page", UrlContext.Navigation, "http://example.com/page"),
            ("http://evil.example/page", UrlContext.Navigation, null),
            ("http://apps.example.com/app", UrlContext.Embed, null),
            ("https://apps.example.com/app", UrlContext.Embed, "https://apps.example.com/app"));

        CheckCases(new AllowlistUrlSecurityPolicy(media: ["cdn.example.com"], navigation: ["example.com"]),
            ("images/a.png", UrlContext.Media, null),
            ("/help", UrlContext.Navigation, null));
        CheckCases(new AllowlistUrlSecurityPolicy(media: ["cdn.example.com"], navigation: ["example.com"],
                allowRelative: [UrlContext.Media]),
            ("images/a.png", UrlContext.Media, "images/a.png"),
            ("/help", UrlContext.Navigation, null));
        CheckCases(new AllowlistUrlSecurityPolicy(embed: ["apps.example.com"]),
            ("images/a.png", UrlContext.Media, null),
            ("/help", UrlContext.Navigation, null),
            ("/embedded/app", UrlContext.Embed, null));
        CheckCases(new AllowlistUrlSecurityPolicy(embed: []),
            ("https://apps.example.com/app", UrlContext.Embed, null),
            ("https://apps.example.com/page", UrlContext.Navigation, null));
    }

    [Fact]
    public void AllowlistHostlessSchemesBaselineAndIpv6IsolationMatch()
    {
        CheckCases(new AllowlistUrlSecurityPolicy(media: ["127.0.0.1"], navigation: ["[::ffff:7f00:1]"]),
            ("https://[::ffff:127.0.0.1]/a.png", UrlContext.Media, null),
            ("https://[::ffff:127.0.0.1]/page", UrlContext.Navigation, "https://[::ffff:127.0.0.1]/page"));
        CheckCases(new AllowlistUrlSecurityPolicy(media: ["cdn.example.com"], navigation: ["*.example.com"]),
            ("data:image/png;base64,iVBORw0KGgo=", UrlContext.Media, "data:image/png;base64,iVBORw0KGgo="),
            ("mailto:help@example.org", UrlContext.Navigation, "mailto:help@example.org"),
            ("tel:+15550100", UrlContext.Navigation, "tel:+15550100"),
            ("https://shop.example.com/p/1", UrlContext.Navigation, "https://shop.example.com/p/1"),
            ("https://evil.example/p/1", UrlContext.Navigation, null));
        CheckCases(new AllowlistUrlSecurityPolicy(media: ["cdn.example.com"], navigation: ["example.com"]),
            ("javascript:alert(1)", UrlContext.Navigation, null),
            ("https:example.com", UrlContext.Navigation, null),
            ("https://cdn.example.com\\a.png", UrlContext.Media, null),
            ("data:image/svg+xml;base64,PHN2Zz4=", UrlContext.Media, null));
    }

    [Fact]
    public void RewriteRunsOnlyAfterAllowAndIsBaselineChecked()
    {
        var prefix = "https://proxy.example.com/?u=";
        var policy = new AllowlistUrlSecurityPolicy(
            media: ["cdn.example.com"], navigation: ["example.com"], allowRelative: [UrlContext.Media],
            rewrite: new Dictionary<UrlContext, UrlRewriteHook>
            {
                [UrlContext.Media] = (url, _, _) => url.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                    ? prefix + EncodeURIComponent(url)
                    : url,
            });
        CheckCases(policy,
            ("https://cdn.example.com/a.png?w=10", UrlContext.Media, prefix + "https%3A%2F%2Fcdn.example.com%2Fa.png%3Fw%3D10"),
            ("https://cdn.example.com/a(1)'!~*.png?x=1&y=2#h", UrlContext.Media, prefix + "https%3A%2F%2Fcdn.example.com%2Fa(1)'!~*.png%3Fx%3D1%26y%3D2%23h"),
            ("https://cdn.example.com/a%20b.png", UrlContext.Media, prefix + "https%3A%2F%2Fcdn.example.com%2Fa%2520b.png"),
            ("https://evil.example/a.png", UrlContext.Media, null),
            ("data:image/png;base64,iVBORw0KGgo=", UrlContext.Media, "data:image/png;base64,iVBORw0KGgo="),
            ("images/a.png", UrlContext.Media, "images/a.png"),
            ("https://example.com/page", UrlContext.Navigation, "https://example.com/page"));

        var relative = new AllowlistUrlSecurityPolicy(
            media: ["cdn.example.com"], navigation: ["example.com"], embed: ["apps.example.com"],
            allowRelative: [UrlContext.Media, UrlContext.Navigation],
            rewrite: new Dictionary<UrlContext, UrlRewriteHook>
            {
                [UrlContext.Media] = (url, _, _) => "/proxy?u=" + EncodeURIComponent(url),
                [UrlContext.Navigation] = (url, _, _) => "/proxy?u=" + EncodeURIComponent(url),
                [UrlContext.Embed] = (url, _, _) => "/proxy?u=" + EncodeURIComponent(url),
            });
        CheckCases(relative,
            ("https://cdn.example.com/a.png", UrlContext.Media, "/proxy?u=https%3A%2F%2Fcdn.example.com%2Fa.png"),
            ("https://example.com/page", UrlContext.Navigation, "/proxy?u=https%3A%2F%2Fexample.com%2Fpage"),
            ("https://apps.example.com/app", UrlContext.Embed, null));

        var noRelativeOptIn = new AllowlistUrlSecurityPolicy(
            media: ["cdn.example.com"], navigation: ["example.com"], embed: ["apps.example.com"],
            rewrite: new Dictionary<UrlContext, UrlRewriteHook>
            {
                [UrlContext.Media] = (url, _, _) => "/proxy?u=" + EncodeURIComponent(url),
                [UrlContext.Navigation] = (url, _, _) => "/proxy?u=" + EncodeURIComponent(url),
                [UrlContext.Embed] = (url, _, _) => "/proxy?u=" + EncodeURIComponent(url),
            });
        CheckCases(noRelativeOptIn,
            ("https://cdn.example.com/a.png", UrlContext.Media, "/proxy?u=https%3A%2F%2Fcdn.example.com%2Fa.png"),
            ("https://example.com/page", UrlContext.Navigation, null),
            ("https://apps.example.com/app", UrlContext.Embed, null));

        var unsafeRewrite = new AllowlistUrlSecurityPolicy(
            media: ["cdn.example.com"],
            rewrite: new Dictionary<UrlContext, UrlRewriteHook>
            {
                [UrlContext.Media] = (_, _, _) => "javascript:alert(",
            });
        CheckCases(unsafeRewrite, ("https://cdn.example.com/a.png", UrlContext.Media, null));
        var noHosts = new AllowlistUrlSecurityPolicy(
            rewrite: new Dictionary<UrlContext, UrlRewriteHook>
            {
                [UrlContext.Media] = (url, _, _) => "https://proxy.example.com/?u=" + EncodeURIComponent(url),
            });
        CheckCases(noHosts,
            ("https://any.example.org/a.png", UrlContext.Media, null),
            ("javascript:alert(1)", UrlContext.Media, null));
    }

    [Theory]
    [InlineData("cdn.example.com", true)]
    [InlineData("CDN.Example.com", true)]
    [InlineData("*.example.com", true)]
    [InlineData("*.example.com:8080", true)]
    [InlineData("localhost:8080", true)]
    [InlineData("example.com:443", true)]
    [InlineData("example.com:0", true)]
    [InlineData("127.0.0.1", true)]
    [InlineData("[::1]", true)]
    [InlineData("[::1]:8443", true)]
    [InlineData("", false)]
    [InlineData("https://cdn.example.com", false)]
    [InlineData("a/b", false)]
    [InlineData("*", false)]
    [InlineData("*.com", false)]
    [InlineData("*.*.example.com", false)]
    [InlineData("cdn.example.com.", false)]
    [InlineData("a@b", false)]
    [InlineData(".example.com", false)]
    [InlineData("*.[::1]", false)]
    [InlineData("*.10.0.0.1", false)]
    [InlineData("127.1", false)]
    [InlineData("*.0x10", false)]
    [InlineData("fa\u00df.de", false)]
    [InlineData("fa%C3%9F.de", false)]
    [InlineData("ex%61mple.com", false)]
    [InlineData("example.com:65536", false)]
    [InlineData("example.com:0080", false)]
    [InlineData("example.com:", false)]
    [InlineData("example.com:+80", false)]
    [InlineData("example.com:-1", false)]
    [InlineData("::1", false)]
    [InlineData("[v1.x]", false)]
    [InlineData("[::%31]", false)]
    public void HostEntryValidationMatchesYaml(string entry, bool valid)
    {
        if (valid)
        {
            _ = new AllowlistUrlSecurityPolicy(media: [entry]);
        }
        else
        {
            Assert.Throws<ArgumentException>(() => new AllowlistUrlSecurityPolicy(media: [entry]));
        }
    }

    [Theory]
    [InlineData("https://cdn.example.com/a.png?token=SECRET#frag", "https://cdn.example.com")]
    [InlineData("https://user:SECRET@cdn.example.com:8443/x", "https:")]
    [InlineData("https://cdn.example.com:443/x", "https://cdn.example.com")]
    [InlineData("https://cdn.example.com:80/x", "https://cdn.example.com:80")]
    [InlineData("https://example.com:0/a", "https://example.com:0")]
    [InlineData("http://cdn.example.com:80/x", "http://cdn.example.com")]
    [InlineData("http://cdn.example.com:443/x", "http://cdn.example.com:443")]
    [InlineData("https://[::ffff:127.0.0.1]/a.png?secret=1", "https://[::ffff:7f00:1]")]
    [InlineData("https://CDN.Example.COM/x", "https://cdn.example.com")]
    [InlineData("https://example.com./x", "https://example.com")]
    [InlineData("HTTPS://CDN.Example.COM/x", "https://cdn.example.com")]
    [InlineData("https://cdn.example.com:SECRET/x", "https:")]
    [InlineData("https://fass%2Ede/x", "https://fass.de")]
    [InlineData("http://[0:0::1]:8080/x", "http://[::1]:8080")]
    [InlineData("http://127.1/x", "http:")]
    [InlineData("https://fa\u00df.de/x", "https:")]
    [InlineData("https://exa\tmple.com/x", "https:")]
    [InlineData("https://cdn.example.com/a\tb", "https:")]
    [InlineData("https://cdn.example.com:/x", "https:")]
    [InlineData("https://cdn.example.com:0443/x", "https:")]
    [InlineData("https://cdn.example.com:65536/x", "https:")]
    [InlineData("https:evil.example/SECRET", "https:")]
    [InlineData("data:image/png;base64,SECRET", "data:image/png")]
    [InlineData("DATA:IMAGE/PNG;base64,SECRET", "data:image/png")]
    [InlineData("data:image/png;charset=SECRET,x", "data:image/png")]
    [InlineData("data:image/svg+xml#SECRET,x", "data:")]
    [InlineData("data:image/png;base64,a\nb", "data:")]
    [InlineData("data:,SECRET", "data:")]
    [InlineData("data:SECRET", "data:")]
    [InlineData("javascript:alert('SECRET')", "javascript:")]
    [InlineData("JaVaScRiPt:alert(1)", "javascript:")]
    [InlineData("mailto:SECRET@example.com", "mailto:")]
    [InlineData("tel:+1555SECRET", "tel:")]
    [InlineData("FILE:///etc/SECRET", "file:")]
    [InlineData("blob:https://cdn.example.com/SECRET", "blob:")]
    [InlineData("ftp://files.example.com/SECRET", "ftp:")]
    [InlineData("vbscript:msgbox(SECRET)", "vbscript:")]
    [InlineData("intent://SECRET/#Intent;scheme=zxing;end", "other:")]
    [InlineData("sk-live-SECRET:rest", "other:")]
    [InlineData("/path?x=SECRET", "relative")]
    [InlineData("//evil.example/SECRET", "relative")]
    [InlineData(" https://evil.example/SECRET", "relative")]
    [InlineData("", "relative")]
    public void RedactionMatchesYaml(string url, string expected) => Assert.Equal(expected, UrlSecurityPolicy.Redact(url));

    [Fact]
    public void ApplyFailsClosedForCustomPoliciesAndValidatesOptIns()
    {
        Assert.Null(new ThrowingPolicy().Apply("https://example.com/", UrlContext.Navigation));
        Assert.Throws<ArgumentException>(() => new PermissiveUrlSecurityPolicy(
            allowedMediaDataTypes: ["not-a-media-type"]));
        Assert.Throws<ArgumentException>(() => new PermissiveUrlSecurityPolicy(allowRelative: [UrlContext.Embed]));
        Assert.Throws<ArgumentException>(() => new AllowlistUrlSecurityPolicy(allowHttp: [UrlContext.None]));
    }

    private static void CheckCases(UrlSecurityPolicy policy, params (string Url, UrlContext Context, string? Expected)[] cases)
    {
        foreach (var item in cases)
        {
            Assert.Equal(item.Expected, policy.Apply(item.Url, item.Context));
            Assert.Equal(item.Expected, policy.SanitizeUrl(item.Url, item.Context));
        }
    }

    private static string EncodeURIComponent(string value) => Uri.EscapeDataString(value)
        .Replace("%21", "!", StringComparison.Ordinal)
        .Replace("%27", "'", StringComparison.Ordinal)
        .Replace("%28", "(", StringComparison.Ordinal)
        .Replace("%29", ")", StringComparison.Ordinal)
        .Replace("%2A", "*", StringComparison.Ordinal);

    private sealed class ThrowingPolicy : UrlSecurityPolicy
    {
        public override string? SanitizeUrl(string url, UrlContext context, UrlCheckInfo? info = null) =>
            throw new InvalidOperationException("blocked");
    }
}
