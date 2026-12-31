# Host URL property overrides

## Goal

Let a trusted host mark URL properties in third-party catalogs. The host must not edit the catalog or change agent messages. For example, a host can classify `MapTile.tileUrl` as media for one catalog and leave another catalog unchanged.

The pinned proposal at https://github.com/a2ui-project/a2ui/blob/38458be6/specification/proposals/url_security_policy.md and its 47 cases do not define this API. This document defines the WinUI implementation contract.

## Current WinUI behavior

`MountedComponent.FilterUrl` returns an unmarked value before it invokes the policy. A custom sanitizer cannot cover this gap because it receives no context for an unmarked property.

The current flow is:

1. `PropertyBinding` resolves literals, `@path`, and calls against the final scoped model.
2. `MountedComponent.FilterUrl` calls `NativeCatalog.UrlPlan` with `SourceCatalogId`, component type, and property name.
3. `UrlResolutionPlan.Apply` transforms marked strings after expression resolution.
4. `UrlSecurityPolicy.Apply` runs baseline, policy, and baseline-on-change.
5. `MediaResolver` applies the native media boundary after resolution.

`NativeCatalog` caches plans by schema, component, and property. The cache does not include host policy identity. `HostComponentBridge` discovers URL properties for `ComponentProps`, but it does not include host overrides.

## Upstream contract review

The upstream snapshots do not agree on one contract.

| Snapshot | Supported targets | Precedence and clearing |
| --- | --- | --- |
| Swift `652491be` | Top-level properties and list items | Host annotation wins. `.notURL` can clear a catalog or built-in mark. |
| Dart `796196f` | Values, lists, and objects | Host override wins. `null` means explicit non-URL. Descendants with their own declaration retain it. |
| Web `e7073db` | Dynamic, static, and array properties | Non-`none` host context replaces the current context. `none` cannot downgrade a schema URL mark. Invalid entries produce local warnings. |

The current upstream `main` pin does not contain this API. These snapshots are design references, not a merged upstream contract.

## WinUI contract

### Key shape

The map is keyed by catalog ID, component type, then top-level property name. The value is a `UrlContext` or explicit non-URL. The public shape is:

```csharp
IReadOnlyDictionary<string,
    IReadOnlyDictionary<string,
        IReadOnlyDictionary<string, UrlContext?>>>
```

A missing key means no override. A present `null` means explicit non-URL. WinUI also accepts `UrlContext.None` and normalizes it to explicit non-URL during snapshot creation.

### Precedence

| Host entry | WinUI behavior |
| --- | --- |
| No entry | Preserve the catalog behavior. |
| `Media`, `Navigation`, or `Embed` | Replace the effective top-level catalog context with the host context. |
| `null` or `None` | Do not clear an existing catalog, built-in, inherited, or nested URL mark. |

A host context on an array or object applies to descendants that do not declare their own context. An explicit nested catalog annotation remains authoritative. A host context on a scalar replaces the scalar catalog context.

This rule intentionally differs from Swift and Dart for explicit non-URL. It also differs from Web for object support and for invalid-entry handling. WinUI uses fail-fast validation instead of Web-style ignore-and-warn behavior.

Host reclassification changes which independent allowlist and rewrite hook apply. The host must supply this configuration from trusted application settings. The renderer does not treat host configuration as a defense against a malicious host.

### Validation

Policy construction validates key types, non-empty keys, identifier rules, context values, and top-level property names. Catalog IDs remain opaque strings. Component and property names use the existing UAX #31 identifier rules.

Catalog installation validates every override for the catalog being installed. It rejects unknown components, unknown properties, and unsupported property shapes. It rejects the candidate registration without publishing a partial catalog. Overrides for catalog IDs that are not registered yet remain valid for a later `AddCatalog` call.

Supported override targets are string or dynamic values, arrays, and objects. Numeric, Boolean, null-only, child, action, function, and other unsupported shapes are rejected for a non-`none` override. Explicit non-URL entries still require a declared top-level property.

## Implementation plan

### 1. Add the policy snapshot

Update `src/Rendering/UrlSecurityPolicy.cs`.

Add a virtual `UrlProperties` property with an empty default. Add `WithUrlProperties` factory methods to `PermissiveUrlSecurityPolicy` and `AllowlistUrlSecurityPolicy`. Keep every existing public constructor unchanged. The factories accept the override map and optional policy settings without changing constructor overload resolution.

```csharp
var policy = AllowlistUrlSecurityPolicy.WithUrlProperties(
    urlProperties: catalogs,
    media: new[] { "tiles.example" });
```

Add an internal snapshot helper. The helper must copy every dictionary, use ordinal comparers, normalize explicit non-URL values, and reject invalid input. It must expose read-only dictionaries to the renderer. Custom policies must return an immutable map or a map that the renderer can snapshot.

### 2. Make plans policy-aware

Update `src/Rendering/NativeCatalog.cs` and `src/Rendering/UrlResolution.cs`.

Capture the effective policy map when a `NativeCatalog` snapshot is created. Pass the exact catalog and component override map to `UrlResolutionPlan.Create`. Include policy identity in the plan cache key or use a policy-scoped cache.

Extend `UrlResolutionPlan` with a host-overlay path. Keep the existing catalog-only path unchanged when no override applies. The overlay path must not mutate cached schema nodes. It must support scalar, array, object, `additionalProperties`, local references, and schema branches.

Create a plan when a valid non-`none` override targets an otherwise unmarked property. Do not create a plan for an explicit non-URL override on an unmarked property. Preserve the existing blocked-string and blocked-list-item behavior.

### 3. Include overrides in host property discovery

Update `src/Rendering/HostComponentBridge.cs` and its callers in `src/Rendering/NativeCatalog.cs`.

Pass the effective override map through `BuildComponents` and `BuildFactory`. Use the schema catalog ID and declared component name to select overrides. Union schema-derived URL names with applicable override names. Deduplicate by property name and preserve the schema Boolean flag.

Keep `CatalogSchema` and `CatalogSchema.ForMount` schema-only. Do not write host configuration into catalog documents or exported capabilities.

### 4. Keep one filtering point

Keep `MountedComponent.FilterUrl` as the only component-value policy call. Use `SourceCatalogId` for plan lookup and `UrlCheckInfo.CatalogId`. Keep pending values pending. Keep binding, Boolean conversion, deep-equality suppression, and renderer callbacks in their current order.

Do not add policy calls to `ComponentProps`, host component factories, or native media loaders. A value must be rewritten once per resolved update.

### 5. Preserve native checks

Keep `MediaResolver` and the action paths unchanged. A host override cannot bypass native media authorization, DNS pinning, redirect rejection, HTTPS playback requirements, relative-file refusal, or SVG limits. A rewritten URL receives the baseline and native checks, not a second full allowlist check.

### 6. Add tests

Add contract coverage in `src/Tests/Contract.Tests/UrlPropertyOverrideTests.cs`.
Add native coverage in `src/Tests/WinUI.Tests/UrlPropertyOverrideNativeTests.cs`.
Invoke the native checks from `src/Tests/WinUI.Tests/Program.cs`.

Cover the following cases:

- Public `Catalog` and `ComponentImplementation` registration with an unmarked third-party property.
- `ComponentProps.Observe` and `ComponentProps.TryGetValue` receive filtered values.
- Conflicting catalog and host marks.
- Explicit non-URL on marked and unmarked properties.
- Unsupported paths and unsupported schema shapes.
- Lists, objects, `additionalProperties`, and local schema references.
- Model updates and pending bindings.
- Per-component `@catalogId` selection.
- Two routers that share one `Catalog` instance but use different policies.
- Late `AddCatalog` registration for a previously unknown catalog ID.
- Redacted `URL_BLOCKED` warnings and latest-rejection deduplication.
- One rewrite per value and unchanged behavior when no overrides are present.
- Existing image, audio, video, media, and `openUrl` behavior.

### 7. Update documentation and evidence

Update these files:

- `docs/v1.0/getting-started.md`
- `docs/v1.0/host-catalogs.md`
- `docs/v1.0/architecture.md`
- `docs/v1.0/conformance-gaps.md`
- `specs/conformance-urlsecurity.md`
- `src/README.md`

Document the API example, precedence rules, validation behavior, cache ownership, and upstream differences. Do not claim that the pinned 47 cases cover this later API. Add separate WinUI-only test evidence. Update conformance counts only after running the required suites.

## Verification

Run these commands from `src`:

```powershell
dotnet build A2UI.slnx -c Release
dotnet test Tests/Contract.Tests -c Release
dotnet run --project Tests/WinUI.Tests -c Release
```

Run the focused URL tests first. Then run the full offline and expanded contract suites. Run the native suite on an authorized Windows desktop with fresh receipt files. Follow `src/Tests/Conformance/acceptance.md` for corpus, TRX, native receipt, and report requirements.

The new contract tests are offline-only. Register them in `offline.jsonl` only. Keep them out of `expanded.jsonl`. Keep the upstream case inventory and expanded corpus inventory unchanged.

Build and inspect the package. Run a clean package consumer that configures `UrlProperties` and registers a third-party catalog through the public API. Keep the pinned upstream inventory unchanged unless a separate reviewed pin update is approved.

## Implementation status

The contract is implemented in `src/Rendering`.
The public configuration uses `WithUrlProperties` factory methods.
The final offline run passed 839 tests. The expanded run passed 1,389 tests.
The integrated native run passed 777 supported cases. Integrated gaps were empty.
The strict diagnostic retained only the existing version-isolation difference.
The clean package consumer passed. Evidence is in `C:/Users/Travis/AppData/Local/Temp/a2ui-urlprops-final`.
