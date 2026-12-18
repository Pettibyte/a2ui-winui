// Test-only extension: dotnet test Tests/Contract.Tests --filter FullyQualifiedName~ProbeFunctionTests
using System.Globalization;
using System.Text.Json.Nodes;
using A2UI.WinUI.DataModel;
using A2UI.WinUI.Expressions;
using Xunit;

public sealed class ProbeFunctionTests
{
    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch;
    }

    [Fact]
    public void RecordingFunctionReceivesTypedChangesAndInjectedEnvironment()
    {
        var functions = new PureFunctions(new(CultureInfo.GetCultureInfo("fr-FR"), TimeZoneInfo.Utc, new Clock()));
        var observed = new List<int>();
        functions.Register("test", "record", (environment, args) =>
        {
            Assert.Equal("fr-FR", environment.Locale.Name);
            Assert.Equal(TimeZoneInfo.Utc, environment.TimeZone);
            Assert.Equal(DateTimeOffset.UnixEpoch, environment.Clock.GetUtcNow());
            var number = args["number"]!.GetValue<int>();
            observed.Add(number);
            return number;
        });
        using var model = new SurfaceData(new JsonObject { ["n"] = 3 });
        var call = JsonNode.Parse("""{"@call":"record","args":{"number":{"@path":"/n"}}}""");
        var evaluator = new Evaluation(model, new("/"), "test", functions);
        Assert.Equal(3, evaluator.Resolve(call)!.GetValue<int>());
        using (model.Watch(Assert.Single(evaluator.Dependencies), () =>
            Assert.Equal(7, new Evaluation(model, new("/"), "test", functions).Resolve(call)!.GetValue<int>())))
        {
            Assert.True(model.Write("/n", 7));
        }
        Assert.True(model.Write("/n", 8));
        Assert.Equal([3, 7], observed);
    }
}
