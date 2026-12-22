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

Use the pinned [protocol](https://github.com/a2ui-project/a2ui/blob/02da109ace10e40f8914c24580cc5dfa54a631f1/specification/v1_0/docs/a2ui_protocol.md#the-component-catalog)
and [JSON schemas](https://github.com/a2ui-project/a2ui/tree/02da109ace10e40f8914c24580cc5dfa54a631f1/specification/v1_0/json).
The [SDK architecture](https://github.com/a2ui-project/a2ui/blob/02da109ace10e40f8914c24580cc5dfa54a631f1/specification/v1_0/docs/sdks_spec.md)
separates validation and state from framework views. It does not prescribe
C# visibility, a registration method or a plug-in loader.

| Protocol contract | WinUI integration decision |
| --- | --- |
| Catalogs describe components and functions. A catalog ID is an opaque string, not a download address. | Trusted host code supplies local documents and bindings. No discovery, reflection, downloaded code or wire registration. A document is imported once and validated at import. |
| The envelope supplies common fields. The selected schema supplies component properties, typed references and composition restrictions. | Validate before creating controls. The host specifies visual order, not graph validity or how to resolve IDs. |

Follow the production renderers at the same pin:

- On macOS and iOS, SwiftUI's [ComponentImplementation](https://github.com/a2ui-project/a2ui/blob/02da109ace10e40f8914c24580cc5dfa54a631f1/swift/swiftui/Sources/A2UISwiftUI/ComponentImplementation.swift)
  pairs a schema and constraints with a main-actor builder. Core's
  [NodeResolver](https://github.com/a2ui-project/a2ui/blob/02da109ace10e40f8914c24580cc5dfa54a631f1/swift/core/Sources/A2UICore/Resolution/NodeResolver.swift)
  identifies typed references and creates scoped template instances.
- On the web, [Catalog.derive and validationSchema](https://github.com/a2ui-project/a2ui/blob/02da109ace10e40f8914c24580cc5dfa54a631f1/typescript/core/web_core/src/catalog/types.ts)
  separate catalog composition from rendering. React's [view](https://github.com/a2ui-project/a2ui/blob/02da109ace10e40f8914c24580cc5dfa54a631f1/typescript/renderers/react/src/react_component_implementation.ts)
  receives a node and `buildChild`. WinUI can supply mounted child views instead
  of exposing recursive construction. No Flutter comparison is assumed.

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

`AddCatalog` installs a catalog for future surfaces; existing surfaces keep
their snapshot, and a second catalog with the same ID is rejected. `Catalogs`
reports the registered set in registration order, independent of peer
capabilities. `GetRendererCapabilities` returns detached capabilities, and a
catalog whose declarations lack native bindings is never advertised.

### Partial catalogs and fallbacks

`PartialCatalogIds` admits missing native bindings for the listed IDs; it does
not register any catalog. Partial rendering cannot bypass schema validation:
documents are still validated, and only the missing builder is tolerated.
`AllowUnknownComponents` admits unknown component types in relaxed validation
only; strict validation and live updates always reject atomically.
`Fallbacks` renders accepted but unavailable occurrences in slot order with one
diagnostic each, and `ShowInitialFallbacks` shows an inert layout for unknown
Basic types or cycles on initial creation. No rejected definition is retained.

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