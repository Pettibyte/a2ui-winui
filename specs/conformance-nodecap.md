# Control graph and resolver limits

## Status

Implemented at upstream revision `061a57192c2873c7abbc0659ac9f08913d90a830`.
The renderer no longer retains the WinUI-only 2,000-definition cap, the
relaxed-streaming 2,000-occurrence guard, the 64-surface cap, the 64-level
native depth cap, or the 1,024 array-index cap. No legacy compatibility shim or
unlimited mode is retained. v0.8/v0.9 support is unchanged.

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

Every supplied value must be a positive integer. There is no `Infinity` API.
Strict and relaxed validation use the same effective limits. Raw message
recursion, action/RPC delivery queues, and native URL/media security policies
are separate contracts. Host schema-validation guards and regex/parser timeouts
are also separate safety policies, not graph capacity shims.

## Topology versus live resolution

`ComponentGraph` counts expanded occurrences, including the root, repeated
references, shared-DAG expansion, template references, and missing
placeholders. Exact `MaxExpandedNodes` passes; a larger count produces
`RECURSION_LIMIT_EXCEEDED`. Depth uses root depth 0: depth 50 passes and depth
51 fails.

The live resolver has a separate `MaxNodes` budget. It counts actual mounted
occurrences and placeholders, omits children that would exceed the budget,
reports `MAX_NODES_EXCEEDED` once per truncation episode, and retries truncated
parents when capacity becomes available. Topology rejection and resolver
truncation are intentionally different behaviors. Rejected candidates remain
atomic; resolver truncation does not reject the whole surface update.

Static and data-driven child lists retain the first `MaxDynamicChildListSize`
items. The resolver budget can truncate them earlier. Array index 10,000 is
inclusive; 10,001 is rejected for pointer-driven growth.

## Scaling evidence

The real upstream timing cases pass:

- relaxed streaming, 200/800 messages;
- no validation configuration, 200/800 messages;
- composition constraints, 1,000/4,000 messages with `max_ratio: 8`.

Two final harness runs observed composition ratios of 3.128 and 7.161, both
within `max_ratio: 8`. The
pending-leaf path checks the changed child and its parent rather than every
child of a container. General composition checks use a reverse-edge delta
index and preserve atomic rollback.

The offline suite passed 801 tests and the expanded suite passed 1,351 tests.
The final baseline proposal reported no inventory drift. The composition case
is now a normal timing case, not a capacity difference. The remaining
intentional difference is `version-isolation`; native URL transport boundaries
remain separately documented.

A complete native corpus receipt run was not completed because an unrelated
routing fixture failed during non-finite-number serialization. Integrated
conformance is therefore not claimed from that incomplete run.

## Upstream references

- `typescript/core/web_core/src/validation/integrity-checker.ts`
- `typescript/core/web_core/src/resolution/node-resolver.ts`
- `swift/core/Sources/A2UICore/Validation/GraphTopologyValidator.swift`
- `swift/core/Sources/A2UICore/Resolution/NodeResolver.swift`
- `dart/a2ui_core/lib/src/validation/component_graph.dart`
- `dart/a2ui_core/lib/src/resolution/node_resolver.dart`
- `dart/a2ui_core/lib/src/resolution/generic_binder.dart`
- `conformance/core/message_processor_scaling.yaml`
