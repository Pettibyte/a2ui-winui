# Implementation strategy

Deliver a standalone WinUI renderer before enabling any new Companion
behavior. The [architecture](architecture.md) defines the boundaries.
[Conformance](conformance.md) defines the evidence needed to cross them.
Each phase ends with a reviewable result, not an assertion that later
capabilities already work.

## Phase 1: Extract the v0.8 renderer

**Objective:** A WinUI application other than Companion can host the same
v0.8 surface without referencing the Tray executable.

Characterize the parser, model, redaction, actions, controls and surface
lifecycle before extraction. Move the library behind the router and host
interfaces. Keep Gateway transport and formatting in the app. Exercise
resource fallback outside the application and keep the renderer independent
of a specific window, app singleton or transport.

**Exit:** Build the library, run the standalone sample and consume a local
package from a clean project. Prove the legacy form, scoped edits, action
redaction, multiple surfaces, reset, disposal and dispatcher shutdown.
Preserve the original wire format and default behavior.

## Phase 2: Establish the v1.0 foundation

**Objective:** Prove one end-to-end path and the boundaries that every
remaining control and function will use.

Pin the upstream inputs and classify the entire inventory before using
results to judge coverage. Introduce explicit version routing, catalog
resolution, graph validation, scoped model subscriptions, expression
evaluation, action policy and bounded request handling. Exercise both
versions in the same router.

Use Text, `formatString`, `regex` and `openUrl` to test display, dynamic
dependencies, validation and host authority. Use a test-only parent to
prove slots and disposal without requiring production Card. Identify the
native helper to reuse for every remaining control.

**Exit:** Change Ada to Lin in the same TextBlock, then remove the surface
without disturbing v0.8. Require the whole foundation cases, the shared
observations within mixed cases and all safety checks. Demonstrate that
removing an observation fails its own check without changing whole-case
credit. Freeze the extension interfaces before distributing independent work.

## Phase 3: Implement the Basic catalog in isolation

**Objective:** Implement the other 17 controls and 11 functions without
making partially integrated behavior available to hosts.

Give each item its own handler, fixture and focused test in a private
catalog. Use the [component reference](components.md) and
[function reference](functions.md) as acceptance contracts. Reuse native
helpers, not duplicate renderers. If an item exposes a shared defect,
repair and recheck the shared behavior separately.

**Exit:** Prove native interaction, model updates, accessibility and cleanup
for controls. Prove typed results, invalid inputs, boundary values and
reevaluation for functions. Review the complete source and evidence
together. A private registration is not a production registration.

## Phase 4: Integrate and accept the standalone renderer

**Objective:** Register exactly 18 Basic components and 14 functions
together without changing the v0.8 registry.

Integrate functions, display and media, containers, then inputs and
actions. Test composition with real factories, not isolated substitutes.
Check the integrated gate against incomplete registration before relying
on a pass. Exercise repeated mounts, malformed input between valid lines,
large templates, ID reuse and delayed replies after reset.

**Exit:** Meet the supported [acceptance targets](conformance.md#acceptance-targets),
account for every difference, review the mounted examples and verify
high contrast. Pack the library and inspect the package. Submit one frozen
source and evidence set for human review before product integration.

## Standalone extension milestone: host-owned catalogs

Use the [public registration specification](host-catalogs.md) for work beyond
Basic. Keep Phase 4 counts scoped to Basic. Integrate local registrations
through the existing router, not by adding consumer catalogs to the library.
Require the [independent consumer test](host-catalogs.md#acceptance-and-verification)
before claiming public extensibility. This milestone does not depend on
Companion integration or change its protocol advertising.

## Phase 5: Integrate with Companion

**Objective:** Use the shared library in Companion without promising a
protocol that the installed producer cannot support.

Start with explicit approval for the target build, profile and desktop.
Verify the application reference, resources, adapters, both legacy push
names, reset, capability output, dumps and redaction. Retain arbitrary
v0.8 roots, late definitions, typed maps and arrays, legacy styles and
`MultipleChoice`.

Before exposing v1.0, establish version and catalog discovery, authorization,
bidirectional routing, correlation, deadlines, replies and reconnect behavior
against the installed producer. A tagged v0.8 event is not that contract.
If the contract is unavailable, retain v0.8, withhold v1.0 advertising and
report the missing guarantee. Do not invent a chat transport.

Where supported, change `canvas.caps`, cold and active dumps, per-surface
versions and authoring guidance together. Prove discovery and invocation
through the supported host path. Exercise existing clients too.

**Exit:** Follow repository validation
and Windows test coverage on the integrated
candidate. Separate focused renderer, formatter, transport and redaction
results from full suites. Use isolated settings and an authorized desktop
for UI, accessibility and end-to-end checks. Report unsupported host paths
separately. Standalone acceptance is not product signoff.
