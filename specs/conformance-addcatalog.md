# Conformance `addcatalog`: active-surface catalogs and null literals

## Introduction

The first v1.0 conformance change after pinned upstream commit `747940b475c2603b73b215675463b75b033dfdee` is `e06163bd525ed15f33e630e1922fe5f7314e1fcf` (`fix(core)!: propagate addCatalog to active surfaces and parse null keyword in expressions`). It requires catalogs registered with `addCatalog` to become available to existing protocol-compatible surfaces, while incompatible catalogs remain isolated, and requires the expression `null` keyword to preserve JSON null in function arguments. This matters because a long-lived surface otherwise cannot use a later catalog and a nullable function argument is silently changed to an empty string.

Upstream Web and Dart pre-check compatible active surfaces before mutating catalog state and reject duplicate or conflicting registrations. Swift propagates compatible catalogs through `MessageProcessor` and `SurfaceViewModel` and invalidates resolver schema entries, but does not perform the same cross-surface preflight. The Web, Swift, and Dart expression parsers return literal null for `null`, while top-level interpolation contributes no text. Flutter consumes the Dart core catalog model and keys resolved subtrees by implementation; the upstream commit does not add a separate Flutter widget implementation.

Before this change, WinUI captured each v1.0 surface's catalog snapshot at creation, and `A2UIRouter.AddCatalog` updated only the router inventory. The implementation now replaces compatible active surfaces' snapshots and filters v1.0 captures, while existing occurrences keep their bindings until the next component update, matching upstream core's lack of a forced rebuild. Its expression parser now preserves JSON null for arguments and empty text for top-level null interpolation, while retaining WinUI's native controls and existing host API.

## Upstream evidence and WinUI decision

The comparison stops at `e06163bd525ed15f33e630e1922fe5f7314e1fcf`; later commits through `main` at `929c45ed134fd725ac6448bed7a6d825ec7bb10b` are not part of this change. The upstream proposal adds two `core/add_catalog.yaml` cases, renames the null-argument expression case, and changes only the `add_catalog.yaml` and `expressions.yaml` imported source blobs. The proposed inventory is 977 cases; the expression projection remains 105.

Web (`typescript/core/web_core`) and Dart (`dart/a2ui_core`) preflight compatible active surfaces before propagation. Swift (`swift/core`) updates the processor and surface catalogs and evicts resolver schema entries, with a weaker cross-surface preflight. Flutter's `A2uiSurface` and `NodeView` already rebuild from the Dart resolver and key subtrees by implementation, so no separate Flutter widget change is required when the core emits its existing resolver notifications. WinUI can converge without a new documented gap: its public `AddCatalog(Catalog)` remains a local host registration API, not a new server-side or wire message, and native WinUI controls remain the rendering implementation. WinUI's stronger preflight is a safety improvement, not a wire-contract divergence.

## Concrete implementation plan

### Contracts and state

- Keep `A2UIRouter.AddCatalog(Catalog)` as the only registration entry point. Build and validate the candidate `NativeCatalog` before publishing it. Reject a duplicate catalog ID or an invalid catalog without changing the router inventory or any active surface.
- A v1.0 `VersionedSurface` may capture a newly registered catalog only when the catalog protocol is compatible with that surface. A v0.9-only catalog must not become visible to a v1.0 surface. Preflight all affected active surfaces before committing the router inventory or any surface snapshot so a rejected registration is atomic.
- Give `VersionedSurface` an internal catalog-update operation. It replaces the captured `SurfaceCatalogs` snapshot used by normalization and component resolution; the existing `SurfaceContext.FindComponent` closure continues to read the current definitions. Existing occurrences keep their bindings until the next component update, matching upstream core behavior rather than forcing a remount. Preserve the existing `Update` atomicity and disposal rules. The router must use the same candidate catalog for newly created surfaces.
- Do not add an `addCatalog` wire envelope or agent SDK. The upstream `addCatalogPaths` conformance driver maps to the existing local host registration operation; subsequent `updateComponents` messages exercise the public rendering path.
- Expression literals remain internal parser values. `null` is a literal null in function arguments and nested expressions. In a top-level interpolation it contributes no text, and adjacent literal text coalesces as before (`a${null}b` becomes `ab`). A path such as `nullValue` remains a reference.

### File changes

1. `src/Expressions/ExpressionTemplate.cs` (the `Literal` declaration near line 9, interpolation handling near lines 54–59, and keyword parsing near line 99): allow a nullable literal value, parse the exact `null` keyword as null, and suppress only that null value when assembling top-level template parts. Keep the existing depth, node, length, and keyword-boundary checks.
2. `src/Expressions/Evaluation.cs` (literal evaluation near line 257): serialize a nullable literal to a JSON node, preserving JSON null for arguments. Retain `Display(null) == string.Empty` for native formatting.
3. `src/Hosting/A2UIRouter.cs` (`AddCatalog` near lines 74–81), `src/Hosting/VersionedSurface.cs` (catalog fields and constructor near lines 14–80), and `src/Rendering/NativeCatalog.cs` (`Capture` near lines 186–190): add candidate validation, compatible-snapshot propagation, v1.0-only capture filtering, and the internal surface update path. Update all catalog-dependent resolution through the new snapshot rather than leaving a per-surface stale capture.
4. `src/Tests/Contract.Tests/EvaluationTests.cs` and, where the imported corpus projection needs it, `src/Tests/Contract.Tests/CorpusTests.cs` (literal projection near line 86): add focused null parsing/evaluation coverage and preserve the existing expression projection contract.
5. `src/Tests/WinUI.Tests/ExternalCatalogTests.cs` and `src/Tests/WinUI.Tests/ProcessorTests.cs`: add active-surface compatible propagation, incompatible-version rejection, duplicate rejection without mutation, later-surface behavior, and actual mounted-content checks. Use the existing catalog fixtures and UI test harness; do not add server-side SDK tests.
6. `src/Tests/Conformance/upstream.lock.json`, `src/Tests/Conformance/cases.jsonl`, and `src/Tests/Conformance/acceptance.lock.json`: apply only the reviewed proposal for `e06163bd525ed15f33e630e1922fe5f7314e1fcf`, then regenerate the reviewed acceptance digests. Do not carry forward the old null-argument case or old active-surface snapshot expectation.
7. `docs/v1.0/conformance.md`, `docs/v1.0/conformance-status.md`, and `docs/v1.0/conformance-gaps.md` if needed: record the new pin, changed case counts, implementation evidence, and the fact that no new intentional divergence is introduced. Keep the four existing safety differences unchanged.

### Tests and success criteria

- [x] Upstream comparison and Web/Swift/Dart/Flutter evidence are recorded with commit IDs and file references.
- [x] Null function arguments arrive as JSON null; `a${null}b` renders `ab`; keyword-prefixed paths remain references.
- [x] A catalog added after surface creation resolves in an existing compatible surface and in a later surface, with mounted native content verified.
- [x] An incompatible catalog is not captured by an active surface; duplicate and invalid registrations leave the prior catalog inventory and views unchanged.
- [x] Focused contract tests, the 702-test offline run, the 1,251-test expanded run, and the WinUI test executable pass.
- [x] The candidate corpus imports and verifies all 977 cases, and the expanded tests pass.
- [x] Freeze the final source, regenerate TRX and native receipts, and confirm the strict comparison reports only the four pre-existing intentional differences.
- [x] Pins, locks, generated case rows, and conformance documentation describe the same `e06163bd` revision and 977-case inventory.
- [x] A fresh final reviewer checks the implementation against the conformance suite and upstream Flutter, Swift, and Web renderers and updates this document.

### Verification notes

The candidate corpus was imported with `import_fixtures.py --refresh` and verified by `baseline.py verify`. The final source-frozen offline and expanded TRX runs passed 702 and 1,251 tests respectively. The native WinUI runner exited zero and produced a fresh receipt stream. The integrated and Phase 1B report passed with 727 passed cases, four unsupported intentional differences, 246 not-applicable cases, no integrated gaps, and no missing foundation receipts. The strict diagnostic exited 1 with the same disposition counts, as required. Baseline, report, and mode/rejection checks also passed. The full solution build completed with zero warnings and errors.

## Final review

- **Upstream parity:** The `e06163bd` comparison shows Web/Dart preflighting compatible active surfaces and Swift propagating catalogs while invalidating resolver schema entries. WinUI builds and validates a candidate before publishing it, precomputes compatible snapshots, and filters v1.0 captures (`src/Hosting/A2UIRouter.cs:73-113`, `src/Hosting/VersionedSurface.cs:93-117`, `src/Rendering/NativeCatalog.cs:186-197`). Flutter has no renderer change in this commit; its surface still listens to the core resolver and `NodeView` keys implementation subtrees by `node.impl` (`dart/a2ui_flutter/lib/src/a2ui_surface.dart:60-65`, `dart/a2ui_flutter/lib/src/node_view.dart:253-256`), so no separate Flutter port is required.
- **Null expressions:** The parser now returns a nullable literal, suppresses only top-level null interpolation, and preserves keyword-prefixed paths (`src/Expressions/ExpressionTemplate.cs:54-60,97-100`). Evaluation serializes the literal as JSON null while retaining empty native display text (`src/Expressions/Evaluation.cs:254-259`); focused tests cover both behaviors (`src/Tests/Contract.Tests/EvaluationTests.cs:66-89`, `src/Tests/Contract.Tests/CorpusTests.cs:84-96`).
- **Catalog behavior and evidence:** Active-surface mounting, duplicate rejection without view mutation, and later-surface use are exercised in `src/Tests/WinUI.Tests/ExternalCatalogTests.cs:130-157`; the schema adapter refreshes snapshots at `src/Tests/WinUI.Tests/ProcessorTests.cs:258-268`. The four new case rows are locked at `src/Tests/Conformance/cases.jsonl:71-74`, and the revision/counts agree with `src/Tests/Conformance/upstream.lock.json:3` and `docs/v1.0/conformance-status.md:5-8,28-43`. Final evidence records 702 offline passes (`a2ui-addcatalog-final2.q2YZO1/offline.log:13`), 1,251 expanded passes (`expanded.log:14`), and 727 passed/four unsupported/246 not applicable with no gaps (`report-final.log:1-4`; `strict-final.log:1-3`).
- **Residual state:** No new intentional divergence was found. Existing mounted occurrences retain their bindings until a subsequent component update (`src/Hosting/VersionedSurface.cs:109-117`), as documented; the four pre-existing safety differences remain unchanged. The final-review checklist is complete.
