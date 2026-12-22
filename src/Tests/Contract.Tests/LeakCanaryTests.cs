using A2UI.WinUI;
using A2UI.WinUI.DataModel;
using A2UI.WinUI.Protocol;
using A2UI.WinUI.Rendering;
using Xunit;

namespace A2UI.Tests;

/// <summary>
/// Leak canaries for the sanitized-diagnostics contract. Adversarial wire data
/// carrying unique markers is pushed through every library path that can log
/// without a WinRT runtime (parser, data model, media resolver), and the
/// captured diagnostics must never contain a marker. If a future refactor
/// starts interpolating wire data (surface ids, component names, data-model
/// keys or values, URLs, exception text) into a log line, these tests fail.
/// Keep the marker list in sync with the positions a refactor might start
/// logging. Each test also asserts its log path actually ran, so the guard
/// cannot pass vacuously.
///
/// Router-level canaries (A2UIRouter needs a DispatcherQueue, which cannot be
/// activated in this xUnit host) live in Tests/WinUI.Tests, which runs on the
/// real WinUI runtime per the README.
/// </summary>
public sealed class LeakCanaryTests
{
    private const string Surface = "CANARY-SURFACE-7f3a";
    private const string Component = "CANARY-COMP-2b9c";
    private const string Kind = "CANARY-KIND-8j2k";
    private const string Key = "CANARY-KEY-9a4b";
    private const string Value = "CANARY-VALUE-5c8d";
    private const string Url = "https://canary.invalid/CANARY-URL-1e6f?token=CANARY-TOKEN-3g7h";
    private const string Malformed = "CANARY-MALFORMED-1d5e";

    /// <summary>The bare prefix catches partial markers (e.g. only the id, truncated).</summary>
    private static readonly string[] s_markers =
        ["CANARY", Surface, Component, Kind, Key, Value, Url, Malformed];

    private static void AssertNoLeak(List<(A2UILogLevel Level, string Message)> captured)
    {
        // Non-vacuous: the log path under test must actually emit.
        Assert.NotEmpty(captured);
        foreach (var (_, message) in captured)
            foreach (var marker in s_markers)
                Assert.DoesNotContain(marker, message);
    }

    [Fact]
    public void Parser_Canary_NeverLogsWireData()
    {
        var captured = new List<(A2UILogLevel Level, string Message)>();
        var oversize = "{\"text\":{\"literalString\":\"" + Malformed + "\"}}"
                       + new string('a', A2UIMessageParser.MaxLineLength);
        // Materialize before asserting: Parse is lazy and the log calls happen
        // during enumeration.
        var parsed = A2UIMessageParser.Parse(string.Join('\n',
            "{\"" + Malformed + "\": truncated json",
            oversize,
            "{\"surfaceUpdate\":{\"surfaceId\":\"" + Surface + "\",\"components\":[{\"id\":\"" + Component + "\",\"component\":{\"Text\":{}}}]}}",
            "{\"" + Kind + "\":{}}"),
            (level, message) => captured.Add((level, message))).ToList();

        Assert.Contains(parsed, m => m is SurfaceUpdateMessage { SurfaceId: Surface });
        Assert.Contains(captured, c => c.Message == "[A2UI] dropping malformed JSONL line");
        Assert.Contains(captured, c => c.Message.StartsWith("[A2UI] dropping oversize JSONL line", StringComparison.Ordinal));
        AssertNoLeak(captured);
    }

    [Fact]
    public void DataModel_Canary_RejectedNotificationsNeverLogWireData()
    {
        var captured = new List<(A2UILogLevel Level, string Message)>();
        // Rejecting dispatcher: every subscriber notification is dropped and
        // logged, which is exactly the path that used to interpolate paths.
        var store = new DataModelStore(_ => false, (level, message) => captured.Add((level, message)));
        var model = store.GetOrCreate(Surface);
        using var subscription = model.Subscribe("/" + Key, () => { });
        model.Write("/" + Key, Value);
        store.ApplyDataModelUpdate(Surface, null,
            [new DataModelEntry { Key = Key, ValueString = Value }]);

        Assert.Contains(captured, c => c.Message.Contains("rejected", StringComparison.Ordinal));
        AssertNoLeak(captured);
    }

    [Fact]
    public async Task Media_Canary_BlockedUrlsAndDecodeFailuresNeverLogWireData()
    {
        var captured = new List<(A2UILogLevel Level, string Message)>();
        using var media = new MediaResolver((level, message) => captured.Add((level, message)));

        Assert.False(media.IsAllowed(Url));
        Assert.Null(media.TryResolveMediaUri(Url));
        // data: URL with a marker that is not valid base64: decode-failure path.
        Assert.Null(await media.LoadImageAsync("data:image/png;base64," + Malformed));

        Assert.Contains(captured, c => c.Message.StartsWith("[A2UI] Media blocked: MediaHostNotAllowed", StringComparison.Ordinal));
        Assert.Contains(captured, c => c.Message == "[A2UI] data: image decode failed");
        AssertNoLeak(captured);
    }
}