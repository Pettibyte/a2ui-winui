# A2UI 1.0 wire protocol

A producer sends newline-delimited JSON (JSONL). Each line is an object
with exactly two keys: `"version":"1.0"` and one operation. The version
is a string, not `1.0` or `"v1.0"`. The operation's value is an object.
Each line is applied independently. Send one object per line. For untrusted
streams, [bound the frame before decoding](../../src/README.md#read-untrusted-jsonl-on-a-worker).

## A complete surface lifetime

Push the lines separately to inspect each result. The first creates a
surface without a root. The second mounts a greeting. The third changes
Ada to Lin. The fourth removes the view.

```jsonl
{"version":"1.0","createSurface":{"surfaceId":"hello","catalogId":"https://a2ui.org/specification/v1_0/catalogs/basic/catalog.json","dataModel":{"name":"Ada"}}}
{"version":"1.0","updateComponents":{"surfaceId":"hello","components":[{"id":"root","component":"Text","text":{"@path":"/name"}}]}}
{"version":"1.0","updateDataModel":{"surfaceId":"hello","path":"/name","value":"Lin"}}
{"version":"1.0","deleteSurface":{"surfaceId":"hello"}}
```

### Producer to renderer

All four operations require a string `surfaceId`. The ID belongs to the
session, not to a particular protocol. Delete it before reusing it.

| Operation | Body in addition to `surfaceId` | Effect |
| --- | --- | --- |
| `createSurface` | Optional `catalogId`, `components`, object `dataModel`, Boolean `sendDataModel` and `metadata` | Reserve a new ID and validate the initial state together. A duplicate does not reset the original. |
| `updateComponents` | Required nonempty `components` array | Insert or replace complete definitions by ID. Leave unmentioned definitions alone. |
| `updateDataModel` | Required `value`, optional string `path` | Replace a [model location](data-and-actions.md#paths-and-replacement). An omitted path targets the root. |
| `deleteSurface` | None | Detach the view, cancel work and release the ID. Repeating deletion of an absent ID is harmless. |

For Basic, send the full catalog ID as shown. In a mixed tree, resolve each
component by `@catalogId` and each ordinary call by `catalogId`, then use
the surface default only when the selector is absent. With no default,
supply explicit selectors. Never inherit the parent catalog, search the
advertised list or substitute Basic. All selected catalogs must use 1.0.
See [function exceptions](functions.md) and the [proposed host registration
contract](host-catalogs.md). Catalog IDs do not authorize downloads.

Metadata uses
an `extensions` object keyed by extension identifier. Metadata is not a
component property bag.

### Component graph

A definition is a named description. An occurrence is one placement of that
description in the tree. References use IDs, not array positions. The
renderer starts at `root` and follows child references in declared order.
A template can therefore yield many controls from one definition.

The router-owned `RendererLimits` defaults are 10,000 expanded occurrences,
depth 50, 10,000 live resolver nodes, array index 10,000, dynamic-value depth
1,000, dynamic child-list size 10,000, and 256 agent-call cache entries. Each
value must be a positive integer. `MaxNodes` has its own default of 10,000 and
does not inherit a custom `MaxExpandedNodes`. There is no definition-count or
surface-count cap and no unlimited
mode. Strict and relaxed validation share the same effective limits.

Closed topology rejects excessive expanded graphs. Live resolution instead
truncates occurrences beyond `MaxNodes`, reports `MAX_NODES_EXCEEDED`, and
retries affected parents when capacity is released. Each static or templated
ChildList retains its own configured prefix. Topology checks still see every
declared reference, including references beyond that prefix. Default
streaming permits a missing child to arrive later. Strict validation can reject
dangling references and unreachable definitions. Raw message recursion remains
a separate fixed upstream contract. Host schema validation, regex/parser
timeouts, action/RPC history and queues, and native URL/media budgets are
separate safety policies; they do not define graph capacity.

WinUI also applies the wire depth of 50 to the resulting v1.0 model, with
the model root at depth zero. The destination path and inserted subtree
must fit together. This WinUI safety check prevents shallow messages from
building a structure too deep for recursive .NET JSON operations. A rejected
write leaves the previous model intact. Changing the component graph's
`MaxDepth` does not change this check.

### Calls, responses and events

| Direction | Operation | Contract |
| --- | --- | --- |
| Producer to renderer | `callRendererFunction` | `functionCallId`, optional `surfaceId` and `callFunction` with `catalogId`, `@call` and optional `args` |
| Renderer to producer | `rendererFunctionResponse` | Correlate by `functionCallId`. Return a value or a structured error. |
| Renderer to producer | `callAgentFunction` | Send the scoped call with `surfaceId` and a new `functionCallId`. |
| Producer to renderer | `agentFunctionResponse` | Resolve the pending ID with `value` or `error`, not both. |
| Renderer to producer | `action` | Report the event name, source, surface, timestamp and resolved context. |
| Renderer to producer | `error` | Report a code and message with applicable correlation information when disclosure permits. |

For example, a renderer can emit this event after a user chooses a row:

```json
{"version":"1.0","action":{"surfaceId":"orders","sourceComponentId":"select","name":"selectOrder","timestamp":"2026-01-01T12:00:00Z","context":{"orderId":"A12"}}}
```

These are message contracts, not a transport negotiation. A host must provide
a [peer and disclosure policy](data-and-actions.md#delivery-and-disclosure).
A queued call is not a completed action. Keep metadata separate from the
wire envelope. Do not infer support from a v0.8 `agent.request`.

## Rejection and recovery

- Reject conflicting operations, invalid paths and unknown versions before
  mutation. Do not retry a malformed v1.0 line as v0.8. Unversioned legacy
  messages follow the [v0.8 protocol](../v0.8/protocol.md).
- If creation fails, correct the message and create again. If an update
  fails, keep the live tree and submit corrected definitions. Reject
  duplicate IDs within a batch, cycles and invalid component shapes.
- A local host can set `ShowInitialFallbacks` for non-strict initial Basic
  creation. For unknown types or cycles, only an inert static layout can
  appear. No rejected definitions become live. Send a complete valid
  replacement. This exception never applies to strict or live updates.
- Treat `INTEGRITY_ERROR` as a reason to check identity and graph state,
  `DATA_ERROR` as a reason to check the target and value, and
  `EXPRESSION_ERROR` as a reason to inspect the binding or call. Do not
  assume that receiving no error establishes delivery or a visible root.
