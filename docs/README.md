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
It covers 731 of 733 applicable v1.0 and shared cases (100% when rounded to
whole percent). Rendering, catalogs, expressions, functions, validation, URL
security, and end-to-end scenarios are included. Two intentional differences
remain documented.
V0.9.x, agent SDK, inference compiler, and transport extension suites are
outside the current support scope.
See [the v1.0 conformance status](v1.0/conformance-status.md) for details.
The [conformance process](v1.0/conformance.md) describes imports and verification.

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
