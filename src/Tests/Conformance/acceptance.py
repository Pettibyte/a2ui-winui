"""Read-only acceptance v1. load() checks reviewed identities; no runner can write them."""
from collections import Counter
import hashlib
import json
from pathlib import Path, PurePosixPath
import re
from uuid import UUID

from coverage_plan import CONTROLS, PURE
from obligations import DIFFERENCES

HERE = Path(__file__).resolve().parent


def unique(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise ValueError(f'duplicate field {key!r}')
        result[key] = value
    return result


def read(path):
    return json.loads(path.read_text(encoding='utf-8'), object_pairs_hook=unique)


def canonical(value):
    return json.dumps(value, ensure_ascii=False, sort_keys=True, allow_nan=False, separators=(',', ':'))


def digest(value):
    return hashlib.sha256(canonical(value).encode()).hexdigest()


def match(field, actual, expected):
    if canonical(actual) != canonical(expected):
        raise ValueError(f'{field}: expected {expected!r}, observed {actual!r}')


def indexed(rows, keys):
    result = {}
    for row in rows:
        key = tuple(row[k] for k in keys)
        if not all(isinstance(s, str) and s.strip() for s in key) or key in result:
            raise ValueError(f'Empty or duplicate {keys}: {key}')
        result[key] = row
    return result


def inventory_digest(rows, keys):
    items = indexed(rows, keys)
    return digest([items[k] for k in sorted(items)])


def check_path(name):
    path = PurePosixPath(name)
    if not path.parts or path.is_absolute() or '..' in path.parts or str(path) != name or ':' in name or '\\' in name:
        raise ValueError(f'Invalid relative path: {name}')


def is_card(name):
    return name.partition('.')[0] in {n + 'Tests' for n in PURE}


def check_fixtures(root, expected):
    fixtures = read(root / 'windows-fixtures.json')
    match('Windows fixture inventory', digest(fixtures), expected)
    for name, sha in fixtures.items():
        check_path(name)
        data = (root.parent / name).read_bytes()
        if name.endswith(('.json', '.jsonl')):
            data = data.replace(b'\r\n', b'\n')
        match(name, hashlib.sha256(data).hexdigest(), sha)


def check_catalog(catalog):
    match('catalog fields', sorted(catalog), ['components', 'functions', 'legacy'])
    for key, expected in [('components', CONTROLS | {'Text'}),
                          ('functions', PURE | {'formatString', 'regex', 'openUrl'})]:
        match(key, sorted(catalog[key].keys()), sorted(expected))
        if not all(isinstance(v, str) and v.strip() for v in catalog[key].values()):
            raise ValueError(f'Invalid {key} implementation')
    match('legacy', sorted(catalog['legacy']), sorted(CONTROLS - {'ChoicePicker'} | {'Text', 'MultipleChoice'}))


def check_cases(cases, upstream):
    match('suite inventory', dict(Counter(r['suite'] for r in cases)), upstream['suites'])
    safety = {}
    for row in cases:
        fields = 'suite case behavior protocol phase fullPhase runner requires difference shared payload'.split()
        if row['suite'] == 'core/node_resolution.yaml':
            fields.extend(('catalog', 'fixture'))
        match(row['case'], sorted(row), sorted(fields))
        check_path(row['suite'])
        if not re.fullmatch('[a-f0-9]{64}', row['payload']):
            raise ValueError(f"Invalid payload hash: {row['case']}")
        for key in ('shared', 'requires'):
            values = row[key]
            if not isinstance(values, list) or len(values) != len(set(values)):
                raise ValueError(f"Invalid {key}: {row['case']}")
        if row['difference'] is not None:
            safety[row['suite'], row['case']] = row['difference']
            if row['difference'] not in row['shared'] or row['fullPhase'] is not None:
                raise ValueError(f"Missing safety requirement: {row['case']}")
    if safety != DIFFERENCES:
        raise ValueError(f'Unreviewed differences: expected {DIFFERENCES}, observed {safety}')


def load(root=HERE):
    path = root / 'acceptance.lock.json'
    try:
        lock = read(path)
        match('version', lock['version'], 1)
        match('fields', sorted(lock), ['cards', 'cases', 'catalog', 'expanded', 'fixtures', 'offline', 'projections', 'provenance', 'version'])
        match('projection groups', sorted(lock['projections']),
              ['bindings', 'expressions', 'format', 'regex', 'shared_checks', 'shared_views', 'topology', 'urlSecurity'])
        if not all(type(n) is int and n > 0 for n in lock['projections'].values()):
            raise ValueError('Invalid projection sizes')
        upstream = read(root / 'upstream.lock.json')
        match('upstream.lock.json', digest(upstream), lock['provenance'])
        match('provenance fields', sorted(upstream), ['examples', 'revision', 'sha256', 'source', 'suites'])
        if not re.fullmatch('[a-f0-9]{40}', upstream['revision']):
            raise ValueError('Invalid upstream revision')
        for name, sha in upstream['sha256'].items():
            check_path(name)
            if not re.fullmatch('[a-f0-9]{64}', sha):
                raise ValueError(f'Invalid hash: {name}')
        catalog = read(root / 'catalog.json')
        match('catalog.json', digest(catalog), lock['catalog'])
        check_catalog(catalog)
        check_fixtures(root, lock['fixtures'])
        inventories = {}
        for name in ('cases', 'offline', 'expanded'):
            rows = [json.loads(line, object_pairs_hook=unique)
                    for line in (root / (name + '.jsonl')).read_text(encoding='utf-8').splitlines()]
            keys = ('suite', 'case') if name == 'cases' else ('id', 'name')
            match(name + ' inventory', inventory_digest(rows, keys), lock[name])
            inventories[name] = rows
        check_cases(inventories['cases'], upstream)
        tests = inventories['offline'] + inventories['expanded']
        indexed(tests, ('id', 'name'))
        for row in tests:
            match('test fields', sorted(row), ['count', 'id', 'name'])
            if str(UUID(row['id'])) != row['id'] or type(row['count']) is not int or row['count'] < 1:
                raise ValueError(f'Invalid test identity or multiplicity: {row}')
        cards = [r for r in tests if is_card(r['name'])]
        match('Phase 2 card identities or multiplicities', inventory_digest(cards, ('id', 'name')), lock['cards'])
        return upstream, catalog, inventories
    except (OSError, ValueError, KeyError, TypeError, AttributeError) as error:
        raise ValueError(f'{path}: {error}') from error


def check_tests(names, mode):
    _, _, inventories = load()
    rows = inventories['offline'] + (inventories['expanded'] if mode == 'expanded' else [])
    expected = Counter({(r['id'], r['name']): r['count'] for r in rows})
    actual = Counter(names)
    if actual != expected:
        missing, extra = expected-actual, actual-expected
        raise ValueError(f'{mode} test identity multiset: missing {missing.total()} {missing.most_common(3)}, '
                         f'unexpected {extra.total()} {extra.most_common(3)}')


def check_partition(plan, accepted=None):
    if accepted is None:
        accepted = load()[2]['cases']
    expected = indexed(accepted, ('suite', 'case'))
    actual = indexed(plan, ('suite', 'case'))
    if actual.keys() != expected.keys():
        raise ValueError(f'Cases missing {expected.keys()-actual.keys()}, unexpected {actual.keys()-expected.keys()}')
    for key, row in actual.items():
        policy = {k: v for k, v in row.items() if k not in ('result', 'executedBy')}
        match(str(key), policy, {k: v for k, v in expected[key].items() if k != 'payload'})
