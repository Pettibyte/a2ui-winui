# A2UI v1.0 conformance gaps

At upstream revision `93730e57`, WinUI passes **736 of 737** applicable
v1.0 and shared behavioral cases. **Version isolation is the only intentional
difference** in the [conformance results](conformance-status.md#intentional-differences).

## Version isolation

The upstream case
`test_v10_get_renderer_data_model_filters_by_surface_protocol_version` in
`core/message_processor_v1_0.yaml` creates a v1.0 surface `s` and a v0.9
surface `t`. A v0.9 data-model request must return only `t`.

WinUI does not implement v0.9. It rejects the v0.9 surface and returns no
legacy model for that request. It preserves the v1.0 surface and its data
without disclosing them to the v0.9 caller.

The [acceptance policy](../../src/Tests/Conformance/obligations.py) records
this case as `version-isolation`. The [native safety check](../../src/Tests/WinUI.Tests/ProcessorTests.cs)
verifies protocol isolation. The case receives no upstream pass credit.

## URL policies and API choices

Neither URL topic below adds a gap to the behavioral results.

### Native URL transport boundary

All **45 applicable URL cases pass**. The other two cases target v0.9 and
v0.9.1. The suite checks URL resolution and navigation, including rewrites
and redacted errors. The native loader can still decline a resolved URL.

WinUI denies remote media by default, never opens relative media as local
files, and requires absolute HTTPS for audio and video. Images use DNS
pinning and reject redirects. Native playback resolves DNS independently.
SVG decoding retains resource limits even when enabled. See the
[media architecture](architecture.md#media) and [URL policy design](../../specs/conformance-urlsecurity.md).

### Host URL property overrides

The pinned suite has no cases for the host `urlProperties` API. WinUI
covers it with separate [contract tests](../../src/Tests/Contract.Tests/UrlPropertyOverrideTests.cs)
and [mounted tests](../../src/Tests/WinUI.Tests/UrlPropertyOverrideNativeTests.cs).

Hosts can reclassify a top-level property by catalog ID and component type.
Unmarked descendants inherit the override, including values in open objects,
arrays and dynamic data. Explicit nested annotations retain their own context.
WinUI preserves existing marks when an override is `null` or `None` and rejects
invalid targets at catalog registration. The [API design](../../specs/urlProperties-api.md)
explains how these choices compare with Web, Swift and Flutter.
