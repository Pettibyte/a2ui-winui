# A2UI v1.0 Conformance Gaps

## 1. Capacity

- **Upstream expectation:** `measure_growth` compares processing at 1,000 and 4,000 messages with `max_ratio: 8`. The description expects approximately four times the processing time at 4n, with relaxed validation and composition constraints. It also expects constraint checks to cover the changed child rather than every child of the container.  
  **Reference:** `../a2ui/conformance/core/message_processor_scaling.yaml`, case `test_scaling_process_single_component_messages_composition_v10`, lines 72–91.

- **WinUI behavior:** The capacity boundary instead rejects the oversized mutation without changing the prior snapshot, enforces a definition cap—the boundary check verifies 2,000 definitions—supports deletion and cleanup, and recovers with a fresh 1,000-message scenario. It does not substitute this safety check for the upstream timing measurement.  
  **References:** `src/Tests/Conformance/policy.py:57`; `docs/v1.0/conformance-status.md:89`; `src/Tests/WinUI.Tests/ProcessorTests.cs:40-77`; `docs/v1.0/protocol.md:53-54`.

- **Documented reason:** The differences preserve a **capacity limit**. The architecture also requires changes to be prepared before commitment so a failed update leaves the prior view usable.  
  **References:** `docs/v1.0/conformance.md:44-48`; `docs/v1.0/architecture.md:34-36`.

- **Inventory mapping:** `capacity` is recorded in `src/Tests/Conformance/cases.jsonl:609` and `src/Tests/Conformance/obligations.py:4`.

## 2. Version isolation

- **Upstream expectation:** The fixture creates v1.0 surface `s` and v0.9 surface `t` in separate steps. A data-model request with `version: "v0.9"` returns version `v0.9` and only surface `t`, demonstrating filtering by surface protocol version.  
  **Reference:** `../a2ui/conformance/core/message_processor_v1_0.yaml`, case `test_v10_get_renderer_data_model_filters_by_surface_protocol_version`, lines 3045–3070.

- **WinUI behavior:** WinUI rejects the v0.9 surface/message, returns no legacy model for the v0.9 request, and preserves the v1.0 surface and its model.  
  **References:** `src/Tests/Conformance/policy.py:58`; `docs/v1.0/conformance-status.md:90`; `src/Tests/WinUI.Tests/ProcessorTests.cs:78-85`.

- **Documented reason:** The policy **isolates model disclosure by protocol**. The architecture likewise requires separate protocols without merging their data models.  
  **References:** `docs/v1.0/conformance.md:44-45`; `docs/v1.0/architecture.md:29-30`.

- **Inventory mapping:** `version-isolation` is recorded in `src/Tests/Conformance/cases.jsonl:728` and `src/Tests/Conformance/obligations.py:5`.

## 3. Deny direct activation

- **Upstream expectation:** With `userActivationPresent: true`, the direct `openExternalUrl` RPC for `call-103` executes because its metadata allows `rendererOrAgent` and requires user activation. The expected response contains `opened: true`.  
  **Reference:** `../a2ui/conformance/core/rpc_functions.yaml`, case `test_rpc_call_renderer_function_requires_user_activation`, lines 73–100.

- **WinUI behavior:** The activation-bearing declaration is rejected, and direct RPC is denied without executing the handler. The recorded boundary check uses a counting handler to require zero invocations and an `INVALID_FUNCTION_CALL` response.  
  **References:** `src/Tests/Conformance/policy.py:59`; `docs/v1.0/conformance-status.md:91`; `src/Tests/WinUI.Tests/ProcessorTests.cs:86-113`.

- **Documented reason:** WinUI denies remote activation requests. Registration is not authorization: the host must verify current activation of the originating control, and a remote call is not a physical gesture.  
  **References:** `docs/v1.0/conformance.md:44-46`; `docs/v1.0/data-and-actions.md:100-103`; `docs/v1.0/architecture.md:31-33`.

- **Inventory mapping:** `deny-direct` is recorded in `src/Tests/Conformance/cases.jsonl:831` and `src/Tests/Conformance/obligations.py:6`.

## 4. Deny nested activation

- **Upstream expectation:** With activation present, `renderTemplate` evaluates `Activated: ${agentSecret()}`. Although `renderTemplate` does not itself require activation, nested `agentSecret` does. Upstream expects the response value `Activated: AGENT_OK`.  
  **Reference:** `../a2ui/conformance/core/rpc_functions.yaml`, case `test_rpc_call_renderer_function_nested_template_user_activation_allowed`, lines 872–901.

- **WinUI behavior:** The declaration and nested RPC are rejected without handler execution. Separately, an authorized local gesture is allowed: programmatic invocation is rejected, while the authorized local path can succeed.  
  **References:** `src/Tests/Conformance/policy.py:56,60`; `docs/v1.0/conformance-status.md:92`; `src/Tests/Conformance/obligations.py:72-76`.

- **Documented reason:** WinUI denies nested remote activation requests. A nested expression, like a remote call, is not a physical gesture. A separate contract check requires static nested authorization to precede every argument and handler.  
  **References:** `docs/v1.0/conformance.md:44-46`; `docs/v1.0/data-and-actions.md:100-103`; `src/Tests/Conformance/policy.py:21`.

- **Inventory mapping:** `deny-nested` and the additional `local-activation` obligation are recorded in `src/Tests/Conformance/cases.jsonl:827` and `src/Tests/Conformance/obligations.py:7,72-76`.

The report explicitly describes a locked baseline, not a fresh test run (`docs/v1.0/conformance-status.md:20-22`). The 246 v0.9.x cases are a separate out-of-scope population (`:31`). These four cases are exactly the `D` rows—one in `message_processor_scaling.yaml`, one in `message_processor_v1_0.yaml`, and two in `rpc_functions.yaml` (`:57,59,63,89-92`). They are **not supported upstream passes** and are **excluded from the 685 supported full-credit cases**; the report’s 689 applicable cases comprise those 685 supported cases plus these four intentional differences (`:28-31`).