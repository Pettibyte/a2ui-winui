# Conformance `strict`: version-correct v1.0 catalog validation

**Status:** complete; final review approved

**Current pin:** `6275ea363dba89ead40d44c106f0a4183d738b7e`  
**Previous pin:** `1ff5fdafe9b0d2d8ea310ef5e7ebc7742e12bd9d`  
**First relevant upstream change:** `6275ea363dba89ead40d44c106f0a4183d738b7e`  
**Fetched upstream `main`:** `93730e57acf2d653f9b572da1d2ed094840c03d7` (comparison stopped at the first relevant change)

## Introduction

Upstream commit `6275ea363dba89ead40d44c106f0a4183d738b7e` makes a v1.0 catalog loaded from JSON resolve protocol references against the v1.0 common types, rather than the runtime superset shared with v0.9. This is necessary because a v1.0 check rule must contain a binding or function call rather than a literal Boolean, unknown rule keys must be rejected, and a v1.0 function call may contain only its declared envelope keys. The earlier post-pin Swift commit is a performance optimization with matching acceptance behavior, and the later fallback-rendering feature is outside this first conformance change.

Upstream Web implements this by recording the v1.0 common-schema set for each parsed v1.0 catalog document and using it for property and mixin references; its generator also adds the function-call key refinement. Flutter/Dart has strict v1.0 common-type schemas and validator checks for `@call` and the allowed call fields. Swift embeds the v1.0 specification schemas, but its inspected compatibility parser and validator still recognize some unprefixed legacy keys, so Swift is not a uniform runtime model to copy. WinUI already has strict v1.0 rules in `BasicSchema` and `WireSchemas`, but its non-host catalog normalization removed `@checks` before closed-document validation. A focused test proved that invalid literal and extra-key rules were accepted; retaining the normalized annotation in the authored copy closes that gap without changing the public API.

WinUI converges without a new public API or wire message: v1.0 validation is strict for both built-in and JSON-loaded catalogs, the legacy v0.9 path is untouched, and Swift's legacy fallback is not adopted in v1.0 paths. The fix validates normalized check rules in the same path used for graph validation and mounting, while leaving custom bare fields and existing native rendering behavior intact. No new intentional divergence is required, so `docs/v1.0/conformance-gaps.md` remains unchanged except for its current pin reference.

## Upstream comparison and decision

The read-only proposal from `1ff5fdafe` to `6275ea36` reported no unresolved issues, no case or projection changes, and no imported source-hash changes. The upstream commit changes Web's generated/runtime validation path, not the conformance YAML inventory. The existing WinUI expanded corpus passed 1,372 tests before the new regressions, but that did not prove the JSON-loaded check-rule behavior. The new test failed before the fix and now passes; the corrected proposal reports only the pin revision change.

| Renderer | Implementation at `6275ea36` | WinUI consequence |
| --- | --- | --- |
| Web/TypeScript | `schema_loader.ts` selects `V10CommonTypes.CommonSchemas` for a v1.0 document; `common-types.ts` makes `DataBinding` and `CheckRule` strict and adds the `FunctionCall` key refinement in the generator. Tests reject literal conditions, extra rule keys, bare v1 dynamic keys, and undeclared call keys while retaining v0.9 behavior. | Use the strict v1 rules in every JSON-loaded/authored catalog path, but do not apply them to legacy v0.9 data. |
| Flutter/Dart | `validation/common_types.g.dart` contains the v1 `DataBinding`, `FunctionCommon`, `FunctionCall`, and closed `CheckRule` schemas; `validation/validator.dart` checks call fields against `@call`, `catalogId`, `args`, and declarations. | WinUI's equivalent checks belong in schema validation, not in a new native control or outbound message. |
| Swift | The generator embeds `specification/v1_0/json/common_types.json`; some `PayloadValidator`/adapter compatibility paths still accept unprefixed `call`, `path`, or `function`. | Do not copy those legacy aliases into v1.0. Preserve only the existing legacy path and test that v1.0 rejects them where the schema requires it. |

The focused regression tests confirm convergence. No new intentional divergence is required; the final review approved convergence.

## Message and validation contracts

- A v1.0 `CheckRule` has required `condition` and optional `message`, no other keys, and a condition that is either a valid `@path` binding or a valid function call. A literal Boolean is invalid in this position.
- A v1.0 function call requires `@call`; its only envelope keys are `@call`, `catalogId`, and `args`. Catalog-specific argument validation remains separate and does not grant execution authority.
- Bare `path` and `call` retain their legacy meaning only where the selected protocol version permits them. In a v1.0 literal `DynamicValue` object they are not silently converted into bindings or calls.
- A component that explicitly declares a custom bare `checks` or `accessibility` field keeps that field as application data. Otherwise the legacy bare annotation is normalized to `@checks` or `@accessibility`, with conflict handling unchanged.
- Validation and mounting must see the same normalized check rules. Unknown fields, missing conditions, invalid conditions, and extra rule keys fail atomically without replacing a live view.

## Concrete implementation plan

### Phase 1 — prove and fix the normalized validation path

1. Add focused contract tests in `src/Tests/Contract.Tests/StrictCatalogTests.cs` (new file) using `CatalogSchema.Read`, `SurfaceCatalogs`, and `DocumentValidator`. Load the published v1 Basic JSON catalog and exercise a `TextField` with valid and invalid `@checks` rules. Include literal Boolean conditions, extra rule keys, valid `@path`/`@call` conditions, and a v0.9 control using a small legacy fixture.
2. Update `src/Protocol/SurfaceCatalogs.cs` around lines 124–130. Keep normalized `@checks` in the authored copy for every catalog, rather than removing it for non-host catalogs. The existing unknown-field loop already exempts this annotation, and `Checkable` now validates the actual rules. Keep `CatalogSchema.Fields`, custom bare fields, and host-owned behavior unchanged.
3. Check `src/Protocol/CatalogSchema.cs` around lines 209–249 and `src/Protocol/BasicSchema.cs` around lines 37–67. These already contain the strict common-type handlers; do not duplicate them or relax `additionalProperties` handling. If a version-selection gap appears, pass the catalog version into the common-schema choice rather than changing v0.9 behavior.
4. If closed-document validation still differs from live validation, update `src/Protocol/DocumentValidator.cs` around lines 50–85 to consume the same validated normalized definition. Do not add a second check-rule evaluator or a new message contract.

### Phase 2 — regression and native coverage

- [x] Prove the new tests fail on the unmodified implementation for the actual gap, then pass after the fix.
- [x] Verify valid v1 checks still mount and invalid checks leave the prior view usable.
- [x] Verify v0.9 literal Boolean check conditions and legacy bare keys remain accepted only on the legacy path.
- [x] Verify function calls with `bogus`, `returnType`, bare `call`, and bare `path` are rejected in their v1 typed positions, while literal objects remain literal where allowed.
- [x] Run the focused contract tests, complete offline suite, expanded corpus, and available native checks; record any unavailable evidence explicitly.

### Phase 3 — pin and documentation

- [x] Review the `6275ea36` proposal and apply only the approved pin/provenance changes after implementation passes.
- [x] Refresh a fresh imported corpus and review generated resources, notices, smoke fixtures, and lock digests; do not copy a draft over a lock.
- [x] Update the pin references in `docs/v1.0/README.md`, `docs/v1.0/conformance.md`, `docs/v1.0/conformance-status.md`, `docs/v1.0/host-catalogs.md`, `src/Tests/Conformance/acceptance.md`, `src/Tests/Conformance/comparison_inventory.py`, and `src/THIRD-PARTY-NOTICES.md` as applicable.
- [x] Keep `docs/v1.0/conformance-gaps.md` unchanged except for its current pin reference; no real divergence remains.

## Verification notes

Focused contract tests: **3/3 passed**, including the v0.9 legacy control. Final offline run: **825/825 passed**. Final expanded run: **1,375/1,375 passed**. The fresh `6275ea36` corpus verified **1,026 cases in 40 suites**. Integrated native: **777 supported cases passed**, zero failures/skips, one intentional version-isolation difference, and 248 not-applicable cases. Foundation: **634 whole cases, 114 shared observations, 43 rendered examples**, with no gaps. The strict diagnostic exited 1 only for version isolation. The final proposal with both TRX files reported no inventory drift. Direct JSON and Express transcript verification passed with Python 3.13. The full solution build had zero warnings/errors. Evidence: `C:/Users/Travis/AppData/Local/Temp/a2ui-strict-release-offline-2qn9c1z4`, `C:/Users/Travis/AppData/Local/Temp/a2ui-strict-release-expanded-sq0yrnd4`, `C:/Users/Travis/AppData/Local/Temp/a2ui-strict-release-native-6dw8wc_i`, and `C:/Users/Travis/AppData/Local/Temp/a2ui-strict-release-report-_a4ekhxb`. Package build/pack and content inspection passed at renderer commit `20ea494ad511a4a6949304b9810cbeb96a4ccd4f`. Package evidence: `C:/Users/Travis/AppData/Local/Temp/a2ui-strict-package-dpkeg9y0`.

## Final review

**Verdict: APPROVED; review complete** for implementation commit `20ea494ad511a4a6949304b9810cbeb96a4ccd4f` against upstream `6275ea363dba89ead40d44c106f0a4183d738b7e`. No blocker or missing required evidence was found.

- Normalized `@checks` remains in the authored copy and is exempted from unknown-field removal (`src/Protocol/SurfaceCatalogs.cs:120-129`). Contract tests cover invalid/valid v1 rules, function envelopes, literal objects, and the v0.9 control (`src/Tests/Contract.Tests/StrictCatalogTests.cs:34-51`, `:55-68`, `:71-136`); native mounting, atomic rejection, and recovery are covered at `src/Tests/WinUI.Tests/ExternalCatalogTests.cs:342-367`.
- Focused upstream reads confirm Web's per-document v1 schemas and strict rules (`typescript/core/web_core/src/catalog/schema_loader.ts:112-114,1748-1749`; `typescript/core/web_core/src/v1_0/schema/common-types.ts:41-44,60-66,204-218`), Dart's v1 schemas and call-field checks (`dart/a2ui_core/lib/src/validation/common_types.g.dart:436-445,585-634`; `dart/a2ui_core/lib/src/validation/validator.dart:652-681`), and Swift's embedded v1 schema with legacy compatibility aliases (`swift/core/Tools/A2UISchemaGeneratorCore/A2UISchemaGenerator.swift:387-390,567-569`; `swift/core/Sources/A2UICore/Validation/PayloadValidator.swift:568-571,925-928`).
- The pin and provenance are recorded at `src/Tests/Conformance/upstream.lock.json:3` and `src/Tests/Conformance/acceptance.lock.json:13-19`. The supplied reports match the recorded 1,026 cases in 40 suites (777 passed, 248 not applicable, one unsupported/version-isolation difference), 634 whole cases, and 114 assertions (`C:/Users/Travis/AppData/Local/Temp/a2ui-strict-release-report-_a4ekhxb/report.log:1-3` and the supplied coverage/foundation JSON). No test or lock was changed by this review. The final documentation follow-up is committed in `conformance-strict`.

## Checklist

### Design and review

- [x] Fetch upstream and identify `6275ea36` as the first post-pin client-side v1.0 conformance change; exclude performance-only, agent/server SDK, and later fallback work.
- [x] Compare Web, Swift, and Flutter/Dart schema and validation behavior with focused evidence.
- [x] Run the isolated pin proposal and compare; no case, source-hash, or projection drift was reported.
- [x] Prove the normalized `@checks` validation gap with a focused test.
- [x] Confirm the implementation preserves public and wire contracts; legacy and native verification continues in the checklist.

### Implementation and tests

- [x] Implement the minimal version-correct validation fix in `SurfaceCatalogs.Normalize`.
- [x] Add focused valid/invalid v1 tests and literal `DynamicValue` controls.
- [x] Run final new-pin offline, expanded, and integrated-native checks, including the legacy control.
- [x] Verify the final pin proposal has no unreviewed inventory drift.
- [x] Run package build/pack and inspect package contents.

### Pin and documentation

- [x] Apply only the reviewed pin/provenance update and reviewed test identities.
- [x] Update conformance documentation with actual executed results.
- [x] Fresh bounded final review approved and updated this document.
- [x] Commit only in `conformance-strict` using a conventional commit with a markdown list of key changes.
