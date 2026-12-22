# Conformance and upstream upgrades

Use this guide to answer two questions: does a renderer meet the Windows
contract, and what changes if we adopt another upstream revision?
A passing test run cannot decide which requirements count.

## Inputs and authority

Start with [a2ui-project/a2ui at 02da109ace10e40f8914c24580cc5dfa54a631f1](https://github.com/a2ui-project/a2ui/tree/02da109ace10e40f8914c24580cc5dfa54a631f1).
Pin Git objects, not a branch, a web page or the state of a working directory.
Keep imported upstream data separate from Windows fixtures and expectations.

The renderer directory is `src`. Its
`Tests/Conformance` directory contains two distinct locks:

| File | Decision it records |
| --- | --- |
| `upstream.lock.json` | Which source URL, commit, raw blob hashes, suite counts and example count supply the inputs? |
| `acceptance.lock.json` | Which provenance, catalog, Windows fixtures, cases, test identities and projection counts did reviewers approve? |

A projection is the set of inputs assigned to a runner. Identify each
case by suite and case name. Assign its protocol, applicability, runner,
dependencies, shared assertions and whole-case obligation before execution.
Do not derive the expected inventory from discovered tests. Builds, imports
for verification, tests and reports must not update the acceptance lock.
Hashes detect drift. They do not authenticate edits to both data and locks.

## Acceptance targets

These are requirements for the named pin, not results of an execution.

| Population | Target | What earns credit |
| --- | ---: | --- |
| Upstream inventory | 976 | Each case has one explicit disposition. |
| Supported | 726 | The real implementation satisfies the full case, with no failures or skips. |
| Intentional differences | 4 | Each has separate Windows safety evidence. None counts as an upstream pass. |
| Outside scope | 246 | Give a protocol or applicability reason. Missing evidence is not an exclusion. |
| Foundation subset | 583 | Whole cases that do not depend on the complete catalog. |
| Shared observations | 118 | Specific assertions on the original input, including mixed cases. Never add these to the case count. |
| Basic examples | 43 | Verify parsing, surface creation, absence of component errors and actual mounted content separately. |

The four differences preserve a capacity limit, isolate model disclosure by
protocol, and deny two remote activation requests (direct and nested).
Require a positive test for the safe behavior in each case. A strict
comparison must still expose those four differences. Do not relax the
comparison to make it green.

The [Phase 5 Windows run](winui-api-gaps.md#phase-5-results) passed all
726 supported cases with no missing Phase 1B receipts. The strict diagnostic
still returned 1 for the four differences above and 246 out-of-scope cases.
The independent package consumer also ran the public component scenarios.
Those checks do not add upstream cases.

### What each check proves

- **Foundation:** require the foundation subset, shared observations and
  safety checks. A correct parent layout cannot earn whole-case credit
  for a child that has no implementation.
- **Integrated:** retain the foundation evidence. Require the production
  registrations, all supported cases, all examples and matching source
  identities. Verify all 17 additional control selectors separately.
- **Strict:** compare against the applicable upstream requirements without
  accepting Windows substitutions. Investigate any unexpected pass or
  additional failure before changing the baseline.

Include the 22 adapter, seven accessibility, seven Markdown and four
v1.0 conversation scenarios. Check login, newsletter, booking and missing
surface behavior against actual views, model state and outbound messages.
Do not infer native rendering from schema validation.

### Public registration evidence

Keep the [separate consumer verification](host-catalogs.md#acceptance-and-verification)
outside the pinned Basic inventory. A passing internal factory test does
not prove public access. A successful package rehearsal does not prove
that a project reference can register a custom catalog.

## Reproduce a baseline

Use Windows x64, the Windows SDK, .NET 10 and PowerShell 7.4 or later.
Follow [Build from source](../../src/README.md#build-from-source)
to prepare json-everything. For exports, set `$env:JsonEverythingRoot` to
the absolute path of that checkout and record its revision separately.
Use an isolated source export and fresh output paths. The offline build
and contract tests require no upstream checkout. For expanded tests, use
Python 3.10+ with PyYAML 6.0.3 and a trusted read-only upstream checkout.
For agent transcripts, use Python 3.12+ with pytest and the pinned upstream
agent and core dependencies.

1. Follow [Reproduce pinned checks](../../src/README.md#reproduce-pinned-checks)
   and the [verification procedure](../../src/Tests/Conformance/acceptance.md#verify-one-source).
   Run the full offline suite, import and verify the pinned corpus, then run
   the expanded suite with its absolute corpus path. Check that missing,
   corrupt and stale inputs fail. Test the return to offline mode.
2. Keep the complete expanded TRX test result file. Preserve test names,
   IDs, execution identities, multiplicity and outcomes. Discovery output,
   a filtered run and a successful build cannot replace it.
3. On an authorized isolated desktop, use the [receipt instructions](../../src/Tests/Conformance/receipts.md).
   Set `A2UI_RECEIPTS` to a fresh file for the full native runner. Pass the
   unmodified stream to `--native`. Do not append, splice or substitute logs.
   Without desktop authority, report missing native evidence.
4. Evaluate all three checks against the same source, binaries and inputs.
   Inspect the whole-case, coverage and foundation reports separately.
   Require the expected exit status and the exact expected differences.
   Run the upstream schema check separately.
5. Review visible content, focus, keyboard edits, scaling, high contrast,
   accessible names and media cleanup with synthetic fixtures. Keep
   screenshots and automation observations with the source identity.
   They supplement rather than replace the receipts.

## Adopt a new upstream commit

A proposal is a comparison, not an approval. Keep the accepted checkout,
locks and evidence intact until the replacement passes review.

### Compare without changing the pin

Run from the renderer directory. Set `$upstream` to a trusted read-only
checkout containing both revisions. Set `$sha` to the full lowercase
candidate commit ID. Use a new PowerShell session and fresh output paths.

```powershell
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$b = 'Tests/Conformance/baseline.py'
$out = (New-Item -ItemType Directory -Path (Join-Path $env:TEMP ([guid]::NewGuid().ToString()))).FullName
python -B -X utf8 $b propose $upstream $sha "$out/draft.json"
$PSNativeCommandUseErrorActionPreference = $false
try {
    python -B -X utf8 $b compare "$out/draft.json"
    $comparison = $LASTEXITCODE
} finally {
    $PSNativeCommandUseErrorActionPreference = $true
}
if ($comparison -notin 0, 1) { throw 'Comparison failed' }
```

Exit 1 can signal drift. Inspect the actual report before proceeding.
Stop on a tool error or an unresolved operation. Review additions and
removals together, but never transfer credit by name similarity. Inspect
changed payloads, schema, catalog, runners, dependencies, exclusions and
safety assertions. Carried-forward test identities are not new results.

### Review and apply in isolation

Use the [pin review runbook](../../src/Tests/Conformance/acceptance.md#propose-a-pin-without-approving-it)
for the machine-readable comparison and exact commands.

1. Implement support for new operations or drivers before importing them.
   Run `review-files` to produce proposed rows and digests. Stop if it
   refuses the draft. Map every removed or changed supported case to a
   reviewed disposition.
2. For an authorized migration, change only the isolated export's upstream
   revision. Run `import_fixtures.py` with `--refresh` and a fresh corpus.
   Review generated resources, licensing notices, smoke fixtures and blob
   provenance. Apply reviewed case rows, digests and projection sizes.
3. Keep the old test identities for the first rebuild. Treat the first
   changed-identity result as diagnostic. The report must reject unapproved
   drift. From the accepted tree, propose again with the export's
   `--offline-trx` and `--expanded-trx`. Review each identity and count,
   then regenerate review files. Map each changed test to its real input.
4. Review Windows fixture, handler, safety policy and offline changes
   separately. Apply only approved rows and hashes. Never copy the draft
   over a lock or bless everything emitted by test discovery.
5. Freeze the reviewed export. Repeat the complete baseline and package
   checks. Compare coverage and outcomes with the old evidence. Present
   the source, fixtures, both locks and results for approval as one change.

If the candidate fails, keep the prior pin. To roll back an adopted update,
restore the previous matching code, generated resources, policies and locks
together and reproduce that baseline. Changing only the revision string
leaves an inconsistent test contract.

## Package rehearsal

Export the complete renderer directory outside the checkout. Include SDK
and build settings (including `Directory.Build.rsp`), fixtures, resources and notices. Exclude Git metadata,
build outputs, caches and evidence. Compare file names and hashes before
building. Set `$revision` to the clean source revision or the base revision
plus the export digest. From the export, run:

```powershell
./Rehearse.ps1 -Revision $revision
```

Inspect the library and symbol packages and verify that the fresh consumer
builds from the local package, not a project reference. Packing alone is
insufficient. Rehearsal does not publish or launch the sample. On an
authorized isolated desktop, repeat the [sample checks](getting-started.md#prepare-the-project)
against that consumer. Record any missing runtime proof explicitly.
