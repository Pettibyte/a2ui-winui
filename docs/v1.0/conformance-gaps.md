# A2UI v1.0 Conformance Gaps

## 1. Capacity

- **Upstream expectation:** `measure_growth` compares processing at 1,000 and 4,000 messages with `max_ratio: 8`. The description expects approximately four times the processing time at 4n, with relaxed validation and composition constraints. It also expects constraint checks to cover the changed child rather than every child of the container.  
  **Reference:** `../a2ui/conformance/core/message_processor_scaling.yaml`, case `test_scaling_process_single_component_messages_composition_v10`, lines 72–91.

- **WinUI behavior:** The capacity boundary instead rejects the oversized mutation without changing the prior snapshot, enforces a definition cap—the boundary check verifies 2,000 definitions—supports deletion and cleanup, and recovers with a fresh 1,000-message scenario. It does not substitute this safety check for the upstream timing measurement.  
  **References:** `src/Tests/Conformance/policy.py:57`; `docs/v1.0/conformance-status.md:89`; `src/Tests/WinUI.Tests/ProcessorTests.cs:40-77`; `docs/v1.0/protocol.md:53-54`.

- **Documented reason:** The differences preserve a **capacity limit**. The architecture also requires changes to be prepared before commitment so a failed update leaves the prior view usable.  
  **References:** `docs/v1.0/conformance.md:44-48`; `docs/v1.0/architecture.md:34-36`.

- **Inventory mapping:** `capacity` is recorded in `src/Tests/Conformance/cases.jsonl:610` and `src/Tests/Conformance/obligations.py:4`.

## 2. Version isolation

- **Upstream expectation:** The fixture creates v1.0 surface `s` and v0.9 surface `t` in separate steps. A data-model request with `version: "v0.9"` returns version `v0.9` and only surface `t`, demonstrating filtering by surface protocol version.  
  **Reference:** `../a2ui/conformance/core/message_processor_v1_0.yaml`, case `test_v10_get_renderer_data_model_filters_by_surface_protocol_version`, lines 3045–3070.

- **WinUI behavior:** WinUI rejects the v0.9 surface/message, returns no legacy model for the v0.9 request, and preserves the v1.0 surface and its model.  
  **References:** `src/Tests/Conformance/policy.py:58`; `docs/v1.0/conformance-status.md:90`; `src/Tests/WinUI.Tests/ProcessorTests.cs:78-85`.

- **Documented reason:** The policy **isolates model disclosure by protocol**. The architecture likewise requires separate protocols without merging their data models.  
  **References:** `docs/v1.0/conformance.md:44-45`; `docs/v1.0/architecture.md:29-30`.

- **Inventory mapping:** `version-isolation` is recorded in `src/Tests/Conformance/cases.jsonl:729` and `src/Tests/Conformance/obligations.py:5`.

The report explicitly describes a locked baseline, not a fresh test run (`docs/v1.0/conformance-status.md:20-22`). The 248 v0.9.x cases are a separate out-of-scope population (`:31`). These two cases are exactly the `D` rows—one in `message_processor_scaling.yaml` and one in `message_processor_v1_0.yaml` (`:57,59`). They are **not supported upstream passes** and are **excluded from the 731 supported full-credit cases**; the report’s 733 applicable cases comprise those 731 supported cases plus these two intentional differences (`:28-31`). The former direct and nested activation differences are removed because the settled upstream fixtures now require the same `INVALID_FUNCTION_CALL` rejection that WinUI implements.

## 3. Native URL transport boundary

- **Upstream expectation:** The URL policy suite checks permissive and allowlist behavior at resolution and navigation, including relative media and rewritten proxy URLs. It does not require a particular native media loader to accept every baseline-allowed URL.
- **WinUI behavior:** The policy and resolved-value contracts converge, including blocked-value omission, nested annotations, rewrites, and redacted `URL_BLOCKED` reporting. The existing native boundary remains intentionally stricter: remote media is denied by default, relative media is not opened as a local file, audio/video requires absolute HTTPS, image connections retain DNS pinning and redirect rejection, and SVG decoding retains byte, geometry, concurrency, and time budgets even when SVG is explicitly enabled.
- **Documented reason:** These are platform safety boundaries, not a relaxed conformance case. The 45 applicable v1.0 URL cases pass; the two v0.9/v0.9.1 resolution cases remain outside scope. The default legacy navigation behavior remains compatible, while explicit policies use the shared contract.
- **References:** `src/Rendering/MediaResolver.cs`, `src/Rendering/UrlSecurityPolicy.cs`, `src/Rendering/UrlResolution.cs`, and `specs/conformance-urlsecurity.md`.

## 4. Deferred host URL-property overrides

- **Upstream difference:** Later Web, Swift, and Flutter feature branches expose host-supplied `urlProperties` overrides in addition to catalog `x-a2ui-url-context` annotations. The pinned `38458be6` proposal and its conformance suite do not include that API or any case for it.
- **WinUI behavior:** This branch deliberately keeps catalog-driven annotations and custom policies. It does not claim support for the later `urlProperties` API. A host can author a marked custom catalog or provide a custom `UrlSecurityPolicy` when it needs different behavior.
- **Documented reason:** This is a deferred later-API surface, not a hidden conformance exclusion. The 45 applicable cases at the pinned revision pass without it; adopting it would require a separate API and compatibility review.