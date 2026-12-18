using System.Text.Json.Nodes;
using A2UI.WinUI;
using A2UI.WinUI.Actions;
using A2UI.WinUI.DataModel;
using A2UI.WinUI.Protocol;
using A2UI.WinUI.Rendering;
using Xunit;

public sealed class ContractTests
{
    [Fact]
    public void Parse_RecoversWithoutLoggingInput()
    {
        var messages = new List<(A2UILogLevel Level, string Message)>();
        var parsed = A2UIMessageParser.Parse("""
            {"https://private.invalid/?token=secret":
            {"deleteSurface":{"surfaceId":"one"}}
            """, (level, message) => messages.Add((level, message)));
        Assert.Equal("one", Assert.IsType<DeleteSurfaceMessage>(Assert.Single(parsed)).SurfaceId);
        Assert.Equal((A2UILogLevel.Warning, "[A2UI] dropping malformed JSONL line"), Assert.Single(messages));
    }

    [Fact]
    public void TypedArray_UpdatesNotifyOnlyUntilUnsubscribe()
    {
        var store = new DataModelStore();
        var model = store.GetOrCreate("one");
        var values = new List<string?>();
        const string path = "/items/0/name";
        using (model.Subscribe(path, () => values.Add(model.ReadString(path))))
        {
            var update = Assert.IsType<DataModelUpdateMessage>(A2UIMessageParser.ParseLine(
                """{"dataModelUpdate":{"surfaceId":"one","contents":[{"key":"items","valueArray":[{"valueMap":[{"key":"name","valueString":"Ada"}]}]}]}}"""));
            store.ApplyDataModelUpdate(update.SurfaceId, update.Path, update.Contents);
            model.Write(path, "Lin");
        }
        model.Write(path, "Sam");
        Assert.Equal(new[] { "Ada", "Lin" }, values);
        Assert.Null(store.Read("two", path));
    }

    [Fact]
    public void SchedulerRejection_DoesNotInvokeOnWrongThread()
    {
        var messages = new List<(A2UILogLevel Level, string Message)>();
        var model = new DataModelStore(_ => false, (level, message) => messages.Add((level, message))).GetOrCreate("one");
        var called = false;
        using var subscription = model.Subscribe("/secret", () => called = true);
        model.Write("/secret", "private");
        Assert.False(called);
        var diagnostic = Assert.Single(messages);
        Assert.Equal(A2UILogLevel.Warning, diagnostic.Level);
        Assert.Contains("rejected", diagnostic.Message);
        Assert.DoesNotContain("secret", diagnostic.Message);
        Assert.DoesNotContain("private", diagnostic.Message);
    }

    [Fact]
    public void Redaction_CoversRegisteredArrayElementsAndDenylistWithoutMutatingModel()
    {
        var source = JsonNode.Parse("""{"items":["private"],"password":"secret","ok":true}""")!;
        var result = SecretRedactor.Redact(source, new HashSet<string> { "/items/0" })!;
        Assert.Equal("[REDACTED]", result["items"]![0]!.GetValue<string>());
        Assert.Equal("[REDACTED]", result["password"]!.GetValue<string>());
        Assert.True(result["ok"]!.GetValue<bool>());
        Assert.Equal("private", source["items"]![0]!.GetValue<string>());
    }

    [Fact]
    public void Envelope_PreservesLegacyActionFields()
    {
        var action = new A2UIAction
        {
            SurfaceId = "one", SourceComponentId = "save", Name = "submit",
            Context = new JsonObject { ["name"] = "Ada" },
            Timestamp = DateTimeOffset.UnixEpoch,
        };
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""
            {"action":{"surfaceId":"one","sourceComponentId":"save","name":"submit","context":{"name":"Ada"},"timestamp":"1970-01-01T00:00:00.0000000+00:00"}}
            """), A2UIActionEnvelope.ToEnvelope(action)));
    }
}
