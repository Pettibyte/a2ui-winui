# v1.0 conformance status

[Documentation home](../README.md) · [Conformance process](conformance.md)

## Scope and method

This report covers only v1.0 support. It uses upstream revision
`93730e57acf2d653f9b572da1d2ed094840c03d7`.

The disposition column shows `supported/applicable (percent)`.
Applicable cases have protocol `1.0` or `shared`.
Supported cases have a full-credit disposition in the documented baseline.
Differences are not supported cases.
The v0.9.x column counts `v0.9` and `v0.9.1` cases.
`N/A` means that a suite has no applicable v1.0 or shared cases.
Percentages below 100% that would round to 100% use one decimal place.

All 41 v0.8-classified cases in the imported behavioral inventory are excluded
from the v1.0 tables. The two v0.8-only suites,
`core/message_processor_v0_8.yaml` and `core/validator_v0_8.yaml`, are not listed.
The disposition tables describe the reviewed support baseline. Candidate
execution results are recorded separately below.

## Summary

| Measure | Result |
| --- | ---: |
| Applicable v1.0 and shared cases | 737 |
| Supported full-credit cases | 736 (99.9%) |
| Intentional differences | 1 |
| v0.9.x cases outside scope | 248 |
| v0.8-classified cases excluded from this report | 41 |

## Core suites

Paths are relative to `../a2ui/conformance/`. `C` means the contract runner and `M` means the mounted WinUI runner. `D` means an intentional difference.

| Suite | v1.0 WinUI disposition | v0.9.x (out of scope) | Contents |
| --- | --- | ---: | --- |
| `core/accessibility.yaml` | 7/7 (100%); 7 M | 0 | Accessibility attributes, labels, descriptions, live regions, hidden state, bindings, roles, and automation properties |
| `core/actions.yaml` | 15/15 (100%); 15 M | 3 | Event dispatch, literal and bound context, relative scope, activation, shorthand actions, and errors |
| `core/adapter_conformance.yaml` | 22/22 (100%); 22 M | 0 | V1 rendering, hierarchies, updates, bindings, actions, validation, accessibility, media, and teardown |
| `core/add_catalog.yaml` | 4/4 (100%); 4 M | 0 | Adding catalogs after processor creation, compatible active-surface propagation, version isolation, later surfaces, and duplicate catalog IDs |
| `core/agent_function_routing.yaml` | 42/42 (100%); 42 M | 1 | Fallback routing to agents, catalog selection, pending values, responses, errors, caching, cancellation, and activation |
| `core/agent_to_renderer.yaml` | 1/1 (100%); 1 C | 2 | Generated agent-to-renderer schemas compared with published schemas |
| `core/catalog.yaml` | 54/54 (100%); 54 C | 21 | Catalog loading, serialization, round trips, validation schemas, derivation, published-catalog equivalence, and custom identifiers |
| `core/common_types.yaml` | 14/14 (100%); 14 C | 10 | Generated common-type schemas and validation of common-type values, including Unicode component identifiers |
| `core/composition_constraints.yaml` | 10/10 (100%); 10 M | 0 | Allowed and disallowed parent and child composition, surface parents, and partial updates |
| `core/data_context.yaml` | N/A | 11 | Scoped relative, nested, empty, dot, and absolute JSON Pointer resolution |
| `core/data_deletion.yaml` | 7/7 (100%); 7 C | 0 | Deleting data-model paths with `null`, including child and sibling deletion behavior |
| `core/data_model.yaml` | N/A | 52 | Reactive data-model reads, writes, automatic container creation, and observer notification |
| `core/data_model_pointers.yaml` | 7/7 (100%); 7 C | 0 | RFC 6901 escaping, numeric array indexing, and pointer validation |
| `core/error_responses.yaml` | 23/23 (100%); 23 M | 1 | Outbound error envelopes, error codes and payloads, surface and catalog failures, and buffered streaming |
| `core/expressions.yaml` | 111/111 (100%); 105 C + 6 M | 0 | Expression parsing, literals, bindings, calls, nested interpolation, escaping, parse errors, and validation |
| `core/functions.yaml` | 150/150 (100%); 148 C + 2 M | 10 | Basic functions and surface and catalog resolution, including formatting, regex, length, numeric, email, required, boolean functions, pluralize, and `openUrl` |
| `core/index_function.yaml` | 4/4 (100%); 4 M | 0 | `@index` in collection templates, offsets, nested paths, and outside-loop errors |
| `core/message_processor_scaling.yaml` | 3/3 (100%); 3 M | 0 | Timing growth for incremental component messages, with and without validation and composition constraints |
| `core/message_processor_v0_9.yaml` | N/A | 48 | V0.9 and v0.9.1 surface lifecycle, catalogs, themes, data model, topology, paths, and capabilities |
| `core/message_processor_v1_0.yaml` | 85/86 (99%); 85 M; 1 D | 1 | V1 surface lifecycle, inline and catalogless creation, updates, deletion, batching, catalogs, functions, capabilities, and data model |
| `core/multi_catalog.yaml` | 8/8 (100%); 8 C | 0 | Explicit and default catalog selection, cross-catalog composition, function resolution, and version mismatches |
| `core/node_resolution.yaml` | 8/8 (100%); 8 M | 26 | Reactive node trees, templates, scoped bindings, incremental streams, cycles, orphan recovery, actions, and disposal |
| `core/reserved_keys.yaml` | 10/10 (100%); 10 M | 0 | Reserved `@path`, `@call`, and `@index` keys, unknown `@` keys, and `@@` unescaping |
| `core/rpc_functions.yaml` | 38/38 (100%); 38 M | 0 | Renderer-function RPC lifecycle, caller and activation rules, correlation, timeouts, cancellation, errors, and nested templates |
| `core/validation_result.yaml` | 7/7 (100%); 7 M | 0 | Dynamic validation results, Boolean fallback, rule ordering, severity, pending and recovery, and coercion |
| `core/validator_v0_9.yaml` | N/A | 40 | V0.9 and v0.9.1 envelope, schema, and topology validation |
| `core/validator_v1_0.yaml` | 50/50 (100%); 50 C | 0 | V1 envelope, schema, and topology validation, including inline components, metadata, IDs, functions, and composition |
| `core/url_security_policy.yaml` | 45/45 (100%); 45 M | 2 | URL baseline, permissive and allowlist policies, final bound-value resolution, catalog annotations, `openUrl`, entries, and redaction |

## Adapter and end-to-end suites

| Suite | v1.0 WinUI disposition | v0.9.x (out of scope) | Contents |
| --- | --- | ---: | --- |
| `adapter/adapter_conformance_v0_9.yaml` | N/A | 16 | Lowered v0.9 framework adapter scenarios for hierarchies, updates, interactions, and disposal |
| `adapter/markdown_subset.yaml` | 7/7 (100%); 7 M | 0 | Emphasis, headings, lists, inline code, raw HTML shown as text, and image and link syntax |
| `e2e/login_form_action.yaml` | 1/1 (100%); 1 M | 0 | Login form, typed email, Sign In action, and signed-in confirmation |
| `e2e/missing_surface_error.yaml` | 1/1 (100%); 1 M | 0 | Update for an uncreated surface and resulting error and apology behavior |
| `e2e/newsletter_signup.yaml` | 1/1 (100%); 1 M | 0 | Newsletter form, email entry, Subscribe action, and reply updates |
| `e2e/restaurant_list_booking.yaml` | 1/1 (100%); 1 M | 0 | Restaurant cards, booking action, date and party-size inputs, and confirmation |
| `e2e/v0_9_1/login_form_action.yaml` | N/A | 1 | V0.9.1 copy of the login scenario |
| `e2e/v0_9_1/missing_surface_error.yaml` | N/A | 1 | V0.9.1 copy of the missing-surface scenario |
| `e2e/v0_9_1/newsletter_signup.yaml` | N/A | 1 | V0.9.1 copy of the newsletter scenario |
| `e2e/v0_9_1/restaurant_list_booking.yaml` | N/A | 1 | V0.9.1 copy of the restaurant scenario |

## Intentional differences

The [version isolation gap](conformance-gaps.md#version-isolation) has a separate WinUI safety check and receives no upstream pass credit.

| Suite and case | Difference | WinUI safety behavior |
| --- | --- | --- |
| `core/message_processor_v1_0.yaml` / `test_v10_get_renderer_data_model_filters_by_surface_protocol_version` | Version isolation | Reject v0.9, return no legacy model, and preserve v1.0 |

## Omitted agent suites

These suites are omitted because this library renders native UI. It does not implement agent SDKs, inference compilers, or transport extensions. A pull request can propose a combined agent and renderer integration suite or a renderer-specific adapter. That would be new scope.

Paths are relative to `../a2ui/conformance/`.

| Suite | Contents | Omission rationale |
| --- | --- | --- |
| `agent/agent_functions.yaml` | Agent-function declaration, inbound RPC routing, and output validation | Agent SDK function implementation and inbound RPC |
| `agent/catalog_provider.yaml` | Filesystem and list catalog providers, discovery, identity, and protocol-version checks | Agent-side catalog loading |
| `agent/catalog_resolution.yaml` | Agent-side capability and catalog negotiation, including inline catalogs | Agent-side capability negotiation |
| `agent/catalog_transformer.yaml` | Catalog pipeline, component and function pruning, and transformation | Agent-side catalog pruning |
| `agent/multi_catalog_formats.yaml` | Cross-catalog compilation, decompilation, parsing, and prompt generation | Agent inference formats |
| `agent/renderer_capabilities.yaml` | Agent-side extraction of renderer capability metadata | Agent-side metadata extraction, not native capability generation |
| `agent/renderer_function_calls.yaml` | Agent-side outbound `callRendererFunction` helper, pending calls, responses, timeouts, and disposal | Agent-side outbound RPC, not renderer function execution |
| `agent/renderer_state.yaml` | Agent-side multi-turn `RendererState`, surface lifecycle, catalog selection, and rollback | Agent-side state. A combined agent and renderer host can request a separate integration suite |
| `agent/request_processor.yaml` | Agent format factories, request processing, catalog binding, capabilities, prompts, and parsing | Agent request facade |
| `agent/skill.yaml` | Skill and SkillSet generation, frontmatter, export, and monolithic skill behavior | Agent authoring and skill generation |
| `agent/streamed_answer.yaml` | Combined Direct JSON stream to renderer message processing | Optional combined agent and renderer integration. It does not test native control rendering |

### Nested agent suites

| Suite | Contents | Omission rationale |
| --- | --- | --- |
| `agent/atom/compiler.yaml` | Experimental Atom S-expression compilation and decompilation | Agent inference format |
| `agent/builder/builder.yaml` | Fluent builder AST serialization and golden-document validation | Agent authoring tool |
| `agent/direct_json/compiler.yaml` | Direct JSON-to-message compilation and validation | Agent inference format |
| `agent/direct_json/decompiler.yaml` | Direct JSON serialization and round trips | Agent inference format |
| `agent/direct_json/prompt_generator.yaml` | Direct JSON prompt golden generation | Agent prompt generation |
| `agent/direct_json/response_parser.yaml` | Response unwrapping, wrapping, parsing, and sentinel recovery | Agent inference format |
| `agent/direct_json/response_streaming.yaml` | Chunk buffering, incremental emission, errors, and streaming recovery | Agent inference format |
| `agent/direct_json/scaling.yaml` | Direct JSON parser performance and scaling | Agent inference format |
| `agent/elemental/compiler.yaml` | Experimental HTML-like compilation and decompilation | Agent inference format |
| `agent/experimental/catalog_inspector.yaml` | Schema property inspection, lookup, and default-catalog resolution | Agent-side schema tooling |
| `agent/express/compiler.yaml` | Express grammar and message compilation | Agent inference format |
| `agent/express/decompiler.yaml` | Express notation serialization and round trips | Agent inference format |
| `agent/express/prompt_generator.yaml` | Express prompt signatures, catalogs, and examples | Agent prompt generation |
| `agent/express/response_parser.yaml` | Express response parsing and wrapping | Agent inference format |
| `agent/express/response_streaming.yaml` | Incremental Express compilation and recovery | Agent inference format |
| `agent/express/scaling.yaml` | Express compilation performance | Agent inference format |
| `agent/legacy/inference_format.yaml` | Legacy v0.8 inference formats, schemas, and catalog selection | Legacy agent interface |
| `agent/legacy/parser.yaml` | Legacy non-streaming parsing and payload repair | Legacy agent interface |
| `agent/legacy/streaming_parser.yaml` | Legacy streaming parsing and root-reachability checks | Legacy agent interface |
| `agent/macros/macros.yaml` | Macro expansion, catalog synthesis, namespacing, and protocol-version behavior | Agent authoring tool |

## Omitted extension suites

| Suite | Contents | Omission rationale |
| --- | --- | --- |
| `extensions/a2a/a2a_integration.yaml` | A2A DataPart MIME serialization, activation and version negotiation, and AgentExtension parameters | A2A transport and agent tooling |
| `extensions/adk/adk_extensions.yaml` | ADK event conversion, tool validation, subagent ownership, and data-model filtering | ADK transport and agent tooling |

Upstream harness self-tests and `conformance/features.yaml` are also outside this report. They are harness infrastructure and feature metadata, not native renderer case suites.

## Separate v1.0 schema validations

The expanded test [`IntegratedTests.PinnedSchemaCorpus`](../../src/Tests/Contract.Tests/IntegratedTests.cs)
runs the [schema checks](../../src/Tests/Contract.Tests/SchemaCorpusTests.cs) on 183 JSON examples
and the four messages in the contact form JSONL transcript. Those 187 validations
span 18 files and stay separate from the 737 behavioral cases. The test composes
the pinned schemas and catalogs locally with JsonSchema.Net and uses the renderer's
Unicode identifier tables for the upstream XID pattern.

For 112 Basic inbound messages the test also exercises WinUI envelope parsing,
strict component normalization and factory validation where applicable. One
intentional transition rule applies. The sender schema rejects bare `metadata`,
while the renderer accepts it as required by
`test_v10_validate_at_prefixed_component_envelope_mixins`. The other schema
checks cover the testing catalog, catalog definitions and protocol messages
outside this Basic inbound path. They provide schema evidence only.

## Execution and process

The [conformance process](conformance.md) describes imports, runners, receipts, and reproduction. The [documentation home](../README.md) links to this report.

### Renderer and coverage fixes at `93730e57`

The offline run passed 841 tests. The expanded run passed 1,392 tests,
including the separate schema corpus. The integrated run passed all 777
supported cases with zero failures or skips, including 736 v1.0 and shared
cases. Strict comparison still identifies only version isolation.

Two new offline tests cover canonical array indexes and strict navigation
URI validation. Contract and mounted tests check that URL overrides reach
unmarked descendants in open containers and dynamic values. The mounted
adapter now checks native field values, picker selections, decoded images,
player sources and icon glyphs. The single-choice fixture requires a named
automation group containing native radio buttons. These changes preserve
the upstream behavioral inventory.

### Host URL property overrides at `93730e57`

The final offline run passed 839 tests and the expanded run passed 1,389 tests.
Corpus verification covered 1,026 cases in 40 suites at `93730e57acf2d653f9b572da1d2ed094840c03d7`.
The integrated native run passed 777 supported cases with zero failures and
zero skips, one intentional `version-isolation` difference, and 248
not-applicable cases. Integrated gaps and missing Phase 1B receipts were empty.
The strict diagnostic exited 1 only for the existing version-isolation
difference. The final proposal reported no inventory drift.

The 14 new contract test identities are offline-only inventory additions.
Upstream case, projection, and expanded corpus inventories are unchanged.
Direct JSON and Express transcript verification passed with Python 3.13.
The full solution build, package inspection, and clean package consumer passed.
Evidence is in `C:/Users/Travis/AppData/Local/Temp/a2ui-urlprops-final`.

### Surface fallback conformance at `93730e57`

The offline run passed 825 tests and the expanded run passed 1,375 tests.
Corpus verification covered 1,026 cases in 40 suites at `93730e57acf2d653f9b572da1d2ed094840c03d7`.
The integrated native run passed 777 supported cases with zero failures and
zero skips, one intentional `version-isolation` difference, and 248
not-applicable cases. Its foundation report contained 634 whole cases, 114
shared observations, and 43 rendered examples; integrated gaps and missing
Phase 1B receipts were empty. The strict diagnostic exited 1 only for the
existing version-isolation difference. The final proposal with both TRX files
reported no inventory drift.

The focused `Fallbacks` native card covers root and child pending presentation,
unknown and cyclic error payloads, null and throwing builders, unknown-to-resolved
replacement, and visible-fallback rollback. Direct JSON and Express transcript
generation and native replay passed with Python 3.13. The full solution build
had zero warnings and errors, and package content inspection passed. Evidence is
in `C:/Users/Travis/AppData/Local/Temp/a2ui-fallback-offline-final3`,
`C:/Users/Travis/AppData/Local/Temp/a2ui-fallback-expanded-final3`,
`C:/Users/Travis/AppData/Local/Temp/a2ui-fallback-native10/native-final3.jsonl`,
`C:/Users/Travis/AppData/Local/Temp/a2ui-fallback-native10/report-final3.log`,
`C:/Users/Travis/AppData/Local/Temp/a2ui-fallback-native10/strict-final3.log`,
`C:/Users/Travis/AppData/Local/Temp/a2ui-fallback-solution-build-clean.log`, and `C:/Users/Travis/AppData/Local/Temp/a2ui-fallback-package-clean`.

### Strict JSON catalog validation at `6275ea36`

The offline run passed 825 tests and the expanded run passed 1,375 tests.
Corpus verification covered 1,026 cases in 40 suites. The integrated native
run passed 777 supported cases with zero failures and zero skips, one
intentional `version-isolation` difference, and 248 not-applicable cases. Its
foundation report contained 634 whole cases, 114 shared observations, and 43
rendered examples; integrated gaps and missing Phase 1B receipts were empty.
The strict diagnostic exited 1 only for the existing version-isolation
difference. The final proposal with both TRX files reported no inventory
drift. The three `StrictCatalogTests` identities, including the legacy
control, are offline-only; upstream case and projection inventories are
unchanged. Direct JSON and Express transcript verification passed with
Python 3.13. The full solution build had zero warnings and errors. Evidence is
in `C:/Users/Travis/AppData/Local/Temp/a2ui-strict-release-offline-2qn9c1z4`,
`C:/Users/Travis/AppData/Local/Temp/a2ui-strict-release-expanded-sq0yrnd4`,
`C:/Users/Travis/AppData/Local/Temp/a2ui-strict-release-native-6dw8wc_i`, and
`C:/Users/Travis/AppData/Local/Temp/a2ui-strict-release-report-_a4ekhxb`.
The full solution build and package content inspection passed at renderer
commit `20ea494ad511a4a6949304b9810cbeb96a4ccd4f`; package evidence is in
`C:/Users/Travis/AppData/Local/Temp/a2ui-strict-package-dpkeg9y0`.

### Envelope reference conformance at `1ff5fdafe`

The offline run passed 822 tests and the expanded run passed 1,372 tests.
Corpus verification covered 1,026 cases in 40 suites. The integrated native run
passed 777 supported cases with zero failures and zero skips, one intentional
`version-isolation` difference, and 248 not-applicable cases. Its foundation
report contained 634 whole cases, 114 shared observations, and 43 rendered
examples; integrated gaps and missing Phase 1B receipts were empty. The strict
diagnostic exited 1 only for the existing version-isolation difference.

The final proposal with both TRX files reported no inventory drift. The new
`GraphTests.EnvelopeIdIsNotAChildReference` identity is offline-only; upstream
case and projection inventories are unchanged. The pin migration also records
one agent-only catalog blob as upstream provenance; no agent SDK feature was
implemented. Direct JSON and Express transcript verification passed with
Python 3.13. The full solution build had zero warnings and errors, and package
content inspection passed. Evidence is in
`C:/workspaces/a2ui-childrefs-final-offline`,
`C:/workspaces/a2ui-childrefs-final-expanded`,
`C:/workspaces/a2ui-childrefs-final-native.jsonl`, and
`C:/workspaces/a2ui-childrefs-final-report`.

### Hardened regex conformance at `8358f35e`

The frozen `8358f35e` verification passed 821 offline tests and 1,371 expanded
tests. Corpus verification covered 1,026 cases in 40 suites. The integrated
native run passed 777 supported cases with zero failures and zero skips, one
intentional `version-isolation` difference, and 248 not-applicable cases. Its
foundation report contained 634 whole cases, 114 shared observations, and 43
rendered examples; integrated gaps and missing Phase 1B receipts were empty.
The strict diagnostic exited 1 only for the existing version-isolation
difference. The full solution build completed with zero warnings and errors.
Evidence is in `C:/workspaces/a2ui-regex-final4.uWXkOm` (`offline.trx`,
`expanded.trx`, `native.jsonl`, `contracts.jsonl`, and `strict.log`). The eight
local regex safety test identities are offline-only inventory additions; upstream
case and projection inventories are unchanged.

### Expanded node limit conformance at `061a5719`

The offline run passed 812 tests and the expanded run passed 1,362 tests.
The contract comparison accounted for 777 supported cases including 41 legacy
cases excluded from the v1.0 summary. All three new expanded-node cases and
all three scaling cases passed in the latest full native runner. Separate
fresh-process composition samples remain borderline (7.525–8.392), with the
threshold and graph implementation unchanged. The foundation report contained
634 whole cases, 114 shared observations, and 43 rendered examples. The final
proposal reported no inventory drift and only the version-isolation difference
above. The non-finite-number routing fix is verified by a complete native run;
the integrated report passed with no integrated or Phase 1B gaps
(`%TEMP%\a2ui-rendering-final.70UGw7\report.log`).

### Unicode identifier conformance at `64e7a9d5`

The offline run passed 791 tests and the expanded run passed 1,341.
The integrated comparison passed 773 cases including 41 legacy cases
excluded from the v1.0 summary. All 14 applicable common-type cases passed.
The foundation report contained 630 whole cases, 115 shared observations,
and 43 rendered examples. Integrated gaps were `[]` and missing Phase 1B
receipts were `{}`. Strict comparison exited 1 for the two intentional
differences above.

The full native runner exited 0 with fresh receipts. Mode and rejection
controls passed. The full solution build had zero warnings and errors.
Package build/pack and content inspection passed. Upstream Direct JSON and
Express transcript verification passed with Python 3.13. The separate upstream
schema runner was not run because Yarn and Ajv are unavailable.

### URL security follow-up at `38458be6`

The offline run passed 791 tests and the expanded run passed 1,340.
The integrated comparison passed 772 cases including 41 legacy cases
excluded from the v1.0 summary. All 45 applicable URL policy cases passed.
The foundation and integrated reports showed no missing evidence. Strict
comparison exited 1 for the two intentional differences above.

### Historical verification at `38458be6` before the URL security follow-up

- Offline: 789 passed, including production guards.
- Expanded: 1,338 passed; report, baseline, and mode/rejection checks passed.
- Native: 772 supported cases passed with zero failures or skips, including
  all 45 applicable URL security cases, two intentional differences, and 248
  not-applicable cases. No integrated or Phase 1B gaps were reported. The
  strict diagnostic retained the two differences and exited 1 as required.
- The full solution build had zero warnings and errors. Package build/pack
  and content inspection passed; the external two-lane consumer proof was not
  run because its proof-lane exports are absent.
- Upstream Direct JSON and Express transcript verification passed with
  Python 3.13. The separate upstream schema runner was not run and is not
  counted as a passing check.
