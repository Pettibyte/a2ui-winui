# Conformance `fallbacks`: unresolved surface rendering

**Status:** implementation and verification complete; final review approved
**Previous pin:** `6275ea363dba89ead40d44c106f0a4183d738b7e`
**Current pin:** `93730e57acf2d653f9b572da1d2ed094840c03d7`
**First relevant upstream change:** `93730e57acf2d653f9b572da1d2ed094840c03d7`

## Introduction

Upstream commit `93730e57acf2d653f9b572da1d2ed094840c03d7` adds host-provided surface fallbacks for unresolved nodes, including a pending root before the first component arrives and error fallbacks for unknown-type and cyclic nodes. This is necessary because a streamed surface can legitimately contain a reference whose definition has not arrived, and a renderer needs a deliberate, host-controlled presentation instead of a blank surface or a crash. The change is client-side rendering only; no agent or server SDK feature is involved.

Upstream Web core resolves missing definitions to pending nodes, unknown catalog types to unknown-type nodes, and repeated ancestors to cyclic nodes. Its `fallbackRequestFor` and `buildFallback` functions map those states to optional `pending` and `error` builders, and the Lit surface renders `rootPendingRequest` while the root is absent. Flutter already has the same pending/error fallback model from earlier commit `0cad6bca0`, including root and nested-child handling and nullable slot omission. SwiftUI does not yet expose the equivalent API: its unresolved nodes render `EmptyView`, and some containers filter them out.

WinUI already had `VersionOneHost.Fallbacks` with nullable native `Pending` and `Error` callbacks and `VersionedSurface.Present` for unresolved child occurrences. It did not present a pending root when `createSurface` omits `components`, and its initial inert-layout path and fallback payload/slot handling were not fully aligned with the upstream model. The implementation extends the existing host API and mount path rather than adding a second fallback system. It retains strict atomic rejection for live invalid updates and the existing fresh-view safety check.

## Upstream comparison and convergence decision

| Renderer | Implementation | WinUI consequence |
| --- | --- | --- |
| Web/TypeScript and Lit | `typescript/core/web_core/src/resolution/fallbacks.ts` defines pending/error request payloads and safe builder invocation; `resolution/node-resolver.ts` creates pending, unknown-type, and cyclic nodes; `typescript/renderers/lit/src/surface/a2ui-surface.ts` handles a missing root and exposes a mutable `fallbacks` property. | Reuse the same state categories and nullable builder behavior in `VersionedSurface`, including the root before its definition arrives. WinUI host options are configured before mounting, so dynamic reassignment is not added to the wire or host contract. |
| Flutter/Dart | `dart/a2ui_flutter/lib/src/fallbacks.dart`, `a2ui_surface.dart`, and `node_view.dart` implement surface-scoped pending/error builders, root pending, nested child fallbacks, nullable slot omission, and instance-keyed replacement. | Preserve one fallback per occurrence, immediate parent type, and replacement of a pending fallback when the real definition arrives. |
| SwiftUI | `swift/swiftui/Sources/A2UISwiftUI/ComponentNodeView.swift` and `Surface.swift` render unresolved nodes as `EmptyView`; `Node+RenderedChildren.swift` filters unresolved Row/Column children. | Do not copy the omission behavior when a WinUI host explicitly supplies a fallback builder. Existing no-builder behavior remains unchanged. |

Convergence is feasible without a new wire message or a new intentional conformance exclusion. The WinUI-specific `MissingImplementation` state is retained for partial host catalogs, and local fallback diagnostics remain local safety observations rather than new peer messages. The public payload exposes upstream-shaped `ParentComponentType` and nested `Error.Type`/`Error.ComponentType` aliases while retaining the existing WinUI fields for compatibility. No dynamic fallback reassignment is claimed: `VersionOneHost` is configured once before surface mounting, consistently with its other immutable host options.

## Message and fallback contracts

- `createSurface` may omit `components`. The canonical root ID is `root`; while its definition is absent, a non-null pending builder receives `ComponentId == "root"` and no parent component type. An explicitly empty `components` array remains invalid under the upstream `ComponentsList` `minItems: 1` contract; it is not treated as an empty surface model.
- A missing child definition produces a pending request with its component ID and immediate parent component type. Unknown types produce an error request with `Error.Type == "unknown-type"` and the declared component type. Cyclic references produce `Error.Type == "cyclic"` and no declared component type in the upstream-shaped error payload.
- `Pending` and `Error` return a fresh, unparented `FrameworkElement` or null. A missing builder, a null result, or a throwing builder produces no UI and takes no layout space. A non-null fallback occupies its occurrence slot and is replaced when the real definition arrives.
- WinUI retains `SurfaceId`, `CatalogId`, and the existing flat `Reason`/`ComponentType` fields as additive host metadata. `MissingImplementation` remains a host-only error kind for a declared catalog entry without a native implementation; it is not sent as a new wire error.
- Fallback builders cannot grant actions, model writes, function authority, or access to rejected definitions. Fallback views must be fresh and unparented; failure is contained and reported through the existing local diagnostic path. Resolver diagnostics remain separate from builder failures.

## Implemented design

### Fallback payload and presentation

- `src/Hosting/A2UIFallbacks.cs` adds `ParentComponentType` aliases and `FallbackError`/`ErrorInfo.Error`, preserving the existing positional records and fields. `unknown-type`, `cyclic`, and the host-only `missing-implementation` kinds are mapped explicitly.
- `src/Hosting/VersionedSurface.cs` mounts a pending root when `components` is null and a pending builder exists. A later root definition uses the existing candidate/mount replacement path.
- Initial unknown definitions are kept in a layout-only copy, outside committed definitions and composition checks. `ShowInertLayout` can invoke pending/error builders for admitted unknown, missing-implementation, pending, and cyclic occurrences. With no builders, the existing collapsed/inert behavior remains.
- `IndexPendingSlots` indexes missing and already-declared unresolved occurrences only when their slots are static and replaceable. `TryFillLeaf` updates an existing definition and its composition edges instead of assuming every late fill is a new ID.

### Slot identity and recovery

- `src/Rendering/MountedComponent.cs` records each mounted child's actual slot parent, including nested containers such as the `List` rows panel. `StageSlot` replaces visible fallback views directly in the parent container, copies Grid row/column/span and alignment layout, and preserves the original border-host path for empty placeholders.
- `RestoreSlot` restores either direct replacement or border-host content. Undo includes the current slot before notification, so a throwing `SlotFilled` callback rolls back every changed occurrence and emits the expected restoration notifications.
- `Column`, `Row`, `List`, and host-created containers retain occurrence order and weighted layout. Null or failed fallbacks remain collapsed/omitted; visible fallbacks occupy their normal slot.

### Tests

`src/Tests/WinUI.Tests/FallbackTests.cs` adds the `Fallbacks` card, invoked from `src/Tests/WinUI.Tests/Program.cs`. It covers root pending, empty-array rejection, nonzero Column/Row/List pending replacement with Grid layout preservation, unknown and cyclic payloads, unknown-to-resolved replacement, null and throwing builders, and visible-fallback rollback/retry.

## Verification evidence

All checks below ran on Windows x64 with the .NET 10 SDK and Python 3.13 for transcript generation/reporting:

- Focused `Fallbacks` card: passed, including Column, Row, List, unknown-to-resolved, and rollback scenarios.
- Offline contract suite: **825 passed**; verifier passed.
- Expanded contract suite: **1,375 passed**; report self-tests passed.
- Candidate corpus: **1,026 cases in 40 suites**, verified at `93730e57`.
- Integrated native run: **777 supported cases passed**, zero failures/skips, one intentional version-isolation difference, and 248 not-applicable cases. Foundation: **634 whole cases, 114 shared observations, 43 rendered examples**; integrated gaps and missing Phase 1B receipts were empty.
- Strict diagnostic exited 1 only for `test_v10_get_renderer_data_model_filters_by_surface_protocol_version` (`version-isolation`).
- Final proposal with both TRX files: **no inventory drift**.
- Clean non-incremental full solution build (`C:/Users/Travis/AppData/Local/Temp/a2ui-fallback-solution-build-clean.log`): zero warnings and errors. Package build/pack and content inspection passed.

Evidence: `C:/Users/Travis/AppData/Local/Temp/a2ui-fallback-offline-final3`, `C:/Users/Travis/AppData/Local/Temp/a2ui-fallback-expanded-final3`, `C:/Users/Travis/AppData/Local/Temp/a2ui-fallback-native10/native-final3.jsonl`, `C:/Users/Travis/AppData/Local/Temp/a2ui-fallback-native10/report-final3.log`, `C:/Users/Travis/AppData/Local/Temp/a2ui-fallback-native10/strict-final3.log`, `C:/Users/Travis/AppData/Local/Temp/a2ui-fallback-solution-build-clean.log`, and `C:/Users/Travis/AppData/Local/Temp/a2ui-fallback-package-clean`.

## Checklist

### Design and implementation

- [x] Fetch upstream and identify `93730e57` as the first post-pin client-side v1.0 conformance change; exclude documentation-only and server/agent SDK work.
- [x] Compare Web/Lit, Flutter, and SwiftUI fallback behavior and document the convergence decision.
- [x] Add root/child pending and unknown/cyclic fallback presentation without weakening atomic validation.
- [x] Add upstream-shaped payload aliases while retaining WinUI compatibility fields and partial-catalog behavior.
- [x] Implement direct slot replacement, nested slot-parent tracking, and rollback for visible fallbacks.
- [x] Add focused native coverage for Column, Row, List, nonzero Grid slots, empty-array rejection, error payloads, builder failures, unknown-to-resolved replacement, and rollback.

### Verification and pin

- [x] Run the focused card and the existing native regression suite.
- [x] Run offline and expanded contract suites and verify the candidate corpus.
- [x] Run integrated native and foundation reports; inspect the strict diagnostic.
- [x] Run the isolated proposal, review its sole revision change, and apply only reviewed pin/provenance updates.
- [x] Confirm the final proposal with both TRX files reports no inventory drift.
- [x] Run the full solution build and package content inspection.
- [x] Update current pin references, conformance status, architecture, host-catalog guidance, and README/notices. `docs/v1.0/conformance-gaps.md` needs no new gap; only its pin reference changed.

### Final review and commit

- [x] Fresh bounded final review against the conformance suite and upstream Web, Flutter, and Swift behavior; update this document with findings.
- [x] Commit only on `conformance` with a conventional commit and the `conformance-fallbacks` tag.

## Final review

**Final verdict: approved.** The two prior bounded reviews found no remaining correctness blocker after the Grid layout and nullable-test fixes. Their only unsupported-evidence concern was the clean-build log path; that path is now recorded in Verification evidence and the referenced log confirms 0 warnings and 0 errors. Empty initial arrays remain rejected because upstream `ComponentsList` requires `minItems: 1`, distinct from an omitted component list. Final3 evidence confirms 825 offline and 1,375 expanded passes, 777 native passes with no integrated gaps, only the known version-isolation strict difference, and no inventory drift.
