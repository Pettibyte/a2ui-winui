using System.Diagnostics;
using System.Text.Json.Nodes;
using A2UI.WinUI.DataModel;
using A2UI.WinUI.Hosting;
using A2UI.WinUI.Protocol;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

// A2UI_PROFILE_RENDERING=10000 dotnet run -c Release --project Tests/WinUI.Tests
// Use a fresh process per size. These observations are not conformance thresholds.
internal static class RenderingProfile
{
    private static string Message(string operation, JsonObject body) =>
        new JsonObject { ["version"] = "1.0", [operation] = body }.ToJsonString();

    internal static void CheckCleanup(StackPanel panel)
    {
        using var router = A2UIRouter.Create(panel.DispatcherQueue);
        var surfaces = new List<VersionedSurface>();
        router.VersionedCreated += surfaces.Add;
        router.EnableVersionOne(new());
        for (int i = 0; i < 65; i++)
        {
            router.Push(Message("createSurface", new JsonObject
            {
                ["surfaceId"] = $"s{i}", ["catalogId"] = BasicCatalog.V1.Id,
                ["components"] = new JsonArray(new JsonObject
                {
                    ["id"] = "root", ["component"] = "Text", ["text"] = new JsonObject { ["@path"] = "/title" }
                })
            }));
        }
        var definitions = new JsonArray();
        for (int i = 0; i < 2001; i++)
            definitions.Add(new JsonObject { ["id"] = $"leaf{i}", ["component"] = "Text", ["text"] = "x" });
        router.Push(Message("updateComponents", new JsonObject { ["surfaceId"] = "s0", ["components"] = definitions }));
        if (surfaces.Count != 65 || surfaces[0].Definitions.Count != 2002 ||
            surfaces.Any(s => s.Tree == null || s.Data.SubscriptionCount == 0))
            throw new InvalidOperationException("relaxed surface capacity or subscription mismatch");
        router.Push(Message("deleteSurface", new JsonObject { ["surfaceId"] = "s0" }));
        static bool Retained(VersionedSurface s) =>
            s.Tree != null || s.Definitions.Count != 0 || s.Data.SubscriptionCount != 0;
        if (Retained(surfaces[0]) || !Retained(surfaces[1])) throw new InvalidOperationException("delete scope");
        router.ResetAll();
        if (surfaces.Any(Retained)) throw new InvalidOperationException("reset retained surface state");
        router.Push(Message("createSurface", new JsonObject
        {
            ["surfaceId"] = "s0", ["catalogId"] = BasicCatalog.V1.Id,
            ["components"] = new JsonArray(new JsonObject { ["id"] = "root", ["component"] = "Text", ["text"] = "x" })
        }));
        router.Dispose();
        if (surfaces.Count != 66 || Retained(surfaces[^1])) throw new InvalidOperationException("dispose or id reuse");
    }

    private static void Measure(string label, Action work)
    {
        var bytes = GC.GetAllocatedBytesForCurrentThread();
        var start = Stopwatch.GetTimestamp();
        work();
        var elapsed = Stopwatch.GetElapsedTime(start);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - bytes;
        Console.WriteLine($"{label} ms={elapsed.TotalMilliseconds:F2} ui_alloc_bytes={allocated}");
    }

    private static async Task FrameAsync()
    {
        var next = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Rendering(object? sender, object args) => next.TrySetResult();
        CompositionTarget.Rendering += Rendering;
        try { await next.Task.WaitAsync(TimeSpan.FromSeconds(30)); }
        finally { CompositionTarget.Rendering -= Rendering; }
    }

    private static void ValidateStream(int count)
    {
        var validator = new TopologyValidator();
        validator.Accept(A2UIMessageParser.ParseLine(Message("createSurface", new JsonObject
        {
            ["surfaceId"] = "s", ["catalogId"] = BasicCatalog.V1.Id,
            ["components"] = new JsonArray(new JsonObject
                { ["id"] = "root", ["component"] = "List", ["children"] = new JsonArray() }),
        }))!);
        var updates = new List<string>(count);
        for (var i = 0; i < count; i++)
        {
            var children = new JsonArray();
            for (var j = 0; j <= i; j++) children.Add($"t{j}");
            updates.Add(Message("updateComponents", new JsonObject
            {
                ["surfaceId"] = "s",
                ["components"] = new JsonArray(
                    new JsonObject { ["id"] = "root", ["component"] = "List", ["children"] = children },
                    new JsonObject { ["id"] = $"t{i}", ["component"] = "Text", ["text"] = "row" }),
            }));
        }
        var parsed = updates.Select(update => A2UIMessageParser.ParseLine(update)!).ToArray();
        Measure($"validation_stream={count}", () =>
        {
            foreach (var message in parsed) validator.Accept(message);
        });
        var replacements = updates.Select((_, index) => A2UIMessageParser.ParseLine(Message("updateComponents", new JsonObject
        {
            ["surfaceId"] = "s",
            ["components"] = new JsonArray(new JsonObject
                { ["id"] = $"t{index}", ["component"] = "Text", ["text"] = "updated" }),
        }))!).ToArray();
        Measure($"validation_replace={count}", () =>
        {
            foreach (var message in replacements) validator.Accept(message);
        });
    }

    private static int CountTextBlocks(DependencyObject root)
    {
        var count = 0;
        void Visit(DependencyObject node)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
            {
                var child = VisualTreeHelper.GetChild(node, i);
                if (child is TextBlock) count++;
                Visit(child);
            }
        }
        Visit(root);
        return count;
    }

    private static void Stream(StackPanel panel, int count)
    {
        using var router = A2UIRouter.Create(panel.DispatcherQueue);
        VersionedSurface? surface = null;
        router.VersionedCreated += created => surface = created;
        router.EnableVersionOne(new());
        var ids = new JsonArray();
        var messages = new string[count];
        for (int i = 0; i < count; i++)
        {
            ids.Add($"t{i}");
            messages[i] = Message("updateComponents", new JsonObject
            {
                ["surfaceId"] = "s",
                ["components"] = new JsonArray(new JsonObject { ["id"] = $"t{i}", ["component"] = "Text", ["text"] = "row" })
            });
        }
        foreach (bool attached in new[] { false, true })
        {
            var root = attached
                ? new JsonObject { ["id"] = "root", ["component"] = "List", ["children"] = ids }
                : new JsonObject { ["id"] = "root", ["component"] = "Text", ["text"] = "root" };
            router.Push(Message("createSurface", new JsonObject
            {
                ["surfaceId"] = "s", ["catalogId"] = BasicCatalog.V1.Id, ["components"] = new JsonArray(root)
            }));
            Measure($"leaves={count} attached={attached}", () => Array.ForEach(messages, router.Push));
            if (surface?.Definitions.Count != count + 1) throw new InvalidOperationException("missing streamed leaves");
            var replacements = messages.Select(m => m.Replace("\"row\"", "\"updated\"")).ToArray();
            Measure($"replace={count} attached={attached}", () => Array.ForEach(replacements, router.Push));
            if ((string?)surface.Definitions["t0"]["text"] != "updated") throw new InvalidOperationException("replacement failed");
            router.ResetAll();
        }
    }

    private static async Task WorkerBurstAsync(StackPanel panel, int count)
    {
        using var router = A2UIRouter.Create(panel.DispatcherQueue);
        router.EnableVersionOne(new());
        VersionedSurface? surface = null;
        router.VersionedCreated += created => surface = created;
        router.Push(Message("createSurface", new JsonObject
        {
            ["surfaceId"] = "s", ["catalogId"] = BasicCatalog.V1.Id
        }));
        var applied = 0;
        var drained = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var watch = surface!.Data.Watch("/value", () =>
        {
            if (Interlocked.Increment(ref applied) == count) drained.TrySetResult();
        });
        var messages = Enumerable.Range(0, count).Select(i => Message("updateDataModel",
            new JsonObject { ["surfaceId"] = "s", ["path"] = "/value", ["value"] = i })).ToArray();
        var clock = Stopwatch.StartNew();
        var remaining = await Task.Run(() =>
        {
            foreach (var message in messages) router.Push(message);
            return count - Volatile.Read(ref applied);
        });
        await drained.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Console.WriteLine($"worker_updates={count} pending_at_return={remaining} dispatcher_drain_ms={clock.Elapsed.TotalMilliseconds:F2}");
    }

    internal static async Task RunAsync(StackPanel panel, int count)
    {
        if (count is < 3 or > 10_000) throw new ArgumentOutOfRangeException(nameof(count));
        Console.WriteLine($"nodes={count} viewport=640x480 os={Environment.OSVersion} runtime={Environment.Version}");
        ValidateStream(Math.Min(count - 1, 200));
        Stream(panel, Math.Min(count - 1, 200));
        var items = new JsonArray();
        for (int i = 0; i < count; i++) items.Add(new JsonObject { ["v"] = i });
        using var data = new SurfaceData(new JsonObject { ["items"] = items });
        using var watch = data.Watch("/items/0/v", () => { });
        void Edit()
        {
            if (!data.Write("/items/0/v", JsonValue.Create(data.Revision + 1)))
                throw new InvalidOperationException("leaf update rejected");
        }
        Edit();
        Measure("leaf_x20", () => { for (int i = 0; i < 20; i++) Edit(); });
        Measure("sparse", () =>
        {
            if (!data.Write("/sparse/10000", JsonValue.Create(true))) throw new InvalidOperationException();
        });
        var invalid = "{\"broken\":\"" + new string('x', 1_100_000);
        Measure("malformed", () =>
        {
            if (A2UIMessageParser.Parse(invalid).Any()) throw new InvalidOperationException();
        });
        foreach (string shape in new[] { "static", "template", "compound" })
        {
            bool compound = shape == "compound";
            int rows = (count - 1) / (compound ? 2 : 1);
            var children = new JsonArray();
            for (int i = 0; i < rows; i++) children.Add("text");
            var root = new JsonObject { ["id"] = "root", ["component"] = "List" };
            root["children"] = shape == "static" ? children :
                new JsonObject { ["componentId"] = compound ? "card" : "text", ["path"] = "/items" };
            var components = new JsonArray(root,
                new JsonObject { ["id"] = "text", ["component"] = "Text", ["text"] = "row" });
            if (compound) components.Add(new JsonObject { ["id"] = "card", ["component"] = "Card", ["child"] = "text" });
            var body = new JsonObject
            {
                ["surfaceId"] = "s", ["catalogId"] = BasicCatalog.V1.Id, ["components"] = components
            };
            if (shape != "static") body["dataModel"] = new JsonObject { ["items"] = children };
            var json = Message("createSurface", body);
            using var router = A2UIRouter.Create(panel.DispatcherQueue);
            VersionedSurface? surface = null;
            router.EnableVersionOne(new());
            router.VersionedCreated += created => surface = created;
            Measure($"{shape}_decode", () => A2UIMessageParser.ParseLine(json));
            var clock = Stopwatch.StartNew();
            Measure($"{shape}_push", () => router.Push(json));
            if (surface?.Tree?.Children.Count != rows) throw new InvalidOperationException("wrong row count");
            var viewport = new Border { Width = 640, Height = 480, Child = surface.Root };
            panel.Children.Add(viewport);
            await FrameAsync();
            using var process = Process.GetCurrentProcess();
            var realizedText = CountTextBlocks(surface.Root);
            Console.WriteLine($"{shape} rows={rows} realized_text={realizedText} subscriptions={surface.Data.SubscriptionCount} " +
                $"push_to_render_ms={clock.Elapsed.TotalMilliseconds:F2} process_peak_bytes={process.PeakWorkingSet64}");
            if (surface.Tree.View is ScrollViewer scroll)
            {
                clock.Restart();
                scroll.ChangeView(null, scroll.ScrollableHeight, null, disableAnimation: true);
                await FrameAsync();
                Console.WriteLine($"{shape} scroll_to_render_ms={clock.Elapsed.TotalMilliseconds:F2}");
            }
            panel.Children.Remove(viewport);
            Measure($"{shape}_reset", router.ResetAll);
            await FrameAsync();
        }
        await WorkerBurstAsync(panel, count);
    }
}
