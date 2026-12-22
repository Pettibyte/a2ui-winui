"""Bind contract and mounted evidence to exact inputs. receipts(args, suites) joins both lanes."""
import base64
import hashlib
import json

from acceptance import HERE, is_card, load
from coverage_plan import classify
from import_fixtures import encode, foundation
from inventory import verify_projections
from native import native_receipts, verify_agent, verify_conversations
from obligations import lookup
from policy import CONTRACT_CHECKS, NATIVE_PROBES, VIEW_EXPECTATIONS
from receipts import contract_results, expect


def source_digest():
    root = HERE.parents[1]
    files = sorted(p.relative_to(root).as_posix() for p in root.rglob('*')
                   if p.is_file() and not set(p.relative_to(root).parts) & {'bin', 'obj', '__pycache__', '.git'})
    manifest = ''.join(hashlib.sha256((root / p).read_bytes()).hexdigest() + '  ' + p + '\n' for p in files)
    return hashlib.sha256(manifest.encode()).hexdigest()


def card_inputs():
    # Email arguments collapse to one display name. Numeric rows retain a truncated ID.
    expected = {}
    for card, file in [('email', 'addresses.json'), ('numeric', 'cases.json')]:
        raw = (HERE.parent / 'Contract.Tests' / 'Fixtures' / card / file).read_bytes()
        digest = hashlib.sha256(raw).hexdigest()
        for index, row in enumerate(json.loads(raw)):
            expected[card, digest, index] = row['id'] if card == 'numeric' else None
    return expected


def fingerprint_for(row):
    # Match JsonElement.GetRawText() within the importer's indented array.
    raw = encode([row]).strip()[1:-1].strip().encode()
    return base64.b64encode(hashlib.sha256(raw).digest()).decode()


def shared_probes(inputs):
    calls, views = inputs['shared_calls'], inputs['shared_views']
    call_hash = hashlib.sha256(encode(calls).encode()).hexdigest()
    view_hash = hashlib.sha256(encode(views).encode()).hexdigest()
    contract_calls = {}
    probes = dict(NATIVE_PROBES)
    for row in views:
        suite, case = row['suite'], row['case']
        for check in lookup(suite, case):
            if check in VIEW_EXPECTATIONS:
                probes['shared', case['name'], check, view_hash] = (suite, case['name'], check)
    for row in calls:
        suite, case = row['suite'], row['case']
        checks = lookup(suite, case)
        if suite in ('core/functions.yaml', 'core/multi_catalog.yaml'):
            suffix = case['name'][-50:]
            if suffix in contract_calls:
                raise ValueError('Ambiguous shared call suffix')
            contract_calls[suffix] = [(suite, case['name'], check) for check in checks]
        else:
            for check in checks:
                probes['shared', case['name'], check, call_hash] = (suite, case['name'], check)
    return contract_calls, probes


def indexed_cases(inputs):
    def keys(lane):
        return [(r['suite'], r['case']['name']) for r in inputs[lane]]

    return {
        'CatalogTests.Schema': keys('contracts'),
        'CorpusTests.Topology': keys('topology'),
        'CorpusTests.ExpressionSyntax': [('core/expressions.yaml', t['name']) for t in inputs['expressions']],
        'CorpusTests.RegexDialect': [('core/functions.yaml', t['name']) for t in inputs['regex']],
        'CorpusTests.FormatString': [('core/functions.yaml', t['name']) for t in inputs['format']],
    }


def indexed_result(owner, name, row, where, indexed, bindings, partial, proof, outcome, add):
    kind = row['type']
    ordinal = row['ordinal']
    cases = indexed.get(owner, bindings)
    if ordinal >= len(cases):
        raise ValueError(f'{where}: ordinal {ordinal} outside 0..{len(cases)-1}')
    case = cases[ordinal]['name'] if kind == 'binding' else cases[ordinal][1]
    expect(where + ' name', row['name'], case)
    prefix = f'{owner}(ordinal: {ordinal}, name: "{case[:50]}"'
    if not name.startswith(prefix):
        raise ValueError(f'{where}: ordinal mismatch, expected {prefix}')
    if kind == 'binding':
        expected = fingerprint_for(bindings[ordinal])
        if ordinal in partial or row['digest'] != expected or f', digest: "{expected}", json: ' not in name:
            raise ValueError(f"{where}: duplicate or mismatched binding digest: expected {expected}, observed {row['digest']}")
        partial.add(ordinal)
        proof['core/functions.yaml', case, 'bound-arguments'] = ('contract', outcome)
    else:
        add(cases[ordinal], outcome)


def argument_result(owner, name, row, where, contract_calls, proof, outcome):
    keys = contract_calls.pop(row['suffix'], None)
    if not keys or not name.startswith(f'{owner}(suffix: "{row["suffix"]}",'):
        raise ValueError(f'{where}: Unknown or duplicate shared call {row["suffix"]}')
    checks = [key[2] for key in keys]
    if row['checks'] != checks or f', checks: "{" ".join(checks)}", json: ' not in name:
        raise ValueError(f'{where}: Mismatched shared call assertions, expected {checks}, observed {row["checks"]}')
    for key in keys:
        proof[key] = ('contract', outcome)


def card_result(owner, name, row, where, inputs):
    expect(where + ' card', row['card'], owner.split('Tests.')[0])
    key = row['card'], row['sha256'], row['index']
    if key not in inputs:
        raise ValueError(f'{where}: stale or duplicate card inputs {key}')
    case_id = inputs.pop(key)
    if case_id and not name.startswith(f'{owner}(id: "{case_id[:50]}"'):
        raise ValueError(f'{where}: card inputs expected ID {case_id}, observed {name}')


def contract_lane(args, suites, fixtures, contract_calls, proof, gallery, add, integrated, attest, required):
    indexed = indexed_cases(fixtures)
    for keys in indexed.values():
        required.update(keys)
    bindings = fixtures['bindings']
    partial = set()
    smoke = json.loads((HERE / 'smoke.json').read_bytes())
    for path, cases in smoke.items():
        if any(case not in suites[path] for case in cases):
            raise ValueError(f'Smoke inputs differ from upstream: {path}')
    legacy_map = ('core/message_processor_v0_8.yaml', 'test_v08_data_model_update_path_and_value_map')
    required.add(legacy_map)
    wire = 'core/validator_v1_0.yaml'
    required.update((wire, case['name']) for case in smoke[wire])
    models = ('core/data_model_pointers.yaml', 'core/data_deletion.yaml')
    required.update((path, case['name']) for path in models for case in suites[path])
    digest = None
    failed = False
    ids = set()
    inputs = card_inputs()
    pending = CONTRACT_CHECKS.copy()
    for test, owner, row in contract_results(args.trx):
        name = test.attrib['testName']
        outcome = {'Passed': 'passed', 'Failed': 'failed', 'NotExecuted': 'skipped'}[test.attrib['outcome']]
        failed |= outcome != 'passed'
        identity = test.attrib['testId']
        if not is_card(name) and identity in ids:
            raise ValueError(f'Duplicate test: {name}')
        ids.add(identity)
        if name in CONTRACT_CHECKS:
            if name not in pending:
                raise ValueError(f'Duplicate contract check: {name}')
            pending.remove(name)
        if row is None:
            continue
        kind = row['type']
        where = f'{args.trx}: {name} [{kind}]'
        if kind in ('renderer', 'contractSource'):
            value = row['sha256']
            expect(where + ' outcome', outcome, 'passed')
            expect(where + ' identity', name, f'{owner}(first: "{value[:32]}", last: "{value[32:]}")')
            if kind == 'renderer':
                expect(where + ' previous renderer', digest, None)
                digest = value
            else:
                attest('contract', value, where)
        elif kind == 'contractWhole':
            ordinal, fingerprint = row['ordinal'], row['digest']
            expect(where + ' arguments', name, f'{owner}(ordinal: {ordinal}, digest: "{fingerprint}")')
            integrated('contract', ordinal, fingerprint, outcome, where)
        elif kind in ('indexed', 'binding'):
            indexed_result(owner, name, row, where, indexed, bindings, partial, proof, outcome, add)
        elif kind == 'arguments':
            argument_result(owner, name, row, where, contract_calls, proof, outcome)
        elif kind == 'contractCase':
            key = row['suite'], row['name']
            if owner.endswith('PinnedLegacyMapKeepsRelativePathAndNestedValues'):
                expect(where, key, legacy_map)
            elif not name.startswith(f'{owner}(suite: "{key[0]}", name: "{key[1][:50]}"'):
                raise ValueError(f'{where}: wrong suite/name {key}')
            elif owner == 'SurfaceDataTests.PinnedModelSteps':
                if key[0] not in models or sum(c['name'][:50] == key[1][:50] for c in suites[key[0]]) != 1:
                    raise ValueError(f'{where}: ambiguous model identity {key}')
            elif key[0] != wire:
                if key[1] not in [c['name'] for c in smoke.get(key[0], [])]:
                    raise ValueError(f'{where}: unknown wire fixture {key}')
                continue
            add(key, outcome)
        elif kind in ('parse', 'schema'):
            file = row['file']
            expect(where, name, f'{owner}(file: "{file}")')
            if file not in gallery or gallery[file][kind] is not None:
                raise ValueError(f'{where}: unknown or duplicate gallery file {file}')
            gallery[file][kind] = outcome
        elif kind == 'cardInput':
            card_result(owner, name, row, where, inputs)
        else:
            raise ValueError(f'{where}: unhandled receipt')
    if inputs:
        raise ValueError(f'{args.trx}: missing card inputs {list(inputs)}')
    if pending:
        raise ValueError(f'Missing contract checks: {sorted(pending)}')
    if not digest:
        raise ValueError('Missing renderer identity')
    if len(partial) != len(bindings) or contract_calls:
        raise ValueError('Missing partial binding or shared call receipts')
    if any(not row['parse'] or not row['schema'] for row in gallery.values()):
        raise ValueError('Missing Basic example contracts')
    return digest, failed, smoke


def receipts(args, suites, *, proof=None, gallery=None, production=None, whole=None):
    production = {} if production is None else production
    whole = {} if whole is None else whole
    fixtures = verify_projections(args.corpus, suites)
    scenarios = fixtures['integrated']

    composed = {}
    surface_cases = {(r['suite'], r['case']['name']) for r in scenarios
                     if r['runner'] == 'contract' and 'steps' in r['case']}

    def integrated(runner, ordinal, fingerprint, status, where):
        if ordinal >= len(scenarios):
            raise ValueError(f'{where}: ordinal {ordinal} outside 0..{len(scenarios)-1}')
        row = scenarios[ordinal]
        key = row['suite'], row['case']['name']
        expected = fingerprint_for(row)
        expect(f'{where}: {key} digest', fingerprint, expected)
        if runner == 'composition':
            if key not in surface_cases or key in composed:
                raise ValueError(f'{where}: unexpected or duplicate composition: {key}')
            composed[key] = status
            return
        if runner != row['runner'] or key in whole:
            raise ValueError(f"{where}: expected one {row['runner']} whole case {key}, observed {runner}")
        whole[key] = status
        (mounted if runner == 'mounted' else required).add(key)

    def attest(runner, digest, where):
        if runner in production:
            raise ValueError(f'{where}: duplicate production identity')
        expect(f'{where}: {runner} production sha256', digest, source_digest() if runner == 'contract' else production['contract'])
        production[runner] = digest

    proof = {} if proof is None else proof
    gallery = {} if gallery is None else gallery
    required = set()
    mounted = set()
    actual = {}
    contract_calls, probes = shared_probes(fixtures)
    for lane, rows in foundation(suites).items():
        if not rows:
            raise ValueError(f'Empty foundation lane: {lane}')
        if args.native and lane != 'contracts':
            mounted.update((r['suite'], r['case']['name']) for r in rows)

    def add(key, status, *, native=False, where=args.trx):
        if key not in (mounted if native else required) or key in actual:
            raise ValueError(f'{where}: Unexpected or duplicate receipt: {key}')
        actual[key] = status

    example_dir = args.corpus / 'catalogs/basic/v1/examples'
    examples = {path.name for path in example_dir.rglob('*.json')}
    expected = {p.split('/')[-1] for p in load()[0]['sha256'] if p.startswith('catalogs/basic/v1/examples/') and p.endswith('.json')}
    expect('Basic gallery', examples, expected)
    for file in sorted(examples):
        gallery[file] = dict(parse=None, schema=None, state=None, errors=None, mounted=None, rendering='unverified')

    digest, failed, smoke = contract_lane(args, suites, fixtures, contract_calls, proof, gallery,
                                          add, integrated, attest, required)
    if 'contract' not in production:
        raise ValueError('Missing production identity')
    if args.native:
        for suite in ('adapter/markdown_subset.yaml', 'core/error_responses.yaml', 'core/rpc_functions.yaml'):
            mounted.update((suite, case['name']) for case in smoke[suite])
        for case in suites['core/accessibility.yaml']:
            probes['accessibility', case['name']] = ('core/accessibility.yaml', case['name'], 'automation-properties')
        mounted.add(('e2e/missing_surface_error.yaml', 'missing_surface_error'))
        rows = native_receipts(args.native, digest, add, examples, probes, proof, gallery,
                               integrated, attest, example_dir)
        verify_conversations(args.corpus, suites, rows)
        verify_agent(args.corpus, suites, rows)
        if required & mounted:
            raise ValueError('Conflicting runner ownership')
        expect('composed case identities', set(composed), surface_cases)
    expected = {(r['suite'], r['case']['name']) for r in scenarios if args.native or r['runner'] == 'contract'}
    if whole.keys() != expected:
        raise ValueError(f'Missing whole receipts: {expected - whole.keys()}')
    if composed.keys() - whole.keys():
        raise ValueError('Missing contract case for mounted composition')
    for key, status in whole.items():
        if key in surface_cases and status == 'passed':
            status = composed.get(key, 'unsupported')
        if status == 'unsupported':
            required.remove(key)
        else:
            add(key, status, native=key in mounted)
    required.update(mounted)
    for path, cases in suites.items():
        for case in cases:
            key = (path, case['name'])
            if key in required and classify(path, case)['runner'] != ('mounted' if key in mounted else 'contract'):
                raise ValueError(f'Wrong runner for {key}')
    if required != actual.keys():
        raise ValueError(f'Missing receipts: {sorted(required - actual.keys())}')
    return actual, failed or any(status != 'passed' for status in composed.values())
