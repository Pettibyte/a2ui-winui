# A2UI v1.0 Conformance Gaps

## 1. Version isolation

- **Upstream expectation:** The fixture creates v1.0 surface `s` and v0.9 surface `t` in separate steps. A data-model request with `version: "v0.9"` returns version `v0.9` and only surface `t`, demonstrating filtering by surface protocol version.
  **Reference:** `../a2ui/conformance/core/message_processor_v1_0.yaml`, case `test_v10_get_renderer_data_model_filters_by_surface_protocol_version`.

- **WinUI behavior:** WinUI rejects the v0.9 surface/message, returns no legacy model for the v0.9 request, and preserves the v1.0 surface and its model.
  **References:** `src/Tests/Conformance/policy.py`; `src/Tests/WinUI.Tests/ProcessorTests.cs`.

- **Documented reason:** The policy **isolates model disclosure by protocol**. The architecture likewise requires separate protocols without merging their data models.

- **Inventory mapping:** `version-isolation` is recorded in `src/Tests/Conformance/cases.jsonl` and `src/Tests/Conformance/obligations.py`.

## 2. Native URL transport boundary

- **Upstream expectation:** The URL policy suite checks permissive and allowlist behavior at resolution and navigation, including relative media and rewritten proxy URLs. It does not require a particular native media loader to accept every baseline-allowed URL.
- **WinUI behavior:** The policy and resolved-value contracts converge, including blocked-value omission, nested annotations, rewrites, and redacted `URL_BLOCKED` reporting. The existing native boundary remains intentionally stricter: remote media is denied by default, relative media is not opened as a local file, audio/video requires absolute HTTPS, image connections retain DNS pinning and redirect rejection, and SVG decoding retains byte, geometry, concurrency, and time budgets even when SVG is explicitly enabled.
- **Documented reason:** These are platform safety boundaries, not a relaxed conformance case. The 45 applicable v1.0 URL cases pass; the two v0.9/v0.9.1 resolution cases remain outside scope. Adopting the upstream media default would grant existing hosts new network access. Native playback resolves DNS independently, so the image connection checks cannot protect it. Navigation also accepts `mailto:` and `tel:` through the host callback.
- **References:** `src/Rendering/MediaResolver.cs`, `src/Rendering/UrlSecurityPolicy.cs`, `src/Rendering/UrlResolution.cs`, and `specs/conformance-urlsecurity.md`.

## 3. Host URL-property overrides

- Upstream difference: Later Web, Swift, and Flutter branches expose host `urlProperties`.
- The pinned `93730e57` proposal and its 47 cases do not include that API.
- WinUI now accepts immutable overrides on `UrlSecurityPolicy`.
- The map selects an exact catalog ID, component type, and top-level property.
- Non-`none` values replace the top-level context.
- `null` and `None` do not clear an existing mark.
- Scalar, array, and object targets are supported.
- Invalid targets reject catalog registration.
- WinUI does not allow explicit non-URL to clear a catalog mark.
- WinUI rejects invalid targets instead of using Web-style ignore-and-warn behavior.
- Object overrides preserve explicit nested annotations.
- Host reclassification changes the independent context policy that applies.
- The 45 applicable cases at the pinned revision remain unchanged.
- The later override API has separate WinUI-only tests.
- The later API is not part of the 47-case conformance claim.
- See the [API contract](../../specs/urlProperties-api.md).
- References: `src/Rendering/UrlPropertyMap.cs`, `src/Rendering/UrlResolution.cs`, `src/Rendering/NativeCatalog.cs`, and `src/Tests/WinUI.Tests/UrlPropertyOverrideNativeTests.cs`.
