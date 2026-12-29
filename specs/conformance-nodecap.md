# Conformance `nodecap`: expanded component occurrence limit

## Introduction

Upstream commit `061a57192c2873c7abbc0659ac9f08913d90a830` is the first post-pin client-side v1.0 conformance-inventory change after `64e7a9d541b549ea663b1bf57a92c2e36c04a9b1`. It adds three `message_processor_v1_0.yaml` cases for the default expanded-node limit of 10,000: a shared-child DAG bomb must fail with `RECURSION_LIMIT_EXCEEDED`, exactly 10,000 expanded occurrences must be accepted, and 10,001 must fail. This limit is necessary to stop a small acyclic definition graph with repeated child references from causing unbounded mounting work or memory use.

At this checkpoint Web's `SurfaceComponentsModel.validateTopology` calls an iterative, memoized `checkExpandedNodeLimit`; Swift's `GraphTopologyValidator.validateExpandedNodeLimit` and Flutter/Dart's `checkComponentGraph`/`_checkExpandedNodeLimit` implement the same occurrence-based topology guard. All three default to 10,000, count missing references as placeholders, and reject only counts above the limit. Their NodeResolver implementations separately cap live nodes and report `MAX_NODES_EXCEEDED`; that is a distinct dynamic-resolution contract, not one of the three new topology cases. WinUI will enforce the topology contract with the same 10,000 boundary for strict, complete graphs. Its relaxed streaming admission path will retain the existing 2,000-occurrence safety boundary and rejection mechanism; that distinction is required by the existing capacity conformance case.

WinUI already caps definitions, depth, and cycles, but `ComponentGraph.Check` memoizes graph heights and does not count expanded occurrences. Its live `Fits` and inert-layout paths also use the old 2,000-occurrence budget. This branch will add an iterative bounded occurrence count to candidate validation, use 10,000 for strict, complete v1.0 graphs while retaining the 2,000-definition cap and the relaxed-streaming 2,000-occurrence guard, preserve atomic updates and the existing public API, and map the failure to the upstream error contract. No wire message or server-side SDK feature is involved; convergence is feasible without a new intentional divergence if the native runner reproduces the three strict cases and the existing relaxed capacity case.

Current pin: `061a57192c2873c7abbc0659ac9f08913d90a830`  
First relevant upstream change: `061a57192c2873c7abbc0659ac9f08913d90a830`  
Fetched upstream `main`: `e74d67e0a713c58455128ae4e60b75984355edbb`  
Status: implementation, verification, and final review complete

## Upstream comparison and convergence decision

The comparison stops at `061a5719`; later commits through the fetched `main` are not silently adopted. The read-only proposal adds exactly three cases and changes only `conformance/core/message_processor_v1_0.yaml`; `review-files` accepts the draft with no unresolved issues. The proposed inventory grows from 1,023 to 1,026 cases, and `core/message_processor_v1_0.yaml` grows from 84 to 87 cases. The proposal's case digest is `906ce0701c01f943314aa7b5a71b092acc61bab19333a25108bf672ecdd8c2df` and its provenance digest is `567c6493782087e0e8c003f409f654f18f80e4f8457e4683254ebd7952e7061b`; these are review outputs, not approved lock updates.

| Renderer | Implementation at `061a5719` | WinUI consequence |
| --- | --- | --- |
| Web/TypeScript | `typescript/core/web_core/src/state/surface-components-model.ts:301-427` validates the cap and uses an explicit post-order stack with memoized subtree counts. `src/validation/integrity-checker.ts:24-25` defines `MAX_EXPANDED_NODES = 10_000`. `src/resolution/node-resolver.ts` separately bounds live nodes and emits `MAX_NODES_EXCEEDED`. | Count repeated occurrences before committing the candidate. Keep the separate dynamic resolver behavior explicit rather than confusing it with the topology error. |
| Swift | `swift/core/Sources/A2UICore/Validation/GraphTopologyValidator.swift:22-24,433-533` defines `maxExpandedNodes = 10_000` and uses an iterative post-order walk with back-edge handling. `Resolution/NodeResolver.swift` has a separate live-node cap. | Use the same inclusive boundary and occurrence semantics; preserve WinUI's existing cycle and rollback policy. |
| Flutter/Dart | `dart/a2ui_core/lib/src/validation/component_graph.dart:32-34,454-601` defines `maxExpandedComponentNodes = 10000` and computes memoized counts iteratively. `resolution/node_resolver.dart` separately caps active nodes. | Converge on the topology count and `RECURSION_LIMIT_EXCEEDED`; no Flutter widget API is needed. |

The upstream topology error is internally `A2uiRecursionError`/`A2UIRecursionError` with `Expanded component tree limit exceeded: node count > <limit>`; the message processors map it to `RECURSION_LIMIT_EXCEEDED`. WinUI will expose the conformance message `Expanded component tree limit exceeded` through its existing `SurfaceFault` path. The existing capacity difference for the 2,000-definition/relaxed-streaming scaling case remains unchanged. No new intentional divergence is proposed, provided the exact-limit strict native case passes and relaxed model expansion remains bounded at 2,000.

## Message and error contract

There is no new wire message. A strict, complete v1.0 `updateComponents` candidate is rejected when its expanded occurrence count exceeds 10,000, including when repeated references make the count much larger than the number of definitions. The rejection must use the existing renderer-error path with code `RECURSION_LIMIT_EXCEEDED`, the affected surface ID, and message `Expanded component tree limit exceeded`. Exactly 10,000 occurrences remains valid. Relaxed streaming keeps its existing 2,000-occurrence admission guard, and legacy v0.8 behavior and the existing definition, depth, dangling-reference, cycle, and rollback rules remain unchanged.

## Concrete implementation plan

### Phase 1 — bounded graph validation

- [x] Update `src/Protocol/ComponentGraph.cs` near the `GraphIssue` enum, `GraphDiagnostic.Message`, and `Check` traversal: add `ExpandedNodeLimit`, the exact upstream message, a 10,000 default constant, and an optional cap for v1.0 callers. Use an iterative post-order frame stack and memoized subtree totals; count the root, every repeated child occurrence, and missing placeholders, and stop as soon as the total would exceed the cap. Count all subtrees only for a missing root or the relaxed combination `allowOrphans && !complete`; with a present root and orphans-only allowance, count the root subtree.
- [x] Update `src/Protocol/TopologyValidator.cs` in `Replace` near lines 93-99: pass the cap only for non-legacy v1.0 graphs. Propagate the new diagnostic as `SurfaceFault(FaultCode.RecursionLimitExceeded, ...)`; keep all other graph errors and the staged commit unchanged.
- [x] Update `src/Hosting/VersionedSurface.cs` in `Update` near lines 216-220 and `GraphFallback` near lines 128-138: pass the v1.0 cap and map `ExpandedNodeLimit` to `RECURSION_LIMIT_EXCEEDED` with category `RecursionError`, without marking a replacement as an integrity error.
- [x] Keep `ShowInertLayout` at the relaxed 2,000-occurrence budget. Pass a policy-dependent expansion limit to `Fits` and `Data.Admit`: 10,000 for strict, complete graphs and 2,000 when dangling references or orphans are allowed. Keep `SurfaceHost.MaxComponentsPerSurface = 2000` for definitions and legacy rendering unchanged, and preserve model-write rollback.
- [x] Do not change public protocol records, host options, wire messages, or server-side SDK behavior.

### Phase 2 — focused contract and native tests

- [x] Extend `src/Tests/Contract.Tests/GraphTests.cs` after the existing depth test: cover a small shared DAG at its exact limit and one over, the actual 13-definition DAG bomb, the 10,000/10,001 boundary, missing-placeholder and allowed-orphan counting, and the new `SurfaceFault` code/category/message. The focused 12-test GraphTests run passed.
- [x] Keep the existing relaxed `SlotTests` 2,000-row model-growth guard unchanged; it is the safety control for the documented streaming difference rather than the strict 10,000 boundary test.
- [x] Import and replay all three upstream cases through `ProcessorTests`; verify the DAG bomb and one-past case return code `RECURSION_LIMIT_EXCEEDED`, surface ID, category `RecursionError`, and message `Expanded component tree limit exceeded`, while the exact-limit surface exists and no rejected update mutates state.
- [x] Run focused contract tests and the native test executable, then the complete offline and expanded conformance suites.

### Phase 3 — reviewed pin, locks, and documentation

- [x] Propose and review upstream commit `061a5719` with `baseline.py propose`, `compare`, and `review-files`; the draft has three additions, one changed source, no removals, and no unresolved issues.
- [x] Refresh only the reviewed corpus inputs in an isolated export and update `upstream.lock.json`, `cases.jsonl`, the reviewed offline identities, and `acceptance.lock.json` from actual proposals and test results. Keep the original 550 corpus-only expanded rows; the six new ordinary GraphTests belong only to the offline inventory. Do not copy the draft over a lock.
- [x] Update pin references in `docs/v1.0/README.md`, `docs/v1.0/conformance.md`, `docs/v1.0/conformance-status.md`, `docs/v1.0/host-catalogs.md`, `docs/v1.0/protocol.md`, `src/README.md`, `src/Tests/Conformance/acceptance.md`, `src/Tests/Conformance/comparison_inventory.py`, and `src/THIRD-PARTY-NOTICES.md` where they identify the accepted revision or occurrence budget.
- [x] Update candidate verification counts in `docs/v1.0/conformance-status.md` from completed runs. Keep the two existing intentional differences unchanged.

### Verification checklist

- [x] The DAG bomb is rejected without excessive expansion or mutation.
- [x] Exactly 10,000 expanded occurrences are accepted and 10,001 are rejected.
- [x] Existing graph, rollback, legacy, definition-capacity, relaxed 2,000-row model-growth, and native tests remain green; strict complete graphs accept 10,000 and reject 10,001.
- [x] The reviewed corpus and strict comparison contain only the documented pre-existing differences.
- [x] Pins, locks, generated inputs, and documentation agree with the accepted revision.
- [x] A fresh bounded final reviewer has assessed the implementation against the conformance suite and upstream Flutter, Swift, and Web implementations and updated this document; see Final review for the verdict, resolved orphan case, and remaining intentional differences.

## Verification notes

- The first read-only proposal added three cases and changed one source blob. The second proposal used the actual offline and expanded TRX files. Its expanded draft repeated six ordinary GraphTests already owned by the offline inventory; review removed only those duplicates and retained the original 550 corpus-only expanded rows.
- Focused `GraphTests`: 12 passed. `C:/workspaces/a2ui-nodecap-verified-offline/offline.trx` contains 797/797 passes and `C:/workspaces/a2ui-nodecap-verified-expanded/expanded.trx` contains 1,347/1,347 passes. The saved logs and TRX files in `C:/workspaces/a2ui-nodecap-verified-modes` also confirm the repeated offline run and the missing, invalid, and stale corpus rejection controls.
- `C:/workspaces/a2ui-nodecap-verified-native/native.jsonl` contains 545 version-1 receipt rows. All three new processor cases passed, and the existing relaxed capacity boundary passed.
- `C:/workspaces/a2ui-nodecap-verified-report/winui.coverage.json` contains 776 passed, 248 not applicable, and 2 unsupported rows. `winui.foundation.json` beside it contains 633 passed whole cases, 115 passed shared observations, 43 passed rendered examples, and no gaps. `C:/workspaces/a2ui-nodecap-verified-strict/winui.coverage.json` has the same 776/248/2 totals and exactly the existing `capacity` and `version-isolation` differences.
- Upstream Direct JSON and Express transcript verification passed with Python 3.13 in the earlier evidence. The separate upstream schema runner was not run; no schema-runner pass is claimed.
- The saved verified mode logs show the Release build and passing runs. `C:/workspaces/a2ui-nodecap-verified-package/A2UI.WinUI.0.8.0-preview.1.nupkg` contains the renderer, the three source-built json-everything assemblies, and license notices. The separate package-only consumer proof was not run.
- Direct inventory recheck after the bounded reviewer: `offline.jsonl` has 767 rows (795 multiplicity) and `expanded.jsonl` has 550 rows; their IDs and names are disjoint. Their digests are `306b15ad9a856a94c7af0f0b5ac06adcc9088701c45652ed84cf8a017e2e2f86` and `87585c892b3df5573f5dcb82941d140a498cef5e7561302046d8d490135dfc3f`, matching `acceptance.lock.json`.

## Final review

Bounded final review used source inspection and saved evidence; no builds or tests were run. The reviewer confirmed the strict cases and parity fix. A direct post-review inventory check completed the one item left outside its tool bound.

**Verdict: no blocker for the three pinned strict conformance cases. The prior present-root/orphans-only parity issue is resolved.**

- At commit `061a57192c2873c7abbc0659ac9f08913d90a830`, Web, Swift, and Flutter/Dart enumerate all subtrees only for `allowMissingRoot`; otherwise they count the present root subtree. WinUI now sets `countAll` only for a missing root or `allowOrphans && !complete` (`src/Protocol/ComponentGraph.cs`). The present-root/orphans-only regression in `src/Tests/Contract.Tests/GraphTests.cs` therefore resolves the prior orphan parity issue for that case.
- The pinned upstream payloads independently compute to 22,369,621 occurrences for the DAG bomb, exactly 10,000 for `test_expanded_node_limit_at_limit`, and 10,001 for `test_expanded_node_limit_one_past_limit_error`. The iterative memoized WinUI counter counts repeated children and missing placeholders and stops above the limit. All three native receipts are `passed` in `C:/workspaces/a2ui-nodecap-verified-native/native.jsonl` (545 rows total).
- `src/Protocol/TopologyValidator.cs` commits only after `ComponentGraph.Check` succeeds. `src/Hosting/VersionedSurface.cs` maps the diagnostic to `RECURSION_LIMIT_EXCEEDED` with message `Expanded component tree limit exceeded` before mounting or commit. Strict complete graphs use 10,000; the documented relaxed streaming path retains its 2,000-occurrence safety budget.
- Verified final evidence agrees with the expected run totals: 797 offline passes, 1,347 expanded passes, 545 native receipts, 776 integrated passes, 633 foundation cases, 115 observations, and 43 examples. Both integrated and strict coverage reports contain exactly the two existing `capacity` and `version-isolation` differences. The verified package contains the expected renderer, json-everything assemblies, and notices.
- **Remaining intentional differences:** the existing relaxed capacity boundary and version-isolation difference remain unchanged; no new intentional divergence or strict-case blocker was found. The direct inventory recheck confirmed 767 offline rows, 550 expanded rows, disjoint IDs/names, and both lock digests.

This review changed only `specs/conformance-nodecap.md`.
