# Rendering improvements for A2UI v1.0

**Status** One implementation, review and fix pass completed on 2026-12-29.
Open checks identify partial coverage and decisions for human review.
The baseline is WinUI `1ddbf90` + `c6880ce`, reviewed against
[upstream 061a5719](https://github.com/a2ui-project/a2ui/tree/061a57192c2873c7abbc0659ac9f08913d90a830).
Keep the [existing defaults](control-limits.md), including independent 10,000
expanded and live node budgets. A logical occurrence counts even when its
native view is offscreen. A child excluded by the budget consumes no slot.

**How to resume** Work through §§1–3 for conformance, §§4–7 for resource
safety, §8 for ingestion and §9 for native lists. Capture the relevant §10
baseline before changing each subsystem. Check off steps as they land. At a
pause, update the checkpoint below with the commit, tests run, remaining
failure and next unchecked step. Mark a section complete only after its exit
gates pass. Record any intentional upstream difference in the v1.0 docs.
§8 includes an optional overload. §9 ends with a prototype decision.
The deferred work at the end is outside the current completion criteria.

> **Checkpoint** The routing fix and composition investigation are recorded.
> The full native receipt run and §10 measurements now pass. The only unchecked
> item is §6's broader scaling evidence. §8 is complete, and §9 is closed as a
> documented no-go with production Lists eager. The optional decoded overload
> was deferred. See the final section.

## 1. Preserve child identity when the live budget runs out

**Why** [VersionedSurface](../src/Hosting/VersionedSurface.cs#L230) can admit
a Card and omit its child. [Card](../src/Rendering/Renderers/Card.cs#L33),
[Modal](../src/Rendering/Renderers/Modal.cs#L27) and
[Tabs](../src/Rendering/Renderers/Tabs.cs#L41) assume every child exists.
An exception can discard the update before the budget reports truncation.
The existing [child plan](../src/Rendering/ChildPlan.cs), binding scope and
pending-placeholder state already describe nearly everything we need.
Keep one ordered collection of admitted children. Adding a parallel slot
collection and resolution enum would require synchronizing two versions of
that collection during replacement, rollback and recovery.

**Implementation**

- [x] Pass the declared slot ordinal through mounting and retain it on each
  admitted occurrence. Use the existing scope for template row identity.
  Enumerate static declarations by source position even when a child is skipped.
  Match by parent, slot, definition and scope during reconciliation.
- [x] Keep the original plan as the source of declared slots. A missing
  definition retains its existing budgeted placeholder. An exhausted budget
  leaves no child object or XAML placeholder. Track retry work on the parent.
- [x] Make Card content optional. Keep Modal inert until both slots are
  available. Associate each admitted tab with its original title. Check
  Button, Row, Column and List for unsafe indexing and incomplete interaction.
  Refresh the affected native slots when children recover.
- [x] In [HostComponentBridge.Snapshot](../src/Rendering/HostComponentBridge.cs#L228),
  map each admitted child to its original plan pointer. Remove assumptions
  that requested template counts equal admitted counts. Keep the public
  host catalog API unchanged.

**Exit gates**

- [x] With small live budgets and a larger topology budget, cut through a
  Card, each Modal slot, Tabs and a repeated compound row. The surface
  commits, no factory throws, and the expected limit diagnostic is emitted.
- [x] Grow a template before an already retained footer at capacity. Check
  the footer pointer, tab titles, duplicate IDs in distinct slots and late
  placeholder replacement before and after recovery. Verify actual views.

## 2. Recover truncated parents across the whole surface

**Why** [Swift](https://github.com/a2ui-project/a2ui/blob/061a5719/swift/core/Sources/A2UICore/Resolution/NodeResolver.swift#L3305)
and [Flutter](https://github.com/a2ui-project/a2ui/blob/061a5719/dart/a2ui_core/lib/src/resolution/node_resolver.dart#L281)
explicitly revisit truncated parents. WinUI's [ResolverBudget.Sync](../src/Rendering/ResolverBudget.cs#L69)
only updates reporting. A static Column with a dynamic List and a footer
has no template watcher of its own. Shrinking the List can leave the footer
absent indefinitely. Central recovery also removes sensitivity to watcher order.

**Implementation**

- [x] Keep a deduplicated, insertion-ordered collection of truncated parents
  per surface. Remove retired parents. Snapshot membership and order for rollback.
- [x] Try expressing Basic static children and templates with the existing
  `ChildPlanEntry` and [MountedComponent](../src/Rendering/MountedComponent.cs#L208)
  reconciliation. Map Card to one entry, Modal to two, Column to its ordered
  entries and List to static entries or a template. Reuse the host plan path
  for retries with current definitions, scope and candidate data.
- [x] Keep simple static mounts cheap. Avoid template watches and general
  reconciliation allocations on the common static path. Retire `Repeat()`
  only if the shared path preserves behavior and cost. Otherwise share the
  matching and retry rules and record why the specialized path remains.
- [x] During reconciliation, account for all retiring subtrees once, then
  allocate additions and retry omitted children in order while capacity
  remains. Keep reservations transaction-wide. Guard reentrancy and stop
  after a pass with no progress.
- [x] Stage recovery before publication. On failure undo new views, leases,
  reservations and model changes. After commit emit one
  `MAX_NODES_EXCEEDED` per continuous episode. Reset when all omissions clear.

**Exit gates**

- [x] With `MaxNodes = 4`, mount Column → List with two rows, followed by
  a static footer. Shrink to zero rows. The footer appears in that update.
- [x] Swap growth and shrinkage across sibling and nested lists in one write.
  Vary watcher order, replace a truncated definition, and delete a parent.
  Check deterministic results, budget counts, retained focus and subscriptions.
- [x] Force a retry factory to fail. Verify complete rollback, then successful
  retry. Shrink and regrow twice to check diagnostic episodes.
- [x] Compare static mount allocations and subscriptions with the §10 baseline.
  Record which paths were consolidated and verify surviving views retain identity.

## 3. Validate the full graph and limit each child list at resolution

**Why** Flutter separates [graph validation](https://github.com/a2ui-project/a2ui/blob/061a5719/dart/a2ui_core/lib/src/validation/component_graph.dart#L449)
from [list expansion](https://github.com/a2ui-project/a2ui/blob/061a5719/dart/a2ui_core/lib/src/resolution/node_resolver.dart#L868).
WinUI currently slices flattened references in [TopologyValidator](../src/Protocol/TopologyValidator.cs#L90),
filters host plans before graph checks, and lets Basic static Lists bypass the
list limit. One rule per stage makes custom limits predictable.

**Implementation**

- [x] Feed all declared references into topology, composition and reverse
  indexing. Remove the blanket `.Take()` and keep the original host plan intact.
  Count a template reference once in topology. Apply the live budget to rows.
- [x] Share one expansion rule across Basic and host components for initial
  mounting, updates and retries. Keep the first `MaxDynamicChildListSize`
  entries of each declared child list. Preserve original ordinals and
  independent singular slots. Keep list clipping separate from live exhaustion.
- [x] Compare capped counts consistently in [MountedComponent](../src/Rendering/MountedComponent.cs#L265)
  so unrelated writes do not continually restage an oversized template.

**Exit gates**

- [x] Set the list limit to two with generous graph and live budgets. Compare
  Basic static and templated lists, two host lists and a singular sibling.
  Exercise initial mount, shrink, regrowth and unrelated writes.
- [x] Check cycles and strict dangling references beyond the displayed prefix.
  Test exact and over-budget DAGs, relaxed placeholders and legacy validators.

## 4. Protect constructed model depth

**Why** A shallow envelope can supply a deep pointer. [SurfaceData.Replace](../src/DataModel/SurfaceData.cs#L172)
creates nested containers that later encounter recursive cloning, comparison
and serialization. [Swift's setter](https://github.com/a2ui-project/a2ui/blob/061a5719/swift/core/Sources/A2UICore/Extensions/JSONValue%2BPath.swift#L257)
recurses and [Dart](https://github.com/a2ui-project/a2ui/blob/061a5719/dart/a2ui_core/lib/src/core/data_model.dart#L295)
walks segments iteratively. Neither core implementation reviewed supplied a
matching pointer segment quota. Reuse WinUI's [wire depth policy](../src/Protocol/VersionedEnvelope.cs#L85)
for materialized model values as a documented .NET safety divergence.

**Implementation**

- [x] Centralize the existing structural JSON depth of 50. Define model root
  as depth zero and count edges consistently. Keep component graph depth
  and dynamic expression limits independent.
- [x] Before allocating missing containers, check destination depth plus
  incoming subtree depth using bounded traversal. Cover seeds, root
  replacements, patches and local binding writes. Preserve valid no-op
  deletions and reads. Keep pointer syntax validation independent.
- [x] Reject unsafe writes atomically through the existing data error path.
  Document that combining individually valid messages can reach this bound.

**Exit gates**

- [x] Test the exact boundary and one beyond with objects, arrays, escaped
  pointers and successive writes. A rejected write leaves revision, model,
  watchers and views unchanged. Subsequent read, clone and sync succeed.

## 5. Roll back one model write at its first changed branch

**Why** [SurfaceData.Write](../src/DataModel/SurfaceData.cs#L115) deep-clones
the entire model for a leaf edit. Flutter [validates before mutation](https://github.com/a2ui-project/a2ui/blob/061a5719/dart/a2ui_core/lib/src/core/data_model.dart#L295)
and Swift updates value collections along the path. Avoiding a full copy
reduces UI work and peak memory without shrinking accepted documents. Each
write has one destination, so one undo operation can cover the entire change.

**Implementation**

- [x] Preflight the path, depth, reserved keys and index growth before
  mutation. Own the incoming value. Preserve the inclusive
  10,000 default index and existing deletion semantics.
- [x] Build any missing suffix off-tree. Capture one undo operation at the
  first change to live state. Restore the old property or array element,
  remove a newly added branch, truncate a grown array to its original length,
  or swap back the old root. Distinguish absent keys from explicit nulls.
- [x] Capture prior references and existence flags for watchers. Account for
  ancestors, descendants and absent siblings filled by sparse array growth.
  Avoid cloning the old root. This still takes work per subscription.
- [x] Scope rollback to this write. Commit after §2 preparation succeeds.
  On earlier failure restore the branch, revision and resolver state together.
  Preserve notification order, equal-value retries and reentrancy guards.

**Exit gates**

- [x] Extend [SurfaceDataTests](../src/Tests/Contract.Tests/SurfaceDataTests.cs)
  for sparse growth, failed nested expansion, nulls, root replacement,
  ancestor notifications, no-op writes and caller ownership.
- [x] Compare one-field writes in 2,000- and 10,000-row models. With a leaf
  watcher, allocations should no longer scale with the untouched model.

## 6. Measure streaming and verify surface cleanup

**Why** The reviewed Swift and Flutter cores have no equivalent of the old
64-surface or 2,000-definition defaults. Per-surface node limits still leave
aggregate state unbounded. The [existing WinUI fast path](../src/Hosting/VersionedSurface.cs#L192)
already passes the [reported scaling cases](control-limits.md). Keep the
current graph implementation and measure where time and memory go.

**Implementation**

- [x] Measure new and disconnected definitions, replacements and streamed
  leaves separately. Identify time spent validating graphs versus mounting views.
- [x] Use test instrumentation to count surfaces, definitions, occurrences
  and subscriptions. Verify release on deletion, reset and disposal.

**Exit gates**

- [ ] Rerun upstream scaling cases. Record ratios and absolute timings for
  streamed DAGs, missing children, replacements and rejected candidates.
- [x] Exercise more than 64 lightweight surfaces and 2,000 disconnected
  definitions in relaxed mode. Verify teardown returns counts to baseline.

**Composition decision.** Leave the upstream `max_ratio: 8` threshold and the
current graph implementation unchanged. The composition case remains open as
a borderline timing issue; take no graph-index action. See §10 for the
fresh-process evidence and conditions for reconsideration.

## 7. Document bounded ingestion at the transport boundary

**Why** Swift and Flutter core processors accept decoded values. Transport
framing and byte admission can happen before the processor sees anything.
WinUI also accepts JSONL. A 10,000-node budget cannot bound one large string,
sparse arrays or many retained surfaces. Hosts know their connection and
session lifetimes. Keep `RendererLimits` as the only public limits configuration.

**Implementation**

- [x] Provide an example that checks a host-selected byte allowance while
  framing input, before buffering a whole line. Show rejection, cancellation
  and cleanup without logging payloads or reporting a graph recursion error.
- [x] Explain how to bound session lifetime and retire unused surfaces.
  Document that small valid updates can accumulate unbounded retained data.
  Input byte limits and background parsing alone cannot bound dispatcher
  backlog or total process memory.

**Exit gates**

- [x] Exercise the example with fragmented input at and above the host's
  chosen boundary. An oversized frame never reaches the router.
- [x] Verify the router still accepts a valid document exceeding the former
  1 MiB line limit when the transport permits it.

## 8. Make background Push consistent and evaluate decoded input

**Why** [Swift](https://github.com/a2ui-project/a2ui/blob/061a5719/swift/core/Sources/A2UICore/Processing/MessageProcessor.swift#L747)
accepts decoded values on the main actor. [Flutter](https://github.com/a2ui-project/a2ui/blob/061a5719/dart/a2ui_core/lib/src/processing/processor.dart#L441)
accepts decoded objects. Its async variant waits for RPC completion.
The [v1.0 ordering rule](https://github.com/a2ui-project/a2ui/blob/061a5719/specification/v1_0/docs/a2ui_protocol.md#L324)
governs dispatch order and leaves decoding threads open. WinUI already
[parses on the caller's thread](../src/Hosting/A2UIRouter.cs#L311).
Keep `Push(string jsonl)` as the default. A worker can already parse JSONL
off the UI thread. The value of an optional `Push(JsonElement envelope)`
overload is interoperability with SDKs that already decoded the message.

**Implementation**

- [x] Fix the thread-dependent catalog lookup in [A2UIRouter.Push](../src/Hosting/A2UIRouter.cs#L312).
  Use immutable catalog information or ordered UI checks for identical
  version routing, validation and legacy theme handling on either thread.
- [x] Document and benchmark a single ordered worker calling `Push(string)`.
  Preserve inline UI behavior and dispatcher ownership of native work.
  Returning from worker `Push` does not acknowledge application or pace delivery.
- [x] Review available integrations. The sample and static interoperability
  fixtures supplied no live decoded SDK transport for a meaningful comparison.
  Keep the existing string API and defer the overload.

**Exit gates**

- [x] Compare UI and worker JSONL results for valid v1.0, legacy, malformed,
  duplicate and over-depth cases. Exercise mixed versions and catalogs.
- [x] Verify mutations preceding RPCs are visible, pending RPCs do not block
  later mutations, and reset, deletion and dispatcher shutdown behave correctly.
  Record dispatcher backlog under a fast producer. Worker-originated ordering,
  late completion after reset/deletion/disposal/off-thread disposal, and a
  dedicated-queue shutdown rejection test pass. Fresh backlog samples are in
  §10; no queued-work race claim is made.

## 9. Prototype lazy realization at the Basic List row boundary

**Why** [SwiftUI uses lazy stacks](https://github.com/a2ui-project/a2ui/blob/061a5719/swift/swiftui/Sources/BasicCatalog/A2UIList.swift#L52)
while [Flutter builds all children](https://github.com/a2ui-project/a2ui/blob/061a5719/dart/a2ui_flutter/lib/src/catalog/basic/list.dart#L22).
Both preserve logical row identity. [WinUI's earlier repeater experiment](../src/Rendering/Renderers/List.cs#L1)
retained stale views after shrinking. Changing only the panel would still
construct every view before the List factory runs. Test whether a List can
own lightweight row descriptors and reuse the existing `MountedComponent`
subtree implementation for each realized row.

**Implementation**

- [x] Limit the prototype to a vertical List with a bounded viewport. Keep
  the eager implementation as the production default during evaluation.
  Test whether row descriptors can preserve scopes and budget accounting
  for all admitted descendants without constructing their XAML.
- [x] Feed logical rows into [ItemsRepeater](https://learn.microsoft.com/en-us/windows/apps/develop/ui/controls/items-repeater)
  with a virtualizing StackLayout. Recycle containers initially. Create
  fresh native subtrees on realization and detach visual handlers, media
  resources and views on clearing. Dispose logical state only on retirement.
- [x] Probe focus, edits, selection, accessibility, metadata, validation,
  pending results and custom factories. Identify which behaviors depend
  on a persistent view. Keep Row and Column unchanged. The evaluation found
  that the prototype bypasses normal configuration and does not cover these
  behaviors; they remain unproven and block adoption.

**Exit gates**

- [x] Reproduce three rows shrinking to one, then regrow, insert, remove,
  reorder and replace templates. Verify actual attached views across layout
  passes. Check independent edits for repeated IDs and removal of focused rows.
  Negative result: the combined simple-row mutation sequence passed, but
  separate layout-pass, repeated-ID, focused-row-removal and template-
  replacement coverage was not established.
- [x] Scroll away, change data, then return. Verify state, no duplicate RPCs,
  no stale actions, stable subscriptions and correct deletion while offscreen.
  Negative result: the simple offscreen edit/return case passed, but the
  prototype has no RPC peer or offscreen-deletion coverage.
- [x] With a bounded viewport and 9,999 simple rows plus root, verify 10,000
  logical occurrences and native row counts that track viewport and cache.
  Compare first frame, scrolling, memory and teardown with the eager baseline.
  Record a go/no-go decision, including any failed lifecycle cases. A
  documented negative result completes the prototype. Keep eager rendering
  for any unproven case.

**Prototype decision: no-go.** The isolated experiment covers simple Text
rows only. Its recycling path disposes logical rows, its scopes do not retain
`BindingScope.Index`, and it bypasses normal component configuration. Focus,
selection, repeated-ID edits, accessibility, metadata, checks, pending results,
custom factories, compound descendants and offscreen RPC/action lifetimes are
not proven. In §9, checked items record a completed evaluation and its negative
result, not passing behavior. Production Lists stay eager; no virtualization
or renderer-wide lifetime change is authorized.

## 10. Record performance and conformance evidence

**Why** The [existing scaling results](control-limits.md) measure processor
growth. They cannot establish first-frame latency or XAML memory use. A
repeatable baseline lets each change justify its complexity and makes it
possible to resume verification after an interruption.

**Implementation**

- [x] Record commit, upstream pin, Windows and SDK versions, hardware,
  Release configuration, viewport, fixture and repeat count. Keep data
  generation outside timed regions. Compare cold and warm runs separately.
- [x] At 2,000, 5,000 and 10,000 total occurrences measure static Text,
  templated and compound Lists, leaf updates and streamed definitions.
  Include oversized malformed input, sparse writes and surface churn.
- [x] Record decoding, validation, end-to-end worker delivery, UI work, first visible
  frame, scroll stalls, peak memory, managed allocations, realized controls
  and retained subscriptions. Attach before/after results to the checkpoint.
  The profiler records decoding, direct `TopologyValidator` stream/replacement
  timings, UI-thread Push and render/scroll timings, allocations, peak memory,
  attached `realized_text` counts, subscriptions and worker delivery. The
  `end_to_end_ms` timer starts before scheduling the worker and ends after
  the last update is observed on the UI thread. It includes parsing,
  submission and dispatch, which can overlap.

**Exit gates**

- [x] From `src`, run `dotnet build A2UI.slnx -c Release`,
  `dotnet test Tests/Contract.Tests -c Release` and
  `dotnet run --project Tests/WinUI.Tests -c Release`. Record results and
  any failing test names, even if pre-existing.
- [x] Follow the [expanded corpus instructions](../src/README.md#L682).
  Record scaling ratios, receipt paths and unresolved gaps. Claim integrated
  native conformance only with a complete passing receipt run.
- [x] Update public API examples, architecture, limits and conformance
  documentation. Record measured tradeoffs and remaining host obligations.

### Results and handoff

**Build and tests.** Release built with zero warnings and errors. The offline
contract run passed 812 tests and the expanded run passed 1,362. The offline
inventory gained exactly 11 model tests. Offline and expanded contract
receipts verified, with 8 baseline and 30 report tests passing. The
contract-only report counted 421 passed, 357 unsupported in that lane
and 248 inapplicable. The standard native harness passed,
including [resolver cases](../src/Tests/WinUI.Tests/RendererLimitTests.cs),
worker parity and cleanup after 65 surfaces and 2,001 disconnected definitions.
The worker test applied a valid 1,100,000-character value on both paths.
The framing example passed fragmented UTF-8, exact-size, oversize and
cancellation checks. Nested sibling recovery, worker-originated pending-RPC
ordering and late-completion teardown checks also passed. A fresh full native
run completed with receipts at `%TEMP%\a2ui-rendering-final.70UGw7\native.jsonl`;
the integrated report passed 777 cases with zero failures, zero skips, one
intentional unsupported case and 248 not-applicable cases, with no integrated
or Phase 1B gaps. The report is `%TEMP%\a2ui-rendering-final.70UGw7\report.log`.

**Method.** [RenderingProfile](../src/Tests/WinUI.Tests/RenderingProfile.cs)
ran on a Core Ultra 7 258V, Windows build 26300, .NET SDK 10.0.405,
runtime 10.0.16 and Windows App SDK 2.7.0. From `src`, set
`A2UI_PROFILE_RENDERING` to 2000, 5000 or 10000 and run the Release native
harness. Baseline and revised samples used one fresh process per size and a
640 × 480 viewport. Each process tested static, template and compound rows
in sequence. Timings include warm-up effects. The render event is a proxy
for first display. These single samples do not establish a latency guarantee.

| Size | UI bytes for 20 leaf edits, baseline → revised | Static Push ms, baseline → revised | Revised Push to rendering event ms, static / template / compound |
| --- | --- | --- | --- |
| 2,000 | 14,418,168 → 18,488 | 93 → 129 | 399 / 363 / 738 |
| 5,000 | 36,018,200 → 18,488 | 376 → 340 | 891 / 720 / 1,147 |
| 10,000 | 72,018,216 → 18,488 | 1,030 → 1,044 | 1,892 / 1,522 / 2,547 |

The static fast path used zero expansion subscriptions. At 10,000 nodes
static Push allocations changed from 53.19 to 53.70 MB. The compound run
had 4,999 Card/Text pairs plus a root. Cumulative peak working set after
all three shapes was about 1.07 GB on both builds. The 10,000-row static
message took 2.44 ms to decode alone. Moving parsing off-thread still
leaves substantial dispatcher work. In a separate 2,000-update worker
burst, 1,546 updates remained pending at return and all applied in 29 ms.

**List decision: no-go for production.** Set `A2UI_LIST_PROTOTYPE=1` for the
isolated [row experiment](../src/Tests/WinUI.Tests/ListPrototype.cs). The fresh
`%TEMP%\a2ui-rendering-final.70UGw7\prototype.log` run counted a root and 9,999
paths, realized 26 Text views and released all subscriptions at teardown.
Scrolling away, changing an offscreen label and returning, shrinking three rows
to one, regrowing and reordering passed only for that narrow fixture. The
experiment bypasses full graph resolution and times layout after seeding data;
its timings cannot be compared directly with production Push. The lifecycle
limitations recorded in §9 block adoption. Keep virtualization out of production.

**Open review items**

- The independent `A2UI_CARD=ProcessorTiming` run with the pinned corpus
  measured median ratios 5.732 relaxed and 1.709 without graph checks.
  Composition took 55.78 ms at 1,000 messages and 454.56 ms at 4,000.
  Its ratio **8.150 exceeded 8**. Five subsequent fresh-process runs produced
  ratios of 7.525–8.392 (median 7.912; three of five passed), so this remains
  open as a borderline issue. The §6 decision stands: leave the threshold and
  graph implementation unchanged, and reconsider only with stage-level
  profiling evidence.
- The non-finite-number routing fix is verified by the complete native run.
  The integrated receipt report at `%TEMP%\a2ui-rendering-final.70UGw7\report.log`
  passed with no integrated or Phase 1B gaps. The earlier incomplete receipts
  under `%TEMP%\a2ui-rendering-c688-review` are superseded and must not be used
  for a conformance claim.
- Nested sibling recovery and retained native footer focus passed in both
  watcher orders. Worker-originated RPC ordering, late completion after
  reset/deletion/disposal/off-thread disposal, and dedicated-queue shutdown
  rejection passed. A blocking UI-callback race probe was abandoned because
  it deadlocked the test harness; it is not evidence.
- Fresh profile logs are `%TEMP%\a2ui-rendering-final.70UGw7\profile-2000.log`,
  `profile-5000.log`, `profile-10000.log`, and `prototype.log`. They record
  single-sample timings and allocations, not latency guarantees. The 2,000,
  5,000 and 10,000-update worker bursts had 1, 13 and 488 updates pending at
  worker return, with end-to-end times of 31.61, 67.62 and 83.24 ms.

## Deferred and out of scope

**Why** The current work tests the smallest changes that preserve protocol
behavior. Revisit these items only when the evidence below justifies the
extra API or maintenance cost. None blocks completion of §§1–10.

| Deferred work | When to revisit | What to verify before adoption |
| --- | --- | --- |
| `Push(JsonElement)` | A decoded SDK transport would otherwise reserialize messages. | Share validation, preserve duplicate and depth checks, measure conversion cost and test immediate disposal of the caller's document. |
| `PushAsync` and a bounded delivery queue | §8 shows sustained backlog or a host needs acknowledgement of application. | Preserve arrival order across sync and async calls. Complete after apply or rejection without awaiting RPC results. Test cancellation, reset, disposal and bounded outstanding work. |
| Public `ResourcePolicy` | A host needs aggregate admission control that transport framing and session management cannot provide. | Define measurable units and exclusions. Account for strings, sparse arrays and retained state across surfaces before allocation. Test rejection, rollback and release. |
| Incremental graph index | §6 identifies repeated graph validation as a bottleneck. | Compare [Swift's graph bounds](https://github.com/a2ui-project/a2ui/blob/061a5719/swift/core/Sources/A2UICore/Validation/ComponentGraphBound.swift) with the existing fast path. Prove equivalent results for DAGs, replacements and rollback. Fall back to full validation when uncertain. |
| Production List virtualization | §9 demonstrates a measurable benefit with correct row lifetimes. | Cover horizontal, nested and unbounded layouts, host factories, accessibility and cleanup. Document fallback behavior in [component guidance](../docs/v1.0/components.md#L132). Avoid a row-count switch. |
| Renderer-wide separation of logical and native lifetimes | §9 identifies specific offscreen behavior that row descriptors cannot preserve and the expected benefit warrants broader changes. | Document the failing cases first. Prove equivalent binding, metadata, RPC, focus and budget behavior before migrating other components. |
