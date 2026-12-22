"""Map results to upstream rows and evaluate Windows gates without launching runners."""
from collections import Counter
import json

from coverage_plan import classify
from inventory import validate_row
from obligations import DIFFERENCES, lookup
from policy import probe_details


def account(suites, schema, actual):
    plan = []
    categories = Counter(dict.fromkeys(['passed', 'failed', 'skipped', 'unsupported', 'not applicable'], 0))
    rows = []
    for path, cases in suites.items():
        for case in cases:
            key = (path, case['name'])
            entry = classify(path, case)
            status = actual.get(key, 'not applicable' if entry['phase'] == 'not applicable' else 'unsupported')
            plan.append(dict(entry, result=status, executedBy=entry['runner'] if key in actual else None))
            categories[status] += 1
            row = {'harness': 'winui-local', 'suite': path, 'case': case['name'], 'status': status}
            if status in ('unsupported', 'not applicable', 'skipped'):
                row.update(status='skipped', reason={
                    'unsupported': ('unsupported: intentional difference: ' + entry['difference']
                                    if entry['difference'] else 'unsupported: no complete behavioral receipt'),
                    'not applicable': 'not applicable: protocol 0.9 family',
                    'skipped': 'skipped: test runner did not execute this case',
                }[status])
            validate_row(row, schema)
            rows.append(json.dumps(row))
    return plan, categories, rows


def rejected(categories, runner_failure, gaps, missing, *, foundation, integrated, strict):
    return bool(runner_failure or categories['failed'] or categories['skipped'] or gaps
                or ((foundation or integrated) and missing) or (strict and categories['unsupported']))


def integrated_gaps(plan, production, gallery, digest):
    gaps = ['Missing or stale production ' + runner for runner in ('contract', 'mounted')
            if production.get(runner) != digest]
    for row in plan:
        if row['fullPhase']:
            ok = row['result'] == 'passed' and row['executedBy'] == row['runner']
        else:
            ok = row['executedBy'] is None and row['result'] == (
                'unsupported' if row['difference'] else 'not applicable')
        if not ok:
            gaps.append(row['suite'] + ':' + row['case'])
    gaps.extend(file for file, stages in gallery.items() if stages != dict(
        parse='passed', schema='passed', state='created', errors=[], mounted=True, rendering='passed'))
    return gaps


def foundation_report(plan, proof, suites, *, whole=()):
    inputs = {(suite, case['name']): case for suite, cases in suites.items() for case in cases}
    if len(plan) != len(inputs) or {(row['suite'], row['case']) for row in plan} != inputs.keys():
        raise ValueError('Incomplete or duplicate foundation inventory')
    obligations = {(r['suite'], r['case'], check) for r in plan for check in r['shared']}
    if proof.keys() - obligations:
        raise ValueError('Unexpected shared evidence')
    records, gaps = [], Counter()
    for row in plan:
        key = row['suite'], row['case']
        if row['difference'] != DIFFERENCES.get(key):
            raise ValueError(f'Unreviewed difference: {key}')
        if row['shared'] and (row['phase'] != '1B' or row['fullPhase'] == '1B'):
            raise ValueError(f'Invalid shared deadline: {key}')
        if row['shared'] != lookup(key[0], inputs[key]):
            raise ValueError(f'Changed shared obligations: {key}')
        if row['phase'] != '1B':
            continue
        if row['fullPhase'] == '1B':
            if row['result'] != 'passed':
                gaps[key[0]] += 1
            continue
        if not row['shared'] or (row['result'] != 'unsupported' and key not in whole):
            raise ValueError(f'Unmapped assertion or premature whole-case credit: {key}')
        for check in row['shared']:
            test, expected, substitutes = probe_details(row, check)
            runner, status = proof.get((*key, check), (None, 'missing'))
            if runner is not None and runner != row['runner']:
                raise ValueError(f'Wrong shared runner: {key}')
            if test is None and status != 'missing':
                raise ValueError(f'No test registered for {key}: {check}')
            if status != 'passed':
                gaps[key[0]] += 1
            records.append(dict(suite=key[0], case=key[1], assertion=check, test=test,
                                runner=row['runner'], executedBy=runner,
                                input={'media-policy': 'Synthetic remote URLs and inline PNG',
                                       'local-activation': 'Mounted Probe: openUrl with and without activation'
                                       }.get(check, '/'.join(key)),
                                expected=expected, actual=status,
                                substitutes=row['requires'] if substitutes is None else substitutes))
    return records, gaps
