# A2UI v1.0 for WinUI 3

[All versions](../README.md) · [Build your first surface](getting-started.md)

The goal is a standalone native renderer. A WinUI application can display a
form, edit its data and handle an action without running Companion, connecting
to a Gateway or hosting a browser. The same library must still accept
[existing v0.8 content](../v0.8/README.md) by default.

## Scope

Use the [upstream source at 02da109](https://github.com/a2ui-project/a2ui/tree/02da109ace10e40f8914c24580cc5dfa54a631f1)
as the reference for protocol 1.0, the Basic catalog, examples and tests.
The catalog identifier is
`https://a2ui.org/specification/v1_0/catalogs/basic/catalog.json`.
It names a contract, not a resource to fetch when a message arrives.

The target includes 18 native components, 14 Basic functions and the runtime
expression `@index`. Treat host permissions, supported upstream cases and
catalog registration as separate decisions. This is not a claim of complete
upstream parity, a v0.9 translator, a public plug-in API or a new Gateway
transport. No producer can install code by naming a catalog.

## Read by task

| If you need to... | Read |
| --- | --- |
| Create a window, mount a form and observe an action | [Getting started](getting-started.md) |
| Send, update or remove a surface | [Protocol](protocol.md) |
| Choose controls and their properties | [Basic components](components.md) |
| Bind a repeated field or handle a click | [Data and actions](data-and-actions.md) |
| Validate, format or combine values | [Basic functions](functions.md) |
| Author or port a catalog | [Host catalogs](host-catalogs.md) |
| Change the native library or host boundary | [Architecture](architecture.md) |
| Review coverage or adopt another upstream commit | [Conformance](conformance.md) |
| Plan delivery and decide when to integrate | [Implementation](implementation.md) |

## Moving a form from v0.8

Start with the data, not a rename of the envelope. Replace typed maps and
arrays with JSON. Give the top component the ID `root`. Replace tagged
values with literals or bindings, then express event context as named fields.
For example, replace a single-choice scalar with a one-element string array
for `ChoicePicker`. Convert a slider frequency to an interval count.
Review disclosure separately: migrating a field does not grant permission
to send it. Keep the original form on the v0.8 path until both behaviors
have independent tests.
