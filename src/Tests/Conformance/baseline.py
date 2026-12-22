"""Inspect, never approve. Example: python -B baseline.py verify CORPUS."""
import argparse
from collections import Counter
import hashlib
import json
from pathlib import Path
import re
import xml.etree.ElementTree as ET

from acceptance import HERE, canonical, digest, indexed, inventory_digest, load, match, read
from coverage_plan import classify
from evidence import card_inputs, card_result, source_digest
from import_fixtures import discover, projections, read_blobs, tagged
from inventory import inventory, projection_sizes
from receipts import contract_results, expect


def offline(trx):
    hashes = {}
    inputs = card_inputs()
    tests = list(contract_results(trx, 'offline'))
    for test, owner, row in tests:
        name = test.get('testName')
        expect(name, test.get('outcome'), 'Passed')
        if row and row['type'] == 'cardInput':
            card_result(owner, name, row, str(trx), inputs)
        elif row and row['type'] in ('renderer', 'contractSource'):
            value = row['sha256']
            expect(owner, name, f'{owner}(first: "{value[:32]}", last: "{value[32:]}")')
            expect(owner, hashes.get(row['type']), None)
            hashes[row['type']] = value
    expect('remaining offline card inputs', inputs, {})
    expect('production source', hashes.get('contractSource'), source_digest())
    expect('hash theories', sorted(hashes), ['contractSource', 'renderer'])
    print(f'Offline: {len(tests)} passed including production guards. Renderer {hashes["renderer"]}')


def approved():
    upstream, catalog, inventories = load()
    return dict(version=1, revision=upstream['revision'], sources=upstream['sha256'],
                projections=read(HERE / 'acceptance.lock.json')['projections'],
                catalog=catalog, issues=[], **inventories)


def observed_tests(trx, issues):
    # Diagnostic only. Do not use this projection for pass credit or approval.
    rows = ET.parse(trx).findall('./{*}Results/{*}UnitTestResult')
    pairs = Counter()
    for test in rows:
        name = test.attrib['testName']
        if test.get('outcome') != 'Passed':
            issues.append(f"Nonpassing test: {name} ({test.get('outcome')})")
        if not name.startswith(('IntegratedTests.Production(', 'CorpusTests.LoadedRenderer(')):
            pairs[test.attrib['testId'], name] += 1
    for owner in ('IntegratedTests.Production(', 'CorpusTests.LoadedRenderer('):
        if sum(t.attrib['testName'].startswith(owner) for t in rows) != 1:
            issues.append(f'Missing or repeated identity: {owner}')
    return [dict(id=i, name=n, count=k) for (i, n), k in sorted(pairs.items())]


def propose(repo, revision, output, offline_trx=None, expanded_trx=None):
    if not re.fullmatch('[0-9a-f]{40}', revision):
        raise ValueError('Use a full lowercase Git commit ID')
    if any(output.resolve().is_relative_to(root.resolve()) for root in (repo, HERE.parents[1])):
        raise ValueError('Write the proposal outside both source trees')
    files = read_blobs(repo, revision)
    issues = []
    suites = discover(files, issues=issues)
    cases = []
    for suite, items in sorted(suites.items()):
        for item in sorted(items, key=lambda c: c['name']):
            try:
                policy = classify(suite, item)
            except (ValueError, KeyError, TypeError) as error:
                policy = dict(suite=suite, case=item['name'], behavior=item['action'])
                issues.append(f"Unclassified {suite}:{item['name']}: {error}")
            cases.append(dict(policy, payload=digest(tagged(item))))
    basic = json.loads(files['catalogs/basic/v1/catalog.json'])
    candidate = approved()
    if not issues:
        try:
            candidate['projections'] = projection_sizes(projections(suites))
        except (KeyError, TypeError, ValueError) as error:
            issues.append(f'Unsupported projection: {error}')
    if issues:
        candidate['projections'] = {}
    for section in ('components', 'functions'):
        registered = candidate['catalog'][section]
        candidate['catalog'][section] = {n: registered.get(n, 'UNREVIEWED') for n in basic[section]}
    offline_rows = candidate['offline']
    if offline_trx:
        candidate['offline'] = observed_tests(offline_trx, issues)
    if expanded_trx:
        # Subtract only independently reviewed offline occurrences, not a possibly incomplete observed run.
        remaining = {(r['id'], r['name']): r for r in observed_tests(expanded_trx, issues)}
        for row in offline_rows:
            key = row['id'], row['name']
            observed = remaining.pop(key, {}).get('count', 0)
            if observed != row['count']:
                issues.append(f"Expanded run: {key} expected {row['count']}, observed {observed}")
        candidate['expanded'] = list(remaining.values())
        if not any(name == 'CorpusTests.PinnedInputsMatchCommittedChecksumsAndCaseCounts' for _, name in remaining):
            issues.append('Missing expanded corpus guard')
    candidate.update(revision=revision, cases=cases, issues=sorted(issues),
                     sources={p: hashlib.sha256(data).hexdigest() for p, data in files.items()})
    with output.open('x', encoding='utf-8', newline='\n') as stream:
        stream.write(canonical(candidate) + '\n')
    return candidate


def changes(before, after):
    match('proposal fields', sorted(after), sorted(before))
    match('proposal version', after['version'], before['version'])
    result = []

    def compare(section, left, right):
        for key in sorted(left.keys() | right.keys()):
            if key in left and key in right and canonical(left[key]) == canonical(right[key]):
                continue
            old, new = left.get(key), right.get(key)
            change = 'added' if key not in left else 'removed' if key not in right else 'changed'
            fields = []
            if isinstance(old, dict) and isinstance(new, dict):
                fields = sorted(k for k in old.keys() | new.keys() if old.get(k) != new.get(k))
            result.append(dict(section=section, identity=key, change=change, fields=fields, before=old, after=new))

    compare('revision', {'pin': before['revision']}, {'pin': after['revision']})
    if after['projections']:
        compare('projections', before['projections'], after['projections'])
    compare('sources', before['sources'], after['sources'])
    match('catalog fields', sorted(after['catalog']), sorted(before['catalog']))
    for section in before['catalog']:
        compare(section, *[dict(Counter(v)) if isinstance(v, list) else v
                           for v in (before['catalog'][section], after['catalog'][section])])
    compare('suites', *[dict(Counter(r['suite'] for r in doc['cases'])) for doc in (before, after)])
    for section in ('cases', 'offline', 'expanded'):
        keys = ('suite', 'case') if section == 'cases' else ('id', 'name')
        compare(section, indexed(before[section], keys), indexed(after[section], keys))
    return dict(changes=result, issues=after['issues'])


def review_files(candidate, output):
    """Export review material only. Never emit an acceptance lock or replace Windows tests."""
    changes(approved(), candidate)
    if candidate['issues'] or not candidate['projections']:
        raise ValueError('Resolve validation issues before exporting review material')
    if output.resolve().is_relative_to(HERE.parents[1]):
        raise ValueError('Review directory must be outside the renderer')
    output.mkdir(exist_ok=False)
    hashes = {'projections': candidate['projections']}
    for name in ('cases', 'expanded'):
        rows = candidate[name]
        keys = ('suite', 'case') if name == 'cases' else ('id', 'name')
        hashes[name] = inventory_digest(rows, keys)
        order = keys if name == 'cases' else ('name', 'id')
        with (output / (name + '.proposed.jsonl')).open('x', encoding='utf-8', newline='\n') as stream:
            for row in sorted(rows, key=lambda r: tuple(r[k] for k in order)):
                stream.write(canonical(row) + '\n')
    upstream = read(HERE / 'upstream.lock.json')
    upstream.update(revision=candidate['revision'], sha256=candidate['sources'],
                    suites=dict(Counter(r['suite'] for r in candidate['cases'])),
                    examples=sum(p.startswith('catalogs/basic/v1/examples/') and p.endswith('.json')
                                 for p in candidate['sources']))
    hashes['provenance'] = digest(upstream)
    print(canonical(hashes))


def summary(diff):
    counts = Counter((r['section'], r['change']) for r in diff['changes'])
    for (section, change), count in sorted(counts.items()):
        print(f'{section} {change}: {count}')
        examples = [r for r in diff['changes'] if (r['section'], r['change']) == (section, change)]
        for r in examples[:3]:
            print(' ', r['identity'], ', '.join(r['fields']) or (f"{r['before']} -> {r['after']}" if section == 'revision' else ''))
    for issue, count in sorted(Counter(i.split(' in (')[0] if i.startswith('Unknown') else i.split(':')[0]
                                       for i in diff['issues']).items()):
        print(f'Needs validation support: {issue} ({count})')
    print('Review required. No approval written.' if any(diff.values()) else 'No inventory drift.')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest='command', required=True)
    commands.add_parser('verify').add_argument('corpus', type=Path)
    commands.add_parser('offline').add_argument('trx', type=Path)
    draft = commands.add_parser('propose')
    draft.add_argument('repo', type=Path)
    draft.add_argument('revision')
    draft.add_argument('output', type=Path)
    draft.add_argument('--offline-trx', type=Path)
    draft.add_argument('--expanded-trx', type=Path)
    diff = commands.add_parser('compare')
    diff.add_argument('candidate', type=Path)
    diff.add_argument('--json', action='store_true')
    review = commands.add_parser('review-files')
    review.add_argument('candidate', type=Path)
    review.add_argument('output', type=Path)
    args = parser.parse_args()
    if args.command == 'verify':
        suites, _ = inventory(args.corpus)
        print(f"Verified {sum(map(len, suites.values()))} cases in {len(suites)} suites at {load()[0]['revision']}")
    elif args.command == 'review-files':
        review_files(read(args.candidate), args.output)
    elif args.command == 'offline':
        offline(args.trx)
    elif args.command == 'propose':
        summary(changes(approved(), propose(args.repo, args.revision, args.output, args.offline_trx, args.expanded_trx)))
    else:
        result = changes(approved(), read(args.candidate))
        if args.json:
            print(canonical(result))
        else:
            summary(result)
        if any(result.values()):
            raise SystemExit(1)


if __name__ == '__main__':
    try:
        main()
    except (OSError, ValueError, KeyError, TypeError, ET.ParseError) as error:
        raise SystemExit(f'Acceptance error: {error}')
