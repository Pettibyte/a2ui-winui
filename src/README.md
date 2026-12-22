# Native A2UI v0.8 and 1.0 Text preview

Version 0.8 remains the default. The opt-in 1.0 preview renders Text, not the
entire Basic catalog. Schema support does not mean that a control is available.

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

A2UIRouter.Create gives the router its own MediaResolver, disposed with
the router. A2UIRouter.CreateWithResolver renders through a resolver you
own: the router never disposes it, so allow only trusted HTTPS hosts and
dispose it after the router. The default policy blocks remote URLs.
Image requests check resolved addresses. Native audio/video playback performs
its own DNS lookup, so the resolver can only check literal addresses for
those URLs. The Windows App SDK brings WebView2 transitively; the
renderer does not use it.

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
Both versions share the 64-surface limit. Delete a surface before reusing its ID.
A 1.0 surface allows 2,000 definitions and 2,000 mounted occurrences. The native
tree depth limit is 64. Missing children can arrive in a later message.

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
| Image | `ImageRenderer.ApplyFit`, `ApplyUsageHint`, `WrapImage`, `BindSource` | Map variant and description. Pass `mount.LoadImageAsync` and own the returned cleanup. Never create a second resolver. |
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
| TextField | `TextFieldRenderer.CreateField` and `InputGuard` | Bind value and placeholder. Masking does not authorize disclosure. |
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
| pluralize | Locale and resolved branches | Plural categories and fallback |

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

Before mounting a surface, call `DeclareAgentFunction` to allow a specific
outbound function. Use `RegisterAgentCallable` only for operations that the
peer can invoke. Validate resolved arguments. Handlers must return promptly,
honor cancellation and check authority at the point of any side effect.
The host must verify a physical gesture before it permits `OpenUrl`.
The renderer does not open a browser itself.

A successful `TrySend` only confirms queue admission. The default session limit
is 64 concurrent calls. The default call timeout is 30 seconds. Timeout and
disconnect do not prove that an effect stopped. The router does not retry.
Dispose the old router before reconnecting. Never feed old messages to a new router.
See `Tests/WinUI.Tests/SessionTests.cs` for the recording peer.

The Companion adapter sends a tagged 0.8 action through `agent.request`.
It does not establish a bidirectional 1.0 session. No installed Gateway
capability or correlated reply route was verified. Do not use chat for RPC.

## Reproduce pinned checks

The build and offline tests need no checkout of the upstream repository.
For the expanded checks, use Python 3.10 or later with PyYAML 6.0.3.
Set `$upstream` to a read-only Git checkout containing the revision in
`Tests/Conformance/upstream.lock.json`. Use a fresh directory outside it.

```powershell
$results = Join-Path $env:TEMP ([guid]::NewGuid())
$corpus = Join-Path $results corpus
python Tests/Conformance/import_fixtures.py $upstream $corpus
dotnet test Tests/Contract.Tests -c Release "-p:A2UICorpus=$corpus" --results-directory $results --logger 'trx;LogFileName=corpus.trx'
python -B Tests/Conformance/test_report.py $corpus "$results/corpus.trx"
$env:A2UI_CORPUS = $corpus
dotnet run --project Tests/WinUI.Tests -c Release | Tee-Object "$results/native.log"
python -B Tests/Conformance/report.py $corpus "$results/corpus.trx" "$results/winui.jsonl" --native "$results/native.log"
```

Check each exit code. Use `--require-phase-1b` to fail on missing foundation
results. Inspect `winui.foundation.json` for whole cases due now, individual
shared assertions, safety checks and gallery stages. A missing test stays
missing. `winui.coverage.json` records the first obligation (`phase`), the
whole-case deadline (`fullPhase`), protocol, runner, dependencies and exact
differences. A shared pass does not change `winui.jsonl`. The strict
`--require-complete` diagnostic includes all unsupported cases, even the
four intentional differences. It is not a Windows acceptance gate. The manifest distinguishes unsupported cases from out-of-scope
versions in the skip reason. This is not an upstream harness registration.

The contract suite checks parsing and component shape for 43 Basic examples.
The native log records surface creation, component errors and actual mounting
separately. A created surface can still have no mounted child. Use a fresh
log from the same renderer binary. Without desktop permission, omit the
native command and `--native`. The upstream schema runner is a separate CI job.

## Rehearse packages

Run `./Rehearse.ps1 -Revision <source-revision>` in a clean export.
The script builds and tests the export, packs A2UI.WinUI and its symbols,
then builds the sample against the local package in a fresh directory.
It does not publish or launch an app. Use the printed paths to inspect
the packages and run the consumer on an isolated desktop.
