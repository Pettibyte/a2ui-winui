# A2UI on Windows

A2UI lets an agent describe an interface as data. The host supplies native
controls and decides what the interface can do. A **surface** is one such
interface, with its own component tree and data model.

Use **v0.8** for the existing Companion canvas contract. Choose **v1.0** to
embed the opt-in Basic catalog preview in a WinUI 3 application. A library
that understands a version does not establish that a Gateway speaks it.

| Contract | [v0.8 reference](v0.8/README.md) | [v1.0 design and reference](v1.0/README.md) |
| --- | --- | --- |
| Start rendering | Send definitions and select a root with `beginRendering` | Create a surface and supply a component named `root` |
| Catalog | Standard, including `MultipleChoice` | Basic, including `ChoicePicker` and 14 functions |
| Values | Tagged literals and paths | JSON literals, `@path` and `@call` |
| Interaction | `userAction` and host transport | Events and function calls subject to host policy |
| Evidence | [Lit and WinUI comparison](v0.8/grading.md) | [Acceptance criteria and upstream upgrades](v1.0/conformance.md) |

## Conformance

For conformance reporting, this library targets v1.0 only.
The reviewed baseline supports 736 of 737 applicable v1.0 and shared cases
(99.9%). The baseline includes rendering, catalogs, expressions, functions,
validation, URL security, and end-to-end scenarios.
The report documents one intentional difference.
The report excludes 248 v0.9.x cases and 41 v0.8-classified cases. Agent SDK,
inference compiler, and transport extension suites are also outside the
current support scope.

See [the v1.0 conformance status](v1.0/conformance-status.md) for details.
The [conformance process](v1.0/conformance.md) describes imports and verification.

## Version number and conformance hash

The base package version is `0.9.0`. CI appends the short hash of the upstream A2UI conformance commit, e.g. `0.9.0-<hash>`.

The hash identifies the conformance baseline. It does not identify the A2UI
protocol version or the renderer commit. The workflow reads the revision from
`src/Tests/Conformance/upstream.lock.json`. Builds without the CI version
override use `0.9.0`. 

## Choose a guide

- **Embed a surface:** [Build a small WinUI host](v1.0/getting-started.md).
- **Write JSONL:** choose the [v0.8 wire format](v0.8/protocol.md) or
  [v1.0 wire format](v1.0/protocol.md) before choosing components.
- **Supply host-owned controls:** see the [proposed public catalog API](v1.0/host-catalogs.md).
- **Extend the renderer:** read the [native design](v1.0/architecture.md)
  and [implementation strategy](v1.0/implementation.md).
- **Check a requirement:** use the [upstream project](https://github.com/a2ui-project/a2ui)
  at the revision named by the relevant version guide. Do not mix catalog
  definitions across versions.
