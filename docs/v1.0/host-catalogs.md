# Host catalogs

A catalog is a local 1.0 document that declares component and function names,
their JSON Schemas and the rules that bind them together. The renderer treats
the catalog ID as an opaque string: it never resolves an ID, `$id` or `$ref`
by I/O. A host supplies the document and, optionally, native bindings. Adding
a catalog changes only the consuming assembly; the renderer never learns a
consumer's IDs, schemas, controls, dependencies or policies.

This page is the product definition for catalogs in the WinUI renderer: the
document contract, the authoring API and the validation boundary. For the
shipping how-to, see [Test a renderer extension](../../src/README.md#test-a-renderer-extension).

## What 1.0 requires

Use the pinned [protocol](https://github.com/a2ui-project/a2ui/blob/93730e57acf2d653f9b572da1d2ed094840c03d7/specification/v1_0/docs/a2ui_protocol.md#the-component-catalog)
and [JSON schemas](https://github.com/a2ui-project/a2ui/tree/93730e57acf2d653f9b572da1d2ed094840c03d7/specification/v1_0/json).
The [SDK architecture](https://github.com/a2ui-project/a2ui/blob/93730e57acf2d653f9b572da1d2ed094840c03d7/specification/v1_0/docs/sdks_spec.md)
separates validation and state from framework views. It does not prescribe
C# visibility, a registration method or a plug-in loader.

| Protocol contract | WinUI integration decision |
| --- | --- |
| Catalogs describe components and functions. A catalog ID is an opaque string, not a download address. | Trusted host code supplies local documents and bindings. No discovery, reflection, downloaded code or wire registration. A document is imported once and validated at import. |
| The envelope supplies common fields. The selected schema supplies component properties, typed references and composition restrictions. | Validate before creating controls. The host specifies visual order, not graph validity or how to resolve IDs. |

Follow the production renderers at the same pin:

- On macOS and iOS, SwiftUI's [ComponentImplementation](https://github.com/a2ui-project/a2ui/blob/93730e57acf2d653f9b572da1d2ed094840c03d7/swift/swiftui/Sources/A2UISwiftUI/ComponentImplementation.swift)
  pairs a schema and constraints with a main-actor builder. Core's
  [NodeResolver](https://github.com/a2ui-project/a2ui/blob/93730e57acf2d653f9b572da1d2ed094840c03d7/swift/core/Sources/A2UICore/Resolution/NodeResolver.swift)
  identifies typed references and creates scoped template instances.
- On the web, [Catalog.derive and validationSchema](https://github.com/a2ui-project/a2ui/blob/93730e57acf2d653f9b572da1d2ed094840c03d7/typescript/core/web_core/src/catalog/types.ts)
  separate catalog composition from rendering. React's [view](https://github.com/a2ui-project/a2ui/blob/93730e57acf2d653f9b572da1d2ed094840c03d7/typescript/renderers/react/src/react_component_implementation.ts)
  receives a node and `buildChild`. WinUI can supply mounted child views instead
  of exposing recursive construction.
- On Flutter, `A2uiSurface` builds a `NodeResolver` over the Dart `SurfaceModel`;
  `NodeView` keys subtrees by implementation. Flutter consumes the Dart core's
  catalog model and existing resolver notification path; this commit adds no
  separate Flutter widget implementation.

## Catalog documents

A catalog document is a JSON object with a `catalogId`, an explicit
`protocolVersion: "1.0"` (omission means 0.9 upstream and is rejected), a
`components` map, a `functions` map and optional `title`, `description`,
`instructions`, `metadata` and `$defs`. `Protocol/HostCatalogDocument.cs` owns
admission. It rejects at import rather than silently ignoring a constraint:

- Root keys, component entries and function entries each have a fixed key
  list. Unknown keys, unknown schema keywords and unknown schema types fail.
  The keyword vocabulary is exactly what the matcher enforces.
- A component entry is an `object` schema whose `component` property is a
  `const` equal to the entry name. The name is the wire discriminator;
  `Surface` is reserved. Envelope properties (`@catalogId`, `id`) are not
  component fields.
- `allowedParents` and `allowedChildren` are composition restrictions the
  graph checks enforce; they never relax schema validation.
- A function entry declares `returnType`, optional `allowedCallers` and
  `requiresUserActivation`, which requires `allowedCallers: "rendererOnly"`.
  A declaration alone grants no execution rights.
- `$defs` may hold the `anyComponent` and `anyFunction` selectors. Selector
  entries resolve locally; a selector may not hide a declaration.
- `$ref` targets are limited to the pinned `common_types.json` definitions
  and local leaf definitions in the same document. Dangling, disallowed or
  external references are rejected. A default value containing `$ref` is data.
- Annotations (`description`, `title`, `deprecated`, `x-deprecated-reason`)
  and `metadata.extensions` are retained and copied, never interpreted.

Numbers follow JSON Schema spelling: `minimum`, `maximum`, `minLength`,
`minItems` and friends are exact, and `type: "integer"` uses the exact decimal
integrality test, so `40e-1` is accepted and `4.5` is not.

## Authoring a catalog

Two routes produce a catalog. Declare entries in code with
`ComponentImplementation` and `FunctionImplementation`, or import a shared
document with `Catalog.FromJson` and attach native builders by declared name.
Both routes validate the complete document before returning.

```csharp
using A2UI.WinUI.Hosting;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

// Code-first: the discriminator, required list and $defs selectors are
// completed on import. Property.DynamicString refers to the pinned
// common_types.json definition.
var caption = new ComponentImplementation(
    "Caption",
    ComponentSchema.Object(required: [Property.DynamicString("text")]),
    node =>
    {
        var label = new TextBlock();
        node.Props.Observe("text", value => label.Text = value?.ToString() ?? "");
        return label;
    });

var catalog = new Catalog("example", [caption]);
```

`Catalog.FromJson` imports a document without restating its schema.
`WithComponent` and `WithFunction` return a copy with one entry bound:

```csharp
var frame = new ComponentImplementation(
    "Frame",
    ComponentSchema.Object(
        required: [Property.Child("heading"), Property.ChildList("body")]),
    node =>
    {
        var panel = new StackPanel();
        node.ObserveChildren(children =>
        {
            panel.Children.Clear();
            foreach (var child in children.All) panel.Children.Add(child.View);
        });
        return panel;
    });

var imported = Catalog.FromJson(document)
    .WithComponent("Caption", node => new TextBlock())
    .WithComponent("Frame", node => new StackPanel());
```

A builder receives a `ComponentNode` for one mounted occurrence: `Props`
reads and writes the resolved definition (`Observe`, `TryGetValue`,
`TryWrite`), `ObserveChildren` supplies an ordered snapshot of child views,
`ObserveChecks` reports pending and valid state, `InvokeAsync` dispatches an
authored action, `TryDispatchEvent` queues a named event whose context is
literal JSON copied into `action.context` — no path or call is evaluated —
and `OnDispose` registers cleanup. A `true` return means only that the peer
queued the event, not that it was delivered. Values are detached;
writing one cannot mutate the catalog, another occurrence or the model.

### Derive and compose

`Derive` keeps or adds entries under a new ID. `Compose` combines entries
taken from independent catalogs, copying the `$defs` leaves they reference and
rejecting conflicts instead of inheriting a source catalog's metadata.
`Select` is the selection-list form of the same operation. `Components` and
`Functions` expose the declared entries, including those with no native
implementation, and `ToJson` exports the detached document only.

```csharp
var small = catalog.Derive("example.small", [Catalog.Keep("Caption")]);
var combined = Catalog.Compose("partner.mixed",
    [partner.Components["Caption"], local.Components["Frame"]]);
```

### Generated typed definitions

The pinned Basic catalog ships generated authoring code, refreshed offline from
`src/Protocol/CatalogSources.json`:

```powershell
python -B Tests/Conformance/generate_basic.py          # refresh BasicDefinitions.g.cs
python -B Tests/Conformance/generate_basic.py --check # fail when the checked-in file is stale
```

`--catalog <document> --name <X> --output <Y>` generates the same shapes for any
local 1.0 document. The generator (`catalog_shapes.py`) emits authoring records,
not validators; wire validation stays with the document rules and matcher.

- `BasicDefinitions` (internal) names every declared component and function and
  reads its schema from the imported document.
- `BasicComponents` and `BasicFunctions` expose the entries as
  `ComponentEntry`/`FunctionEntry` values, including declarations with no
  native implementation.
- `BasicShapes` exposes typed records for component properties and function
  arguments: `CatalogValue<T>` is a literal, a `@path` binding or a `@call`;
  `CatalogChildren` is static IDs in presentation order or one repeated
  template; `CatalogField<T>.From` copies the original property schema,
  constraints and references included.

```csharp
var text = new BasicShapes.TextProps
{
    Text = CatalogValue<string>.Path("/title"),
    Variant = BasicShapes.TextPropsVariantOption.Caption,
};
// {"component":"Text","text":{"@path":"/title"},"variant":"caption"}
var props = text.ToJson();

var column = new BasicShapes.ColumnProps { Children = CatalogChildren.Items("b", "a") };
var rows = column with { Children = CatalogChildren.Template("item", "/rows") };
```

`BasicCatalog.V1` assembles the Basic catalog: the pinned document is imported
once, 18 native factories and 14 pure function strategies bind by declared
name, and assembly fails unless the generated names, the declared names and
the bound names are the same set. Hosts reference `BasicCatalog.V1` or these
accessors; they never restate the Basic schema.

## Registering a catalog

Opt-in is configured on the host. `EnableVersionOne` builds and validates the
complete catalog set before it publishes anything, so invalid input fails
synchronously and leaves the router unconfigured for a corrected attempt.
`VersionOneHost.Catalogs` is the complete 1.0 set; omit it for Basic only and
include `BasicCatalog.V1` explicitly in a mixed set. Components mount by
declared name, and the registry binds one native factory per name.

```csharp
var router = new A2UIRouter();
router.EnableVersionOne(new VersionOneHost
{
    Catalogs = [BasicCatalog.V1, partner],
    Peer = peer,
});
```

`AddCatalog` installs a catalog for future surfaces and compatible active
v1.0 surfaces on their next component update. Existing occurrences keep their
bindings until that update; incompatible versions remain isolated, and a second
catalog with the same ID is rejected. `Catalogs`
reports the registered set in registration order, independent of peer
capabilities. `GetRendererCapabilities` returns detached capabilities, and a
catalog whose declarations lack native bindings is never advertised.

### URL property overrides

A trusted host can supply `UrlProperties` on its URL security policy. The map
selects an exact catalog ID, component type, and top-level property name. The
catalog document and agent messages stay unchanged.

Non-`none` values replace the top-level catalog context. `null` and `None` do
not clear an existing mark. Arrays and objects inherit the host context into
unmarked descendants. Explicit nested annotations remain authoritative.

WinUI validates override targets during catalog registration. Invalid targets
reject the candidate registration without publishing a partial catalog. A
later `AddCatalog` call can use an override for a catalog ID that was unknown
at policy creation.

`ComponentProps` receives values after binding resolution and URL filtering.
Each router keeps its own policy-scoped plan cache. Native media and transport
checks remain unchanged. See the [host guide](getting-started.md#mark-third-party-url-properties)
and the [API contract](../../specs/urlProperties-api.md).

### Partial catalogs and fallbacks

`PartialCatalogIds` admits missing native bindings for the listed IDs; it does
not register any catalog. Partial rendering cannot bypass schema validation:
documents are still validated, and only the missing builder is tolerated.
`AllowUnknownComponents` admits unknown component types in relaxed validation
only; strict validation and live updates always reject atomically.
`Fallbacks` renders accepted but unavailable occurrences in slot order with one
diagnostic each. Its pending builder also handles a root whose definition has
not arrived, and its error builder receives upstream-shaped `unknown-type` and
`cyclic` identities (plus WinUI's partial-catalog `missing-implementation`
kind). A visible fallback occupies its slot and is replaced when the real
definition arrives; a null, missing, or failed builder omits the slot. Fallback
configuration is host-owned and fixed before mounting. `ShowInitialFallbacks`
additionally shows an inert layout for unknown Basic types or cycles on initial
creation. No rejected definition is retained.

### Function routing

Renderer-initiated calls follow `AgentRoutingMode`. The default
`ProtocolFallback` admits unknown or schema-only calls in a resolved catalog on
a connected host; `ExplicitOnly` requires an explicit route or a per-catalog
grant. `DeclareAgentFunction` admits an agent function after checking its
resolved arguments, and a denial never falls through. No routing mode
authorizes disclosure: the host's `AllowDisclosure` policy still approves every
outbound envelope, and route choice never changes that.

## Porting a catalog

A developer who ports a catalog keeps its ID, schemas, component names,
functions and messages, and replaces the view builders with WinUI code. They
need no second inventory of components, no graph traversal algorithm and no
knowledge of renderer internals. Where the upstream SDKs differ, follow the
1.0 protocol and the boundaries above; keep a Windows-specific step only when
the platform requires it. An existing internal API is not a reason to expose
an extra step.

## Validator decision

[CatalogAssertions.cs](../../src/Protocol/CatalogAssertions.cs) owns local
value constraints at a single schema location on a source-built
JsonSchema.Net: type, enum, const, required, size bounds, min/max bounds and
multipleOf. It returns a Boolean per location and never receives the
catalog's reference graph. [CatalogSchema.cs](../../src/Protocol/CatalogSchema.cs)
keeps the bounded structural traversal: local and bundled references,
combinators, branch selection, pattern and property matching, evaluated
property tracking and mount plans. One owner per assertion; there is no
second production validator and no parsing of defective diagnostic paths.

The [opt-in probe](../../src/Tests/Conformance/SchemaCandidate.cs) compares
the dependency with the renderer. Point `$suite` at an absolute checkout of
[JSON Schema Test Suite `245a45a`](https://github.com/json-schema-org/JSON-Schema-Test-Suite/tree/245a45abc90190c0bff04d97e6d2b541b4bb9f12)
and run it separately from the A2UI corpus:

```powershell
dotnet test Tests/Contract.Tests -c Release "-p:SchemaSuite=$suite" --filter FullyQualifiedName~SchemaCandidate --logger "console;verbosity=detailed"
```

Rebuild without `SchemaSuite` before collecting normal receipts. A passing
probe does not mean the recorded upstream defects are fixed:

- [Repeated `items` in the evaluation path](jsonschema-net-bug-items.md).
- [Wrong schema location under a local `$ref`](jsonschema-net-bug-ref.md).
- [`type: integer` rejects `40e-1`](jsonschema-net-bug-type.md).

Keep branch selection, evaluated fields and condition probes in
`CatalogSchema`. Revisit this decision when a candidate preserves integer
acceptance, bounds work during traversal and supplies successful annotations
without a second walk. Diagnostic path spelling alone is not a blocker.

### Migration gates

The validator swap proceeds by behavior, not by exact internal counters. A
diagnostic discrepancy is a warning while no production decision relies on
it; a wrong validation result, child, binding or outbound argument is a
blocker for the affected path.

| Gate | Required evidence |
| --- | --- |
| 1. Acceptance | Pin the dependency. Compare valid and invalid inputs through imported and code-authored catalogs, published fixtures and the relevant JSON Schema suite. Reject unrecognized keywords at admission. |
| 2. Branch attribution | Check both discriminator orders, nested references and arrays, all successful `anyOf` branches, `oneOf`, `allOf` and `if`/`then`. Verify actual children, subscriptions and forwarded defaults, excluding failed branches and condition probes. |
| 3. Resource safety | Keep network and file resolution disabled, safe regex and format policies, and A2UI message limits. Demonstrate bounded work, rejection without a partial mount and successful recovery. |
| 4. Cost and distribution | Reuse prepared assertions. Compare registration, allocations and repeated UI-thread work. Build a clean package and exercise a package-only sample. |
| 5. Production switch | Remove the corresponding hand-written checks as each group moves. Preserve a single graph and mount plan. Re-run offline, expanded, native and package checks. |

The 8,192 visits and depth 64 in `CatalogSchema` are WinUI policy, not JSON
Schema or A2UI requirements.

## Compatibility with reference renderers

The comparison pin is [Google A2UI `93730e57`](https://github.com/a2ui-project/a2ui/tree/93730e57acf2d653f9b572da1d2ed094840c03d7).
The Web, Flutter and Swift columns are source comparisons at that pin, not
runs; WinUI results come from the standalone test suites. A difference from
one renderer is not necessarily a protocol violation: compare like host
permissions, catalogs, locale, time zone and inputs, and record unknown
results rather than assuming the other renderers agree.

### Verified behavior

| Case | Behavior | WinUI proof |
| --- | --- | --- |
| S1: string `minLength: 2` | The constraint is enforced, not rejected at import | Imported and code-authored catalogs enforce it; the native harness rejects `😀` and mounts `😀a` on the same surface ID. |
| S2: Slider `max:100`, `value:25` as `4`, `4.0`, `4e0` | A mathematical integer is valid; fractional and out-of-range values reject | `SliderTests.Variants`: all three spellings give frequency 25; `4.5` and `2147483648` reject, then a valid create succeeds. |
| S3: item defaults in arrays and local references | Defaults apply before forwarding; rejected alternatives contribute nothing | `ForwardOnlyApplicableItemDefaultsAndPreserveNull` observes `[{"quantity":1},{"quantity":null}]` through a local reference. |
| S4: child or text across applicable branches | Only successful branches contribute child slots and bindings | `OnlyMatchingVariantsContributeChildSlots` and `MountPlanKeepsEverySuccessButNeverAProbeOrFailedBinding` keep child order and omit probe and failed-binding annotations. |
| B1: multi-selection order | References append in selection order | Native chips keep the selection sequence through list edits, dependent text and outbound context; reselecting appends. |
| B2: `℘item` identifiers | Unicode 17.0.0 XID Start/Continue governs names | `WireAndExpressionsUseTheSameIdentifierProfile` checks IDs, extensions, function and argument names. The v1.0 common-types case and `UnicodeIdentifier` native card cover definitions and references. Regenerate with `Tests/Conformance/generate_xid.py` and the pinned `DerivedCoreProperties.txt`. |
| B3: Image `variant: header` with `fit: contain` | An explicit fit is honored; `scaleDown` never enlarges | `ImageTests` verifies the full 48×12 image in a square header and both `scaleDown` directions. |
| B5: `pluralize` with explicit `two` | Explicit zero, one and two precede locale categories | Russian, Polish and Japanese cases pass; omitting the exact form restores the locale result. |
| B7: `formatNumber(1.23456)`, precision omitted | Web's decimal default: at most three fractional digits in en-US | `formatNumberTests`: `1.235` in en-US, `1,235` in de-DE, no padding for `1.2`; explicit `decimals` is kept. |
| B9: `${.}` with `Café` | Display shows readable Unicode; wire JSON keeps required escaping | `EvaluationTests` displays Café and escapes quotes, backslashes and controls; default wire JSON retains `\u00E9`. |
| R1: aggregate send size | The host controls transport limits for the envelope and metadata | `LargeMetadataIsNotTruncatedAndDisclosureRemainsAtomic` covers large metadata, disclosure and delivery. |
| R2: 16,384 call IDs per direction | Session history is an intentional limit; IDs over 256 characters fail; reset never replays | `HistoriesAreSeparateAndResetCannotReplayEffects` checks exhausted histories, duplicates, reset and independent generated IDs. |

### Documented differences

These are intentional and stay visible in strict comparisons:

- **B4 — `length` counts scalars.** WinUI and Swift accept `😀` under
  `max: 1`; Web and Dart count UTF-16 units and Swift's grapheme clustering
  differs again. Test non-ASCII limits explicitly and keep Basic `length`
  separate from JSON Schema string constraints.
- **B6 — numeric TextField input scope.** The Windows input scope permits
  intermediate and invalid text; a numeric rule must precede dispatch. OS
  clipboard paste and IME composition remain unverified.
- **B8 — empty interpolation rejects.** `Total ${} USD` is an expression
  error; Web substitutes an empty string. Use a nonempty interpolation such
  as `Total ${/amount} USD`.
- **R1/R2 recovery.** On an aggregate-size refusal, reduce synchronized data
  before a new interaction. Keep IDs within 256 characters. On history
  exhaustion, replace the authenticated session and router, not just the
  surface, and never replay uncertain effects.

### Catalog handling

Importing a catalog does not prove that its components and functions work.
Track import, registration, mounting and advertisement separately, and test
from an independent consumer.

| Catalog | Import and schema | Native implementation | Advertisement |
| --- | --- | --- | --- |
| Basic | Round trip and production registration checked | 18 controls and 14 functions registered | Subject to host policy |
| Foundation, MCP, VegaChart | Published documents round trip | Deferred until a consumer defines interaction, dependency and security requirements | Not advertised on schema import alone |
| CopilotKit standard fixture | Round trip | `Chart` and `calc` unbound | Incomplete — excluded from advertisement |

### Disposition

- **Comparison coverage (C1):** resolved for the approved cases — the
  188-location inventory and the integrated report cover distinct
  populations. Exhaustive device and interaction combinations stay deferred;
  extend the matrix when a control or its input path changes.
- **Capability gating (C2):** resolved — external and partial catalog tests
  distinguish import from registration, mounting and advertisement.
- **S1–S4, B1–B3, B5, B7, B9:** resolved within the supported profile by the
  proofs above. Unsupported keywords still reject import.
- **B4, B6, B8, R1, R2:** intentional differences, documented above.
- **Component API gaps 1–8:** resolved — the public-only
  `ComponentNodeTests` source runs in the native harness and in the
  independent package consumer. The wire theme is retired: strict validation
  rejects a legacy `theme`, and hosts use native styling.
