# Native A2UI v0.8 and 1.0 Basic catalog preview

Version 0.8 remains the default. The opt-in 1.0 preview registers 18 Basic
controls and 14 functions. The runtime provides `@index` separately. Registration
does not authorize a function call, remote media or model disclosure.

By default the router rejects an invalid component tree. A local host can set
`VersionOneHost.ShowInitialFallbacks` to show an inert layout for an unknown
Basic type or cycle during non-strict initial creation. Only static containers
render. No rejected definitions become live. Send a complete valid replacement
to recover. A bad update never replaces a live tree.

### Build from source

Place a [json-everything checkout](https://github.com/json-everything/json-everything/tree/13fe1f8f63cfc878650efa0c6951c5b74b438d93)
beside the openclaw-windows-node checkout. CI uses commit
`13fe1f8f63cfc878650efa0c6951c5b74b438d93`. For an exported renderer or a different
checkout layout, set `$env:JsonEverythingRoot` to the absolute path of that source
root. No published json-everything binaries are used. Keep `Directory.Build.rsp`
and `JsonEverything.targets` in the export: they restrict the sibling's multi-target
CLI build to .NET 10 without editing its projects.

On Windows x64 with .NET SDK 10.0.405 and the Windows SDK, run these
commands from this directory. The two app projects are unpackaged.
Use an isolated interactive desktop for the last two commands.

```powershell
dotnet build A2UI.slnx -c Release
dotnet test Tests/Contract.Tests -c Release
dotnet run --project Tests/WinUI.Tests -c Release
dotnet run --project Sample -c Release
```

The sample loads `Sample/Fixtures/form.jsonl`. Select Update to change Ada
to Lin. Edit Name, enter a synthetic PIN and select Save. Only the name
belongs in the recorded context. Add a second surface, reset, then reload
the form. Clear Record actions to reload without a sink. Close the window
to dispose the renderer.

## Host a surface

Reference A2UI.WinUI from a WinUI 3 app targeting
`net10.0-windows10.0.22621.0`. Initialize XamlControlsResources in the app.
The single A2UI.WinUI assembly includes the protocol, model and native controls.

```csharp
using A2UI.WinUI.Hosting;

// In the window constructor, after creating a StackPanel named panel:
var renderer = A2UIRouter.Create(DispatcherQueue);
renderer.SurfaceCreated += (_, host) => panel.Children.Add(host.RootElement);
Closed += (_, _) => renderer.Dispose();
renderer.Push(jsonl);
```

Keep one router per window. Track roots by surface ID and detach them on
SurfaceDeleted as in Sample/Program.cs. Call ResetAll to reuse the router.
Pass an IActionSink to receive scoped actions. No sink means no delivery.

Threading: create the router on the UI thread. Push is thread-safe: it
parses on the calling thread and applies on the UI thread. Dispose is safe
from any thread. On the UI thread it cleans up synchronously; off it, the
router stops accepting work immediately and surface cleanup completes
asynchronously on the UI thread. Work that cannot run, because the
dispatcher rejected it or the router was disposed first, is dropped and
counted through IA2UITelemetry.DispatchDropped; synchronous drops are also
logged as warnings. Shutdown-race drops (queued before Dispose, run after)
are counted only.

Diagnostics and telemetry are optional.
Pass `diagnostic: (level, message) => ...` to filter sanitized messages by
`A2UILogLevel` (Debug, Info, Warning or Error). The callback may run on a
background thread and must not throw.
GetSnapshot redacts secret model paths, not arbitrary component literals.
Never include credentials in definitions, identifiers or sample data.

### Read untrusted JSONL on a worker

Use one ordered reader per authenticated connection. Choose a frame allowance
for the transport and apply it before decoding. This example accepts UTF-8
without a BOM, counts bytes across fragmented reads and stops the reader on
an oversized frame or invalid encoding. Supply `maxLineBytes` from trusted
configuration.

```csharp
static async Task ReadFramesAsync(Stream stream, int maxLineBytes, Action<string> push,
    CancellationToken cancellation)
{
    ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxLineBytes);
    var utf8 = new System.Text.UTF8Encoding(false, true);
    var buffer = new byte[8192];
    var frame = new byte[maxLineBytes];
    int used = 0;
    void Flush()
    {
        cancellation.ThrowIfCancellationRequested();
        if (used != 0) push(utf8.GetString(frame, 0, used));
        used = 0;
    }
    int count;
    while ((count = await stream.ReadAsync(buffer.AsMemory(), cancellation)) != 0)
    {
        for (int i = 0; i < count; i++)
        {
            byte b = buffer[i];
            if (b == '\r' || b == '\n') { Flush(); continue; }
            if (used == frame.Length) throw new InvalidDataException("Incoming JSONL frame too large.");
            frame[used++] = b;
        }
    }
    Flush();
}
```

Start the reader with
`await Task.Run(() => ReadFramesAsync(stream, maxLineBytes, renderer.Push, ct), ct)`.
On cancellation or framing failure, close the stream and dispose the connection's
router. Report the transport failure without logging the frame. Dispose drops
queued work, so keep the router alive while accepted updates should still run.

Worker `Push` parses each line and schedules UI work. Returning does not mean
the UI has applied it. Pace the sender and bound the session lifetime. Retire
unused surfaces promptly. A frame allowance cannot bound the dispatcher backlog,
the cumulative data from many small writes, or total native memory. The
10,000-node default applies per surface.

## Authorize remote media

WinUI blocks remote media by default. Unlike Web, SwiftUI and Flutter,
WinUI requires host approval because an agent can otherwise cause requests
from the user's network without a click. This is a Windows policy, not an
A2UI protocol requirement.

Use `MediaPolicy` from `A2UI.WinUI.Rendering`. Supply exact host names
from trusted application configuration, never from a surface or agent.
For an image at `https://images.example/photo.png`, use:

```csharp
using var router = A2UIRouter.Create(dispatcher, mediaPolicy: new MediaPolicy
{
    AllowedHosts = ["images.example", "video.example"]
});
```

The router owns the resolver. It copies the host list at creation.
The resolver compares names without regard to case. Approval covers all
HTTPS ports on that host, not subdomains. Supply names without schemes,
ports, paths or wildcards. To diagnose blocked requests, pass a
`diagnostic` callback to `Create`. Warnings include reasons such as
`MediaHostNotAllowed` without the URL.

If your app accepts requests to arbitrary HTTPS hosts, use
`MediaPolicy.AnyPublicHttps` instead. This permits tracking and disclosure
of data in URLs. You can pass the policy to `Create` or own the resolver:

```csharp
using var media = new MediaResolver(MediaPolicy.AnyPublicHttps);
using var router = A2UIRouter.CreateWithResolver(dispatcher, media);
```

Dispose the router before the resolver. For resolver diagnostics, pass
`logger` to the resolver constructor. Existing apps can still call
`AllowHost` on their own resolver.

Both policies use direct image connections without a system proxy.
The resolver rejects non-public DNS answers, connects to a checked address
and refuses redirects. It limits remote images to 8 MiB and inline
`data:` images to 2 MiB. These limits apply to image bytes, not decoded pixels.

For audio and video, Windows resolves names and handles playback itself.
The resolver rejects known loopback names and non-public IP literals.
It cannot enforce image connection or download limits on playback.
Even with `AnyPublicHttps`, a playback host can resolve to a private address.
Prefer explicit hosts for agent-authored surfaces.

### Mark URL properties in host catalogs

A trusted host can configure `UrlProperties` on `PermissiveUrlSecurityPolicy`
or `AllowlistUrlSecurityPolicy`. The map selects an exact catalog ID, component
type, and top-level property name. It does not edit the catalog or agent messages.

Non-`none` values replace the top-level catalog context. `null` and `None` do
not clear an existing mark. Arrays and objects inherit the host context into
unmarked descendants. Explicit nested annotations remain in force. Invalid
keys and unsupported targets are rejected during policy creation or catalog
registration. Overrides for an unregistered catalog remain valid for a later
`AddCatalog` call.

Filtering happens after binding resolution and before `ComponentProps` receives
a value. Each router keeps its own policy-scoped plan cache. Native media and
transport checks remain unchanged. See the [host guide](../docs/v1.0/getting-started.md#mark-third-party-url-properties)
and the [API contract](../specs/urlProperties-api.md).

The Windows App SDK brings WebView2 transitively. The renderer does not use it.

## Try 1.0 alongside 0.8

In the sample, select **1.0 Text**, **Update Text**, then **Delete Text**.
The separate greeting shows Ada, changes to Lin, then disappears. The 0.8
form stays mounted. The three `Sample/Fixtures/greeting*.jsonl` files contain
the exact messages.

For local rendering, add this code before the first `Push` in the example above:

```csharp
var views = new Dictionary<string, Microsoft.UI.Xaml.FrameworkElement>();
renderer.EnableVersionOne(new VersionOneHost());
renderer.VersionOneCreated += view =>
{
    views.Add(view.SurfaceId, view.Root);
    panel.Children.Add(view.Root);
};
renderer.SurfaceDeleted += (_, id) =>
{
    if (views.Remove(id, out var root)) panel.Children.Remove(root);
};
```

Version 1.0 uses the exact string `"1.0"`. Each message contains one operation.
Missing children can arrive in a later message. Delete a surface before reusing
its ID. There is no renderer-owned definition or surface-count cap.

### Renderer limits

`A2UIRouter` owns a `RendererLimits` object. Pass it when creating the router:

```csharp
var limits = new RendererLimits
{
    MaxExpandedNodes = 10_000,
    MaxDepth = 50,
    MaxNodes = 10_000,
    MaxArrayIndex = 10_000,
    MaxDynamicValueDepth = 1_000,
    MaxDynamicChildListSize = 10_000,
    MaxAgentCallCacheEntries = 256,
};
using var router = A2UIRouter.Create(DispatcherQueue, limits: limits);
```

Every supplied value must be a positive integer. `MaxNodes` has its own
10,000 default and does not inherit a custom `MaxExpandedNodes`. The defaults
are shown above. There is no `Infinity` or nullable unlimited mode. Strict and relaxed validation use
the same effective limits. Closed topology rejects excessive expanded graphs;
live resolution instead omits occurrences beyond `MaxNodes`, reports
`MAX_NODES_EXCEEDED` once per truncation episode, and retries omitted parents
when rows shrink. Each static or templated child list retains its own
configured prefix. The complete declared graph still undergoes validation.
WinUI applies the wire depth of 50 to [constructed v1.0 models](../docs/v1.0/protocol.md#component-graph)
to protect recursive JSON operations. The model root has depth zero.

The router does not retain the old 2,000-definition/occurrence policy, the
64-surface cap, the 1,024 array-index cap, or legacy WinUI compatibility
shims. v0.8/v0.9 support is unchanged. Action/RPC delivery queues, host
schema-validation guards, regex/parser timeouts, and native URL/media security
policies are separate host concerns, not upstream graph limits.

## Register host catalogs

Use `A2UI.WinUI.Hosting` to define a component once and reuse it across catalogs.
A builder runs on the UI thread. Return a fresh, unparented element for each occurrence.

```csharp
var caption = new ComponentImplementation("Caption",
    ComponentSchema.Object(required: [Property.DynamicString("text")]), node =>
    {
        var label = new TextBlock();
        node.Props.Observe("text", value => label.Text = value?.ToString() ?? "");
        return label;
    });
var example = new Catalog("example", [caption]);
renderer.EnableVersionOne(new VersionOneHost { Catalogs = [BasicCatalog.V1, example] });
```

Omit `Catalogs` for Basic alone. An explicit list replaces that default.
Select the surface default with `catalogId` and override it on a component
with `@catalogId`. Registration order never selects the default.
The standalone sample imports Caption from a separate library. Its Host catalog
command combines a Basic Text heading and a row template inside Frame.

For an existing local document, use `Catalog.FromJson(document).WithComponent("Caption", builder)`.
WinUI supports a subset of JSON Schema 2020-12. JsonSchema.Net 9.7.3 checks
local constraints, including string length, property counts, exclusive bounds
and `multipleOf`. WinUI resolves local and bundled references and determines
which branches contribute children, bindings and defaults. An unsupported
assertion such as `prefixItems` rejects the whole catalog at import.
The error identifies the field. Partial rendering does not bypass this check.

The host decides whether to render a partial catalog. The catalog document
cannot opt in. By default, registration requires a builder for every component.
To inspect a catalog before all builders are ready, configure the host:

```csharp
var preview = Catalog.FromJson(document);
renderer.EnableVersionOne(new VersionOneHost
{
    Catalogs = [preview],
    PartialCatalogIds = [preview.Id]
});
```

List the catalog in `Catalogs` or register it with `AddCatalog`. Its ID alone
does not register it. WinUI still validates declared components without
builders, even in strict mode. It does not advertise incomplete catalogs.

For undeclared types, the host must separately set `AllowUnknownComponents`
to `true` and use relaxed validation. Strict validation rejects them.
`Fallbacks.Error` handles missing builders and permitted unknown types.
`Fallbacks.Pending` handles late definitions, including a root when
`createSurface` omits `components`. Return a new native element each time or
null for no view. `PendingInfo.ParentComponentType` and `ErrorInfo.Error` expose
the upstream-shaped parent and error payloads; existing WinUI fields remain
available. See **Partial catalog** in the sample.

`ToJson()` returns a detached
document without executable code. If registration fails, correct the indicated
entry and retry. No partial set becomes visible.

```csharp
var combined = BasicCatalog.V1.Derive("combined",
    [Catalog.Keep("Text"), Catalog.Add(caption)], [Catalog.Keep("formatNumber")]);
renderer.AddCatalog(combined);
var capabilities = renderer.GetRendererCapabilities();
```

Use typed selections to combine libraries without registering the originals:

```csharp
var report = Catalog.Compose("report",
    [BasicComponents.Text, BasicComponents.Column, example.Components["Caption"]],
    [BasicFunctions.FormatNumber]);
var compact = report.Select("compact", [ComponentSelection.Keep("Text")], []);
```

For `Select` and `Derive`, omitted lists retain all entries of that kind.
Empty lists retain none. `renderer.Catalogs` returns a registration-order
snapshot, including catalogs that the renderer cannot advertise.
Additions affect future surfaces and compatible active v1.0 surfaces on their
next component update. Existing occurrences keep their bindings until that
update; incompatible catalog versions remain isolated. Reset removes surfaces
but keeps catalogs.
Query capabilities on the owning UI thread. Only request inline documents
when the agent accepts them. The host decides whether to send the result.

Use `FunctionImplementation` for a bounded pure local function or an explicit
agent route. For an imported declaration, use `WithFunction`. The schema
alone grants no execution rights. Incomplete catalogs are not advertised.

Use `node.ObserveChildren` to arrange child views by property name. The
renderer resolves child references and template rows. Use `node.Props.TryWrite`
for direct bindings and `node.InvokeAsync` for an authored action property.
Register native handler removal with `node.OnDispose`. Stop asynchronous work
when `node.Lifetime` is canceled. Do not block or reenter the router in callbacks.

### Read and observe an occurrence

A trusted component can read the entire surface model, not just its declared
properties. Use `node.Read("id")` for a sibling, `node.Read(".")` for this
row and `node.Read("/totals")` for an absolute path. Invalid JSON Pointer
escapes throw `FormatException`. A snapshot has state `Missing`, `Null`,
`Value` or `Retired`. Its JSON is detached. `node.Index` is the innermost
zero-based template index, or null outside a template or after retirement.

```csharp
node.ObserveData("name", data =>
{
    label.Text = data.State == ComponentDataState.Value ? data.Value?.ToString() ?? "" : "";
});
```

Observers get the initial snapshot and changed values until the occurrence
retires. Use `node.Metadata` for component metadata and `node.SurfaceMetadata`
for surface metadata. Both return detached copies. To read one extension,
use `node.TryGetExtension("tag", out var value)`. Pass `surface: true` for a
surface extension. True with a null value means the key is present.

Use `node.FindComponent("chart")` or `node.FindComponent(node.ComponentId)`
on the UI thread after commit. The result contains the resolved `CatalogId`
and a detached normalized `Definition`. A builder can see only the previously
committed graph, not the pending update. Missing IDs and retired callers
return null. A repeated ID identifies one definition, not a row or control.
Use `ObserveChildren` for placement, not lookup.

```csharp
node.ObserveMetadata(meta => ShowReview(meta?["extensions"]?["reviewed"]));
bool changed = node.TrySetExtension("reviewed", true);
```

Register the observer during construction. Write only from an active
interaction, not from an observer. Use `TryRemoveExtension("reviewed")`
to remove the key or `TrySetMetadata(null)` to clear the envelope.
Removing the last key clears the envelope. Pass `surface: true` to any
of these APIs for surface state. Writes copy JSON, validate extension
identifiers and accept only an optional `extensions` object. Invalid,
unchanged and inactive writes return false without notification.

Repeated rows share edits to their definition. A changed incoming host
definition starts with its own metadata and retires the old view. An
identical replay, a rejected update or a new occurrence of the same
definition keeps the edits. Surface edits survive component replacement
but not surface deletion. Observers receive detached initial and changed
values until retirement. These edits never change the authored snapshot,
catalog, model, action or transport metadata. Nothing persists or syncs.

Subscribe to `node.ObserveDiagnostics` in the builder for this occurrence's
binding and action outcomes. Initial binding diagnostics arrive on activation.
The callback receives only the operation and reason, not a model path, payload
or peer detail. It cannot suppress protocol errors. Keep it nonblocking and
do not reenter the renderer. For connection-wide diagnostics, see
[Monitor a version 1.0 connection](#monitor-a-version-10-connection).

### Handle actions

Use `await node.InvokeWithResultAsync("action")` when the authored function
has a result. Inspect `Status` before reading `Value`: `Succeeded` can have
a null answer. `Failed` can carry a local `Reason`, including `Timeout` or
`DisclosureDenied`. A peer error is not a local cancellation. Function-call
retirement cancels pending work with `Cancelled`; an event already being
resolved remains surface-bound across component replacement, and surface
deletion or reset cancels it. Neither cancellation nor timeout undoes a
request already sent. The Boolean and result APIs share the same checks,
activation, function routing and disclosure policy.

For an interactive search, pass resolved data rather than an expression:

```csharp
var result = await node.CallAgentAsync("search", new JsonObject { ["query"] = input }, token);
if (!token.IsCancellationRequested && !node.Lifetime.IsCancellationRequested && result.Succeeded)
    ShowMatches(result.Value);
```

Cancel the previous search token when input changes. Each call has a
distinct ID. A late reply cannot complete another call. Cancellation does
not retract an enqueued effect. Do not automatically retry. Use
`catalogId:` to override the surface default. Local functions are never
forwarded. Connected hosts allow protocol fallback by default. For an
allowlist set `AgentRouting = AgentRoutingMode.ExplicitOnly` and use
`DeclareAgentFunction` or `ConfigureAgentRouting` before mounting.
Checks, caller restrictions, activation, argument defaults and validation,
capacity and disclosure still apply. Strings and objects such as
`{"@path":"/name"}` remain data.

For an event you construct during an interaction, call `TryDispatchEvent`
on the UI thread. Pass the event name, not a property name:

```csharp
bool queued = node.TryDispatchEvent(commandName, new JsonObject { ["row_id"] = selectedRow.Id });
bool dismissed = node.TryDispatchEvent(dismissalName); // context: {}
bool selected = node.TryDispatchEvent("select", new() { ["id"] = selectedRow.Id },
    metadata: new() { ["extensions"] = new JsonObject { ["origin"] = "row" } },
    userMessage: "Selected a row");
```

The renderer copies the JSON object into `action.context` as data. It does
not evaluate paths or calls. The four-argument overload also copies action
metadata and a literal user message. Invalid metadata prevents enqueue. Pass
null for either omitted object. The optional second argument to `InvokeAsync`
is metadata, not context. Both paths use the mounted component and surface
IDs, the host clock, validation checks and the session disclosure policy.
A blank name, inactive or disposed node, blocking or pending check, missing
peer, denied disclosure or rejected enqueue returns false. True means only
that the peer queued the event. See `Sample/Controls/RowButton.cs`.

## Test a renderer extension

These are internal test seams, not a stable package API. Start with
`Tests/WinUI.Tests/TextTests.cs`. It uses the real Text factory and a test-only
Card. Push the following lines one at a time through the enabled router:

```jsonl
{"version":"1.0","createSurface":{"surfaceId":"greeting","catalogId":"https://a2ui.org/specification/v1_0/catalogs/basic/catalog.json","dataModel":{"name":"Ada"},"components":[{"id":"root","component":"Text","text":{"@path":"/name"}}]}}
{"version":"1.0","updateDataModel":{"surfaceId":"greeting","path":"/name","value":"Lin"}}
{"version":"1.0","deleteSurface":{"surfaceId":"greeting"}}
```

Expect Ada, then Lin in the same TextBlock. After deletion, expect no view
or subscriptions. For an isolated test, add a static method with signature
`[CardTest("Name")] internal static Task RunAsync(StackPanel panel)` in the
card's own test file. Use `CardHarness.Create` with the real factory and a
dictionary of named sibling factories. Production Text is already registered.
Never substitute the subject. Detach all views before returning. The selector
rejects missing and duplicate names. A selected run cannot supply a full log.

```powershell
$env:A2UI_CARD = 'Text'
try { dotnet run --project Tests/WinUI.Tests -c Release }
finally { Remove-Item Env:A2UI_CARD }
dotnet test Tests/Contract.Tests -c Release --filter FullyQualifiedName~ProbeFunctionTests
```

For a function, follow `Tests/Contract.Tests/ProbeFunctionTests.cs`. Register
only in the test's `PureFunctions` instance. Inject locale, time zone and clock.
Check typed arguments, then change the watched path and check the new value.
Neither kind of test needs a runner edit or a production registration.

When the function schema specifies `DynamicBoolean`, declare the argument on
`PureFunctions.Register`. For example, `dynamicBooleans: [("flag", false)]`
converts one resolved value. Use `[("values", true)]` for array elements.
The handler receives booleans, not validation objects. Omitted optional
arguments stay absent. Do not declare untyped arguments this way.
See `Tests/Contract.Tests/SharedCallTests.cs` for recording examples.

- A `ComponentFactory` validates a definition, lists child IDs in order and
  creates one view per occurrence. Use `ChildTemplate.FromChildren` for a
  repeater. Read `MountedComponent.Children` and handle `ChildrenChanged`.
  See the Repeater and Editor test doubles in `Tests/WinUI.Tests/SlotTests.cs`.
- For a weighted axis, use each child's `SlotLength` as the Grid column
  width or row height. Positive weights divide space left after automatic
  sizing. Keep the placeholder in its original cell. On `SlotFilled(i)`,
  read `Children[i].SlotLength` again. See `SlotTests.Sizing` for a parent
  that mounts real Text siblings at two widths.
- Use `Bind` for model changes. Suppress edit handlers while applying a model
  value. Use `Write` only for user changes, with the original relative path.
  Use `Own` for leases that must end when the occurrence detaches.
- Pass media policy to the router, not to a navigation callback. Use
  `MountedComponent.LoadImageAsync` with cancellation and `ResolvePlayback`
  for playback. Own cancellation, stale-result checks and release per mount.
  Run `A2UI_CARD=MediaPolicy` via the selector above for synthetic checks.
- Use WinUI resource keys and `RendererStrings.Get` for library strings.
  Let `MountedComponent.ApplyAccessibility` bind explicit automation properties.
  Do not import legacy theme payloads or use a one-time name for a reactive label.
- Observe `Checks` and `ChecksChanged`. Use `InvokeAsync` for actions.
  Leave activation and disclosure decisions to the host. See the recording
  peer and test action source in `Tests/WinUI.Tests/SessionTests.cs`.

Reserved paths below are relative to this directory. Replace `Name` with
one listed name, preserving case. Do not create production registrations,
package references or shared fixture manifests in a card.

| Kind | Implementation | Test | Fixtures |
| --- | --- | --- | --- |
| Control | `Rendering/Renderers/Name.cs` | `Tests/WinUI.Tests/NameTests.cs` | `Tests/WinUI.Tests/Fixtures/Name/` |
| Pure function | `Expressions/Functions/Name.cs` | `Tests/Contract.Tests/NameTests.cs` | `Tests/Contract.Tests/Fixtures/Name/` |

Controls: Icon, Divider, Image, Video, AudioPlayer, Row, Column, List, Card,
Tabs, Modal, Button, TextField, CheckBox, ChoicePicker, Slider, DateTimeInput.

Functions: required, length, numeric, email, and, or, not, formatNumber,
formatCurrency, formatDate, pluralize. Use the injected locale, time zone
and clock. These paths reserve names only. The sizing probe is not a
production Row or Column. Wait for human review before handoff.

### Frozen worker contract (Phase 1B)

Each name above reserves exactly its three paths in the table. Keep the wire
case in filenames even for functions. Prefer a distinct internal type such as
`IconAdapter` to avoid shadowing WinUI types. Both test projects copy files
under their own `Fixtures/Name/` to the same path under
`AppContext.BaseDirectory`. Read them there, not from the checkout. Use a
unique selector or fully qualified test name. A successful selection prints
`CARD ONLY: Name` or the expected nonzero xUnit count. If discovery fails,
check spelling and duplicate selectors. Do not patch the entry point.

The integrator owns everything outside these paths, including catalog
registration, declarations, package inputs, shared tests and manifests.
Freeze the following internal interfaces for workers, not for package clients:

- Supply a `ComponentFactory` with validation, ordered references and creation
  callbacks. Include a template callback for repeated children. Register the
  subject only via `CardHarness.Create` in its test. Use the slot events above.
- Use `MountedComponent.BindProperty` and `WriteProperty` for named editable
  properties. Only a live path is writable. Apply native changes inside one
  `InputGuard.Apply` per occurrence. Ignore events while `Applying`. For a
  deferred native notification also compare the current value before writing.
  Call `Own(new RendererCleanup(...))` to detach handlers. See the scoped
  Editor in `SlotTests`. Do not hold controls by definition ID.
- Read the initial `Checks`, then handle `ChecksChanged`. Pending is not a
  pass. Leave action context, activation and disclosure to `InvokeAsync` and
  the session. Keep the default denial, including for sensitive full models.
- Use the existing `PureFunctions.Register` handler shape
  `(FunctionEnvironment, JsonObject) -> JsonNode?` in a private test registry.
  Use `Evaluation.Resolve` for nested calls and paths. Test the real handler,
  not a sibling's predicted answer. Registration for production waits for
  integration.

Return a minimal failing example if a shared contract is missing. Do not
copy a legacy renderer or change a shared file to unblock one card.

### Reuse audit before card assignment

Both versions call `NativeText.Create` in `DisplayRenderers.cs` for wrapping,
WinUI styles and fallback. Legacy Text watches plain text and reads
`usageHint`. The 1.0 factory owns body, caption and safe Markdown inlines.
`Program.cs` checks the legacy echo. `TextTests.cs` checks identity, updates,
caption, automation and cleanup.

The other helpers below are available now and called by 0.8. They are not
1.0 adapters. Use resolved values and native callbacks, not a fabricated
`RenderContext`. The source classes live in `Rendering/Renderers/`.
Run the `LegacyReuse` selector for the native characterization and the
unfiltered harness for the legacy form and scoped Editor.

| Card | 0.8 owner and reusable code | New or different in the adapter |
| --- | --- | --- |
| Icon | DisplayRenderers: `IconRenderer.CreateIcon` and `MapName`, including unknown glyph | Bind name and reactive accessibility. |
| Image | `ImageRenderer.ApplyFit`, `ApplyUsageHint`, `WrapImage`, `BindSource` | Apply fit after variant sizing. Keep `scaleDown` inside a down-only Viewbox. Pass `mount.LoadImageAsync` and own the returned cleanup. Never create a second resolver. |
| Video | `VideoRenderer` now uses `NativePlayback.Create`, `SetSource`, `Release` | Pass `mount.ResolvePlayback`, own release and load poster through image policy. |
| AudioPlayer | `AudioPlayerRenderer.StyleCaption` and the same `NativePlayback` helpers | Update caption presence even when initially empty. |
| Row | ContainerRenderers: `RowRenderer` uses `ContainerHelpers.Stack`, `ApplyAlignment`, `ApplyDistribution` | Map justify and align. Stretch is not space distribution. Use Grid columns for weights. |
| Column | `ColumnRenderer` uses the same helpers with vertical orientation | Use Grid rows for weights. A StackPanel cannot split remaining height. |
| List | `ListRenderer.CreateList` builds the scroll host, layout and repeater | Supply an occurrence template. Legacy ID caching would reuse one view for repeated rows. |
| Card | `CardRenderer.CreateBorder` with native default padding and brushes | Retain the late slot host. Never attach its child twice. |
| Tabs | `TabsRenderer.CreateTabs` and `CreateTab` | Bind titles from tabs, localize fallback and release removed slots. |
| Modal | `ModalRenderer.CreateTrigger` and `CreateDialog` | Map trigger and content. Own open lifetime, deletion and focus return. |
| Divider | `DividerRenderer.CreateLine` with axis and resource brush | Use native spacing. Prove both axes in high contrast. |
| Button | InteractiveRenderers: `ButtonRenderer.CreateButton` with accent option | Map all variants. Use checks and mounted actions, not the 0.8 sink. |
| TextField | `TextFieldRenderer.CreateField` and `InputGuard` | Bind value and placeholder. Number input still writes strings. Masking does not authorize disclosure. |
| CheckBox | `CheckBoxRenderer` uses `InputGuard`. Construct a native CheckBox directly. | Bind label and boolean. Write once to the originating scope. |
| ChoicePicker | `MultipleChoiceRenderer.CreateComboBox`, `CreateListView`, `SelectSingle`, `SelectMultiple` and `InputGuard` | Map variants, filtering and options. Handle empty selection explicitly. Write arrays, not the legacy single scalar. |
| Slider | `SliderRenderer.CreateSlider` and `InputGuard` | Convert interval count to frequency. Four steps over 10 to 30 mean 5, not the legacy frequency 4. |
| DateTimeInput | `DateTimeInputRenderer.CreatePickers` and `InputGuard` | Bind bounds and use ISO values. Do not inherit legacy local parsing or output format. |

There is no 0.8 catalog handler for any of these functions. Legacy typed
values cannot evaluate a scoped call. Reuse the evaluator and injected
environment above. Keep new behavior in the named card only.

| Function | Shared input or result contract | Card owns |
| --- | --- | --- |
| required | Resolved value, validation result | Missing and empty values |
| length | String or array, validation result | Unicode length and bounds |
| numeric | Typed number, validation result | Minimum and maximum |
| email | Dynamic string, validation result | Address predicate |
| and | DynamicBoolean elements of `values` | Conjunction |
| or | DynamicBoolean elements of `values` | Disjunction |
| not | DynamicBoolean scalar `value` | Negation |
| formatNumber | Locale and DynamicBoolean `grouping` | Precision, rounding and separators |
| formatCurrency | Locale and DynamicBoolean `grouping` | Currency and fraction defaults |
| formatDate | Locale, time zone and clock | Date input and requested pattern |
| pluralize | Locale and resolved branches | Exact zero, one and two, then locale category and fallback |

These checks do not prove any future control or function. Keep the complete
upstream cases separate from the isolated tests.

## Connect a recording peer

Use a new router for each authenticated connection. Call `EnableVersionOne`
on the UI thread. Set `Peer` to an `IVersionOnePeer` implementation and set
`AllowDisclosure` to a policy that checks the entire message and metadata.
Without both, the router cannot send. To permit `sendDataModel`, also set
`AllowModelSync` for each eligible surface. This includes the complete model
of every opted-in surface in transport metadata. Refuse synchronization if
any field is sensitive. Version 1.0 models do not appear in legacy snapshots.

**Migration for connected hosts:** `EnableVersionOne` now defaults to
`AgentRoutingMode.ProtocolFallback`. With a peer and disclosure callback,
a schema-only function or an undeclared name in a resolved catalog can
produce a request. Strict validation still rejects undeclared names.
Review disclosure approval for the full envelope and metadata. To keep an
allowlist, set `AgentRouting = AgentRoutingMode.ExplicitOnly` and call
`DeclareAgentFunction` before mounting. An explicit
`ConfigureAgentRouting(id, declarations, allowUndeclared: false)` restricts
that catalog even under the default. Local failure never triggers forwarding.
 Use `RegisterAgentCallable` only for operations that the
peer can invoke. Validate resolved arguments. Handlers must return promptly,
honor cancellation and check authority at the point of any side effect.
The host must verify a physical gesture before it permits `OpenUrl`.
The renderer does not open a browser itself.

A successful `TrySend` only confirms queue admission. The default session limit
is 64 concurrent calls. The default call timeout is 30 seconds. Timeout and
disconnect do not prove that an effect stopped. The router does not retry.
Dispose the old router before reconnecting. Never feed old messages to a new router.
See `Tests/WinUI.Tests/SessionTests.cs` for the recording peer.

### Monitor a version 1.0 connection

Set `VersionOneHost.Diagnostic` to a nonblocking, thread-safe callback. Record
the operation and `DiagnosticReason`, not the payload. Do not call back into
the router. A binding can report `MissingData` (absent, not explicit null),
`Pending` or `EvaluationFailed`. A send can report `DisclosureDenied` or
`PeerRejected`. No diagnostic sends another message.

The renderer does not impose a WinUI-only 1 MiB envelope or model-size cap.
A host transport may impose its own explicit resource policy. Disclosure
checks still apply to the complete envelope and metadata.

Read `router.Capacity` on the UI thread. Incoming requests and explicitly
assigned outbound calls each have 16,384 single-use IDs of at most 256 UTF-16
code units. Generated outbound IDs do not consume either history. Rejected
attempts can reserve IDs. `ResetAll()` does not clear them. Check
`IncomingRemaining`, `AssignedRemaining` and `DroppedReplies`. Before
exhaustion, retire the router and authenticated connection together. Never
replay an effect to recover a lost reply.

The Companion adapter sends a tagged 0.8 action through `agent.request`.
It does not establish a bidirectional 1.0 session. No installed Gateway
capability or correlated reply route was verified. Do not use chat for RPC.

## Author typed component properties and calls

Use `BasicShapes` to build the JSON for a component or a function call.
The compiler checks required members, scalar types and enum choices.
For example, bind a number to the model and display the formatted result:

```csharp
var price = new BasicShapes.FormatNumberArgs
{
    Value = CatalogValue<double>.Path("/price"),
    Grouping = true
};
var label = new BasicShapes.TextProps
{
    Text = CatalogValue<string>.Call(price.ToJson()),
    Variant = BasicShapes.TextPropsVariantOption.Caption
}.ToJson();
label["id"] = "priceLabel";
```

`ToJson()` returns a fresh object. Use `BasicShapes.TextProps.Fields.Text.Name`
for the wire name, or `.From(BasicComponents.Text.Schema)` to copy the property
and its original constraints. Local references still need their catalog definitions.
Use `CatalogChildren.Items("a", "b")` for a list or
`CatalogChildren.Template("item", "/rows")` for a repeated child.

For your own 1.0 catalog, run the generator from the renderer source directory.
Compile its output in your application with a reference to A2UI.WinUI.

```powershell
python -B Tests/Conformance/generate_basic.py --catalog partner.json --name PartnerShapes --output PartnerShapes.g.cs
```

Use a separate output file per catalog. Add `--check` to detect stale output.
The generator rejects ambiguous C# names. Open unions and untyped values
remain JSON nodes. The generator does not install builders, grant permissions
or replace validation. Import the original document with `Catalog.FromJson`.
The host still checks constraints, function arguments and catalog references.

## Refresh Basic definitions

After verifying the pinned documents with `import_fixtures.py`, run
`python -B Tests/Conformance/generate_basic.py` from this directory. Review
the generated C# alongside the independent inventory in
`Tests/Conformance/catalog.json`. Use `--check` to detect drift without editing
the checkout. Builds use the checked-in definitions and do not run Python.

## Reproduce pinned checks

The build and offline tests need no checkout of the upstream repository.
Both modes check the production catalog, factories, legacy registry and source
identity. Only the expanded run compares them with imported files. See
[Acceptance and pin review](Tests/Conformance/acceptance.md) for offline TRX
verification, mode switching and candidate comparison.
For the expanded checks, use Python 3.10 or later with PyYAML 6.0.3.
The transcript step requires a trusted upstream checkout and Python 3.12+
with pytest and the pinned Python agent and core dependencies. Set
`$agentPython` to that interpreter. It runs the parser in a temporary archive.
Set `$upstream` to a read-only Git checkout containing the revision in
`Tests/Conformance/upstream.lock.json`. Use a fresh directory outside it.

```powershell
$results = Join-Path $env:TEMP ([guid]::NewGuid())
$corpus = Join-Path $results corpus
python -B -X utf8 Tests/Conformance/import_fixtures.py $upstream $corpus
& $agentPython -B -X utf8 Tests/Conformance/agent_wire.py $upstream $corpus
dotnet test Tests/Contract.Tests -c Release "-p:A2UICorpus=$corpus" --results-directory $results --logger 'trx;LogFileName=corpus.trx'
python -B Tests/Conformance/test_baseline.py $corpus
python -B Tests/Conformance/test_report.py $corpus "$results/corpus.trx"
$env:A2UI_CORPUS = $corpus
$env:A2UI_RECEIPTS = Join-Path $results native.jsonl
try { dotnet run --project Tests/WinUI.Tests -c Release | Tee-Object "$results/native.log" }
finally { Remove-Item Env:A2UI_RECEIPTS }
python -B Tests/Conformance/report.py $corpus "$results/corpus.trx" "$results/winui.jsonl" --native "$results/native.jsonl"
```

Run `--require-integrated` on the same inputs to check every supported case,
production registrations, mounted examples and the build-time source identities.
Check each exit code. Use `--require-phase-1b` to fail on missing foundation
results. Inspect `winui.foundation.json` for whole cases due now, individual
shared assertions, safety checks and gallery stages. A missing test stays
missing. `winui.coverage.json` records the first obligation (`phase`), the
whole-case deadline (`fullPhase`), protocol, runner, dependencies and exact
differences. A shared pass does not change `winui.jsonl`. The strict
`--require-complete` diagnostic includes all unsupported cases, including the
remaining version-isolation difference. It is not a Windows acceptance gate. The manifest distinguishes unsupported cases from out-of-scope
versions in the skip reason. This is not an upstream harness registration.

See [receipt protocol v1](Tests/Conformance/receipts.md) for the two transports,
the schema, test identity rules and examples. Always use fresh output paths.
Do not pass diagnostic stdout or historical RC4 logs to the current reader.

The contract suite checks parsing and component shape for 43 Basic examples.
The native receipt file records surface creation, component errors and actual mounting
separately. A created surface can still have no mounted child. Use a fresh
receipt file from the same renderer binary. Without desktop permission, omit the
native command and `--native`. The upstream schema runner is a separate CI job.

## Pack the library

Set `$env:JsonEverythingRoot` as described in [Build from source](#build-from-source).
From this directory, build and pack:

```powershell
dotnet build A2UI.WinUI.csproj -c Release
dotnet pack A2UI.WinUI.csproj -c Release --no-build "-p:RepositoryCommit=<source-revision>"
```

The package includes the three source-built json-everything assemblies and their
MIT license. The consumer does not need the source checkout. CI runs the same
commands on every pull request and uploads the package as an artifact.
