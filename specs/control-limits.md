# Control graph and resolver limits

## Goal and scope

Make the WinUI renderer follow the upstream SDK defaults and configurable
positive-integer limits. Remove WinUI-only capacity behavior and legacy
compatibility shims without weakening atomic updates, occurrence lifetimes,
protocol support, or conformance honesty.

The implementation is based on upstream revision
`061a57192c2873c7abbc0659ac9f08913d90a830`. v0.8/v0.9 support remains in place.
Raw-message recursion, action/RPC delivery queues, and native URL/media security
policies are separate contracts and are not used to preserve capacity behavior.
Host schema-validation guards and regex/parser timeouts are likewise separate
safety policies; they reject or bound hostile input rather than impose a graph
capacity compatibility shim.

## Configuration

`A2UIRouter` owns `RendererLimits` and passes it through topology, surface,
model, expression, and resolver paths. Defaults are:

| Setting | Default |
| --- | ---: |
| `MaxExpandedNodes` | 10,000 |
| `MaxDepth` | 50 |
| `MaxNodes` | 10,000 (independent of `MaxExpandedNodes`) |
| `MaxArrayIndex` | 10,000 |
| `MaxDynamicValueDepth` | 1,000 |
| `MaxDynamicChildListSize` | 10,000 |
| `MaxAgentCallCacheEntries` | 256 |

Every supplied value must be a positive integer. The API has no `Infinity`,
nullable unlimited mode, or renderer-specific escape hatch. Strict and relaxed
validation use the same effective limits. There is no independent definition
count, surface count, relaxed occurrence guard, or legacy 64-level depth cap.

## Topology and live resolution

`ComponentGraph` counts expanded occurrences, including the root, repeated
references, shared-DAG expansion, template references, and missing placeholders.
An exact `MaxExpandedNodes` passes; a larger count produces
`RECURSION_LIMIT_EXCEEDED`. Depth uses root depth 0: depth 50 passes and depth
51 fails.

The live resolver has a separate `MaxNodes` budget. It counts actual mounted
occurrences and placeholders, omits children that would exceed the budget,
reports `MAX_NODES_EXCEEDED` once per truncation episode, and retries truncated
parents when capacity becomes available. Closed topology rejection and live
truncation are intentionally different behaviors. Rejected candidates remain
atomic; resolver truncation does not reject the whole surface update.

Static and data-driven child lists retain the first `MaxDynamicChildListSize`
items. The resolver budget can truncate them earlier. Array index 10,000 is
inclusive; 10,001 is rejected for pointer-driven growth. Staged reconciliation
reserves capacity for stale subtrees before allocating replacements, so an
omitted sibling can recover when rows shrink without partially mounting a tree.

## Verification

- Offline contract suite: **812 passed**.
- Expanded contract suite: **1,362 passed**.
- Native WinUI harness: passed, including exact-cap, truncation, nested
  shrink/regrow, static-footer recovery, focus and parent-retirement checks.
- Real upstream scaling cases were rerun. The latest full native run passed
  relaxed 200/800, no-validation 200/800 and composition 1,000/4,000 messages.
  Separate fresh-process composition samples remain borderline (7.525–8.392);
  the `max_ratio: 8` threshold and graph implementation are unchanged.
- Expanded receipt verification, its 30 report tests, and 8 baseline tests
  passed with the raw TRX receipts. The reviewed offline inventory and digest
  match the generated proposal.
- The final baseline proposal reported no inventory drift and only the
  `version-isolation` difference.

The non-finite-number routing fix is verified by a complete native corpus run.
Its integrated receipt report passed 777 cases with zero failures, zero skips,
one intentional unsupported case and 248 not-applicable cases, with no
integrated or Phase 1B gaps (`%TEMP%\a2ui-rendering-final.70UGw7\report.log`).
Package build/content inspection and the broader §6 scaling evidence remain
separate open gates.

## Upstream references

- `typescript/core/web_core/src/validation/integrity-checker.ts`
- `typescript/core/web_core/src/resolution/node-resolver.ts`
- `swift/core/Sources/A2UICore/Validation/GraphTopologyValidator.swift`
- `swift/core/Sources/A2UICore/Resolution/NodeResolver.swift`
- `dart/a2ui_core/lib/src/validation/component_graph.dart`
- `dart/a2ui_core/lib/src/resolution/node_resolver.dart`
- `dart/a2ui_core/lib/src/resolution/generic_binder.dart`
- `conformance/core/message_processor_scaling.yaml`
