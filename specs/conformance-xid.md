# Conformance `xid`: Unicode component identifiers

## Introduction

The first client-side v1.0 conformance change after pinned commit `38458be65c3361420dc0b9e6cce7d8dd916a7ab2` is upstream commit `64e7a9d541b549ea663b1bf57a92c2e36c04a9b1`. It adds the UAX #31 pattern `^[\p{XID_Start}_][\p{XID_Continue}]*$` to `ComponentId` and adds the `test_v10_component_id_is_unicode_identifier` conformance case. This rule is necessary because component definitions and references must use a stable Unicode identifier instead of accepting hyphens, whitespace, leading digits, or empty strings.

Upstream Web uses a `ComponentIdSchema` refinement with `isValidUax31Identifier`, and that schema is reused for component IDs and child references. Upstream Swift adds a v1.0 pre-pass for component definition IDs in `MessageProcessor` and checks IDs and component types in `PayloadValidator`. Upstream Flutter checks definition IDs in `MessageProcessor`, checks IDs in `PayloadValidator`, and explicitly validates `componentReferences`. Web and Dart therefore cover references directly. Swift uses generated schemas for the remaining schema validation, but no separate Swift child-reference walk was found in the inspected implementation.

WinUI already has rune-based XID validation in `Identifier.cs` and generated Unicode 17 tables in `Xid.cs`. Inline component IDs, catalog declaration names, extensions, and expressions already use that helper. The missing pieces are the published `ComponentId` pattern and safe enforcement in the Basic and authored-schema validators. This branch will reuse the existing helper and special-case only the exact upstream pattern. Native controls, public host APIs, legacy v0.8 behavior, and unrelated regex handling remain unchanged. Convergence is feasible without a new intentional divergence.

Current pin: `38458be65c3361420dc0b9e6cce7d8dd916a7ab2`  
First relevant upstream change: `64e7a9d541b549ea663b1bf57a92c2e36c04a9b1`  
Fetched upstream `main`: `3418c40bd114e86d5977b6b5950bf23037ed0a95`  
Status: implementation and verification complete; final review signed off

## Upstream comparison and decision

The read-only proposal for `64e7a9d5` adds one case, `core/common_types.yaml/test_v10_component_id_is_unicode_identifier`, and changes 13 imported source blobs. The `core/common_types.yaml` suite grows from 23 to 24 cases. The proposal has no unresolved issues and no projection-count changes. `review-files` accepts the draft and proposes a new case digest and provenance digest. These are review outputs, not approved lock updates.

| Renderer | Implementation at `64e7a9d5` and current `main` | WinUI consequence |
| --- | --- | --- |
| Web/TypeScript | `typescript/core/web_core/src/v1_0/schema/common-types.ts:23-33` applies `.refine(isValidUax31Identifier, ...)`. `ChildSchema`, child lists, and template `componentId` reuse `ComponentIdSchema`. `src/common/uax31.ts:32-52` implements the Unicode property pattern with a Unicode-mode regular expression. | Publish the same pattern and use the existing rune-based helper for every `ComponentId` reference. Do not pass the pattern to .NET regex. |
| Swift | `swift/core/Sources/A2UICore/Processing/MessageProcessor.swift:1308-1335` checks each v1.0 component definition ID before batch validation. `Validation/PayloadValidator.swift:191-245` checks definition IDs and component types. `Validation/UnicodeIdentifierValidator.swift:20-27` implements the first-scalar and continuation-scalar rules. | Reuse the same XID semantics. WinUI will enforce the published schema for references as Web and Dart do, even though no separate Swift reference walk was found. |
| Flutter/Dart | `dart/a2ui_core/lib/src/processing/processor.dart:1428-1448` checks batch definition IDs. `dart/a2ui_core/lib/src/validation/validator.dart:347-360,421-427` checks referenced IDs and definition IDs. The validator removes the Unicode property pattern before `json_schema_builder` and applies the Dart helper directly. | Use the same direct helper rather than compiling the pattern with .NET regex. |

The upstream protocol document also requires JSON Schema validators to support `\p{XID_Start}` and `\p{XID_Continue}`. WinUI cannot delegate this one pattern to its generic .NET `Regex` path. A bounded rune check preserves that boundary without adding a dependency or changing the public API. The existing capacity, version-isolation, and native URL transport differences remain unchanged. No update to `docs/v1.0/conformance-gaps.md` is needed for this change.

## Message and schema contract

There is no new wire message. The v1.0 `ComponentId` schema becomes:

```json
{
  "type": "string",
  "description": "The unique identifier for a component, used for both definitions and references within the same surface.",
  "pattern": "^[\\p{XID_Start}_][\\p{XID_Continue}]*$"
}
```

The first rune must be `XID_Start` or `_`. Every rune must be `XID_Continue`. The accepted conformance values are `root`, `user_card`, `userCard`, `_private`, and `ünïcode`. The rejected values are `user-card`, `1st_item`, `has space`, `root\n`, and the empty string. The pattern applies to component definition `id`, `Child`, child-list items, and template `componentId`. It does not apply to `sourceComponentId`, catalog IDs, function call IDs, or legacy v0.8 messages.

The existing `Identifier.Valid` method is the runtime authority. It enumerates Unicode runes and uses the generated XID start and continuation ranges. The schema export carries the exact upstream pattern for other validators, while WinUI recognizes only that exact pattern and evaluates it through `Identifier.Valid`.

## Concrete implementation plan

### Phase 1: schema export and bounded validation

- [x] Update `src/Protocol/Identifier.cs` near line 9. Add the exact `XidPattern` constant and an `IsXidPattern` predicate. Keep the existing `Valid` method and Unicode 17 tables unchanged.
- [x] Update `src/Protocol/WireSchemas.cs` at the `ComponentId` entry near line 275. Add `pattern: Identifier.XidPattern` while preserving the existing description and schema shape.
- [x] Update `src/Protocol/BasicSchema.cs` in `Matches` near lines 147-190. When the schema contains the exact XID pattern, validate string values through `ValidComponentId`. Leave all other pattern handling and the existing child-plan behavior unchanged.
- [x] Update `src/Protocol/CatalogSchema.cs` near lines 288-289. Route the exact XID pattern through `Identifier.Valid` before the generic non-backtracking regex path. Keep the existing recursion, time, and pattern limits for every other pattern.
- [x] Update `src/Protocol/HostCatalogDocument.cs` near lines 369-375. Accept the exact XID pattern without constructing a .NET regex. Continue to reject invalid or unsupported patterns for authored schemas.
- [x] Update `src/Protocol/CatalogDocuments.cs` after `Bundle`. Remove the pattern from non-v1.0 validation documents so legacy schema goldens remain unchanged.
- [x] Regenerate `src/Protocol/Basic.schema.json` and the other pinned inputs through `src/Tests/Conformance/import_fixtures.py --refresh`. Do not hand-maintain a second XID table or edit generated output independently of the reviewed import.

### Phase 2: focused contract and native tests

- [x] Extend `src/Tests/Contract.Tests/HostCatalogTests.cs` with the exact upstream accept and reject table. Exercise `BasicSchema.Common("ComponentId", value)` with its default configuration, not only with `validateChildIds: true`.
- [x] Add schema export and round-trip assertions in `src/Tests/Contract.Tests/HostCatalogTests.cs` and `src/Tests/Contract.Tests/CatalogAuthoringTests.cs`. Require the exact pattern in `WireSchemas.CommonTypes()` and in bundled v1.0 validation documents.
- [x] Extend the existing child-reference tests in `src/Tests/Contract.Tests/HostCatalogTests.cs` and update the invalid-ID expectation in `src/Tests/Contract.Tests/GraphTests.cs`. Cover valid Unicode child IDs, template `componentId`, child-list items, and invalid references.
- [x] Add the focused native regression `UnicodeIdentifier` in `src/Tests/WinUI.Tests/TextTests.cs`. Mount a valid Unicode child ID, reject an invalid replacement, and verify that the prior native view remains usable.
- [x] Run the focused contract tests and the native test executable. The isolated `UnicodeIdentifier` card and the complete native runner passed.

### Phase 3: reviewed pin, locks, and documentation

- [x] Apply only the reviewed `64e7a9d5` proposal. Refresh a fresh corpus with the documented import procedure and review the generated Basic schema, provenance, smoke inputs, and license notice.
- [x] Update `src/Tests/Conformance/upstream.lock.json`, `src/Tests/Conformance/cases.jsonl`, `src/Tests/Conformance/expanded.jsonl`, and `src/Tests/Conformance/acceptance.lock.json` from the reviewed proposals and actual test identities. The second proposal records one new case and 54 ordinal-only identity shifts.
- [x] Update the pin references in `docs/v1.0/README.md`, `docs/v1.0/conformance.md`, `docs/v1.0/conformance-status.md`, `docs/v1.0/host-catalogs.md`, `src/Tests/Conformance/acceptance.md`, `src/Tests/Conformance/comparison_inventory.py`, and `src/THIRD-PARTY-NOTICES.md` where they identify the accepted revision.
- [x] Update candidate verification counts in `docs/v1.0/conformance-status.md` only from completed runs. Keep the two existing intentional differences unchanged. Update `docs/v1.0/architecture.md` with the bounded XID validation boundary.

### Success criteria and verification checklist

- [x] Every upstream accept and reject value has the required result through the default common-type contract path.
- [x] The exact pattern is exported for v1.0 and is evaluated without .NET regex failures in Basic, host, and local-schema paths.
- [x] Valid Unicode definitions and references mount or normalize. Invalid replacements produce validation faults without mutating the prior view.
- [x] Legacy v0.8 behavior, unrelated regex patterns, diagnostic redaction, and existing host APIs remain unchanged.
- [x] Focused tests, the complete offline suite, the expanded suite, and the complete native runner pass. The full solution build and package rehearsal pass.
- [x] The reviewed corpus verifies the new case and the strict comparison reports only the two pre-existing intentional differences.
- [x] Pins, locks, generated inputs, and conformance documentation describe the same `64e7a9d5` revision and the observed case counts.
- [x] A fresh bounded final reviewer checked the implementation against the conformance suite and upstream Flutter, Swift, and Web implementations and updated this document.

## Verification notes

The initial proposal added one case and 13 source blobs. The second proposal added one expanded row and 54 ordinal-only identity shifts. The accepted proposal at `64e7a9d5` reports no inventory drift.

- Offline: 791 passed, including production guards.
- Expanded: 1,341 passed. All 30 report tests and 8 baseline tests passed.
- Mode transitions and missing, invalid, and stale corpus rejection controls passed.
- Integrated: 773 passed, zero failed, zero skipped, two intentional differences, and 248 not applicable. Integrated gaps were `[]` and missing Phase 1B receipts were `{}`.
- Foundation: 630 whole cases, 115 shared observations, and 43 rendered examples.
- Strict: exited 1 with the same two intentional differences and 248 not-applicable cases.
- Native: the complete runner exited 0 with 542 fresh receipt rows in `C:/workspaces/a2ui-xid-final-native.jsonl`.
- Build and package: the full solution build had zero warnings and errors. Package build/pack and content inspection passed in `C:/workspaces/a2ui-xid-package`.
- Transcripts: upstream Direct JSON and Express verification passed with Python 3.13 through `agent_wire.py`. The separate upstream schema runner was not run because Yarn and Ajv are unavailable.

## Final review

**Verdict: SIGN-OFF — no code or documentation blocker found.** This fresh bounded review used only the requested inputs and did not rerun tests.

- **Exact pattern and upstream parity:** `src/Protocol/Identifier.cs:10-12` and `src/Protocol/WireSchemas.cs:275-280` publish exactly `^[\p{XID_Start}_][\p{XID_Continue}]*$` and recognize only that exact string. This matches the UAX #31 contract and Web's shared `ComponentIdSchema` refinement (`../a2ui/typescript/core/web_core/src/v1_0/schema/common-types.ts:23-33`). `src/Protocol/BasicSchema.cs:165-166`, `src/Protocol/CatalogSchema.cs:288-297`, and `src/Protocol/HostCatalogDocument.cs:371-378` route only this pattern to the existing rune validator; unrelated patterns retain their prior validation paths.
- **Reference handling and legacy guard:** Web reuses `ComponentIdSchema` for definition IDs, `Child`, child-list items, and template `componentId` (`../a2ui/typescript/core/web_core/src/v1_0/schema/common-types.ts:125-165`). WinUI's shared `ComponentId` definition covers the same reference positions. Dart directly validates component references and v1 IDs (`../a2ui/dart/a2ui_core/lib/src/validation/validator.dart:346-360,420-427`), while Swift gates its definition pre-pass to v1 (`../a2ui/swift/core/Sources/A2UICore/Processing/MessageProcessor.swift:1320-1338`). `src/Protocol/CatalogDocuments.cs:55-56` removes the pattern from non-v1 documents, preserving legacy validation behavior.
- **Pins and recorded evidence:** `src/Tests/Conformance/upstream.lock.json:3-4,15` pins revision `64e7a9d541b549ea663b1bf57a92c2e36c04a9b1`, 43 examples, and 24 `core/common_types.yaml` cases; `src/Tests/Conformance/acceptance.lock.json:13-19` records the fixture, provenance, case, offline, and expanded digests. The recorded integrated result remains **773 passed**, with the two pre-existing intentional differences noted above. `C:/workspaces/a2ui-xid-final-expanded2/integrated.foundation.json:2,3784` contains **630 wholeCases, all passed**, and **115 assertions** (the document's shared observations), including the passing `test_v10_component_id_is_unicode_identifier` case. The foundation receipt does not independently recompute the 773 total; no tests were rerun for this review.
