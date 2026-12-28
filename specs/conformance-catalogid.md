# Conformance `catalogid`: source catalog on outbound actions

**Status:** implementation, verification and final review complete
**Current pin:** `242ac087a3615f91817eb70f60337f19b0e97768`
**Previous pin:** `15e157e87ce7a82999bfb95d5d0ef45779f3399d`
**First relevant upstream change:** `242ac087a3615f91817eb70f60337f19b0e97768`
**Fetched upstream `main`:** `929c45ed134fd725ac6448bed7a6d825ec7bb10b`

## Introduction

The first client-relevant v1.0 conformance change after the pinned revision is upstream commit `242ac087a3615f91817eb70f60337f19b0e97768`, “emit optional catalogId on outbound A2uiRendererAction across all SDKs.” The preceding commits in the comparison are Angular-only changes and do not alter the v1.0 client contract. This change is necessary because an agent receiving an event from a component in a secondary catalog cannot otherwise tell which catalog owns the source component; omitting the field for the surface default keeps the common case compact and unambiguous.

Upstream Web captures the firing component's catalog in `ComponentContext`, captures it again before awaiting a pending action, and adds `catalogId` only when it is nonempty and differs from the surface default. Swift carries the same source catalog through `ResolvedAction` and `NodeResolver`, then applies the identical filter in `MessageProcessor.forwardAction`. Flutter has no separate widget change in this commit: its Dart core `ComponentContext` passes the component catalog and `SurfaceModel.dispatchAction` applies the same rule, so Flutter inherits the behavior through core. Explicit default, implicit default, missing, and empty source catalogs omit the field; a nonempty source catalog on a defaultless surface emits it. Payload-supplied catalog IDs are not an outbound override, and function calls without a `catalogId` continue to resolve against the surface default.

WinUI currently mounts an occurrence without retaining its effective component catalog and `SurfaceActions.EventBody` never emits `catalogId`. We will retain the effective catalog on each mounted occurrence, capture it when action dispatch begins, and conditionally add it to the existing v1.0 `action` envelope. Function-call waits remain occurrence-bound; an event already being resolved is surface-bound so replacement cannot change its origin, while surface deletion and reset still cancel it. This follows upstream's source-component and pending-action rules while preserving native controls, the closed authored-event schema, function-call resolution, and the existing host API. Convergence is feasible without adding a documented intentional divergence.

## Upstream comparison and decision

The read-only proposal for `242ac087a` was generated from the accepted `15e157e` baseline. It reports no unresolved issues and no imported behavioral-case or source-blob changes; the revision is the only proposed pin drift. Later commits through fetched `main` are outside this branch. The earlier Angular commits are not a WinUI v1.0 contract change, and subsequent server-side SDK, builder, transport, and URL-security work is not part of this first-change implementation.

| Area | Upstream implementation and evidence | WinUI assessment |
| --- | --- | --- |
| Web/TypeScript | `typescript/core/web_core/src/resolution/component-context.ts` passes `componentModel.catalog?.id`; `state/surface-model.ts` captures the source before awaiting and emits a nonempty, non-default ID. Tests cover explicit payload IDs being ignored and replacement during a pending dispatch. | Add the same captured identity to the existing event body. Do not use an action payload's `catalogId` as a source override. |
| Swift | `Models/ResolvedAction.swift` carries `sourceCatalogID`; `Resolution/NodeResolver.swift` captures it; `Processing/MessageProcessor.swift` filters it against the surface default. Tests cover default, non-default, defaultless, empty, and pending replacement cases. | An immutable occurrence catalog captures the origin; in-flight events use the surface lifetime so replacement preserves it without changing the public host API. |
| Flutter/Dart | `dart/a2ui_core/lib/src/resolution/component_context.dart` supplies the firing component catalog; `core/surface_model.dart` applies the same nonempty/non-default filter. No Flutter widget file changes in this commit. | No separate Flutter-style widget API is needed; the WinUI occurrence captures the source and the surface bounds the pending event. |
| Function calls | Upstream `message_processor_v1_0.yaml` explicitly requires an omitted function `catalogId` to resolve against the surface default, not the component catalog. | Leave `Evaluation`, `PropertyBinding`, `CallAgentAsync`, and `callAgentFunction` routing unchanged. Only event-action metadata is in scope. |

The authored event schema remains closed: `catalogId` is an outbound action property, not a new authored event property. Legacy v0.8 actions and server-side SDK features remain untouched.

## Message contract

For a v1.0 event, the existing envelope becomes:

```json
{
  "version": "1.0",
  "action": {
    "name": "submit",
    "surfaceId": "s",
    "sourceComponentId": "button",
    "catalogId": "secondary-catalog",
    "timestamp": "...",
    "context": {}
  }
}
```

`catalogId` is present exactly when the firing occurrence's effective catalog is a nonempty string and differs from the surface's default catalog. Thus implicit or explicit default, missing, and empty source catalogs omit it, while a nonempty source catalog on a defaultless surface emits it. The value is captured before asynchronous context or user-message resolution, so replacing the source definition while an agent call is pending cannot change the originating event's catalog. In-flight event actions use the surface lifetime; function-call waits remain occurrence-bound, and surface deletion or reset cancels pending events. Function-call and property-binding messages retain their existing catalog-resolution rules.

## Concrete implementation plan

### Phase 1 — occurrence identity and event metadata

- [x] Update `src/Hosting/VersionedSurface.cs` at the `Mount` construction near line 243, inert-layout construction near line 302, and `TryFillLeaf` construction near line 390 to pass the effective catalog: definition `@catalogId` when present, otherwise the surface default. Keep pending and fallback occurrences inert.
- [x] Update `src/Rendering/MountedComponent.cs` at the primary constructor near line 16, `Actions` near line 391, and authored-action invocation near line 420 to retain/pass the immutable source catalog and use surface lifetime only for event actions. Update the corresponding public comments in `src/Hosting/ComponentImplementation.cs`. Existing constructor callers remain source-compatible through an optional parameter; do not change `PropertyBinding` or function-call catalog selection.
- [x] Update `src/Actions/SurfaceActions.cs` at the primary constructor near line 13 and `EventBody` near lines 15–25 to capture the source catalog and conditionally add `action.catalogId` using the upstream nonempty/non-default rule. Do not alter `CallAgentAsync`, `Evaluation`, `PropertyBinding`, legacy `SurfaceHost`, or inbound `VersionOneSession` contracts.

### Phase 2 — focused native and contract tests

- [x] Extend `src/Tests/WinUI.Tests/ExternalCatalogTests.cs` so real mounted events verify omitted implicit/explicit-default catalogs, emitted non-default and defaultless catalogs, and the existing event fields. Use actual host catalogs and recording peer messages. Cover empty and missing source catalogs in the contract test.
- [x] Add a pending-action regression in `src/Tests/WinUI.Tests/ExternalCatalogTests.cs`: start an event whose context waits for an agent response, replace the source definition with a default-catalog component, then answer and verify the original non-default `catalogId` and resolved context are retained. Verify surface reset cancels a separate pending event and emits no stale action.
- [x] Add the emission-table contract coverage in `src/Tests/Contract.Tests/SessionTests.cs`; no session serialization change is expected. Preserve all existing exact outbound-envelope assertions.
- [x] Run focused WinUI tests, the complete offline contract suite, and the expanded/native conformance checks available on this Windows machine. Record any unavailable desktop or dependency evidence explicitly rather than claiming it passed.
- [x] Correct the action-producing synthetic sources in `src/Tests/WinUI.Tests/RoutingTests.cs` to use the surface default catalog instead of the unrelated `probe` catalog. The probe fallback remains only for the pinned defaultless case, which has no action expectations; this preserves upstream expectations without stripping the new `catalogId` field.

### Phase 3 — pin, locks, and documentation

- [x] Review the `242ac087a` proposal and apply only the reviewed pin/provenance changes. Do not copy draft case or expanded inventories over the acceptance lock; this commit is expected to leave case identities and counts unchanged.
- [x] Update `src/Tests/Conformance/upstream.lock.json`, the pin references in `docs/v1.0/README.md`, `docs/v1.0/conformance.md`, `docs/v1.0/conformance-status.md`, `docs/v1.0/host-catalogs.md`, `src/Tests/Conformance/comparison_inventory.py`, and `src/THIRD-PARTY-NOTICES.md` where they identify the accepted upstream revision. Document the event/function lifetime distinction in `docs/v1.0/architecture.md` and `docs/v1.0/data-and-actions.md`. Refresh generated inputs only through the documented import procedure if the review requires it.
- [x] Update the candidate verification section and counts in `docs/v1.0/conformance-status.md` from actual runs. Keep the two existing intentional differences (`capacity` and `version-isolation`) unchanged; do not add a new gap unless testing proves one.
- [x] Mark this checklist complete only after implementation, verification, pin/documentation consistency checks, and a fresh final review are complete.

## Verification notes

The reviewed migration is applied in this worktree. The fresh corpus is `C:/workspaces/a2ui-catalogid-review-242ac/corpus-expanded`; final evidence is under `results-offline-final2`, `results-expanded-final`, `results-modes-final`, and `results-native-final`.

- Offline: 703 passed, including production guards; `baseline.py offline` passed.
- Expanded: 1,252 passed; baseline (8 tests) and report (30 tests) regressions passed.
- Mode and rejection controls passed, including offline/expanded transitions and missing, invalid, and stale corpus rejection.
- Native: 727 passed, zero failed, zero skipped, two unsupported intentional differences, and 246 not-applicable cases. Integrated gaps were `[]` and missing Phase 1B receipts were `{}`. Strict mode exited 1 with the same two differences.
- Final TRX proposal and comparison reported no inventory drift; case, expanded, projection, and provenance digests match the reviewed locks. The additive offline identity is `SessionTests.ActionCatalogUsesOnlyNonDefaultSourceCatalog`.
- Full solution build: zero warnings and errors. Package build/pack and content inspection passed. The external two-lane consumer proof was not run because its proof-lane exports are absent.
- Upstream Direct JSON and Express transcript verification passed with Python 3.13. The separate upstream schema runner was not run and is not claimed as passing.

## Final review

Fresh bounded final review at `242ac087a3615f91817eb70f60337f19b0e97768`: satisfactory; no implementation blockers or required corrections. A follow-up review found an overbroad routing-harness claim, which is narrowed below: the only probe fallback in the pinned corpus is a defaultless case with no action expectations. No suites were rerun for this documentation clarification.

- Outbound emission follows the required rule: `src/Actions/SurfaceActions.cs:16,26-28` omits implicit/explicit default, missing, and empty catalogs and emits a nonempty non-default catalog, including defaultless surfaces. The contract table covers these cases at `src/Tests/Contract.Tests/SessionTests.cs:396-402`; mounted coverage is at `src/Tests/WinUI.Tests/ExternalCatalogTests.cs:273-307`.
- Source identity is immutable on each occurrence (`src/Rendering/MountedComponent.cs:19`), and all mount/fill paths pass the effective catalog (`src/Hosting/VersionedSurface.cs:243-245,303-304,389-393`). Event resolution uses surface lifetime while function calls retain occurrence lifetime (`src/Rendering/MountedComponent.cs:391-424`). Replacement and reset behavior is exercised at `src/Tests/WinUI.Tests/ExternalCatalogTests.cs:154-253` and recorded in `native-reset.log`.
- Function-call and binding resolution remains on the existing paths (`src/Actions/SurfaceActions.cs:59-75,102-169`). Both action-producing routing cases use `conformance/routing` as their source default (`src/Tests/WinUI.Tests/RoutingTests.cs:109-129`). The remaining defaultless fallback case has no `expectActions` entries in `routing.json`, so its probe does not affect the action contract.
- Upstream parity is confirmed at the pin: Web captures before awaiting and filters at `typescript/core/web_core/src/resolution/component-context.ts:63-75` and `typescript/core/web_core/src/state/surface-model.ts:712-781`; Swift carries and filters the source at `swift/core/Sources/A2UICore/Resolution/NodeResolver.swift:2771-2850` and `swift/core/Sources/A2UICore/Processing/MessageProcessor.swift:1994-2030`; Dart does the same at `dart/a2ui_core/lib/src/resolution/component_context.dart:88-100` and `dart/a2ui_core/lib/src/core/surface_model.dart:370-450`. The omitted-function-catalog default case remains at `conformance/core/message_processor_v1_0.yaml:1492`.
- Pin, locks, identity, counts, and docs agree: `src/Tests/Conformance/upstream.lock.json:3`, `src/Tests/Conformance/acceptance.lock.json:13-18`, `src/Tests/Conformance/offline.jsonl:673`, and `docs/v1.0/conformance-status.md:154-167`. Saved final receipts report 703/703 offline, 1,252/1,252 expanded, and 727 passed with zero failed native cases; `compare-final2.log:1` and `review-final.log:1` report no inventory drift. The two failures in the earlier `native-final.log:62-63` are superseded by the later routing and final integrated/strict evidence.
