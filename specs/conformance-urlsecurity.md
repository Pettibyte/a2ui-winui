# Conformance `urlsecurity`: URL security policy and catalog annotations

**Status:** 45-case conformance review complete; full upstream API-parity sign-off remains open  
**First relevant upstream change:** `38458be65c3361420dc0b9e6cce7d8dd916a7ab2`  
**Fetched upstream `main`:** `a71e066599866d9e77c873561006a4ac003cfa63`  
**Scope:** client-side v1.0 rendering; server-side SDKs and v0.9/v0.9.1 surfaces remain out of scope

## Introduction

Upstream commit `38458be6` adds the shared URL security policy contract, `x-a2ui-url-context` catalog annotations, and the 47-case `core/url_security_policy.yaml` suite. It is necessary because a prompt-injected agent can otherwise place data-model values in a URL on an arbitrary host and cause the renderer to fetch or open them. The suite covers the baseline, permissive and allowlist policies, final bound-value resolution, catalog-load validation, `openUrl`, and redacted reporting. Two cases target v0.9/v0.9.1 and are outside this renderer's v1.0 scope; the other 45 cases are the implementation target.

Upstream Web, Swift, and Flutter implement the same two-stage model on their URL-security feature branches: preserve the annotation through catalog schemas, apply the configured policy to the final resolved value (including nested arrays and data-bound changes), then apply only the baseline at the native load/open boundary. Their public policies default to a permissive baseline, provide an HTTPS-only allowlist with optional relative/HTTP/data-type/rewrite opt-ins, and report blocked URLs with redaction. Web checks final signals in its binder and browser `openUrl`; Swift filters resolver values and publishes `urlBlockedPublisher`; Flutter filters through the surface context and baseline-checks native media/Markdown loading. The implementation branches are research references, not additional pins.

WinUI already has a `MediaResolver` with remote-media denial, HTTPS/public-address checks, DNS pinning, redirect rejection, and bounded decoding, but it has no general navigation/embed policy or catalog annotation handling. This branch converges on the shared policy and resolution contracts while retaining WinUI's native transport boundary: the default remote-media policy remains deny-by-default rather than upstream's permissive default, relative media is not turned into a local file, and native audio/video still require an absolute HTTPS URL. Those platform safety differences are documented rather than weakening the existing defenses. No new wire message is introduced; blocked component properties produce local `URL_BLOCKED` warnings, and blocked `openUrl` produces a local `URL_BLOCKED` error plus the v1.0 `EXECUTION_ERROR` forwarded by the existing error path.

## Upstream evidence and convergence decision

The comparison stops at `38458be6`; later commits through `a71e0665` are not silently adopted. The upstream commit itself adds the contract and suite but explicitly leaves runtime implementation to stacked renderer PRs. The relevant implementation references are:

| Renderer | Evidence and behavior | WinUI consequence |
| --- | --- | --- |
| Web | `origin/feat/url-security-web-core`: `typescript/core/web_core/src/security/url_security_policy.ts`, `url_schema.ts`, `allowlist_url_security_policy.ts`, `processing/message-processor.ts`, and `common/basic_functions.ts`; `origin/feat/url-security-web-renderers`: Angular `component-binder.service.ts`. The binder checks final resolved signals and nested arrays; `openUrl` checks navigation before `window.open`. | Use the same final-value filtering and navigation check. WinUI keeps its host `OpenUrl` callback and native loader rather than a browser API. |
| Swift/SwiftUI | `origin/feat/url-security-swift-core`: `A2UICore/Security/*`, `NodeResolver.swift`, `BasicCatalog+MediaURL.swift`, and `OpenURLFunction.swift`; `origin/feat/url-security-swiftui`: `A2UIURLSanitizer.swift` and `BasicCatalog/MediaURL.swift`. The resolver filters bound and nested values and publishes redacted warnings; views do not re-run the full allowlist on an already checked/rewritten URL. | Filter in the binding/resolution layer and baseline-check only at the native boundary. Do not require a rewritten proxy host to be on the original allowlist a second time. |
| Flutter/Dart | `origin/feat/url-security-flutter`: `dart/a2ui_core/lib/src/security/*` and `dart/a2ui_flutter/lib/src/catalog/basic/{media,media_image,markdown,text}.dart`. The surface context applies the full policy; native media and Markdown apply baseline checks. The core conformance harness covers policy, entries, redaction, and resolution. | Preserve the same separation. WinUI's existing public-address/DNS checks remain an additional native safety boundary. |

The implementation is feasible without changing the wire protocol. The main WinUI-specific divergence is intentional: upstream's permissive default is not used to open arbitrary remote media by default. Existing `MediaPolicy` behavior remains the default host configuration, while an explicit `UrlSecurityPolicy` can express the upstream permissive/allowlist contracts for resolution and navigation. The native boundary remains stricter for relative URLs and non-HTTPS playback, and SVG decoding retains the existing geometry/time/byte budgets even when a policy explicitly opts into SVG data URLs.

## Contracts and class outline

- Add public `UrlContext` (`media`, `navigation`, `embed`, `none`), `UrlCheckInfo`, `UrlSecurityPolicy`, `PermissiveUrlSecurityPolicy`, and `AllowlistUrlSecurityPolicy` under `src/Rendering`. A policy returns the original or rewritten string, or `null` to block. The central apply operation is baseline -> policy -> baseline only when the result changed. Policy exceptions block. Allowlist entries support exact hosts, subdomain wildcards, ports, IPv4/IPv6, HTTPS-only defaults, HTTP/relative/data-type opt-ins, and per-context rewrites.
- Add a schema annotation validator and a schema-driven URL filter. `x-a2ui-url-context` is preserved in catalog export/capabilities. Non-`none` marks are rejected at unsupported placements and on impossible declared types; `none` and unmarked schemas remain valid. The filter follows local `#/$defs/` and `allOf`/`anyOf`/`oneOf`, chooses `embed > navigation > media > none`, leaves non-strings unchanged, nulls blocked strings, and omits blocked string-list items. It runs after expression evaluation and on every model-driven refresh.
- Reuse the router-owned `MediaResolver` as the policy owner. Existing `MediaPolicy` constructors remain compatible and map to an allowlist/permissive policy. Add an explicit `UrlSecurityPolicy` router/resolver configuration path for hosts that need navigation/embed/rewrite behavior. `NativeCatalog` exposes the selected policy to bindings and actions. The native loader applies the baseline plus WinUI's HTTPS/public-address/DNS rules after resolution; it does not re-run the full host allowlist on a policy-rewritten URL.
- Add a local warning callback on `VersionOneHost` (surface ID, `URL_BLOCKED`, redacted message). `FaultCode` gains `URL_BLOCKED`. Component/theme warnings never call `Send`; `openUrl` uses the existing local-error and outbound-error paths. `openUrl` preserves the existing `Func<Uri,bool>` host API and uses `Uri.OriginalString` for the exact allowed/rewritten value; relative navigation still requires the host's explicit base/policy opt-in.
- No agent SDK, inference format, transport extension, server-side URL check, or new agent-to-renderer message is added.

## Concrete implementation plan

### Phase 1 — policy and schema contracts

- [x] Add `src/Rendering/UrlSecurityPolicy.cs` (or focused partial files) with the public policy contracts, strict baseline parser, allowlist matching, rewrite handling, and redaction. Use the upstream YAML as the executable oracle; do not rely only on `System.Uri` normalization.
- [x] Update `src/Rendering/MediaPolicy.cs` and `src/Rendering/MediaResolver.cs` around their constructors and `Rejection`/`TryResolveMediaUri` methods to expose the selected policy and retain the existing native DNS/HTTPS/byte/SVG safeguards. Update `src/Hosting/A2UIRouter.cs` creation overloads so the router and all its sessions share the same policy.
- [x] Add `src/Protocol/UrlCatalog.cs` and wire it into `CatalogSchema.Read` and `HostCatalogDocument` schema-keyword/`$ref` handling. Preserve annotations in `CatalogSchema.Export` and inline capabilities.
- [x] Add focused contract tests in `src/Tests/Contract.Tests` for every policy action and annotation placement, including malformed hosts, numeric hosts, ports, data URLs, redaction, rewrites, and invalid catalog marks.

### Phase 2 — resolved values and native boundaries

- [x] Extend `CatalogSchema.ForMount`/mount metadata and `NativeCatalog` lookup so each top-level component property has its schema-driven URL plan. Update `HostComponentBridge.HostComponentContext.ObserveValue` and `MountedComponent.BindProperty`/`Observe` to filter final resolved values with surface/catalog/component/property information. Keep pending values pending and preserve existing binding/write behavior.
- [x] Update `SurfaceActions.InvokeWithResultAsync` (`src/Actions/SurfaceActions.cs`) so `openUrl` applies navigation policy after argument resolution and activation, before the host callback. Add local warning/error reporting without forwarding raw URLs.
- [x] Add native regression coverage in `src/Tests/WinUI.Tests` for Image, Video/poster, AudioPlayer, data-bound changes, formatString-derived URLs, rewritten values, and `openUrl`. Verify blocked values produce no native request/source and allowed values still mount.

### Phase 3 — conformance driver and pin review

- [x] Extend `src/Tests/Conformance/import_fixtures.py` with the five URL actions and a `urlSecurity` projection; extend `coverage_plan.py` so the 45 applicable cases have explicit protocol/runner dispositions and the two legacy cases are `not applicable`.
- [x] Add `src/Tests/WinUI.Tests/UrlSecurityTests.cs` and invoke it from the native test program. Replay direct policy, entries, catalog, redaction, and resolution cases through production policy/catalog/binding/action code with inert recording factories where the upstream case is resolver-oriented. Emit one receipt per applicable whole case; do not count the two legacy cases as passes.
- [x] Run `baseline.py propose` at `38458be6`, inspect all additions/changes, and run `review-files` only after the new actions classify cleanly. Refresh the isolated pin/corpus with the documented import procedure, review generated Basic annotations and provenance, and apply only reviewed case/projection/lock changes. Keep the existing two intentional differences unchanged.

## Implemented file map

- `src/Rendering/UrlSecurityPolicy.cs:38-101,138-223`: public contexts, check metadata, baseline/policy/rewrite pipeline, allowlist matching, and redaction.
- `src/Protocol/UrlCatalog.cs:16-145` plus `CatalogSchema.Read` and `HostCatalogDocument`: annotation validation and preservation at catalog load.
- `src/Rendering/UrlResolution.cs:23-275` and `src/Rendering/NativeCatalog.cs:48,183-193`: schema-driven final-value plans and catalog lookup.
- `src/Rendering/MountedComponent.cs:34-36,371-405` and `src/Rendering/HostComponentBridge.cs`: binding-time filtering for native and host components.
- `src/Rendering/MediaResolver.cs:183-260,367-380` and `src/Hosting/A2UIRouter.cs`: resolved-versus-direct native checks, shared policy ownership, and router configuration.
- `src/Actions/SurfaceActions.cs:85-190,221-237`: navigation policy, activation, rewritten host callback, and direct-function compatibility.
- `src/Hosting/VersionOneHost.cs:42` and `src/Hosting/VersionOneSession.cs:181-185`: local redacted warning contract; `src/Protocol/FaultCode.cs` adds `URL_BLOCKED` without a new wire message.
- `src/Tests/WinUI.Tests/UrlSecurityTests.cs:10-320` and `src/Tests/Conformance/{import_fixtures.py,coverage_plan.py,inventory.py,acceptance.py}`: whole-case replay and reviewed projection/disposition support.

### Phase 4 — verification and documentation

- [x] Run focused tests, the complete offline suite, expanded corpus tests, native URL cases and existing WinUI checks, full solution build, and package rehearsal. Record any unavailable authorized UI/receipt evidence explicitly. (Frozen evidence supplied; not rerun by this reviewer.)
- [x] Update `docs/v1.0/conformance.md`, `conformance-status.md`, `conformance-gaps.md`, `architecture.md`, and pin references to the reviewed `38458be6` checkpoint and resulting counts. Document the native default/transport divergences and the absence of server-side scope.
- [x] Keep this checklist current through implementation. After all items pass, obtain a fresh bounded final review against the upstream suite and Flutter, Swift, and Web implementations; incorporate that review here and commit only in this worktree.

## Verification checklist

- [x] All 33 direct policy cases pass with exact original/rewritten/blocked results.
- [x] Allowlist entry acceptance/rejection and all redaction examples match exactly.
- [x] Catalog-load valid/invalid annotation cases match, including unsupported keywords, function args, local refs, and type constraints.
- [x] All 9 applicable v1.0 resolution cases pass, including nested custom catalogs, bound lists/objects, rewrites, and `openUrl`; the 2 legacy cases remain out of scope.
- [x] Blocked URLs never reach native image/media loads or the host `OpenUrl` callback; warnings/errors contain no path, query, fragment, userinfo, or data payload.
- [x] Existing capacity, version-isolation, media DNS/redirect/SVG, activation, and rollback tests remain green.
- [x] Final fresh reviewer assessment is recorded below.

## Final review

**Result:** The 45 applicable cases and two legacy exclusions are accurately reported, and the reviewed implementation follows the upstream two-stage policy model by inspection. The remaining later-API difference is explicitly documented below; it is outside the pinned `38458be6` contract.

- **Catalog and corpus:** `cases.jsonl` contains exactly the 47 corpus case names: 45 applicable `1B` cases and the two v0.9/v0.9.1 exclusions. The action split is 33 policy checks, 11 resolution cases (nine applicable plus two legacy), one entries case, one catalog case, and one redaction case. The supplied frozen evidence was accepted, not rerun: build 0 warnings/errors; offline 789 passed; expanded 1338 passed; native 772 passed/0 failed/2 unsupported/248 not applicable; 629 foundation cases and 115 shared observations with no integrated or Phase 1B gaps; strict diagnostic exited 1; package contents passed.
- **Security, redaction, and actions:** `UrlSecurityPolicy.Apply` performs baseline -> policy -> baseline-on-change and fails closed on exceptions. Blocked component values become null/omit list items, warnings use redacted forms, and `SurfaceActions.cs:168-190` checks `openUrl` before the host callback while preserving the rewritten value. The native media path retains the documented HTTPS, public-address/DNS, redirect, and SVG safeguards.
- **Upstream comparison:** The Web core/renderer, Swift core/SwiftUI, and Flutter refs were inspected with `git show`; their final-value filtering, baseline-on-change, redacted reporting, and native baseline-only boundary agree with the reviewed design.
- **Deferred API-parity difference:** Upstream Swift and Flutter feature branches expose host-supplied `urlProperties`, and the Web binder also honors them. Those overrides are not present in the pinned `38458be6` proposal or its 47-case suite. WinUI intentionally remains catalog-annotation-driven at `src/Rendering/UrlSecurityPolicy.cs:38-47` and `src/Rendering/NativeCatalog.cs:183-193`; hosts can author a marked custom catalog or check unmarked values inside their component. A custom policy alone receives no unmarked properties. See the [follow-up API design](urlProperties-api.md). This deferred later-API surface is recorded in `docs/v1.0/conformance-gaps.md` and is not claimed as conformance to a later upstream revision.
- **Checklist:** The frozen verification and final-review boxes are checked. The reviewer found no blocker to the stated 45-case target. The deferred `urlProperties` difference is documented rather than silently omitted. Only this design document was changed by the reviewer.
