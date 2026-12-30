# A2UI v1.0 for WinUI 3

[All versions](../README.md) · [Build your first surface](getting-started.md)

The goal is a standalone native renderer. A WinUI application can display a
form, edit its data and handle an action without running Companion, connecting
to a Gateway or hosting a browser. The same library must still accept
[existing v0.8 content](../v0.8/README.md) by default.

## Scope

Use the [upstream source at 1ff5fdafe](https://github.com/a2ui-project/a2ui/tree/1ff5fdafe9b0d2d8ea310ef5e7ebc7742e12bd9d)
as the reference for protocol 1.0, the Basic catalog, examples and tests.
The catalog identifier is
`https://a2ui.org/specification/v1_0/catalogs/basic/catalog.json`.
It names a contract, not a resource to fetch when a message arrives.

The target includes 18 native components, 14 Basic functions and the runtime
expression `@index`. Treat host permissions, supported upstream cases and
catalog registration as separate decisions. This is not a claim of complete
upstream parity, a v0.9 translator or a new Gateway transport. The host
registers local catalogs. No producer can install code by naming a catalog.

## Read by task

| If you need to... | Read |
| --- | --- |
| Create a window, mount a form and observe an action | [Getting started](getting-started.md) |
| Send, update or remove a surface | [Protocol](protocol.md) |
| Choose controls and their properties | [Basic components](components.md) |
| Bind a repeated field or handle a click | [Data and actions](data-and-actions.md) |
| Validate, format or combine values | [Basic functions](functions.md) |
| Register a catalog from a separate WinUI assembly | [Register host catalogs](../../src/README.md#register-host-catalogs) |
| Author or port a catalog | [Host catalogs](host-catalogs.md) |
| Diagnose an unsupported schema keyword | [JSON Schema compatibility](#json-schema-compatibility) |
| Change the native library or host boundary | [Architecture](architecture.md) |
| Review coverage or adopt another upstream commit | [Conformance](conformance.md) |
| Review compatibility with reference renderers | [Host catalogs](host-catalogs.md#compatibility-with-reference-renderers) |
| Plan delivery and decide when to integrate | [Implementation](implementation.md) |

## JSON Schema compatibility

WinUI supports a subset of JSON Schema 2020-12. A valid third-party catalog
can fail to import. If `Catalog.FromJson` finds an unsupported keyword, it
rejects the entire catalog and reports the schema path and keyword. Neither
partial rendering nor generated C# types bypass this limit.

JsonSchema.Net 9.7.3 enforces local catalog assertions, including `minimum`,
`maximum`, `exclusiveMinimum`, `exclusiveMaximum`, `multipleOf`, `minLength`,
`maxLength`, `minProperties` and `maxProperties`. WinUI still resolves references,
tracks successful branches and applies the catalog's regex and format policies.
It accepts `if` paired with `then`, but not `else`. See
[HostCatalogDocument.cs](../../src/Protocol/HostCatalogDocument.cs)
for the rules at each schema location. Do not drop a constraint just to make
an import succeed.

### When to expand support

Keep the current subset until a real catalog needs another keyword. These
tiers distinguish current support from possible extensions.

| Tier | Examples | Recommendation |
| --- | --- | --- |
| A. Local constraints | `minLength`, `maxLength`, `exclusiveMinimum`, `minProperties` | Supported. Keep boundary tests, including Unicode characters for string lengths. |
| B. Branches and collections | `not`, `else`, `prefixItems`, `contains`, `uniqueItems` | Use the [migration gates](host-catalogs.md#migration-gates) before extending the profile. Test which branches contribute children and bindings. |
| C. Broad 2020-12 support | Dynamic references, recursive schemas, tracking evaluated fields across branches | Avoid building a general-purpose validator in WinUI. Assess a maintained library and the cost of integrating it with the renderer. |

Start with a minimal catalog that reproduces the rejection. Pin the relevant
[JSON Schema Test Suite](https://github.com/json-schema-org/JSON-Schema-Test-Suite)
cases and test both valid and invalid values through imported and code-authored
catalogs. Update import checks and runtime enforcement together.

[CatalogSchema.cs](../../src/Protocol/CatalogSchema.cs)
also identifies child slots and dynamic properties. A rejected branch must
not add children or bindings. Verify child order and function defaults, keep
reference resolution local, and preserve evaluation limits. Run standalone
A2UI conformance before documenting the new keyword as supported.

## Moving a form from v0.8

Start with the data, not a rename of the envelope. Replace typed maps and
arrays with JSON. Give the top component the ID `root`. Replace tagged
values with literals or bindings, then express event context as named fields.
For example, replace a single-choice scalar with a one-element string array
for `ChoicePicker`. Convert a slider frequency to an interval count.
Review disclosure separately: migrating a field does not grant permission
to send it. Keep the original form on the v0.8 path until both behaviors
have independent tests.
