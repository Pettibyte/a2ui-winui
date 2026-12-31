using System.Globalization;
using System.Threading;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.XamlTypeInfo;
using Microsoft.UI.Xaml.Media;
using A2UI.WinUI;
using A2UI.WinUI.Actions;
using A2UI.WinUI.Hosting;
using A2UI.WinUI.Protocol;
using A2UI.WinUI.Rendering;
using A2UI.WinUI.Telemetry;

/// <summary>Run on an isolated desktop with dotnet run --project Tests/WinUI.Tests.</summary>
internal sealed class Program : Application, IActionSink, IXamlMetadataProvider
{
    // Without App.xaml, the XAML compiler does not generate the provider for Fluent resources.
    private readonly XamlControlsXamlMetaDataProvider _metadata = new();

    public IXamlType GetXamlType(Type type) => _metadata.GetXamlType(type);
    public IXamlType GetXamlType(string fullName) => _metadata.GetXamlType(fullName);
    public XmlnsDefinition[] GetXmlnsDefinitions() => _metadata.GetXmlnsDefinitions();

    private Window? _window;
    private readonly TaskCompletionSource<A2UIAction> _action = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    [STAThread]
    public static int Main()
    {
        Environment.ExitCode = 1;
        WinRT.ComWrappersSupport.InitializeComWrappers();
        Start(_ =>
        {
            SynchronizationContext.SetSynchronizationContext(
                new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            new Program();
        });
        return Environment.ExitCode;
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args) => _ = RunAndExitAsync();

    private async Task RunAndExitAsync()
    {
        try
        {
            Resources.MergedDictionaries.Add(new XamlControlsResources());
            var panel = new StackPanel();
            var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            panel.Loaded += (_, _) => loaded.TrySetResult();
            _window = new Window { Content = panel };
            _window.Activate();
            await loaded.Task.WaitAsync(Timeout);
            if (Environment.GetEnvironmentVariable("A2UI_LIST_PROTOTYPE") == "1")
            {
                await ListPrototype.RunAsync(panel);
                Environment.ExitCode = 0;
                return;
            }
            if (int.TryParse(Environment.GetEnvironmentVariable("A2UI_PROFILE_RENDERING"), out var count))
            {
                await RenderingProfile.RunAsync(panel, count);
                Environment.ExitCode = 0;
                return;
            }
            if (Environment.GetEnvironmentVariable("A2UI_PROFILE_SCHEMA") == "1")
                ProfileSchema();
            if (Environment.GetEnvironmentVariable("A2UI_CARD") is { Length: > 0 } name)
            {
                await CardHarness.RunAsync(name, panel);
                Environment.ExitCode = 0;
                return;
            }
            using var receipts = NativeEvidence.Open();
            await RunAsync(panel);
            await RunSeamChecksAsync(panel);
            await ExternalCatalogTests.RunAsync(panel);
            PartialCatalogTests.Run(panel);
            await FallbackTests.RunAsync(panel);
            UrlSecurityTests.CheckHostProperties(panel);
            await UrlPropertyOverrideNativeTests.Run(panel);
            NativeEvidence.Emit(new Receipt.Check("legacy-form"));
            panel.Children.Clear();
            await LegacyReuseTests.RunAsync(panel);
            await TextTests.RunAsync(panel);
            NativeEvidence.Emit(new Receipt.Check("text-adapter"));
            await new SessionTests().RunAsync(panel);
            SlotTests.Run(panel);
            MutationTests.Run(panel);
            void RunRendererLimits()
            {
                RendererLimitTests.Run(panel);
                RenderingProfile.CheckCleanup(panel);
                NativeEvidence.Emit(new Receipt.Check("renderer-limits"));
            }
            bool integrated = true;
            if (Environment.GetEnvironmentVariable("A2UI_CORPUS") is { Length: > 0 } corpus)
            {
                AccessibilityProbes.Run(panel, corpus);
                await UrlSecurityTests.RunAsync(panel, corpus);
                ProcessorTests.Run(panel, corpus);
                await RoutingTests.RunAsync(corpus);
                await ActionTests.RunAsync(corpus);
                await SessionTests.OutboundAsync(corpus);
                SessionTests.Inbound(panel, corpus);
                await RpcUiTests.RunAsync(panel, corpus);
                TextScenarios.Run(panel, corpus);
                await SharedCheckProbes.RunAsync(panel, corpus);
                await SharedViewProbes.RunAsync(panel, corpus);
                await NodeTests.RunAsync(panel, corpus);
                ProcessorTests.Boundaries(panel, corpus);
                ProcessorTests.Timing(panel, corpus);
                RunRendererLimits();
                await IntegratedLifetime.RunAsync(panel);
                integrated = IntegratedChecks.Run(panel, corpus);
                integrated &= await IntegratedViews.RunAsync(panel, corpus);
                NativeEvidence.Emit(new Receipt.Production(IntegrationEvidence.Source()));
            }
            else RunRendererLimits();
            using var smoke = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "Fixtures", "smoke.json"));
            NativeEvidence.Emit(new Receipt.Fixtures(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(smoke))));
            using var assembly = File.OpenRead(typeof(A2UIRouter).Assembly.Location);
            NativeEvidence.Emit(new Receipt.Completed(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(assembly))));
            Environment.ExitCode = integrated ? 0 : 1;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
        }
        finally
        {
            _window?.Close();
            Exit();
        }
    }

    // Opt-in timing on the dispatcher, not a threshold or a native completion receipt.
    private static void ProfileSchema()
    {
        static T Measure<T>(string stage, int count, Func<T> run)
        {
            long allocated = GC.GetAllocatedBytesForCurrentThread();
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            var result = run();
            for (int i = 1; i < count; i++) result = run();
            var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(start);
            long bytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
            Console.WriteLine($"Schema {stage} ({count}): {elapsed.TotalMicroseconds / count:F2} us, {bytes / count} bytes/op");
            return result;
        }

        var registry = Measure("cold registration", 1, () =>
        {
            var catalog = Catalog.FromJson(System.Text.Json.Nodes.JsonNode.Parse("""
                {"catalogId":"profile","protocolVersion":"1.0","components":{"Name":{"type":"object",
                  "properties":{"component":{"const":"Name"},"value":{"anyOf":[
                    {"type":"string","minLength":2},{"type":"integer","minimum":1}]}},
                  "required":["component","value"]}}}
                """)!.AsObject(), new Dictionary<string, Func<ComponentNode, FrameworkElement>>
                {
                    ["Name"] = _ => new TextBlock()
                });
            return NativeCatalog.Create(new(), [catalog], null);
        });
        var surface = registry.Capture("s", "profile");
        var data = System.Text.Json.Nodes.JsonNode.Parse("""{"id":"root","component":"Name","value":"😀a"}""")!.AsObject();
        Measure("first normalization", 1, () => surface.Normalize(data, 0, false));
        Measure("warm normalization", 1000, () => surface.Normalize(data, 0, false));
    }

    private async Task RunAsync(StackPanel panel)
    {
        static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));
        using var router = A2UIRouter.Create(panel.DispatcherQueue, this);
        router.SurfaceCreated += (_, host) => panel.Children.Add(host.RootElement);
        router.Push(Fixture("form.jsonl"));
        router.Push(Fixture("second.jsonl"));
        panel.UpdateLayout();
        Check(panel.Children.Count == 2, "both surfaces");
        var form = router.Surfaces["profile"];
        var input = Descendants<TextBox>(form.RootElement).Single();
        Check(input.Text == "Ada", "initial data");
        var echo = Descendants<TextBlock>(form.RootElement).Single(t => t.Text == "Ada");
        Check(echo.TextWrapping == TextWrapping.Wrap && ReferenceEquals(echo.Style, Resources["BodyTextBlockStyle"]), "legacy body style");
        router.Push("""{"dataModelUpdate":{"surfaceId":"profile","contents":[{"key":"name","valueString":"Lin"}]}}""");
        Check(input.Text == "Lin" && echo.Text == "Lin", "reactive update");
        var written = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var model = router.DataModel.GetOrCreate("profile");
        using var subscription = model.Subscribe("/name", () =>
        {
            if (model.ReadString("/name") == "Sam") written.TrySetResult();
        });
        input.Text = "Sam";
        await written.Task.WaitAsync(Timeout);
        var password = Descendants<PasswordBox>(form.RootElement).Single();
        var edited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var pinSubscription = model.Subscribe("/pin", () =>
        {
            if (model.ReadString("/pin") == "synthetic") edited.TrySetResult();
        });
        password.Password = "synthetic";
        await edited.Task.WaitAsync(Timeout);
        Check(form.GetSnapshot()["dataModel"]!["pin"]!.GetValue<string>() == "[REDACTED]", "redaction");
        var button = Descendants<Button>(form.RootElement).Single(b => b.Content is TextBlock { Text: "Save" });
        var peer = FrameworkElementAutomationPeer.CreatePeerForElement(button);
        ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
        var action = await _action.Task.WaitAsync(Timeout);
        Check(action.Name == "save" && action.SurfaceId == "profile" && action.SourceComponentId == "send", "action identity");
        Check(action.Context?.ToJsonString() == """{"name":"Sam"}""", "action scope");
        router.Push("""{"deleteSurface":{"surfaceId":"status"}}""");
        Check(router.Surfaces.Count == 1, "delete");
        router.ResetAll();
        Check(router.Surfaces.Count == 0 && router.DataModel.Read("profile", "/name") == null, "reset");
        model.Write("/name", "stale");
        Check(input.Text == "Sam", "detached subscriptions");
        panel.Children.Clear();

        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
        using var defaults = A2UIRouter.Create(panel.DispatcherQueue);
        defaults.Push("""
            {"beginRendering":{"surfaceId":"one","root":"unknown"}}
            {"surfaceUpdate":{"surfaceId":"one","components":[{"id":"unknown","component":{"Experimental":{}}}]}}
            """);
        panel.Children.Add(defaults.Surfaces["one"].RootElement);
        panel.UpdateLayout();
        Check(Descendants<TextBlock>(panel).Any(t => t.Text == "Unsupported component: Experimental"), "localized fallback");
        var diagnostics = new List<(A2UILogLevel Level, string Message)>();
        void Record(A2UILogLevel level, string message) => diagnostics.Add((level, message));
        using var guarded = A2UIRouter.Create(panel.DispatcherQueue, diagnostic: Record, localize: key => key);
        guarded.Push("""
            {"surfaceUpdate":{"surfaceId":"private","components":[{"id":"choice","component":{"Experimental":{}}}]}}
            {"beginRendering":{"surfaceId":"private","root":"choice"}}
            """);
        var fallback = guarded.Surfaces["private"].RootElement;
        panel.Children.Add(fallback);
        panel.UpdateLayout();
        Check(Descendants<TextBlock>(fallback).Any(t => t.Text == "Unsupported component: Experimental"), "missing override");
        guarded.SurfaceDeleted += (_, id) =>
        {
            if (id == "private") throw new InvalidOperationException("synthetic");
        };
        guarded.Push(Fixture("second.jsonl"));
        var deleted = new List<string>();
        guarded.SurfaceDeleted += (_, id) => deleted.Add(id);
        guarded.ResetAll();
        Check(deleted.Contains("status"), "cleanup after callback failure");
        using var media = new MediaResolver(Record);
        const string url = "https://private.invalid/?token=synthetic";
        Check(!media.IsAllowed(url) && media.TryResolveMediaUri(url) == null, "media policy");
        Check(diagnostics.Any(d => d.Level == A2UILogLevel.Warning && d.Message.Contains("Media blocked")), "media warning");
        Check(diagnostics.All(d => !d.Message.Contains("private") && !d.Message.Contains("synthetic")), "safe diagnostics");
    }

    /// <summary>
    /// Seam checks that need the real dispatcher loop: background-thread Push,
    /// off-thread Dispose, drop counting, and a router-level leak canary whose
    /// wire markers must never reach diagnostics.
    /// </summary>
    private async Task RunSeamChecksAsync(StackPanel panel)
    {
        var diagnostics = new List<(A2UILogLevel Level, string Message)>();
        void Record(A2UILogLevel level, string message) => diagnostics.Add((level, message));
        var telemetry = new RecordingTelemetry();
        int uiThread = Environment.CurrentManagedThreadId;

        // Background-thread Push: parsing happens off the UI thread; the apply
        // must land on it.
        using (var threaded = A2UIRouter.Create(panel.DispatcherQueue, diagnostic: Record, telemetry: telemetry))
        {
            var created = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            int appliedOn = 0;
            threaded.SurfaceCreated += (_, host) =>
            {
                appliedOn = Environment.CurrentManagedThreadId;
                created.TrySetResult(host.SurfaceId);
            };
            _ = Task.Run(() => threaded.Push("""
                {"surfaceUpdate":{"surfaceId":"bg-surface","components":[{"id":"t","component":{"Text":{"text":{"literalString":"ok"}}}}]}}
                """));
            Check(await created.Task.WaitAsync(Timeout) == "bg-surface", "background push");
            Check(appliedOn == uiThread, "background push applied on UI thread");
        }

        // Off-thread Dispose must not throw; cleanup completes on the UI thread.
        var offThread = A2UIRouter.Create(panel.DispatcherQueue, diagnostic: Record, telemetry: telemetry);
        var deleted = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        offThread.SurfaceDeleted += (_, id) => deleted.TrySetResult(id);
        offThread.Push("""{"surfaceUpdate":{"surfaceId":"doomed","components":[{"id":"t","component":{"Text":{"text":{"literalString":"ok"}}}}]}}""");
        await Task.Run(() => offThread.Dispose());
        Check(await deleted.Task.WaitAsync(Timeout) == "doomed", "off-thread dispose cleanup");

        // Work pushed after Dispose is dropped and counted, not silently lost.
        int droppedBefore = telemetry.Dropped;
        offThread.Push("""{"surfaceUpdate":{"surfaceId":"after","components":[]}}""");
        Check(telemetry.Dropped == droppedBefore + 1, "post-dispose push counted");

        // Leak canary: unique markers in every loggable wire position (surface
        // id, component id/name, data-model key/value, unknown envelope kind,
        // malformed JSON) must never appear in captured diagnostics. The
        // unknown-component marker is allowed to reach the UI; only the log
        // stream is guarded.
        var canary = new List<(A2UILogLevel Level, string Message)>();
        void CanaryRecord(A2UILogLevel level, string message) => canary.Add((level, message));
        using (var guarded = A2UIRouter.Create(panel.DispatcherQueue, diagnostic: CanaryRecord, telemetry: telemetry))
        {
            guarded.Push("""
                {"surfaceUpdate":{"surfaceId":"CANARY-SURFACE-7f3a","components":[{"id":"CANARY-COMP-2b9c","component":{"CANARY-COMPONENT-4d1e":{}}}]}}
                {"beginRendering":{"surfaceId":"CANARY-SURFACE-7f3a","root":"CANARY-COMP-2b9c"}}
                {"dataModelUpdate":{"surfaceId":"CANARY-SURFACE-7f3a","contents":[{"key":"CANARY-KEY-9a4b","valueString":"CANARY-VALUE-5c8d"}]}}
                {"CANARY-KIND-8j2k":{"deleteSurface":{"surfaceId":"CANARY-SURFACE-7f3a"}}}
                {"truncated CANARY-MALFORMED-1d5e
                """);
            Check(guarded.Surfaces.ContainsKey("CANARY-SURFACE-7f3a"), "canary surface applied");
            // Non-vacuous: the guarded log paths must actually run.
            Check(canary.Any(d => d.Message == "[A2UI] Unknown envelope kind; skipping"), "canary unknown-envelope log");
            Check(canary.Any(d => d.Message == "[A2UI] dropping malformed JSONL line"), "canary malformed log");
            foreach (var (level, message) in canary)
                Check(!message.Contains("CANARY"), $"canary leak: {level} {message}");
        }
        await SessionTests.DispatcherShutdownAsync(panel);
    }

    private sealed class RecordingTelemetry : IA2UITelemetry
    {
        public int Dropped;
        public void Push(string surfaceId, string kind, int messageCount) { }
        public void Action(string surfaceId, string actionName, string? sourceComponentId) { }
        public void UnknownComponent(string surfaceId, string componentName, string componentId) { }
        public void MediaBlocked(string surfaceId, string url, string reason) { }
        public void DispatchDropped() => Interlocked.Increment(ref Dropped);
    }

    public void Raise(A2UIAction action) => _action.SetResult(action);

    private static IEnumerable<T> Descendants<T>(DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

    private static void Check(bool condition, string operation)
    {
        if (!condition) throw new InvalidOperationException(operation);
    }
}
