# Conformance: regex

## Introduction

Upstream commit `8358f35eaf58c42e03d6a9e481e5b477f3b68ecc` aligns Swift's `RegexSubset` safety checks with the hardened v1.0 `regex` dialect. The v1.0 contract already requires rejection of nested lookahead, ambiguous or excessive repetition, bounded alternation blowups, and chained-backtracking patterns before matching. Before this change, WinUI parsed a smaller safety subset and had runtime work limiting but not the required static analysis, so an agent-supplied pattern could be accepted when another renderer rejected it. This change is necessary for cross-renderer validation behavior and for bounded client-side work.

Web implements the portable parser and static analyzer in `typescript/core/web_core/src/common/regex_subset.ts`, then `validateRegex` compiles the validated pattern with Unicode mode and applies the 4,096-code-point value limit. Swift has the corresponding hardened AST, rejection tokens, and work estimator at `swift/core/Sources/BasicCatalog/Functions/RegexSubset.swift`; commit `8358f35e` specifically adds nested-lookahead, nullable-repeat, zero-width-repeat, bounded-alternation, adjacent-overlap, and worst-case-work checks. Flutter/Dart still has the older `dart/a2ui_core/lib/src/primitives/regex_subset.dart` guard and explicitly accepts some patterns that the v1.0 specification rejects, so it is not a safe conformance authority for this change.

WinUI converges on the v1.0 specification and the Web/Swift analyzer rather than copy Flutter's legacy behavior. `src/Expressions/RegexSubset.cs` now contains the complete portable AST, scanner, Unicode-scalar range algebra, and static safety pass. `src/Expressions/RestrictedRegex.cs` retains its internal, platform-independent matching API and expression-error tokens and evaluates the validated AST with a bounded position-set matcher. No wire message or public host API changes are needed. The existing `regex` function contract remains `{"valid": boolean}` for a completed check and `EXPRESSION_ERROR` with the existing rejection token for an invalid or unsafe pattern. WinUI does not forward an untrusted pattern to a platform backtracking regex engine.

## Contract and design

- Parse patterns as Unicode code points, with a 256-code-point pattern limit. Reject lone surrogates, unsupported escapes, malformed classes, invalid quantifiers, and nested lookahead with `UNSUPPORTED_SYNTAX` (or the existing more specific token where the current contract requires it).
- Preserve search semantics, ASCII-only `\d`, `\w`, and `\b`, ECMAScript whitespace and dot behavior, anchors, groups, alternation, lookahead, and lazy/bounded quantifiers. A value over 4,096 code points returns `valid: false` without an error; null and undefined values follow the existing expression coercion contract. Valid surrogate pairs are combined, while lone UTF-16 surrogates remain individual input code units and class-level surrogate behavior follows Web; lone surrogates in patterns remain rejected.
- Apply the v1.0 static rules in order: pattern length, nested lookahead, unsafe repetition, overlapping alternation, adjacent overlap, and worst-case work/bounded-choice budgets. Use saturating arithmetic so hostile bounds cannot overflow the analyzer.
- Keep matching occurrence-independent and allocation-bounded. The matcher evaluates sets of reachable code-point positions, never captures, executes code, or invokes .NET's backtracking engine. The runtime work counter remains a backstop, not a replacement for static rejection.
- Preserve the existing error mapping in `Expressions/Evaluation.cs`: parser and safety `FormatException` messages become the v1.0 `ExpressionError` category and the rejection token message. No server-side SDK feature is introduced.

## Concrete implementation plan

1. Add `src/Expressions/RegexSubset.cs`: `RegexNode` at lines 11-36, `ParseAndCheck` at line 453, `WorkEstimate`/`AnalyzeWork` at line 812, and `CheckSafety` at line 1164. Include `CodePointRange`, range helpers, and class-level `MatchSurrogates` metadata, including original range membership for ranges spanning the surrogate block. Reduce `src/Expressions/RestrictedRegex.cs` to `Matches` and input conversion at lines 9-36 and the bounded matcher at lines 46-136. The original partial parser in `RestrictedRegex.cs` is removed; `Expressions/Evaluation.cs` needs no change.
2. Add `src/Tests/Contract.Tests/RegexSafetyTests.cs`: grammar at lines 15-45, repetition at lines 48-73, alternation at lines 76-95, work/backtracking at lines 98-144, additional unanchored-repeat and surrogate-range cases at lines 147-177, and Unicode/matching boundaries at lines 179-220. Cover nested lookahead; `(a?){1000}a{1000}`; `(a{1,2})+`; zero-width repeat 16 versus 17; bounded alternation budgets; large bounded/unbounded adjacent overlaps; unanchored and lookahead work cases; grammar errors; and Unicode/matching boundaries. Keep the existing `EvaluationTests.cs` regex recovery tests unchanged.
3. Keep the pinned corpus driver `src/Tests/Contract.Tests/CorpusTests.cs` (regex cases around lines 169-190) unchanged unless the reviewed import actually changes its inputs. The candidate proposal reports no case or projection drift; its `regex` projection remains 29 cases.
4. Update `src/Tests/Conformance/upstream.lock.json:3` to `8358f35eaf58c42e03d6a9e481e5b477f3b68ecc` and `src/Tests/Conformance/acceptance.lock.json:14-19` provenance/offline/expanded fields to the reviewed values. Keep upstream case, catalog, fixture, expanded-only, and projection inventories unchanged. Add exactly the reviewed `RegexSafetyTests` identities to `offline.jsonl` and update the offline digest at `acceptance.lock.json:18`; do not duplicate them in `expanded.jsonl`.
5. Update `docs/v1.0/conformance.md`, `docs/v1.0/conformance-status.md`, and the historical comparison note in `src/Tests/Conformance/acceptance.md` as applicable. Record actual verification results, not proposal counts as executed results. `docs/v1.0/conformance-gaps.md` needs no new divergence because WinUI can implement the specified behavior.

## Checklist

### Design and review

- [x] Identify `8358f35e` as the first client-side v1.0 conformance change after `061a5719`; exclude server-side SDK work.
- [x] Compare Web, Swift, and Flutter implementations and select the v1.0 specification as authority.
- [x] Run the isolated pin proposal and review: only the revision changes; compare exits 1 for that expected drift; no inventory issues.
- [x] Confirm the final implementation preserves the existing public and wire contracts.

### Implementation and tests

- [x] Port the complete parser and static safety analysis to `RegexSubset.cs`.
- [x] Adapt the bounded position-set matcher and preserve Unicode/search/lookahead semantics.
- [x] Add focused accepted/rejected and boundary tests.
- [x] Run the contract test suite and investigate every failure.
- [x] Run the pinned corpus verification and expanded tests when the required corpus is available.
- [x] Run the WinUI/native checks that are available on this Windows machine and record any unavailable evidence explicitly.

### Pin and documentation

- [x] Apply the reviewed pin/provenance update and the reviewed offline-only test identities without changing case, expanded-only, or projection inventories.
- [x] Update conformance status and procedure documentation with the new pin and actual results.
- [x] Update this design document with final file references, verification evidence, and the fresh reviewer outcome.
- [x] Commit the additional matcher fixes only in `conformance-regex` using a conventional commit with a markdown list of key changes.

## Verification notes

The final frozen evidence is in `C:/workspaces/a2ui-regex-final4.uWXkOm`:

- Offline: 821 passed. Expanded: 1,371 passed. Corpus verification: 1,026 cases in 40 suites.
- Integrated native: 777 passed, zero failed, zero skipped, one intentional `version-isolation` difference, and 248 not applicable. Integrated gaps were `[]` and missing Phase 1B receipts were `{}`.
- Foundation: 634 whole cases, 114 shared observations, and 43 rendered examples. The strict diagnostic exited 1 only for `version-isolation`.
- Report, baseline, mode/rejection, Direct JSON/Express transcript, full solution build, and package content checks passed.
- The two unique dynamic-hash TRX identities, present in both `offline.trx` and `expanded.trx`, are intentionally excluded from the JSONL count sums: `IntegratedTests.Production` and `CorpusTests.LoadedRenderer`. Their first/last fragments concatenate exactly to the `production` and `completed` SHA-256 inventory values in `native.jsonl`; they are aggregate identities, not additional contract rows. The eight local regex safety test identities are offline-only.
- Ill-formed UTF-16 input is handled explicitly: valid pairs are combined, lone surrogates remain individual code units, and `MatchSurrogates` preserves Web-compatible dot/class behavior. Tests distinguish a lone surrogate from literal U+FFFD and cover ranges spanning the surrogate block.
- The root matcher may stop at the first Boolean match without computing further repeat endpoints. Surrogate membership is captured from the original class range before normalization, and negation is applied exactly once.

A first fresh reviewer reached its turn limit and did not approve or edit the document. Its count and UTF-16 questions are resolved by the checks and implementation above.

The additional matcher fixes received the fresh bounded review recorded below.

Second bounded final review: APPROVED within the permitted references. The implementation diff follows the v1.0/Web/Swift analyzer and bounded matcher, Flutter's older guard is a warranted divergence, and the frozen evidence supports the recorded counts and UTF-16 behavior. The documented upstream pin matches `8358f35e`; the dynamic identity hashes match `native.jsonl`. No blockers were found in the permitted review. Lock-file contents were outside that reviewer's references, so the implementing session independently verified `acceptance.load()`, disjoint inventories, a no-drift final proposal, and package contents directly.

Fresh bounded review of the additional matcher fixes: APPROVED within the permitted references. The unanchored `(a|b|c|d|e|f)+` test uses exactly 4,096 `a` code points and relies on root-only nonempty-result short-circuiting; repeat bodies remain full-set, preserving Boolean search endpoint semantics. The positive and negated `[\uD7FF-\uE000]` cases retain original range membership with one negation, yielding true and false respectively for lone U+D800. The specification's frozen evidence notes record offline 821 passed and expanded 1,371 passed; `expanded.trx` explicitly shows the negative range case Passed, and `strict.log` records 777 passed/0 failed. No blockers were found; this review did not rerun the suite.
