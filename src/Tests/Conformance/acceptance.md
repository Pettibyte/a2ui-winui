# Review standalone acceptance

Run from the renderer directory on Windows x64. Use the [standalone prerequisites](../../README.md#reproduce-pinned-checks).
Use Python 3.10+ and PyYAML 6.0.3 for the verifier. A plain offline
`dotnet test` requires neither Python nor an upstream checkout.

## Verify one source

Choose a fresh directory outside both trees. Set `$upstream` to a trusted
read-only Git checkout containing the pin. Skip the upstream steps for offline work.

```powershell
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$out = Join-Path $env:TEMP ([guid]::NewGuid())
$c = "$out/corpus"
$b = 'Tests/Conformance/baseline.py'
dotnet test Tests/Contract.Tests -c Release --results-directory $out --logger 'trx;LogFileName=offline.trx'
python -B -X utf8 $b offline "$out/offline.trx"

python -B -X utf8 Tests/Conformance/import_fixtures.py $upstream $c
python -B -X utf8 $b verify $c
dotnet test Tests/Contract.Tests -c Release "-p:A2UICorpus=$c" --results-directory $out --logger 'trx;LogFileName=expanded.trx'
python -B -X utf8 Tests/Conformance/report.py $c "$out/expanded.trx" "$out/contracts.jsonl"
python -B -X utf8 Tests/Conformance/test_report.py $c "$out/expanded.trx"
python -B -X utf8 Tests/Conformance/test_baseline.py $c
python -B -X utf8 Tests/Conformance/test_modes.py $c "$out/modes"
```

Use an absolute, nonempty corpus path. Omission means offline. Expanded builds
verify the pinned files, classifications and exact generated inputs before
compilation. The mode test uses one Release output directory. It rejects absent
and corrupt imports, repeated offline card inputs and stale no-build runs.
It reads full TRX files after offline, expanded and offline builds. A filtered
run, discovery listing or successful process alone cannot qualify either mode.
Use `offline` on the rehearsal's `contracts.trx` from the matching export too.

The contract-only report does not prove rendering. Follow the [receipt instructions](receipts.md)
for authorized native runs and the three gates. Keep isolated card runs separate.
The accepted target is 777 supported cases out of 1026, one difference with
safety evidence and 248 outside scope. Require 634 whole foundation cases,
114 shared observations, 43 rendered examples and all 17 control selectors.
Strict comparison must fail only for the version-isolation difference.

## Authority and format

- `upstream.lock.json` owns the Git revision, source URL, SHA-256 of each raw
  blob, suite sizes and example count. Import reads Git objects, not worktree files.
- `coverage_plan.py` assigns protocol, applicability, deadline and runner.
  `obligations.py` owns differences and shared assertions. `policy.py` names
  Windows tests, ordered native checks, substitutes and expected observations.
- `acceptance.lock.json` version 1 binds those decisions to reviewed data.
  Its exact keys are integer `version`, positive integer `projections` by
  runner input group, and lowercase SHA-256 values: `provenance` for the full
  upstream lock, `catalog` for `catalog.json`, `fixtures` for `windows-fixtures.json`,
  `cases`, `offline`, `expanded` and `cards`. The last four cover sorted arrays.
  No build, test, import or report updates this file.
- `cases.jsonl` contains one row per exact (suite, case). All policy fields
  must equal the classifier output. No result or execution field belongs here.
  `payload` hashes the parsed, tagged YAML case including its name, resolved
  node fixture and protocol when present. The importer preserves nonfinite
  values as reserved `$yamlFloat` markers. The raw file inventory also catches
  external fixture changes and formatting changes.
- `offline.jsonl` and `expanded.jsonl` are disjoint. The latter adds only
  corpus tests. Each row has a lowercase UUID `id`, full display `name` and
  positive integer execution `count`. Two separate hash theories,
  `CorpusTests.LoadedRenderer` and `IntegratedTests.Production`, run once in
  both modes. Their arguments change with the build. Match both halves to
  [receipt v1](receipts.md), not an old ID. The independent `cards` digest covers
  all pure-function rows (468 occurrences, 440 pairs). Card input receipts
  also bind repeated display names to individual fixture indexes.
- `catalog.json` lists Basic names, expected factory owners, function handlers
  and legacy names. The test reads the actual registration table including
  delegates wrapped for Boolean conversion. It checks the declaring type for
  the anonymous length handler. Built-ins have no registered delegate.
  `windows-fixtures.json` pins private files relative to Tests. Normalize
  CRLF to LF for JSON and JSONL before hashing, never for images or Git blobs.
- Canonical JSON uses UTF-8 without BOM or trailing newline, sorted object keys,
  no optional spaces, unescaped Unicode and no nonfinite literals. Sort case
  arrays by (suite, case) and test arrays by (id, name), in Unicode code point
  order. Preserve all nested array order. Store one JSON object per line.
  Reject duplicate fields, duplicate identities, absolute paths, backslashes,
  dot segments and noncanonical relative paths. Case and spelling matter.
  Digests detect drift, not malicious edits to both data and lock. Review both.
- `inventory.py` verifies the corpus. `receipts.py`, `evidence.py` and `native.py`
  bind results to tests, inputs, binaries and source. `accounting.py` evaluates
  case and gate rules. `report.py` writes the same three artifacts as before.

## Propose a pin without approving it

Keep the accepted tree intact. Supply a full lowercase commit ID in `$sha`.
Use fresh output paths. Compare exits 1 on drift. Run it once for people and
once for tools, allowing that exit code only after checking the output.

```powershell
python -B -X utf8 $b propose $upstream $sha "$out/draft.json"
$PSNativeCommandUseErrorActionPreference = $false
python -B -X utf8 $b compare "$out/draft.json"
python -B -X utf8 $b compare "$out/draft.json" --json > "$out/diff.json"
$PSNativeCommandUseErrorActionPreference = $true
python -B -X utf8 $b review-files "$out/draft.json" "$out/review"
```

The draft is a versioned comparison snapshot, not a lock. Unobserved Windows
and expanded tests are carried forward unchanged, not claimed as executed.
Review additions and removals together for possible renames. No name similarity
can transfer credit. Inspect all payload, runner, applicability, deadline,
dependency and assertion changes. Review every exclusion and catalog change.
Resolve unknown actions, operations, new drivers, schema changes and missing
safety coverage in code first. The normal importer rejects unknown operations.
`review-files` refuses unresolved issues. It writes only proposed case and
expanded rows, and prints proposed digests and projection sizes.

The accepted comparison at `061a57192c2873c7abbc0659ac9f08913d90a830`
adds three expanded-node-limit cases to `core/message_processor_v1_0.yaml`.
Their topology actions are implemented and the reviewed corpus verifies 1026
cases. Projection counts are unchanged. A fresh proposal at the accepted pin
reports no inventory drift.

The migration from `8358f35eaf58c42e03d6a9e481e5b477f3b68ecc` to
`1ff5fdafe9b0d2d8ea310ef5e7ebc7742e12bd9d` changes the pin revision and one
agent-only catalog blob. It reports no case, catalog, fixture, or projection
drift; the regex projection remains 29 cases. The renderer fix adds one
reviewed offline-only test identity, and the final proposal with both TRX
files reports no inventory drift.

The migration from `1ff5fdafe9b0d2d8ea310ef5e7ebc7742e12bd9d` to
`6275ea363dba89ead40d44c106f0a4183d738b7e` changes only the pin revision and
provenance. The reviewed proposal reports no case, source-hash, catalog,
fixture, expanded-inventory, or projection drift. Three reviewed offline-only
`StrictCatalogTests` identities cover normalized check rules, function-call
keys, and literal `DynamicValue` objects; the expanded inventory is unchanged.

The migration from `6275ea363dba89ead40d44c106f0a4183d738b7e` to
`93730e57acf2d653f9b572da1d2ed094840c03d7` changes only the pin revision and
provenance. The reviewed proposal reports no case, source-hash, catalog,
fixture, expanded-inventory, or projection drift. The fallback implementation
adds a native-only card; it does not add an upstream case or a contract-test
identity. The final proposal with both TRX files reports no inventory drift.

For a later, authorized migration:

1. In an isolated source export, review the proposed case rows against the
   original lock and upstream fixtures. Resolve every removed or changed
   supported case explicitly. Do not accept a missing result as a removal.
2. Only after that review, change the export's upstream lock revision and run
   `python -B -X utf8 Tests/Conformance/import_fixtures.py $upstream $freshCorpus --refresh`.
   Inspect the generated resources, notices, smoke cases and full provenance.
   Apply the reviewed case file, provenance and case digests and projection sizes
   in the export. Keep the old expanded and Windows identities. Rebuild with
   the new corpus. This first TRX is diagnostic only. Its report must reject
   changed test identities.
3. From the accepted tree, repeat `propose` with a new output and
   `--offline-trx $offlineTrx --expanded-trx $expandedTrx` from the export.
   Review the exact identity and multiplicity diff. Rerun `review-files` on
   that proposal. Independently map each changed theory to reviewed inputs
   and a real test before applying any expanded rows and digest. Never approve
   results just because discovery emitted them. Windows fixtures, handlers,
   safety rules and offline test changes require separate explicit review.
4. Freeze the complete reviewed export. Repeat all verification and authorized
   native and package proofs on it. Compare exact coverage, outcomes and
   foundation records with the old packet. Do not combine evidence across
   source identities or treat a proposal as qualification.
