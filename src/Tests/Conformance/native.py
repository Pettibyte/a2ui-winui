"""Join native JSONL with mounted inputs and pinned transcript replays via native_receipts."""
from collections import Counter
import hashlib
import json

from import_fixtures import HERE, REVISION, integrated_cases
from policy import MOUNTED_CHECKS
from receipts import expect, native_file


def native_receipts(path, digest, add, examples, probes, proof, gallery, integrated, attest, example_dir):
    rows = native_file(path)
    checks = []
    rendered = set()
    singles = {}
    for number, row in enumerate(rows, 1):
        kind = row['type']
        where = f'{path}:{number} [{kind}]'
        if kind in ('production', 'lifetime', 'fixtures', 'completed', 'agentWire', 'conversations'):
            if kind in singles:
                raise ValueError(f'{where}: duplicate receipt')
            singles[kind] = row
            if kind == 'production':
                attest('mounted', row['sha256'], where)
            elif kind == 'completed':
                expect(where + ' sha256', row['sha256'], digest)
            elif kind == 'fixtures':
                expect(where + ' sha256', row['sha256'], hashlib.sha256((HERE / 'smoke.json').read_bytes()).hexdigest())
        elif kind in ('whole', 'composed'):
            integrated('composition' if kind == 'composed' else 'mounted',
                       row['ordinal'], row['digest'], row['status'], where)
        elif kind == 'passed':
            add((row['suite'], row['name']), 'passed', native=True, where=where)
        elif kind == 'check':
            index = len(checks)
            expect(where + ' id', row['id'], MOUNTED_CHECKS[index] if index < len(MOUNTED_CHECKS) else None)
            checks.append(row['id'])
        elif kind in ('probe', 'shared', 'accessibility', 'boundary'):
            if kind == 'probe':
                key = (kind, row['id'], row['subject'], row['substitute'])
            elif kind == 'shared':
                key = (kind, row['name'], row['assertion'], row['sha256'])
            else:
                key = (kind, row['name'])
            if key not in probes or probes[key] in proof:
                raise ValueError(f'{where}: Unknown or duplicate shared receipt: {key}')
            proof[probes[key]] = ('mounted', 'passed')
        elif kind == 'example':
            file = row['file']
            if file not in examples:
                raise ValueError(f'{where}: unknown or duplicate file {file}')
            if row['errors'] or not row['mounted']:
                raise ValueError(f'{where}: expected mounted without errors, observed {row}')
            gallery[file].update(state=row['state'], errors=row['errors'], mounted=row['mounted'])
            examples.remove(file)
        elif kind == 'rendered':
            file = row['file']
            if file not in gallery or file in rendered or not gallery[file]['mounted']:
                raise ValueError(f'{where}: expected one mounted example before rendering {file}')
            expect(where + ' sha256', row['sha256'], hashlib.sha256((example_dir / file).read_bytes()).hexdigest())
            rendered.add(file)
            gallery[file]['rendering'] = 'passed'
        elif kind != 'transcript':
            raise ValueError(f'{where}: unhandled receipt')
    expect(f'{path}: check count', len(checks), len(MOUNTED_CHECKS))
    if examples:
        raise ValueError(f'{path}: missing example replay: {sorted(examples)}')
    if rendered != gallery.keys():
        raise ValueError(f'{path}: Missing rendered examples: {sorted(gallery.keys() - rendered)}')
    missing = set(probes.values()) - proof.keys()
    if missing:
        raise ValueError(f'{path}: missing shared assertions: {sorted(missing)}')
    expect(f'{path}: singleton receipts', sorted(singles),
           ['agentWire', 'completed', 'conversations', 'fixtures', 'lifetime', 'production'])
    return rows


def verify_agent(corpus, suites, lines):
    hashes = [r['sha256'] for r in lines if r['type'] == 'agentWire']
    path = 'e2e/missing_surface_error.yaml'
    case, = suites[path]
    raw = (corpus / 'agent-wire.json').read_bytes()
    fixture = (corpus / 'conformance' / path).read_bytes()
    expected = [turn['expectWire'] for turn in case['turns']]
    if hashes != [hashlib.sha256(raw).hexdigest()] or json.loads(raw) != {
            'revision': REVISION, 'fixture': hashlib.sha256(fixture).hexdigest(),
            'parsed': {f'{name}/{mode}': expected for name in case['formats'] for mode in ('stream', 'single')}}:
        raise ValueError('Incomplete or mismatched agent replay')


def verify_conversations(corpus, suites, lines):
    """Require replay of the pinned parser output, not just decoded fixture messages."""
    receipts = [r['sha256'] for r in lines if r['type'] == 'conversations']
    raw = (corpus / 'conversations.json').read_bytes()
    if receipts != [hashlib.sha256(raw).hexdigest()]:
        raise ValueError('Missing, duplicate or stale native transcript replay')
    expected = {}
    for row in integrated_cases(suites):
        path, case = row['suite'], row['case']
        if path.startswith('e2e/'):
            turns = [turn['expectWire'] for turn in case['turns']]
            expected[path] = dict(fixture=hashlib.sha256((corpus / 'conformance' / path).read_bytes()).hexdigest(),
                                  parsed={f'{fmt}/{mode}': turns for fmt in case['formats'] for mode in ('stream', 'single')})
    completed = Counter((r['name'], r['mode'], r['turns']) for r in lines if r['type'] == 'transcript')
    required = Counter((suites[path][0]['name'], mode, len(turns))
                       for path, data in expected.items() for mode, turns in data['parsed'].items())
    expect('transcript name/mode/turns', completed, required)
    if json.loads(raw) != dict(revision=REVISION, conversations=expected):
        raise ValueError('Incomplete or mismatched conversation replay')
