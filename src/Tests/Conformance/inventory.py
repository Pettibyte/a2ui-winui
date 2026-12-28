"""Verify corpus files before discovery. inventory(root) returns suites and output schema."""
import hashlib
import json
import re

from acceptance import HERE, check_partition, digest, load, match, read
from coverage_plan import classify
from import_fixtures import discover, encode, projections, tagged, yaml


def inventory(root):
    lock, catalog, inventories = load()
    files = {}
    for name, expected in lock['sha256'].items():
        data = (root / name).read_bytes()
        if hashlib.sha256(data).hexdigest() != expected:
            raise ValueError(f'Changed input: {name}')
        files[name] = data
    paths = sorted(p.relative_to(root).as_posix() for folder in ('catalogs', 'conformance', 'specification')
                   for p in (root / folder).rglob('*') if p.is_file())
    unexpected = set(paths) - files.keys()
    if unexpected:
        raise ValueError(f'Unexpected corpus files: {sorted(unexpected)}')
    examples = [p for p in files if p.startswith('catalogs/basic/v1/examples/') and p.endswith('.json')]
    match('gallery size', len(examples), lock['examples'])
    basic = json.loads(files['catalogs/basic/v1/catalog.json'])
    for section in ('components', 'functions'):
        match(section, sorted(basic[section]), sorted(catalog[section]))
    suites = discover(files)
    plan = [classify(p, c) for p, cases in suites.items() for c in cases]
    check_partition(plan, inventories['cases'])
    payloads = {(p, c['name']): digest(tagged(c)) for p, cases in suites.items() for c in cases}
    for row in inventories['cases']:
        key = row['suite'], row['case']
        match(f'{key} payload', payloads[key], row['payload'])
    verify_projections(root, suites)
    schema = output_schema(files)
    return suites, schema


def projection_sizes(inputs):
    names = ('bindings', 'expressions', 'format', 'regex', 'shared_views', 'topology', 'urlSecurity')
    checks = sum(r['suite'] in ('core/expressions.yaml', 'core/validation_result.yaml') for r in inputs['shared_calls'])
    return dict(shared_checks=checks, **{name: len(inputs[name]) for name in names})


def verify_projections(root, suites):
    inputs = projections(suites)
    match('runner projections', projection_sizes(inputs), read(HERE / 'acceptance.lock.json')['projections'])
    for name, value in inputs.items():
        path = root / (name + '.json')
        if path.read_bytes() != encode(value).encode():
            raise ValueError(f'Stale or malformed projection: {path}')
    return inputs


def output_schema(files):
    # No WinUI harness is registered. Never borrow another SDK’s exceptions.
    if 'winui-local' in yaml.safe_load(files['conformance/allowed_skips.yaml']):
        raise ValueError('Review upstream skip policy before adopting it')
    schema = json.loads(files['conformance/executed_case_manifest.schema.json'])
    if set(schema['properties']['status']['enum']) != {'passed', 'failed', 'skipped', 'xfailed'}:
        raise ValueError('Unknown manifest status contract')
    return schema


def validate_row(row, schema):
    # The hash-locked schema uses only object keys, string constraints and
    # one conditional required field. No external schema resolver is needed.
    props = schema['properties']
    required = set(schema['required'])
    if row.get('status') in schema['if']['properties']['status']['enum']:
        required.update(schema['then']['required'])
    if not required <= row.keys() or (not schema['additionalProperties'] and row.keys() - props.keys()):
        raise ValueError(f'Invalid manifest fields: {row}')
    for key, value in row.items():
        rule = props[key]
        if (not isinstance(value, str) or len(value) < rule.get('minLength', 0)
                or ('enum' in rule and value not in rule['enum'])
                or ('pattern' in rule and not re.search(rule['pattern'], value))):
            raise ValueError(f'Invalid manifest value: {key}')

