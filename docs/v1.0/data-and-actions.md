# Data binding and actions

A surface owns a JSON model. A component reads it through bindings and
calls. An editable binding can also write to the model. Sending data to
a peer is a separate decision.

## Paths and replacement

A literal such as `"Ada"` is constant. `{"@path":"/name"}` reads the
current value. Use `~1` for a slash in a key and `~0` for a tilde.
For example, `/rates/a~1b` selects the key `a/b` inside `rates`.
Use zero-based array indices without leading zeros.

In an update, `/` or an omitted path addresses the entire model.
An update replaces rather than merges its target. Writing `null` removes an
object member, clears an array slot without renumbering its siblings, or
resets the root to an empty object. A missing read returns no value.
Invalid traversal or a rejected expansion must leave the old state intact.

## One definition, two editors

Given `{"title":"Orders","items":[{"name":"Ada"},{"name":"Lin"}]}`,
put these definitions into the same `components` array:

```json
[
  {"id":"root","component":"List","children":{"componentId":"edit","path":"/items"}},
  {"id":"edit","component":"TextField","label":{"@path":"/title"},"value":{"@path":"name"}}
]
```

Both labels read the absolute path `/title`. The second value reads
`/items/1/name`. An empty relative path or `.` reads the current item.
`{"@call":"@index"}` returns the innermost zero-based index. Add
`"args":{"offset":1}` for one-based display. Outside a collection,
`@index` is an evaluation error.

A user edit writes once through the occurrence's resolved path. Applying
that change back to a native control must not generate another edit.
Replacing the array must release obsolete subscriptions and rebind reused
rows. A callback from an old row must not edit its replacement.

## Expressions

Use `{"@call":"formatString","args":{"value":"Hello ${/name}"}}` to
combine a literal with data. A plain string does not interpolate. Resolve
nested arguments in scope and track their dependencies, including paths
read by a template. If the template changes, stop watching paths it no
longer uses. Discard stale asynchronous results. Do not infer a write path
from a computed value. See the [function reference](functions.md).

## Validation

Use `@checks` on an interactive component. Each rule needs a `condition`
binding or call and can supply a `message`. For example:

```json
{"id":"send","component":"Button","child":"caption","action":{"event":{"name":"submit"}},"@checks":[{"condition":{"@call":"email","args":{"value":{"@path":"/email"}}},"message":"Enter a valid email address."}]}
```

Evaluate rules in order. A pending check is not success. A failed check
blocks submission at severity `error` (the default), not `warning` or
`info`. A rule message overrides a function's default. A result read from
a path keeps its own message, with the rule as fallback. Never edit the
model object to apply presentation text.

## Event or function

Choose exactly one branch of `action`. For a row event, resolve the context
against the clicked occurrence, not the first definition with that ID:

```json
{"event":{"name":"selectOrder","context":{"orderId":{"@path":"id"}}}}
```

The optional `userMessage` must resolve to text when present. Context is
explicit. The renderer does not need to walk the entire form to infer it.
A bad context expression must not produce a partial event.

For a host-mediated action, use a call instead:

```json
{"functionCall":{"@call":"openUrl","args":{"url":"https://example.org/help"}}}
```

A registered action is not an authorization. For navigation the host must
verify current activation of the originating control and approve the URL.
Focus, a remote call and a nested expression are not physical gestures.
Do not replay an action when a check or permission changes.

## Delivery and disclosure

`VersionOneHost` without a peer is local only. To send, supply both
`IVersionOnePeer` and `AllowDisclosure`. Check the complete outbound
message and metadata on each attempt, including context, user messages
and function arguments. Deny the whole operation if any part is unsafe.
Obscured controls, diagnostic redaction and UI hiding are not consent.

`sendDataModel:true` additionally requires `AllowModelSync` approval at
creation. The peer can receive `a2uiRendererDataModel` metadata with a
version and a map of participating surfaces. Inspect all of them, not just
the event source. Do not mix versions or silently send a partial snapshot.

`TrySend` must enqueue without blocking or calling back into the router.
A true return means accepted by the local queue, not delivered, executed
or acknowledged. Correlate replies by call ID within the same session.
On expiry, deletion or disconnect, discard obsolete results rather than
replaying side effects. See [session ownership](architecture.md).
