# Backlog · Host URL property overrides

## Goal

Let a trusted host mark URL properties in third-party catalogs without editing
the catalog or changing agent messages. For example, a host could classify
`MapTile.tileUrl` as media for one catalog while leaving another catalog's
`MapTile` unchanged.

Today `MountedComponent.FilterUrl` returns an unmarked value before invoking
the policy. A custom sanitizer alone cannot cover this gap. The pinned
[proposal](https://github.com/a2ui-project/a2ui/blob/38458be6/specification/proposals/url_security_policy.md)
and its 47 cases do not specify this API.

## Upstream implementations

The map is keyed by catalog ID, component type, then top-level property name.
The value identifies the context. The following snapshots in `../a2ui`
differ on overrides, so review the current upstream contract before shipping.

- [Swift resolver](https://github.com/a2ui-project/a2ui/blob/652491be5e14bf07f665ab2522ed21fd9ef5f39d/swift/core/Sources/A2UICore/Resolution/NodeResolver.swift#L1189)
  unions the keys and prefers the host annotation.
- [Dart binder](https://github.com/a2ui-project/a2ui/blob/796196f27a602b592e508bd1f14f92b56e966f89/dart/a2ui_core/lib/src/resolution/generic_binder.dart#L1236)
  supports values, lists and objects. Its `UrlPropertyMap` uses null for an
  explicit non-URL classification.
- [Web binder](https://github.com/a2ui-project/a2ui/blob/e7073db791c04e9f0a710ecaf8102efb00b60940/typescript/core/web_core/src/resolution/generic-binder.ts#L2389)
  handles dynamic, static and array properties, warns about unsupported
  entries and prevents clearing a catalog URL mark with `none`.

## Proposed WinUI work

1. Expose an immutable `UrlProperties` map on `UrlSecurityPolicy` and accept
   optional configuration on both built-ins. Preserve existing constructor
   signatures where practical. Snapshot host input and validate keys and contexts.
2. Decide precedence explicitly. Prefer preserving existing marks when a host
   requests `None`. Review reclassification carefully because contexts have
   independent host lists. Document any divergence from upstream.
3. Incorporate the effective catalog ID and overrides in
   `NativeCatalog.UrlPlan`, `UrlResolutionPlan.Create` and property discovery
   in `HostComponentBridge`. Keep cached plans scoped to the host policy.
   Preserve nested annotations, resolve bindings first and rewrite each URL
   once. Keep Basic native media authorization and transport checks intact.
4. Exercise public registration and `ComponentProps` with unmarked third-party
   properties, conflicting marks, unsupported paths, lists, model updates,
   per-component catalog selection and two routers sharing a catalog.
   Verify redacted warnings, one rewrite per value, and unchanged behavior
   without overrides. Update the host guide and conformance gaps.
