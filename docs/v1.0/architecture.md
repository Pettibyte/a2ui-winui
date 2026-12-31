# Native renderer architecture

**Separate the protocols. Share the native controls.** A TextBlock can wrap
text for either version. It cannot decide whether `usageHint` or `variant`
selected the style. Make that decision before calling the native helper.

The repository ledger records ownership.
This guide explains the design inside the renderer. For the public host
API, see [getting started](getting-started.md).

## Library boundary

`A2UI.WinUI` is one WinUI 3 assembly. The protocol, data model, native
controls, resource fallbacks and local policies must work without Tray,
Gateway services, application settings or a browser. Companion and the
standalone sample reference the same library. Keep application-specific
transport and message formatting in Companion's `CanvasAdapters`.

The host supplies a dispatcher, a place to mount each root and optional
policy callbacks. It owns the window and attaches and detaches views.
The library owns the surfaces. A peer transports approved messages, not
native controls. No application singleton belongs in a component factory.

## From a line to a control

1. `A2UIRouter.Push` parses lines on the calling thread using the catalog
   version information published at the start of the call. Use one ordered
   reader per connection. Worker calls queue native work on the dispatcher
   and return without waiting for application. UI calls apply inline.
2. Route legacy envelopes through the v0.8 parser and registry. Only an
   explicit opt-in enables the v1.0 session. Preserve one shared ID namespace
   without merging the two data models or imposing a renderer surface cap.
3. Capture the surface catalog. Resolve component and function names against
   registered handlers and validate the candidate definitions. A declaration
   does not supply an implementation or grant caller authority.
4. Check the candidate graph with the router's
   [configured limits](protocol.md#component-graph). Prepare changes before
   committing. A failed update must leave the prior view usable. V1.0 validation
   counts expanded occurrences, including repeated shared-child references and
   missing placeholders, using the same effective limits in strict and relaxed
   modes. Live resolution separately applies `MaxNodes`: it truncates over-limit
   occurrences, reports `MAX_NODES_EXCEEDED`, and retries truncated parents when
   capacity becomes available.
5. Mount each occurrence in its own scope. Bind properties, checks, native
   events and accessibility to that lifetime. The host receives a stable
   root even when the first content arrives in a later message.

### Model writes and recovery

For a v1.0 write, validate the destination and incoming value before
attaching the first changed branch. Retain enough information to undo that
one edit. Expansion watchers account for retiring rows before any new row
claims capacity. Reconcile changed plans in mount order and retry other
truncated parents in truncation order. Static containers retain a retry
plan only when they run out of space. Each admitted child keeps its source
slot so template growth cannot relabel a retained sibling.

If preparation fails, undo the edit and discard staged occurrences. Finish
the child changes and budget before notifying bindings. Watchers still
incur per-subscription work, but a leaf edit no longer clones unrelated rows.

### Component identifiers

The v1.0 `ComponentId` contract uses the UAX #31 identifier profile. WinUI
publishes the upstream pattern and evaluates that exact pattern with its
rune-based XID tables. It does not pass the pattern to .NET regex. The rule
covers component definitions and typed references. Legacy v0.8 schemas retain
their existing behavior.

### Component reference identity

A v1.0 component's top-level `id` is its envelope identity, never a child
reference, even when its schema reuses the `ComponentId` type. Basic,
authored-catalog, and closed-document extraction all exclude only that root
field. Real child, list, template, and nested references—including an
`items[].id` property—remain graph edges and mount slots. Closed-document
validation and native mounting share the same successful child plan, so a
valid root/leaf tree is accepted while a genuine self-child is still rejected.

### Unresolved occurrences and fallbacks

A v1.0 `createSurface` may omit `components`. While the canonical `root`
definition is absent, the host's pending fallback can present the root and is
replaced by the first root update. Missing child definitions use the same
pending path with the immediate parent type. Unknown-type and cyclic
occurrences use the error path; WinUI's partial-catalog missing-implementation
state remains a host-specific extension. Fallback builders receive structural
identity only and return a fresh native element or null. A visible fallback
keeps its occurrence slot and is replaced in place when a leaf definition
arrives; a missing, null, or failed builder omits the slot. Strict live
validation and rejected replacements remain atomic, and fallback views never
acquire actions, model writes, or function authority.

## Reuse without translation

Extract a native helper when both versions need the same WinUI behavior.
Pass resolved values and callbacks, not a fabricated legacy render context.
Keep the old adapter on the same helper and characterize its behavior
before moving it.

| Shared behavior | Keep in the protocol adapter |
| --- | --- |
| Wrapping, native text styles and theme resources | v0.8 plain text versus v1.0 safe Markdown and caption selection |
| Stack alignment, spacing and control creation | Weighted Grid slots, child references and repeated template scopes |
| Selection controls and edit guards | Legacy scalar selection versus v1.0 arrays, including empty selections |
| Date and time pickers | ISO bounds, serialization and local date semantics |
| Image loading and media playback | Reactive source, poster, caption and occurrence lifetime |

Do not translate a v1.0 message to v0.8 to reuse controls. Translation
would lose call identity, scoped bindings and the distinction between a
local action and an outbound event.

## Host catalogs and Basic maintenance

The [host catalog proposal](host-catalogs.md) adds local registrations at
`EnableVersionOne`. Host components use the same validation and mounting
path as Basic through a public occurrence context. Keep the registry,
mutable mounts and session internal. Do not add consumer adapters to the
renderer or require consumers to fork Basic.

### Maintaining Basic internally

For a control, start with a real Text factory and a minimal parent. Supply
a private definition and fixture. Bind through the mounted occurrence,
use its child slots, and register every cleanup with that mount. Test a
late child, a changed property and removal. A component ID alone is not a
view cache key: two rows can use the same definition at the same time.

For a function, declare argument and result types and allowed callers.
Use the shared evaluator for nested calls and dynamic Boolean conversion.
Inject locale, time zone and clock instead of reading global state inside
the handler. Test invalid arguments and reevaluation. Keep a private test
catalog separate from production registration. These internal tests do not prove public registration.

## Session lifetime

Create the router on the UI thread. Give each authenticated connection
its own router and keep its views within one window. On deletion, release
subscriptions, dialogs, native handlers, media and pending work. Function-call
waits and recycled-row callbacks remain occurrence-bound. An event already
being resolved is surface-bound so replacing its source cannot change the
originating catalog; deleting or resetting the surface cancels that event.
On reconnect, dispose the old router before binding a new peer, even if IDs repeat.

The default host bounds unresolved calls to 64 across both directions and
waits up to 30 seconds per call. Correlate responses within the session.
Cancellation and expiry do not establish remote execution or authorize a
retry. See [delivery and disclosure](data-and-actions.md#delivery-and-disclosure).

Disposal on the UI thread cleans up synchronously. Off-thread disposal
stops admission immediately and queues UI cleanup. Dispatcher rejection
and work overtaken by disposal count as dispatch drops. Do not try to
recover by touching UI objects from the calling thread.

## Media

`Create` owns and disposes its resolver. With `CreateWithResolver` the
caller owns it and must dispose it after the router. Remote URLs are
blocked by default. Use trusted HTTPS hosts only. Share the occurrence's
media budget across image and video work. Cancel old requests and reject
late completions after a source change.

Image fetches check resolved addresses and pin the connection. Native
audio and video playback resolves the URI again. Literal address checks
do not provide equivalent DNS protection. If that risk is unacceptable,
leave remote playback disabled.

Host `UrlProperties` overrides use the same final-value path. `NativeCatalog`
keeps plans separate for each policy. `MountedComponent.FilterUrl` remains the
only component-value policy call. Overrides do not change `MediaResolver`
checks.

Catalog `x-a2ui-url-context` annotations are enforced after expression
resolution, including nested arrays and data-bound changes. The shared
permissive/allowlist policy also covers navigation and embed contexts and
redacts blocked URLs. Each mounted property remembers only its most recent
rejection to suppress repeated warnings. Inline SVG requires an explicit
`image/svg+xml` opt-in and an exact media type match. Signature detection
can select the SVG decoder only for remote images. A policy-approved rewrite is checked only at the
baseline boundary, not against the original host list a second time. WinUI
retains its stricter native transport boundary: default remote-media denial,
absolute HTTPS playback, DNS pinning, redirect rejection, and bounded SVG
decoding. See the [native URL transport boundary](conformance-gaps.md#native-url-transport-boundary).

### Navigation

Strict validation checks literal `openUrl` arguments against the catalog URI
format. Permissive streaming defers that check to the navigation policy so
activation and blocked-URL reporting still run. Both modes check resolved
destinations before navigation.

The Basic `openUrl` function checks the resolved address against the navigation
policy and passes only an approved URI to the host callback. A blocked address
raises a typed expression error containing the redacted URL. The direct function
fixtures exercise this implementation with a recording callback.

For surface actions, `SurfaceActions` verifies user activation before invoking
the function. It maps a blocked expression to local `URL_BLOCKED` and forwards
the same redacted message as `EXECUTION_ERROR`. Ordinary expressions and
inbound agent calls cannot invoke the built-in to bypass activation.

## Distribution

Keep the sample, tests and conformance inputs outside the runtime package.
Include resources and required notices. Prove the project-reference path
and the [package-only consumer](conformance.md#package-rehearsal) separately.
A package version never negotiates a wire version.
