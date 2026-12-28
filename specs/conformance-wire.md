# Conformance `wire`: v1.0 wire-schema and catalog alignment

**Status:** implementation and final assessment complete  
**Current pin:** `747940b475c2603b73b215675463b75b033dfdee`  
**First relevant upstream change:** `747940b475c2603b73b215675463b75b033dfdee`  
**Fetched upstream `main`:** `929c45ed134fd725ac6448bed7a6d825ec7bb10b`

## 1. Upstream comparison

The first post-pin commit affecting the client-side v1.0 contract is
`fix(spec,catalogs,blueprints): align v1.0 wire schemas, protocol docs, and
module blueprints (#4798)`. The preceding commit only changes Angular HTML
metadata.

The conformance harness was run without approving a draft at
`747940b475c2603b73b215675463b75b033dfdee`:

- `baseline.py propose` reported 20 changed source inputs and wrote no approval.
- `baseline.py compare` exited 1 for expected drift; the draft retained 976
  locked cases and reported no unresolved case issues at this revision.
- `baseline.py review-files` accepted the draft. The proposed case and expanded
  files contain the same 976 and 549 JSON objects as the current locks; their
  textual diff is only line-ending normalization. The proposed provenance
  digest is
  `570d63829d61df7aa2f23d2959ffa4d2fda91bdfacf4162f5a116684175aa809`.
  This is review output, not an approved lock update. Repeating the proposal
  with the old offline and expanded TRX files produced the same case and
  expanded objects and the same digests, so the upstream commit itself does
  not require a test-identity migration.
- No `conformance/core` behavioral case changes and no imported file additions
  or removals occur at this commit. The 20 imported inputs comprise the Basic
  v1 catalog, nine Direct JSON prompt fixtures, the Express catalog-instruction
  fixture, two v1.0 validation-schema fixtures, five v1.0 JSON schema files,
  the agent call-message fixture, and the upstream schema test runner.

**Scope correction:** this commit is a schema/docs/generated-artifact change,
not a runtime implementation. Pointer normalization/root replacement,
active-lifetime IDs, and validation-message precedence were clarified here but
predate it. Outbound action `catalogId` is only a schema addition here; runtime
emission arrives in `242ac087a`. Active-surface `addCatalog` propagation and
expression-null changes arrive in `e06163bd5`. None of those later behaviors
will be implemented as part of `wire`.

This work is limited to client-side rendering. Agent SDKs, builders, macros,
inference formats, transport extensions, and server-side behavior remain out of
scope. Agent-only prompt and Express fixtures may be refreshed as inert
provenance inputs, but they are not native runner inputs and do not authorize
implementing those SDK features.

## 2. Upstream renderer comparison

The renderers do not provide a uniform runtime implementation for this commit.
Their schema artifacts change, while later runtime behavior must be assessed
separately.

| Renderer | Evidence at `747940b4` | Later behavior and design consequence |
| --- | --- | --- |
| Flutter/Dart | The commit changes generated Dart schema artifacts and catalog tests, not the surface/processor runtime files. `core/common.dart:64-171` models v1 calls as `@call`, optional `catalogId`, and `args`; `core/catalog.dart:141-203,1473-1598` permits deprecation annotations on raw definitions, while typed `FunctionApi` has no typed deprecation fields. Capabilities and active-lifetime deletion/reuse already exist. | At `core/surface_model.dart:412-423`, pinned Dart forwards an explicit action/payload `catalogId`. At `origin/main`, `:436-443` derives it from the source component and omits the surface default. That source-derived emission and late-catalog propagation are later work, not this change. |
| Swift | At the pin, `PayloadValidator.swift:125-188` validates catalog-specific component definitions and `CallFunctionPayload.swift:17-60` models `@call`, `catalogId`, and `args`; `returnType` remains catalog-side. The commit changes schema tests, not core runtime processing. Pinned `RendererAction.swift:21-56` has no catalog ID field. Function deprecation annotations are absent from Swift's typed `FunctionAPI` at both revisions. | `MessageProcessor.swift:269-315` generates capabilities, but Swift alphabetically sorts IDs (`:284`), diverging from the new preference-order contract. At `origin/main`, `RendererAction.swift:32-56` adds `catalogID`, and `:2028-2059` derives it from the source component. Those later runtime changes and late-catalog propagation are not pulled into `wire`. |
| Web/TypeScript | The commit changes `v1_0/schema/*`, `types/common-types.ts`, schema generators, and schema tests. At `state/surface-model.ts:727-739`, the pinned runtime forwards an explicit event/payload `catalogId`; it does not yet derive one from the source component. | At `origin/main`, `state/surface-model.ts:714-781` captures the source catalog and emits it only when it differs from the surface default. This is later `242ac087a` behavior. |

The common upstream direction is therefore clear: core envelopes are
catalog-agnostic, catalogs own resolved component/function validation, and
schema metadata is retained without granting execution rights. A uniform
source-catalog action-emission requirement does **not** exist at this commit.

## 3. WinUI audit and convergence decision

The existing Windows safety differences in `docs/v1.0/conformance-gaps.md`
remain unchanged. Scoped convergence is feasible without weakening capacity,
atomic rollback, protocol isolation, or activation denials.

Verified local findings:

- `src/Protocol/WireSchemas.cs:134-165,226-251` still exports catalog-coupled
  `Component`/`FunctionCall` schemas and old surface-lifetime descriptions.
  Golden tests are owned by `src/Tests/Contract.Tests/CatalogTests.cs:66-157`.
- `src/Protocol/CatalogSources.json:1128-1131` differs from the upstream Basic
  projection only in the `pluralize` description. `Basic.schema.json` is
  already identical. `CatalogDocuments.cs:47-60` still emits an empty
  `anyFunction`; `HostCatalogDocument.cs:38-41,248-275` rejects function
  deprecation metadata and `:145-153` requires `anyFunction`.
- `src/Actions/SurfaceActions.cs:15-28,43-49,139` and
  `MountedComponent.cs:391-420` lack source-catalog action context. This is a
  later upstream runtime change (`242ac087a`) and is intentionally deferred.
- `SurfaceData.cs:9-20,34-40` preserves repeated/trailing slashes. Non-null
  primitive/array root replacement already exists at `:122`;
  `VersionOneSession.cs:127-137` rejects non-object roots during
  synchronization. These are pre-existing gaps/clarifications, not new
  `747940b4` runtime features. Root `null` continues to reset to an empty
  object.
- `CatalogSchema.cs:111-126` already generates a closed capabilities object
  with `supportedCatalogIds` in catalog enumeration order and optional
  `inlineCatalogs`; `NativeCatalog.cs:156-175` filters unsupported catalogs
  without changing that order. Add regression assertions rather than sorting
  or adding fields.
- Ordinary delete/reuse and unknown-delete handling already exist in
  `A2UIRouter.cs:470-527`; void null responses are covered by
  `SessionTests.cs:383-384`. `AddCatalog` intentionally retains old-surface
  snapshots, tested in `HostCatalogCard.cs:398-406`; do not reverse it for this
  commit.

**Decision:** converge on the catalog-agnostic wire schemas, catalog union and
function-annotation admission, and the associated schema/provenance fixtures.
Do not implement later action, active-catalog, expression, pointer, or node-limit
behavior in this branch. WinUI has no existing `renderer_to_agent` or
renderer-capabilities schema exporter; do not create a new public schema API
just to mirror those files. The locked suite has no `renderer_to_agent`
schema runner, so adding one would be new test scope. Cover the existing
generated capabilities and envelope validation instead. Any pre-existing
clarification gap will be
documented as a separate review item rather than silently changing runtime
policy.

## 4. Message and metadata contracts

The implementation target is the upstream schema shape at `747940b4`:

- `Component`: validate `ComponentCommon` plus an object with a required string
  `component` discriminator other than `Surface`. Do not reference
  `catalog.json#/$defs/anyComponent` or use `unevaluatedProperties: false` to
  make the core envelope catalog-specific.
- `FunctionCall`: validate `FunctionCommon` plus either the reserved
  `IndexSystemFunction` alternative or a closed object containing required
  `@call` matching `^[^@]`, optional `catalogId`, and optional object `args`.
  Do not reference the catalog's `anyFunction` from the core wire schema.
- `Action`: retain the closed event/functionCall alternatives in the existing
  common schema. The upstream outbound `action` schema gains optional
  `catalogId` and closes its property set; WinUI does not export that schema,
  so this is recorded as a schema-only contract, not a new emission behavior
  or a reason to add an exporter.
- `callAgentFunction`: require a non-`@`, non-empty `@call` and the resolved
  catalog contract; do not route reserved system functions to an agent.
- `callRendererFunction`: retain the resolved-catalog requirement and the
  existing renderer/agent caller policy; do not weaken activation denials.
- `FunctionResponse`: preserve the value-or-error contract and describe
  `value: null` for successful void functions. Keep correlation and mutual
  exclusion rules intact.
- Catalog composition: expose `anyComponent` and `anyFunction` under the
  catalog's `$defs` for explicit single-catalog composition. The upstream
  `run_tests.py` composes those unions into temporary validation copies; it
  does not put them back into the published core envelopes. A composed
  validation projection may omit an empty `anyFunction`; that does not relax
  the raw catalog-definition requirement for selectors when `$defs` is
  present. Keep document admission and validation projection distinct. Resolve
  the surface default, component `@catalogId`, and function `catalogId` before
  applying catalog-specific validation.
- Function definitions: accept and retain optional Boolean `deprecated` and
  string `x-deprecated-reason` annotations. These are metadata, not execution
  grants or a reason to change caller policy.
- Renderer capabilities: preserve `supportedCatalogIds` order as renderer
  preference and reject unknown fields in the v1.0 capabilities object.

## 5. Concrete implementation plan

### Phase 1 — wire and catalog contracts

- [x] Update `src/Protocol/WireSchemas.cs` around `Current()` (lines
  134-165) and `CommonTypes()` (lines 226-251) to match the upstream v1.0
  schemas, including the closed action/call/response contracts above.
- [x] Update `src/Protocol/HostCatalogDocument.cs` function root keys and
  annotation validation around lines 38-41 and 248-275. Preserve the existing
  declaration-only/no-execution-rights rule.
- [x] Update `src/Protocol/CatalogDocuments.cs` union generation around lines
  47-60 so the composed validation projection has the reviewed upstream
  shape, including omission of an empty `anyFunction` where required. Keep
  raw `HostCatalogDocument` selector admission intact and keep
  `Basic.schema.json` unchanged unless regeneration proves a real difference.
- [x] Refresh `CatalogSources.json` through the reviewed import procedure rather
  than hand-editing its generated contents. The expected semantic change is
  the Basic `pluralize` description only.
- [x] Extend the existing golden tests in `src/Tests/Contract.Tests/CatalogTests.cs:66-157`,
  `HostCatalogTests.cs:291-335`, and `CatalogAuthoringTests.cs:48-70` with
  positive and negative cases. Reuse existing test methods where possible so
  locked test identities do not change accidentally.

### Phase 2 — focused regression coverage

- [x] Add schema assertions for unknown component names at the core envelope
  boundary, missing/`Surface` discriminators, ordinary `@call` names, reserved
  ordinary calls, missing calls, non-object `args`, and unknown envelope fields.
- [x] Add catalog assertions for valid/invalid deprecation annotations and
  empty/non-empty `anyFunction` unions.
- [x] Add capability assertions for preference order and unknown fields.
- [x] Add regression assertions for closed action shape, non-@/empty agent
  call names, renderer-call catalog requirements, and response value/error
  mutual exclusion.
- [x] Do **not** add source-derived action emission, active-catalog propagation,
  pointer normalization, or later node-limit behavior to this phase.
- [x] Confirm the four existing safety cases and their positive evidence remain
  unchanged.

### Phase 3 — reviewed conformance inputs and documentation

- [x] Review the 20 changed source inputs and proposed provenance/catalog/
  fixture digests. The case and expanded inventories are expected to remain
  semantically unchanged at this commit. The Basic catalog digest used by
  `comparison_inventory.py` changes from `58d194ba5f7a38ac7fd011b949f3482c094f0987c2ba880b322001eb91eac758`
  to `7553d64873e5b985f4d118a063e41a3fbee03a26b5151e4132a64ae601605554`;
  this is a review input, not an automatic expectation update.
- [x] If the implementation passes review, change only the isolated
  `upstream.lock.json` revision to `747940b4`, then run the prescribed
  `import_fixtures.py --refresh` against a fresh corpus. Review regenerated
  Basic sources, upstream lock, license, and smoke inputs; apply only reviewed
  acceptance-lock changes. Do not copy a draft over either lock.
- [x] Update `comparison_inventory.py` and the pin references in
  `docs/v1.0/README.md`, `conformance.md`, `conformance-status.md`,
  `host-catalogs.md`, and `src/THIRD-PARTY-NOTICES.md`. Review fixture files
  that mention the old revision individually rather than blindly replacing
  hashes.
- [x] Record the deferred later runtime items in this design; do not update
  `conformance-gaps.md` unless a new actual divergence is approved.

#### Conformance mechanics

From `src`, the read-only comparison is:

```text
python -B -X utf8 Tests/Conformance/baseline.py propose <upstream> <sha> <draft>
python -B -X utf8 Tests/Conformance/baseline.py compare <draft>   # exit 1 = drift
python -B -X utf8 Tests/Conformance/baseline.py review-files <draft> <review-dir>
```

For an authorized migration, first change only the isolated
`upstream.lock.json` revision, then run
`python -B -X utf8 Tests/Conformance/import_fixtures.py <upstream> <fresh-corpus> --refresh`.
Run `agent_wire.py` with the documented Python 3.12+ interpreter before the
expanded/native runs. Review generated source, lock, license and smoke inputs
before applying acceptance-lock provenance, catalog, fixture, case, and test
digests. Keep old test identities for the first diagnostic rebuild; any
identity change requires a separate reviewed proposal with matching TRX files.

### Phase 4 — verification and assessment

- [x] Run focused tests, offline and expanded conformance, native checks,
  local schema/example checks, and package rehearsal at the reviewed identity;
  record the unavailable upstream Yarn schema runner separately.
- [x] Keep this checklist current and record unavailable evidence explicitly.
- [x] Obtain a fresh final assessment against upstream conformance and Flutter,
  Swift, and Web implementations; incorporate its assessment into this file.

## 6. Evidence

### Candidate verification at `747940b4`

- `baseline.py verify` verified 976 cases in 39 suites at the new pin.
- Offline contract tests: 700 passed, including production guards. The three
  new annotation rows were reviewed and added only to the offline inventory;
  the expanded-only inventory remains 549 rows with no overlap. A reproposal
  reported no inventory drift.
- Expanded contract tests: 1,249 passed. Report, baseline, and mode/rejection
  checks passed.
- Full native report: 726 supported cases passed, zero failures/skips, four
  documented unsupported differences, and 246 not-applicable cases; no
  integrated or Phase 1B gaps. The strict diagnostic retained the four
  differences and exited 1 as required.
- Full `A2UI.slnx` Release build succeeded with zero warnings and zero errors.
- Package build/pack succeeded. The package contains the renderer, all three
  source-built JSON assemblies, and their licenses. The external two-lane
  CopilotKit consumer proof was not run because its proof-lane exports are not
  present in this repository; no such result is claimed.
- The separate upstream schema runner was attempted in an isolated export but
  could not complete its full Yarn dependency installation (1.7 GiB fetch,
  link-step timeout). It is not counted as a passing check.

### Old-pin baselines

All of these are old-pin baselines, not evidence for the proposed revision:

- Offline contract tests: 697 passed, no skips.
- Full pinned corpus: 253 files, 43 Basic examples, 976 cases in 39 suites.
- After `agent_wire.py`, expanded contract tests: 1,246 passed.
- Full native report: 726 supported cases passed, zero failures/skips, four
  documented unsupported differences, and 246 not-applicable cases; no
  integrated or Phase 1B gaps. The strict diagnostic retained the four
  differences and exited 1 as required.
- Full `A2UI.slnx` Release build and package rehearsal succeeded with zero
  warnings and zero errors.

## 7. Checklist

- [x] Identify the first relevant upstream change and record the comparison.
- [x] Compare Flutter/Dart, Swift, and Web/TypeScript schema/runtime evidence.
- [x] Audit WinUI files, tests, and conformance inputs.
- [x] Decide scoped convergence and defer later runtime changes.
- [x] Produce a concrete phased implementation plan and success criteria.
- [x] Implement Phases 1-2.
- [x] Review and apply Phases 3 only after the implementation passes review.
- [x] Complete Phase 4 verification.
- [x] Obtain the fresh final assessment and update this document.

## 8. Final assessment

**Complete — no confirmed blockers or required corrections.**

The scoped diff matches the pinned catalog-agnostic wire schemas and catalog
union projection, admits function deprecation annotations without changing
caller policy, and keeps later runtime and server-side SDK behavior deferred.
The four documented Windows safety differences remain intact. The recorded
offline, expanded, native, build, and package evidence is consistent; the
upstream Yarn schema runner remains incomplete and is not claimed as passing.

**Final checklist:** all items are complete, including this fresh assessment.
