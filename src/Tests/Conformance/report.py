"""Build a local WinUI executed-case manifest from an imported corpus and real receipts.

Usage: python report.py CORPUS CORPUS.trx REPORT.jsonl [--native WINUI.jsonl]
Unsupported cases are gaps, not allowed skips. --require-complete is the strict upstream diagnostic.
"""
import argparse
import json
from pathlib import Path

from acceptance import HERE, check_partition
from accounting import account, foundation_report, integrated_gaps, rejected
from evidence import receipts, source_digest
from inventory import inventory


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for arg in ('corpus', 'trx', 'report'):
        parser.add_argument(arg, type=Path)
    parser.add_argument('--native', type=Path)
    parser.add_argument('--require-integrated', action='store_true')
    parser.add_argument('--require-complete', action='store_true')
    parser.add_argument('--require-phase-1b', action='store_true')
    args = parser.parse_args()
    if args.report.resolve().is_relative_to(HERE):
        parser.error('Write reports outside the conformance source directory')
    suites, schema = inventory(args.corpus)
    proof, gallery = {}, {}
    production, whole_cases = {}, {}
    actual, runner_failure = receipts(args, suites, proof=proof, gallery=gallery,
                                      production=production, whole=whole_cases)
    plan, categories, rows = account(suites, schema, actual)
    check_partition(plan)
    records, missing = foundation_report(plan, proof, suites, whole=whole_cases)
    gaps = integrated_gaps(plan, production, gallery, source_digest()) if args.require_integrated else []
    whole = [dict(suite=r['suite'], case=r['case'], runner=r['runner'], actual=r['result'])
             for r in plan if r['fullPhase'] == '1B']
    args.report.with_suffix('.foundation.json').write_text(
        json.dumps(dict(wholeCases=whole, assertions=records, gallery=gallery, gaps=missing), indent=2) + '\n', encoding='utf-8')
    args.report.with_suffix('.coverage.json').write_text(json.dumps(plan, indent=2) + '\n', encoding='utf-8')
    args.report.write_text('\n'.join(rows) + '\n', encoding='utf-8', newline='\n')
    print(json.dumps(categories))
    if args.require_integrated:
        print('Integrated gaps:', json.dumps(gaps))
    if args.require_phase_1b or args.require_complete or args.require_integrated:
        print('Missing Phase 1B receipts:', json.dumps(missing, sort_keys=True))
    if rejected(categories, runner_failure, gaps, missing, foundation=args.require_phase_1b,
                integrated=args.require_integrated, strict=args.require_complete):
        raise SystemExit(1)


if __name__ == '__main__':
    main()
