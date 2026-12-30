# Conformance `childrefs`: envelope IDs are not child references

**Status:** implementation and verification complete; fresh final review approved  
**Current pin:** `1ff5fdafe9b0d2d8ea310ef5e7ebc7742e12bd9d`  
**Previous pin:** `8358f35eaf58c42e03d6a9e481e5b477f3b68ecc`  
**First relevant upstream change:** `1ff5fdafe9b0d2d8ea310ef5e7ebc7742e12bd9d`  
**Fetched upstream `main`:** `93730e57a` (comparison stopped at the first relevant change)

## Introduction

Upstream commit `1ff5fdafe9b0d2d8ea310ef5e7ebc7742e12bd9d` corrects v1.0 child-reference discovery so a component's top-level `id` is treated as its envelope identity, not as a reference to another component. Without that correction, a schema that reuses `ComponentId` for the standard envelope can make every component appear self-referential during topology validation; the change is necessary to validate and mount ordinary root/leaf trees while still rejecting a real `child: "root"` cycle.

Upstream Web implements the fix in both schema-analysis paths: `extractRefFields` removes only the top-level `id` field, and raw JSON Schema inspection skips that field while retaining nested array-item references. At the same revision Swift already excludes `id` through `GraphTopologyValidator.nonReferenceKeys`, and Flutter/Dart already skips top-level `id` and `component` in `ReferenceSchemaReader.fields`; neither platform needs a new widget or wire API for this commit. Web's added tests cover Zod and raw schemas, valid root/leaf topology, a genuine self-child, and preservation of nested `items.id` references.

WinUI has separate Basic, authored-catalog, and closed-document reference-extraction paths. The Basic reader follows schema-typed child fields rather than arbitrary strings, while the authored matcher could record a `ComponentId` slot for the envelope `/id`, and the document validator could likewise enumerate that field. WinUI now excludes only the top-level envelope field in each reference-analysis path, preserves real child, list, template, and nested `id` references, and reuses the existing child plan for closed-document validation and native mounting. The public host API and wire messages are unchanged. No new intentional divergence or server-side SDK feature was introduced; this is a client-side topology correctness fix.

## Upstream comparison and decision

The read-only proposal from `8358f35e` to `1ff5fdafe` reports no unresolved issues, no behavioral-case additions or removals, and no projection-count changes. Its only changed imported source blob is `conformance/test_data/catalogs/list_item_action_catalog_v1_0.json`, introduced by the intervening agent/Express work. That agent feature is outside this library's scope; the renderer change itself is in Web core and does not alter the wire schema or conformance case inventory.

| Renderer | Implementation at `1ff5fdafe` | WinUI consequence |
| --- | --- | --- |
| Web/TypeScript | `typescript/core/web_core/src/resolution/ref-fields.ts` deletes top-level `id` after schema analysis; `catalog/reference-map.ts` skips top-level `id` in `inspectRawProperties`. Tests in the same commit cover Zod, raw JSON Schema, topology, self-reference, and nested references. | Exclude the envelope field at the component-root boundary in both typed/authored and raw/document paths. Do not remove the `ComponentId` schema marker or discard nested `id` fields. |
| Swift | `swift/core/Sources/A2UICore/Validation/GraphTopologyValidator.swift` defines `nonReferenceKeys` with `id`, `component`, and catalog/metadata keys, and `extractReferences` applies it before schema traversal. | WinUI already needs the same root-boundary rule; use the existing graph and mount plans rather than adding a Swift-style parallel validator. |
| Flutter/Dart | `dart/a2ui_core/lib/src/primitives/reference_schema.dart` skips top-level `id` and `component` in `ReferenceSchemaReader.fields`; `validation/component_refs.dart` consumes that map for graph validation and resolution. | Reuse WinUI's existing `CatalogSchema`/`ChildPlanResolver` plan so graph validation and native mounting cannot disagree. |

Convergence is feasible without changing `docs/v1.0/conformance-gaps.md`. The schema's top-level `id` remains a valid `ComponentId` for envelope validation; only reference discovery changes. Legacy v0.8 behavior and server-side SDKs remain untouched.

## Reference and message contract

- A component definition retains its existing wire shape: `id` identifies that definition, `component` selects its type, and real child fields contain IDs of other definitions.
- At the component root, `id` never contributes a graph edge or mounted child slot, even when its schema is `$ref: ComponentId` or `Child`.
- A nested object or array-item property named `id` remains a reference when its own schema says `ComponentId`, `Child`, or `ChildList`; the exclusion is not a global property-name filter.
- Child lists, `{componentId, path}` templates, repeated IDs, ordering, pending references, composition checks, cycle detection, and expanded-node accounting retain their existing contracts.
- No message contract, public host API, native control, or legacy v0.8 behavior changes.

## Concrete implementation plan

### Phase 1 — root-aware reference extraction

1. Update `src/Protocol/CatalogSchema.cs` in `MatchComponent` and `Matches` near lines 212–253. Record successful schema annotations for both mounted and closed-document schemas, and do not add a slot when the current pointer is exactly the component envelope `/id`. Retain every other pointer, including nested `/items/0/id`, and preserve all validation assertions and the existing `FieldsForMount` cache behavior.
2. Update `src/Protocol/BasicSchema.cs` in `Children` near lines 68–100. Carry a root/nested context through `allOf`, object properties, and array items so only a root field named `id` is skipped. Keep schema-typed traversal; do not scan arbitrary string values for IDs.
3. Update `src/Protocol/DocumentValidator.cs` in its `Children` callback near lines 54–85. Use `ChildPlanResolver.FromSchema` with the normalized catalog's `OrderedChildren` result instead of maintaining a second schema walker. Convert array-index pointers back to the existing diagnostic form (for example, `items[0].id`) and retain template edges without inventing a new wire contract.
4. Check `src/Rendering/NativeCatalog.cs` (`UnboundReferences`, lines 73–78) and `src/Rendering/HostComponentBridge.cs` (`Plan`, lines 83–86). They should inherit the corrected `OrderedChildren` result without a second, inconsistent filter. Do not change `CatalogDocuments.Flatten`: the exported validation schema must continue to describe the envelope `id` as a `ComponentId`.

### Phase 2 — focused contract and native tests

- Extend `src/Tests/Contract.Tests/GraphTests.cs` with a raw/authored schema containing a top-level `ComponentId` `id`: a valid root/leaf batch must pass, a real `child: "root"` self-reference must still fail, and nested `items[].id` must remain an edge.
- Assert the effective schema plan in `src/Tests/Contract.Tests/GraphTests.cs`: no envelope self-edge, preserved direct child and nested `id` edges, and the exact ordered pointers `/child` and `/items/0/id`. The same test exercises the closed `DocumentValidator` path.
- Add a native regression in `src/Tests/WinUI.Tests/ExternalCatalogTests.cs` that mounts a Basic `Card`/`Text` tree with envelope IDs, verifies actual mounted content, and rejects a genuine self-child without destroying the prior view.
- Add the new contract-test identities to the reviewed offline inventory only after running them; do not hand-bless expanded or upstream case inventories.

### Phase 3 — pin, locks, and documentation

- Review and apply only the `1ff5fdafe` proposal. Keep the old accepted pin and evidence until the replacement is verified. If the required import refresh changes the agent-only catalog blob, treat it as upstream provenance data only; do not implement or test the agent SDK feature.
- Update `src/Tests/Conformance/upstream.lock.json` and the reviewed provenance/acceptance digests, plus any pin references in `docs/v1.0/README.md`, `docs/v1.0/conformance.md`, `docs/v1.0/conformance-status.md`, `docs/v1.0/host-catalogs.md`, `src/Tests/Conformance/acceptance.md`, `src/Tests/Conformance/comparison_inventory.py`, and `src/THIRD-PARTY-NOTICES.md` that identify the accepted revision.
- Update conformance status with actual executed results, not proposal counts. Keep the existing intentional differences unchanged and do not add a new gap for this fix.

## Verification notes

- Offline: **822 passed**, including the new `GraphTests.EnvelopeIdIsNotAChildReference` identity. Expanded: **1,372 passed**. Corpus verification covered **1,026 cases in 40 suites**.
- Integrated native: **777 passed**, zero failed, zero skipped, one intentional `version-isolation` difference, and **248 not applicable**. Integrated gaps were `[]` and missing Phase 1B receipts were `{}`.
- Foundation: **634 whole cases passed**, **114 shared observations passed**, and **43 rendered examples** with mounted content and no errors. Strict comparison exited 1 only for `version-isolation`.
- The final proposal with both TRX files reported **no inventory drift**. The new test is offline-only; upstream case, expanded, catalog, fixture, and projection inventories are unchanged.
- Direct JSON and Express transcript verification passed with Python 3.13. The full solution build had zero warnings and errors; package build and content inspection passed.
- Evidence: `C:/workspaces/a2ui-childrefs-final-offline`, `C:/workspaces/a2ui-childrefs-final-expanded`, `C:/workspaces/a2ui-childrefs-final-native.jsonl`, and `C:/workspaces/a2ui-childrefs-final-report`.

## Final review

**Verdict: approved; no blockers found.** The bounded review found root-only exclusion in `BasicSchema` and `CatalogSchema`, while nested array-item `id` pointers remain in the plan. `DocumentValidator` consumes the same `OrderedChildren`/`ChildPlanResolver` plan as mounting, preserving graph/mount semantics. Focused tests cover valid root/leaf trees, nested `items[0].id` diagnostics, real self-cycles, exact `/child` and `/items/0/id` pointers, and native atomic rejection.

At `1ff5fdafe9b0d2d8ea310ef5e7ebc7742e12bd9d`, the upstream Web diff removes only top-level `id` in both reference paths; Swift and Dart retain their root-key exclusions. The lock diff moves the upstream revision to the requested pin, updates provenance/offline digests, and adds one offline test identity without changing the expanded lock.

Recorded evidence: offline **822/822 passed**; expanded **1,372/1,372 passed**; strict and WinUI JSONL each contain **1,026 records = 777 passed + 249 skipped** (the specification records 248 not-applicable cases and one intentional `version-isolation` difference). Native JSONL contains **43 created** states and **44 passed** statuses. No tests were rerun in this review.

## Checklist

### Design and review

- [x] Fetch upstream and identify `1ff5fdafe` as the first post-pin client-side v1.0 conformance change; exclude agent/server SDK work.
- [x] Compare Web, Swift, and Flutter reference discovery and record the root-versus-nested contract.
- [x] Run the isolated pin proposal and compare; no case or projection drift was reported.
- [x] Confirm the implementation preserves all existing public and wire contracts.

### Implementation and tests

- [x] Implement root-aware exclusions in Basic, authored, and document reference extraction.
- [x] Preserve direct, list, template, repeated, and nested references and existing diagnostics.
- [x] Add focused contract and native regression tests for valid trees and genuine cycles.
- [x] Run focused tests, the complete offline suite, and available expanded/native checks; investigate every failure.
- [x] Verify the final pin proposal has no unreviewed inventory drift.

### Pin and documentation

- [x] Apply only the reviewed pin/provenance update and reviewed test identities.
- [x] Update conformance documentation with the new pin and actual verification results.
- [x] Obtain a fresh bounded final review and update this document with its outcome.
- [x] Commit only in `conformance-childrefs` using a conventional commit with a markdown list of key changes.
