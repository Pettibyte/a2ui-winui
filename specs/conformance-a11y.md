# Conformance `a11y`: settled v1.0 accessibility and activation fixtures

**Status:** implementation, verification and final review complete  
**Current pin:** `15e157e87ce7a82999bfb95d5d0ef45779f3399d`  
**First relevant upstream change:** `15e157e87ce7a82999bfb95d5d0ef45779f3399d`  
**Fetched upstream `main`:** `929c45ed134fd725ac6448bed7a6d825ec7bb10b`

## Introduction

The first client-relevant v1.0 conformance change after the pinned revision is upstream commit `15e157e87ce7a82999bfb95d5d0ef45779f3399d`, “align v1.0 conformance fixtures with settled spec and schemas.” It removes synthetic non-Basic accessibility properties, makes the accessibility runner execute multi-step fixtures, replaces the combiner-only schema fixture with a flat schema, and changes activation fixtures to require `rendererOnly` calls to be rejected. This is necessary because the old fixtures could pass without testing real native semantics and could require remote activation that the settled contract forbids.

Upstream Flutter and Web do not add a new child-label algorithm in this commit. Flutter's `NodeView` applies explicit accessibility attributes around native semantics, and its Basic button puts the child in a native button; Web's Basic button likewise renders the child and applies explicit ARIA attributes, leaving implicit naming to the native control. Swift's headless `Node.accessibilityAttributes` adds the missing recursive fallback from a non-hidden singular `child`, while its conformance runner now executes `steps`. The same commit updates the activation fixtures to expect `INVALID_FUNCTION_CALL` for `rendererOnly` functions even when activation is present.

WinUI already infers a Basic button's name from its visible `TextBlock` child and keeps that name reactive, while its session already denies remote calls to `rendererOnly` activation functions. We will therefore converge by proving the actual native names and the new rejection cases, rather than adding a parallel accessibility API or weakening the activation policy. The two remaining intentional differences are capacity and protocol-version isolation; no server-side SDK feature is in scope.

## Upstream comparison and WinUI decision

The comparison starts at `e06163bd525ed15f33e630e1922fe5f7314e1fcf` and stops at `15e157e87ce7a82999bfb95d5d0ef45779f3399d`; it does not adopt later changes through `main`. The read-only proposal contains 975 cases, adds the flat-schema case and two rejection cases, removes five obsolete cases, and changes seven existing case payloads. Six imported source blobs change, including the Foundation catalog's earlier alpha.12 provenance update. Foundation is not a registered WinUI catalog and remains inert provenance; no Foundation renderer or server-side SDK work is implied.

| Area | Upstream implementation and fixtures | WinUI assessment |
| --- | --- | --- |
| Implicit labels | Flutter `dart/a2ui_flutter/lib/src/node_view.dart` wraps native semantics; `catalog/basic/button.dart` nests the child in a native button. Web `typescript/core/web_core/src/universal/basic_catalog/components/Button.ts` nests the child and sets explicit `aria-label` only when supplied. Swift `swift/core/Sources/A2UICore/Models/Node.swift` adds the child fallback for its headless model. | `src/Rendering/Renderers/Button.cs` already copies visible child text to `AutomationProperties.Name` and subscribes to child text changes. The probes must assert that native name instead of treating the child source as a substitute. No new public contract is needed. |
| Accessibility fixtures | The commit removes `Button.title`, `CheckBox.checked`, and `ChoicePicker.selectedIndex` from synthetic `surface` blocks, resolves dynamic expectations, and executes `steps` in Swift's runner. | WinUI already applies `@accessibility` and hidden state to mounted occurrences. Refresh the imported corpus and make the shared probe assert real names and reactive values. |
| Schema fixture | The old combiner-branch `Pager` case becomes `test_v10_custom_envelope_properties_on_flat_component_schema`; the TypeScript known-divergence skip is removed. | This is a fixture correction, not a new WinUI wire feature. The existing schema/normalization path must be exercised by the expanded mounted runner. |
| Activation | `rendererOnly` plus `requiresUserActivation` now expects rejection for direct, nested `@call`, and `${...}` calls even with activation present. | Existing caller and activation checks already deny these remote calls. Remove the two obsolete intentional differences and retain positive tests for the denial. Local physical-gesture authorization remains a separate host policy. |

Convergence is feasible without a new documented divergence. If the migrated native run exposes a semantic gap, the implementation plan below will be amended with a narrowly scoped renderer fix; it will not relax the capacity, version-isolation, disclosure, or activation safeguards.

## Concrete implementation plan

### Contracts and state

- Keep the existing v1.0 messages and host API unchanged. `@accessibility` remains the explicit label/description/live/hidden contract; a missing explicit label permits native child-text inference.
- Keep caller metadata host-owned. `rendererOnly` functions are not callable by an agent, including nested expression evaluation, regardless of the fixture's activation flag. A real local gesture remains subject to `VersionOneHost.HasUserActivation` and the existing action checks.
- Do not add `addCatalog`, agent RPC, transport, Foundation components, or any server-side SDK behavior. The flat schema case uses the existing catalog schema and component normalization path.
- The accepted intentional differences after this migration are only `capacity` and `version-isolation`. The old `deny-direct` and `deny-nested` differences are removed because the upstream expectations now match WinUI's safe behavior.

### File changes

1. `src/Tests/WinUI.Tests/AccessibilityProbes.cs` (label assertion near lines 50–54): require the actual native automation name for explicit and inferred labels on every accessibility step; retain native hidden, live, description, stable-root, and teardown checks.
2. `src/Tests/WinUI.Tests/SharedViewProbes.cs` (accessibility scenario near lines 236–240): require the implicit button's native name to be `Save Changes`, while retaining the explicit override and child-source assertions.
3. `src/Tests/Conformance/obligations.py` (`DIFFERENCES` and `lookup`): remove the two RPC differences and their obsolete shared-obligation mapping. Keep capacity and version isolation unchanged; retain the standalone local-gesture assertions without assigning them to a deleted upstream case.
4. `src/Tests/Conformance/import_fixtures.py` (`boundary_cases`): derive the expected boundary count from `DIFFERENCES` and require every remaining difference to have a real case, rather than requiring four historical cases.
5. `src/Tests/Conformance/policy.py` and `src/Tests/Conformance/accounting.py`: remove receipt mappings for deleted RPC cases, update the accessibility probe description to require inferred native names, and remove any now-unused local-activation proof obligation without dropping the standalone activation test.
6. `src/Tests/Conformance/import_fixtures.py` (inbound projection) and `src/Tests/WinUI.Tests/SessionTests.cs`: route the new direct, nested `@call`, and template rejection fixtures through the existing inbound runner, and remove only the obsolete local-activation receipt emission. The standalone local-gesture assertions and the capacity/version boundary runner remain intact.
7. `src/Tests/Contract.Tests/CorpusTests.cs` and the generated conformance inputs: review ordinal/projection assertions and preserve existing test identities. The diagnostic rebuild showed no identity drift, so no expanded-row regeneration was needed.
8. `src/Tests/Conformance/upstream.lock.json`, `cases.jsonl`, `acceptance.lock.json`, `smoke.json`, `catalog.json`, `Basic.schema.json`, and `CatalogSources.json`: apply the reviewed `15e157e` import and reviewed case rows/digests. Do not copy a draft over the acceptance lock or carry forward removed case credit.
9. `docs/v1.0/conformance.md`, `docs/v1.0/conformance-status.md`, and `docs/v1.0/conformance-gaps.md`: record the new pin, actual inventory and execution counts, the two remaining differences, and the removal of the two activation differences. Update the procedure's numerical targets only where the new inventory requires it.

### Tests and success criteria

- [x] The proposal and final import both identify `15e157e87ce7a82999bfb95d5d0ef45779f3399d`; all six changed source blobs and the 975-case inventory are reviewed.
- [x] The implicit Button case proves `AutomationProperties.GetName` is `Submit Form` (and the adapter probe proves `Save Changes`), explicit labels win, and bound labels/hidden state update reactively.
- [x] The flat-schema case mounts and preserves bare `metadata`/`catalogId` separately from `@metadata`.
- [x] Direct, nested `@call`, and nested `${...}` `rendererOnly` activation cases return `INVALID_FUNCTION_CALL` without invoking a handler; the standalone authorized local gesture still works.
- [x] Focused contract tests and the complete offline suite pass with zero failures.
- [x] The expanded suite passes against the frozen imported corpus; report, baseline, mode, and rejection checks pass.
- [x] The native WinUI run passes every supported case and both remaining safety probes, with no missing Phase 1B or integrated receipts.
- [x] The strict diagnostic exits 1 only for the two remaining intentional differences; the documented supported/difference/out-of-scope counts match the generated report.
- [x] Pins, locks, generated inputs, and conformance documentation agree; the full solution build and package rehearsal pass where the local Windows prerequisites are available.
- [x] A fresh final reviewer assesses the implementation against the conformance suite and upstream Flutter, Swift, and Web implementations and updates this document.

## Verification notes

The final isolated corpus is `C:/workspaces/a2ui-a11y-review/corpus-15e`. The final evidence is in `C:/workspaces/a2ui-a11y-review/results-offline-final`, `results-expanded-final`, `modes-final`, `native.jsonl`, and `winui-final.*`.

- Offline: 702 passed, including production guards.
- Expanded: 1,251 passed; the TRX proposal reported no inventory drift, and the reviewed case and expanded rows matched the accepted locks.
- Report regressions: 30 report tests and eight baseline tests passed. The complete mode-transition and rejection suite passed.
- Native: 727 passed, zero failed, zero skipped, two unsupported intentional differences, and 246 not applicable. Integrated gaps were `[]` and missing Phase 1B receipts were `{}`. The strict diagnostic exited 1 with the same two differences, as required.
- Foundation evidence contains 584 whole cases, 115 shared observations, and 43 rendered examples.
- The full solution build completed with zero warnings and errors. Package build/pack and content inspection passed. The external two-lane consumer proof was not run because its proof-lane exports are absent.
- The pinned Python transcript generator completed with Python 3.13 for Direct JSON and Express, stream and single modes, and all required turns.
- The focused `A2UI_CARD=Button` run passed, including reactive inferred child-text naming, explicit overrides, activation gating, and teardown.

## Final review

The fresh bounded reviewers inspected the working-tree diff, the pinned upstream sources, and the saved final evidence and updated this document. They did not execute the upstream renderers or rerun the test suite. The implementing session directly verified the critical results listed above, including the focused Button card and strict diagnostic.

- **Accessibility:** Flutter applies explicit semantics around a native button containing its child; Web does the same with native `<button>` and ARIA, and Swift adds the recursive non-hidden singular-child fallback. WinUI's existing `ButtonAdapter` infers `AutomationProperties.Name` from a direct `TextBlock` child and synchronizes it on child text changes; explicit bindings are applied afterward. The production-factory probes assert the actual names `Submit Form` and `Save Changes`, explicit overrides, and dynamic values. The focused Button card also passed reactive inferred naming and teardown. No renderer change was needed.
- **Activation and differences:** The direct, nested `@call`, and `${...}` fixtures expect `INVALID_FUNCTION_CALL`, and the inbound runner checks zero handler invocations. The final native report has 727 passes, two unsupported intentional differences, and 246 not-applicable rows. Only capacity and version isolation remain. The strict diagnostic exited 1 with those same two differences, as required.
- **Locks and results:** The baseline verifier passed all 975 cases and the reviewed case/expanded rows matched the accepted locks. Offline and expanded runs passed 702 and 1,251 tests respectively; report, baseline, mode/rejection, full-build, and package checks passed. The package contains the renderer, source-built JSON assemblies, and notices.
- **Residual scope:** Upstream Flutter, Swift, and Web were source-compared, not executed. The external two-lane consumer proof remains unrun because its proof-lane exports are absent. No new intentional divergence was introduced.
