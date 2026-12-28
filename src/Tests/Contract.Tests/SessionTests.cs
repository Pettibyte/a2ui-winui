// Recording peer checks. Run dotnet test Tests/Contract.Tests --filter FullyQualifiedName~SessionTests.
using System.Globalization;
using System.Text.Json.Nodes;
using A2UI.WinUI.Actions;
using A2UI.WinUI.DataModel;
using A2UI.WinUI.Expressions;
using A2UI.WinUI.Hosting;
using A2UI.WinUI.Protocol;
using A2UI.WinUI.Rendering;
using Xunit;

public sealed class SessionTests
{
    private sealed class Peer : IVersionOnePeer
    {
        internal bool Accept { get; set; } = true;
        internal List<JsonObject> Messages { get; } = [];
        internal JsonObject? Metadata { get; private set; }
        public bool TrySend(JsonObject message, JsonObject? metadata)
        {
            if (!Accept) return false;
            Messages.Add(message);
            Metadata = metadata;
            return true;
        }
    }

    private static PureFunctions Functions() => new(new(CultureInfo.InvariantCulture, TimeZoneInfo.Utc, TimeProvider.System));
    private static SurfaceContext Surface(bool sync = false) => new("same", "app", new(new() { ["name"] = "Ada" }), sync);
    private static bool Inline(Action run) { run(); return true; }
    private static JsonObject Call() => new() { ["@call"] = "fetch", ["catalogId"] = "app", ["args"] = new JsonObject() };
    private static JsonObject Request(string id, JsonObject? args = null) => new()
    {
        ["functionCallId"] = id,
        ["callFunction"] = new JsonObject { ["@call"] = "host", ["catalogId"] = "app", ["args"] = args ?? new() },
    };

    [Fact]
    public void CombinedMetadataCannotStarveDeliverySilently()
    {
        var peer = new Peer();
        var diagnostics = new List<RendererDiagnostic>();
        bool disclose = true;
        using var first = new SurfaceContext("a", "app", new(new() { ["s"] = new string('a', 550000) }), true);
        using var second = new SurfaceContext("b", "app", new(new() { ["s"] = new string('b', 550000) }), true);
        using var unrelated = Surface();
        var live = new List<SurfaceContext> { first, second, unrelated };
        var host = new VersionOneHost { Peer = peer, AllowModelSync = _ => true,
            AllowDisclosure = (_, _) => disclose, Diagnostic = diagnostics.Add };
        using var session = new VersionOneSession(host, Inline, () => live);
        var body = new JsonObject { ["surfaceId"] = unrelated.Id };
        Assert.False(session.Send("action", body, unrelated));
        Assert.Equal(new RendererDiagnostic("action", DiagnosticReason.MessageTooLarge), Assert.Single(diagnostics));
        Assert.True(second.Data.Write("/s", new string('<', 90000))); // Escaped UTF-16 expands to six characters.
        Assert.False(session.Send("action", body, unrelated));
        Assert.Equal(DiagnosticReason.MessageTooLarge, diagnostics.Last().Reason);
        Assert.True(second.Data.Write("/s", new string('é', 90000)));
        Assert.False(session.Send("action", body, unrelated));
        Assert.Equal(DiagnosticReason.MessageTooLarge, diagnostics.Last().Reason);
        live.Remove(second);
        disclose = false;
        Assert.False(session.Send("action", body, unrelated));
        Assert.Equal(DiagnosticReason.DisclosureDenied, diagnostics.Last().Reason);
        disclose = true;
        peer.Accept = false;
        Assert.False(session.Send("action", body, unrelated));
        Assert.Equal(DiagnosticReason.PeerRejected, diagnostics.Last().Reason);
        Assert.Empty(peer.Messages);
        peer.Accept = true;
        Assert.True(session.Send("action", body, unrelated));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{"version":"1.0","action":{"surfaceId":"same"}}"""), Assert.Single(peer.Messages)));
        var expected = JsonNode.Parse("""
            {"a2uiRendererDataModel":{"version":"1.0","surfaces":{"a":{"s":""}}}}
            """)!;
        expected["a2uiRendererDataModel"]!["surfaces"]!["a"]!["s"] = new string('a', 550000);
        Assert.True(JsonNode.DeepEquals(expected, peer.Metadata));

        // Keep the metadata fixed and consume exactly the remaining envelope space.
        int used = peer.Messages.Single().ToJsonString().Length + peer.Metadata!.ToJsonString().Length;
        body["surfaceId"] = new string('x', unrelated.Id.Length + 1048576 - used);
        Assert.True(session.Send("action", body, unrelated));
        body["surfaceId"] = (string)body["surfaceId"]! + "x";
        Assert.False(session.Send("action", body, unrelated));
        Assert.Equal(DiagnosticReason.MessageTooLarge, diagnostics.Last().Reason);
        Assert.Equal(2, peer.Messages.Count);
    }

    [Fact]
    public async Task HistoriesAreSeparateAndResetCannotReplayEffects()
    {
        var peer = new Peer { Accept = false };
        using var surface = Surface();
        var diagnostics = new List<RendererDiagnostic>();
        using var session = new VersionOneSession(new() { Peer = peer, AllowDisclosure = (_, _) => true,
            Diagnostic = diagnostics.Add }, Inline, () => [surface]);
        int effects = 0;
        session.Register("app", "host", new(_ => true, (_, _) => ValueTask.FromResult<JsonNode?>(++effects), true));
        var functions = Functions();
        session.Dispatch(Request(new string('x', 257)), functions);
        Assert.Contains(new RendererDiagnostic("callRendererFunction", DiagnosticReason.InvalidId), diagnostics);
        var before = session.Capacity;
        peer.Accept = true;
        var invalid = await session.CallAgentAsync(surface, Call(), default, assignedId: new string('x', 257));
        Assert.Equal("INVALID_FUNCTION_CALL", invalid.Error);
        Assert.Equal(new RendererDiagnostic("callAgentFunction", DiagnosticReason.InvalidId), diagnostics.Last());
        Assert.Equal(before, session.Capacity);
        Assert.Empty(peer.Messages);

        for (int i = 0; i < 16384; i++)
        {
            string id = i == 0 ? new string('x', 256) : $"id{i}";
            peer.Accept = false;
            session.Dispatch(Request(id), functions);
            // Deliver the boundary ID and a fresh ID before filling the remaining history.
            peer.Accept = i < 2;
            var call = session.CallAgentAsync(surface, Call(), default, assignedId: id);
            if (peer.Accept)
            {
                Assert.Equal(id, (string?)Assert.Single(peer.Messages)["callAgentFunction"]!["functionCallId"]);
                session.Accept(new() { ["functionCallId"] = id, ["value"] = true });
                Assert.True((bool)(await call).Value!);
                peer.Messages.Clear();
            }
            else Assert.Equal("NOT_SENT", (await call).Error);
        }
        Assert.Equal(16384, effects);
        Assert.Equal(new SessionCapacity(0, 0, 16385), session.Capacity);
        session.Reset();
        session.Dispatch(Request("id1"), functions);
        Assert.Equal(DiagnosticReason.DuplicateId, diagnostics.Last().Reason);
        session.Dispatch(Request("fresh"), functions);
        Assert.Equal(16384, effects);
        Assert.Contains(new RendererDiagnostic("callRendererFunction", DiagnosticReason.HistoryFull), diagnostics);
        Assert.Equal("CALL_LIMIT", (await session.CallAgentAsync(surface, Call(), default, "fresh")).Error);
        peer.Accept = true;
        var pending = session.CallAgentAsync(surface, Call(), default);
        var generated = (string)Assert.Single(peer.Messages)["callAgentFunction"]!["functionCallId"]!;
        session.Accept(new() { ["functionCallId"] = generated, ["value"] = true });
        Assert.True((bool)(await pending).Value!);
    }

    [Fact]
    public async Task BindingDiagnosticsSeparateAbsentNullPendingAndFailure()
    {
        var events = new List<RendererDiagnostic>();
        var peer = new Peer();
        var host = new VersionOneHost { Peer = peer, AllowDisclosure = (_, _) => true, Diagnostic = events.Add };
        using var surface = new SurfaceContext("same", "app", new(new() { ["actual"] = null }), false);
        using var session = new VersionOneSession(host, Inline, () => [surface]);
        var catalog = NativeCatalog.Create(host, [new Catalog("app")], null);
        void Bind(JsonObject property)
        {
            using var binding = new PropertyBinding(surface, new("/"), catalog, session, property, (_, _) => { });
            binding.Refresh(true);
        }
        Bind(new() { ["@path"] = "/actual" });
        Assert.Empty(events);
        Bind(new() { ["@path"] = "/absent" });
        Assert.Equal(new RendererDiagnostic("binding", DiagnosticReason.MissingData), Assert.Single(events));

        var call = Call();
        call["args"]!["query"] = new JsonObject { ["@path"] = "/actual" };
        var applied = new List<(string? Value, bool Pending)>();
        using var live = new PropertyBinding(surface, new("/"), catalog, session, call,
            (value, pending) => applied.Add(((string?)value, pending)));
        live.Refresh(true);
        live.Activate();
        var id = (string?)Assert.Single(peer.Messages)["callAgentFunction"]!["functionCallId"];
        session.Accept(new() { ["functionCallId"] = id,
            ["error"] = new JsonObject { ["code"] = "EXECUTION_ERROR", ["message"] = "private peer detail" } });
        await live.Completion;
        Assert.Equal([(null, true), (null, false)], applied);
        Assert.Equal(new RendererDiagnostic("EXPRESSION_ERROR", DiagnosticReason.EvaluationFailed), events.Last());

        Assert.True(surface.Data.Write("/actual", "private query"));
        var next = peer.Messages.Last()["callAgentFunction"]!;
        Assert.Equal("private query", (string?)next["callFunction"]!["args"]!["query"]);
        Assert.NotEqual(id, (string?)next["functionCallId"]);
        session.Accept(new() { ["functionCallId"] = next["functionCallId"]!.DeepClone(), ["value"] = "recovered" });
        await live.Completion;
        Assert.Equal([(null, true), (null, false), (null, true), ("recovered", false)], applied);
        Assert.Equal([new RendererDiagnostic("binding", DiagnosticReason.MissingData),
            new("binding", DiagnosticReason.Pending), new("EXPRESSION_ERROR", DiagnosticReason.EvaluationFailed),
            new("binding", DiagnosticReason.Pending)], events);
    }

    [Fact]
    public async Task CorrelationIsSingleUseAndBoundedAcrossResetAndSurfaceReuse()
    {
        var peer = new Peer();
        using var old = Surface();
        using var next = Surface();
        var current = old;
        using var session = new VersionOneSession(new() { Peer = peer, AllowDisclosure = (_, _) => true, CallLimit = 1 }, Inline, () => [current]);
        var pending = session.CallAgentAsync(old, Call(), default);
        var id = peer.Messages.Single()["callAgentFunction"]!["functionCallId"]!.GetValue<string>();
        Assert.Equal("CALL_LIMIT", (await session.CallAgentAsync(old, Call(), default)).Error);
        session.Accept(new() { ["functionCallId"] = "unrelated", ["value"] = 1 });
        Assert.False(pending.IsCompleted);
        session.Reset();
        current = next;
        Assert.Equal("CANCELLED", (await pending).Error);
        var replacement = session.CallAgentAsync(next, Call(), default);
        var newId = peer.Messages.Last()["callAgentFunction"]!["functionCallId"]!.GetValue<string>();
        Assert.NotEqual(id, newId);
        session.Accept(new() { ["functionCallId"] = id, ["value"] = "stale" });
        Assert.False(replacement.IsCompleted);
        session.Accept(new() { ["functionCallId"] = newId, ["value"] = "first" });
        session.Accept(new() { ["functionCallId"] = newId, ["value"] = "second" });
        Assert.Equal("first", (await replacement).Value!.GetValue<string>());
        Assert.Equal(0, session.PendingCount);
        Assert.Equal(2, peer.Messages.Count);
    }

    [Fact]
    public async Task TimeoutAndShutdownNeverReplayAnAcceptedRequest()
    {
        var peer = new Peer();
        using var surface = Surface();
        var clock = new ManualClock();
        using var session = new VersionOneSession(new() { Peer = peer, Clock = clock, AllowDisclosure = (_, _) => true }, Inline, () => [surface]);
        var pending = session.CallAgentAsync(surface, Call(), default);
        clock.Expire();
        Assert.Equal("TIMEOUT", (await pending).Error);
        var second = session.CallAgentAsync(surface, Call(), default);
        session.Dispose();
        Assert.Equal("CANCELLED", (await second).Error);
        Assert.Equal(2, peer.Messages.Count);
        Assert.Equal(0, session.PendingCount);
    }

    [Fact]
    public async Task PeerCancellationCodeIsAnErrorNotLocalCancellation()
    {
        using var surface = Surface();
        var peer = new Peer();
        using var session = new VersionOneSession(new() { Peer = peer, AllowDisclosure = (_, _) => true }, Inline, () => [surface]);
        var pending = session.ResolveAgentAsync(surface, Call(), default).AsTask();
        var id = peer.Messages.Single()["callAgentFunction"]!["functionCallId"]!.DeepClone();
        session.Accept(new JsonObject
        {
            ["functionCallId"] = id,
            ["error"] = new JsonObject { ["code"] = "CANCELLED", ["message"] = "peer error" },
        });
        var failure = await Assert.ThrowsAsync<AgentCallException>(() => pending);
        Assert.False(failure.Result.LocallyCancelled);
        Assert.Equal("peer error", failure.Result.Detail);
        session.ReportFailure(surface.Id, failure.Result);
        Assert.Equal("EXPRESSION_ERROR", (string?)peer.Messages.Last()["error"]!["code"]);
    }

    [Fact]
    public async Task TimedOutHandlerKeepsCapacityUntilItActuallyStops()
    {
        var clock = new ManualClock();
        var peer = new Peer();
        var reply = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var work = new TaskCompletionSource<JsonNode?>();
        int started = 0;
        using var session = new VersionOneSession(new()
        {
            Peer = peer, AllowDisclosure = (_, _) => true, Clock = clock, CallLimit = 1,
        }, run => { run(); reply.TrySetResult(); return true; }, () => []);
        session.Register("app", "host", new(_ => true, (_, _) => { started++; return new(work.Task); }, true));
        session.Dispatch(Request("first"), Functions());
        clock.Expire();
        await reply.Task.WaitAsync(TimeSpan.FromSeconds(5));
        session.Dispatch(Request("second"), Functions());
        Assert.Equal(1, started);
        Assert.Equal("EXECUTION_ERROR", (string?)peer.Messages.First()["rendererFunctionResponse"]!["error"]!["code"]);
        Assert.Equal("INVALID_FUNCTION_CALL", (string?)peer.Messages.Last()["rendererFunctionResponse"]!["error"]!["code"]);
        work.SetResult(null);
        session.Dispatch(Request("first"), Functions());
        Assert.Equal(1, started);
        Assert.Equal(2, peer.Messages.Count);
    }

    private sealed class ManualClock : TimeProvider
    {
        private Action? _fire;
        internal void Expire() => (_fire ?? throw new InvalidOperationException())();
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Assert.Equal(TimeSpan.FromSeconds(30), dueTime);
            _fire = () => callback(state);
            return new Timer(_ => { }, null, Timeout.Infinite, Timeout.Infinite);
        }
    }

    [Fact]
    public void SyncAndDisclosureAreAtomicAndFailClosed()
    {
        using var surface = Surface(sync: true);
        var peer = new Peer();
        bool permit = false;
        var host = new VersionOneHost
        {
            Peer = peer, AllowModelSync = id => id == "same",
            AllowDisclosure = (message, metadata) =>
            {
                message.Clear();
                return permit && metadata?["a2uiRendererDataModel"]?["surfaces"]?["same"]?["name"]?.GetValue<string>() == "Ada";
            },
        };
        using var session = new VersionOneSession(host, Inline, () => [surface]);
        session.Report("same", FaultCode.ValidationFailed);
        Assert.Empty(peer.Messages);
        permit = true;
        session.Report("same", FaultCode.ValidationFailed);
        Assert.Equal("/", peer.Messages.Single()["error"]!["path"]!.GetValue<string>());
        surface.Data.Write("/name", "secret");
        session.Report("same", FaultCode.IntegrityError);
        Assert.Single(peer.Messages);
        Assert.Equal("Ada", peer.Metadata!["a2uiRendererDataModel"]!["surfaces"]!["same"]!["name"]!.GetValue<string>());
    }

    [Fact]
    public void StaticNestedAuthorizationPrecedesEveryArgumentAndHandler()
    {
        var peer = new Peer();
        var functions = Functions();
        int invoked = 0;
        functions.Register("app", "observe", (_, _) => ++invoked, Callers.Both);
        functions.Register("app", "restricted", (_, _) => ++invoked);
        using var session = new VersionOneSession(new() { Peer = peer, AllowDisclosure = (_, _) => true }, Inline, () => []);
        session.Register("app", "host", new(_ => true, (_, _) => ValueTask.FromResult<JsonNode?>(++invoked), true));
        var args = JsonNode.Parse("""{"ok":{"@call":"observe","catalogId":"app"},"denied":[{"@call":"restricted","catalogId":"app"}]}""")!.AsObject();
        session.Dispatch(Request("blocked", args), functions);
        Assert.Equal("INVALID_FUNCTION_CALL", peer.Messages.Single()["rendererFunctionResponse"]!["error"]!["code"]!.GetValue<string>());
        Assert.Equal(0, invoked);
        session.Dispatch(Request("ok"), functions);
        session.Dispatch(Request("ok"), functions);
        Assert.Equal(1, invoked);
        Assert.Equal(2, peer.Messages.Count);
    }

    [Fact]
    public void RejectedDispatcherDoesNotFallBackToWrongThreadOrRetry()
    {
        var peer = new Peer();
        int attempts = 0, executions = 0;
        using var session = new VersionOneSession(new() { Peer = peer, AllowDisclosure = (_, _) => true, CallLimit = 1 },
            run => ++attempts > 1 && Inline(run), () => []);
        session.Register("app", "host", new(_ => true, (_, _) => ValueTask.FromResult<JsonNode?>(++executions), true));
        session.Dispatch(Request("one"), Functions());
        Assert.Empty(peer.Messages);
        Assert.Equal(1, session.DroppedReplies);
        session.Dispatch(Request("one"), Functions());
        Assert.Equal(1, attempts);
        Assert.Equal(1, executions);
        session.Dispatch(Request("two"), Functions());
        var response = Assert.Single(peer.Messages)["rendererFunctionResponse"]!;
        Assert.Equal("two", (string?)response["functionCallId"]);
        Assert.Equal(2, (int)response["value"]!);
        Assert.Equal(2, attempts);
        Assert.Equal(1, session.DroppedReplies);
    }

    [Fact]
    public void QueuedCompletionsRespectSurfaceAndSessionGenerations()
    {
        using var old = Surface();
        using var replacement = Surface();
        var current = old;
        var queue = new Queue<Action>();
        var peer = new Peer();
        using var session = new VersionOneSession(new() { Peer = peer, AllowDisclosure = (_, _) => true },
            run => { queue.Enqueue(run); return true; }, () => [current]);
        session.Register("app", "host", new(_ => true, (_, _) => ValueTask.FromResult<JsonNode?>(null), true));
        var call = Request("old");
        call["surfaceId"] = "same";
        session.Dispatch(call, Functions());
        current = replacement;
        queue.Dequeue()();
        session.Dispatch(Request("isolated"), Functions());
        session.Reset();
        queue.Dequeue()();
        Assert.Empty(peer.Messages);
    }

    [Fact]
    public void ActionCatalogUsesOnlyNonDefaultSourceCatalog()
    {
        JsonObject Send(string? surfaceCatalog, string? sourceCatalog)
        {
            var peer = new Peer();
            using var surface = new SurfaceContext("same", surfaceCatalog, new SurfaceData(new()), false);
            using var session = new VersionOneSession(new() { Peer = peer, AllowDisclosure = (_, _) => true },
                Inline, () => [surface]);
            var catalog = NativeCatalog.Create(session.Host, [new Catalog("app"), new Catalog("other")], null);
            var actions = new SurfaceActions("button", surface, new("/"), catalog, session, sourceCatalog);
            Assert.True(actions.DispatchEvent("tap", null, null, null, default).Succeeded);
            return peer.Messages.Single()["action"]!.AsObject();
        }

        Assert.False(Send("app", null).ContainsKey("catalogId"));
        Assert.False(Send("app", "app").ContainsKey("catalogId"));
        Assert.False(Send("app", "").ContainsKey("catalogId"));
        Assert.Equal("other", Send("app", "other")["catalogId"]!.GetValue<string>());
        Assert.False(Send(null, null).ContainsKey("catalogId"));
        Assert.False(Send(null, "").ContainsKey("catalogId"));
        Assert.Equal("other", Send(null, "other")["catalogId"]!.GetValue<string>());
    }
}
