# Standalone conformance receipts, version 1

Follow [Reproduce pinned checks](../../README.md#reproduce-pinned-checks).
The version here describes **test evidence**, not an A2UI wire version.
[receipt.schema.json](receipt.schema.json) defines the closed JSON objects.
[golden.jsonl](golden.jsonl) contains one example per type, not evidence of a run.

## Transport and ownership

- **Native:** set `A2UI_RECEIPTS` to a new file for the full runner. The runner
  opens it exclusively. Each line is one UTF-8 JSON object, including a line
  ending after the final `completed`. Do not append, combine, sort or edit files.
  Pass the file to `--native`, not stdout. Logs, screenshots, selector output
  (`CARD ONLY`) and failure diagnostics give no report credit. A selected run
  cannot open the stream. Without the variable the runner collects no receipts.
- **Contract:** use the full expanded VSTest TRX. Each method listed in
  `receipts.OWNERS` emits one line through xUnit's output helper in that
  execution's `UnitTestResult/Output/StdOut`. XML may omit the final newline.
  Other results must not supply receipts. The run summary is not a receipt
  stream. The method identifies the input family; a row identifies its input,
  not a pass. Only the TRX outcome determines success. Keep the original
  definition, test ID, display name, entry and unique execution ID together.
- Require successful processes and reports. Use one frozen export for both
  runs. These are consistency checks on trusted local runner output, not
  authentication of untrusted files. Regenerate evidence after any change.
  Without desktop permission omit `--native`. Missing mounted results remain gaps.

```jsonl
{"version":1,"type":"passed","suite":"e2e/missing_surface_error.yaml","name":"missing_surface_error"}
{"version":1,"type":"example","file":"sample.json","state":"created","errors":[],"mounted":true}
{"version":1,"type":"indexed","ordinal":3,"name":"example"}
```

## Evidence inventory

| Transport | Types | Required association |
| --- | --- | --- |
| TRX | `renderer`, `contractSource` | Loaded assembly and complete source manifest. Both hash halves must match the theory. |
| TRX | `indexed`, `contractCase` | Schema, topology, expression, format and regex ordinals; model, legacy map and wire suite/name. Match pinned inputs and original test identity. |
| TRX | `binding`, `arguments` | Bound argument ordinal, name and digest; unique suffix and ordered assertions. Shared proof alone never passes a case. |
| TRX | `cardInput` | Email and numeric fixture hash and row index, once each. Keep all 468 function occurrences, including repeated IDs. |
| TRX | `parse`, `schema` | Separate per-file gallery contracts. Neither proves rendering. |
| TRX | `contractWhole` | Contract-owned integrated ordinal and digest. Surface cases also need mounted composition. |
| Native | `passed`, `check` | One result per assigned suite/name and the exact ordered sequence of mounted checks. |
| Native | `probe`, `accessibility`, `boundary`, `shared` | Subject and substitute, accessibility case, safety case, or named assertion and fixture hash. No whole-case credit. |
| Native | `example`, `rendered` | Creation without errors, mount, then actual rendering and file digest for each of 43 files. |
| Native | `agentWire`, `conversations`, `transcript` | Pinned parser artifacts, matching fixture bytes, every format, stream mode and turn count. |
| Native | `whole`, `composed` | Mounted integrated outcomes or composition of contract-owned steps, never interchangeable. |
| Native | `lifetime`, `production`, `fixtures`, `completed` | Once each: lifecycle checks, source manifest, smoke fixture and final loaded assembly. |

Use integer literals for version, ordinals, indexes and turn counts. The
reader rejects decimal and exponent notation even when JSON Schema treats
the numerical value as an integer. Duplicate object keys are invalid.
Ordinals and indexes start at zero. `sha256` is lowercase hexadecimal.
`digest` is base64 SHA-256 over the exact imported JSON element bytes.
The source manifest hashes relative paths and bytes, including tests and
untracked sources. `report.py` checks input ownership, identities, outcomes,
multiplicities and phase rules after `receipts.py` validates each object.
A syntactically valid object alone earns no credit.

## Change the contract

1. Change the schema and add a sealed record in [Receipt.cs](../Receipt.cs).
   Use the existing scalar and array keywords or extend the validator and
   its tests first. Never accept extra fields. Bump the integer version for
   incompatible changes, including new required receipts. Update producers
   and the reader together. Read historical logs with their archived source
   and pinned inputs only. There is no legacy fallback.
2. Emit after the native assertion, or bind an input to its xUnit result and
   register the method in `OWNERS`. Specify the exact allowed inputs, order,
   count and outcome in the report. Reject absent and duplicate evidence.
3. Extend both golden tests and the negative mutations. Run the full contract
   and authorized native checks. When adding tests, compare old and new
   sorted `(testId, testName)` multisets with [the reviewed inventories](acceptance.md).
   Exclude only the two dynamic hash theories. Both also run offline.
   Keep the independent Phase 2 digest unchanged. Compare the full case,
   runner, status and shared-assertion records, not just totals.
