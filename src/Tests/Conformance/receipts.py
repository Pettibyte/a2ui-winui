"""Decode standalone receipts. Example: native_file(path) validates every physical line."""
from collections import Counter
from acceptance import check_tests, unique
import json
from pathlib import Path
import re
import xml.etree.ElementTree as ET


SCHEMA = json.loads(Path(__file__).with_name('receipt.schema.json').read_bytes())
SHAPES = {s['properties']['type']['const']: s for s in SCHEMA['oneOf']}
OWNERS = {
    'CorpusTests.LoadedRenderer': 'renderer',
    'IntegratedTests.Production': 'contractSource',
    'IntegratedTests.Whole': 'contractWhole',
    'CatalogTests.Schema': 'indexed',
    **{'CorpusTests.' + method: 'indexed' for method in ('Topology', 'ExpressionSyntax', 'RegexDialect', 'FormatString')},
    'CorpusTests.SharedBinding': 'binding',
    'SharedCallTests.Arguments': 'arguments',
    'VersionBoundaryTests.PinnedLegacyMapKeepsRelativePathAndNestedValues': 'contractCase',
    'VersionBoundaryTests.PinnedValidationNegativesAreRejectedAtWireBoundary': 'contractCase',
    'SurfaceDataTests.PinnedModelSteps': 'contractCase',
    'CorpusTests.BasicExampleEnvelopes': 'parse',
    'CorpusTests.BasicExampleComponentSchemas': 'schema',
    'emailTests.FixtureBoundariesYieldTheTypedValidationResult': 'cardInput',
    'numericTests.PinnedCasesResolveToThePinnedVerdict': 'cardInput',
}


def expect(field, actual, expected):
    if type(actual) is not type(expected) or actual != expected:
        raise ValueError(f'{field}: expected {expected!r}, observed {actual!r}')


def validate(field, value, rule):
    # Only the closed schema's scalar and array keywords. Fail closed on schema extensions.
    if rule.keys() - {'const', 'enum', 'type', 'minLength', 'minimum', 'pattern', 'items'}:
        raise ValueError(f'{field}: unsupported schema rule {rule}')
    if 'const' in rule:
        expect(field, value, rule['const'])
    if 'enum' in rule and value not in rule['enum']:
        raise ValueError(f"{field}: expected {rule['enum']}, observed {value!r}")
    if 'type' in rule:
        expected = {'string': str, 'array': list, 'integer': int, 'boolean': bool}[rule['type']]
        if (type(value) is not expected or ('minLength' in rule and len(value) < rule['minLength'])
                or ('minimum' in rule and value < rule['minimum'])
                or ('pattern' in rule and not re.fullmatch(rule['pattern'], value))):
            raise ValueError(f'{field}: expected {rule}, observed {value!r}')
    if 'items' in rule:
        for i, item in enumerate(value):
            validate(f'{field}[{i}]', item, rule['items'])


def decode(line, source, owner=None):
    kind = '?'
    try:
        row = json.loads(line, object_pairs_hook=unique)
        if not isinstance(row, dict):
            raise ValueError(f'expected object, observed {row!r}')
        kind = row.get('type')
        if not isinstance(kind, str) or kind not in SHAPES:
            raise ValueError(f'unknown receipt type {kind!r}')
        shape = SHAPES[kind]
        missing = set(shape['required']) - row.keys()
        extra = row.keys() - shape['properties'].keys()
        if missing or extra:
            raise ValueError(f'missing fields {sorted(missing)}, unexpected fields {sorted(extra)}')
        for key, value in row.items():
            validate(key, value, shape['properties'][key])
        if owner is None:
            if kind in OWNERS.values():
                raise ValueError('expected native receipt, observed contract type')
        else:
            expect('type for ' + owner, kind, OWNERS.get(owner))
        return row
    except (ValueError, RecursionError) as error:
        raise ValueError(f'{source} [{kind}]: {error}') from error


def native_file(path):
    rows = []
    with path.open('rb') as stream:
        for number, raw in enumerate(stream, 1):
            source = f'{path}:{number}'
            if not raw.endswith(b'\n'):
                raise ValueError(f'{source}: truncated JSONL, expected final newline')
            try:
                rows.append(decode(raw.decode('utf-8'), source))
            except UnicodeError as error:
                raise ValueError(f'{source}: invalid UTF-8') from error
    if not rows or rows[-1]['type'] != 'completed':
        raise ValueError(f'{path}: expected completed as last receipt')
    return rows


def contract_results(path, mode='expanded'):
    try:
        root = ET.parse(path).getroot()
    except ET.ParseError as error:
        raise ValueError(f'{path}: invalid TRX: {error}') from error
    results = root.findall('./{*}Results/{*}UnitTestResult')
    definitions = root.findall('./{*}TestDefinitions/{*}UnitTest')
    methods = {}
    occurrences = Counter(r.get('testId') for r in results)
    for definition in definitions:
        identity = definition.get('id')
        execution = definition.findall('{*}Execution')
        method = definition.findall('{*}TestMethod')
        if identity in methods or len(method) != 1 or len(execution) != 1:
            raise ValueError(f'{path}: expected one definition, execution and method for {identity}')
        methods[identity] = method[0], execution[0].get('id'), definition.get('name')
    entries = Counter((e.get('testId'), e.get('executionId')) for e in root.findall('./{*}TestEntries/{*}TestEntry'))
    represented = set()
    executions = set()
    names = []
    for test in results:
        name = test.get('testName', '')
        owner = name.partition('(')[0]
        identity, execution = test.get('testId'), test.get('executionId')
        where = f'{path}: {name} ({execution})'
        if not execution or execution in executions:
            raise ValueError(f'{where}: Duplicate test execution or missing ID')
        executions.add(execution)
        if not identity or entries.pop((identity, execution), 0) != 1 or identity not in methods:
            raise ValueError(f'{where}: expected one matching TRX definition and entry for {identity}')
        method, representative, display = methods[identity]
        expect(where + ' owner', method.get('className', '') + '.' + method.get('name', ''), owner)
        expect(where + ' assembly', Path(method.get('codeBase', '').replace('\\', '/')).name.lower(), 'contract.tests.dll')
        expect(where + ' adapter', method.get('adapterTypeName'), 'executor://xunit/VsTestRunner3/netcore/')
        outputs = test.findall('./{*}Output/{*}StdOut')
        expect(where + ' StdOut count', len(outputs), int(owner in OWNERS))
        row = None
        if outputs:
            lines = (outputs[0].text or '').splitlines()
            expect(where + ' line count', len(lines), 1)
            row = decode(lines[0], where, owner)
        if owner not in ('IntegratedTests.Production', 'CorpusTests.LoadedRenderer'):
            names.append((identity, name))
        if test.get('outcome') not in ('Passed', 'Failed', 'NotExecuted'):
            raise ValueError(f"{where}: invalid outcome {test.get('outcome')!r}")
        yield test, owner, row
        # Non-serializable theories share a definition with one representative execution.
        if execution == representative:
            expect(where + ' definition name', display, name if occurrences[identity] == 1 else owner)
            represented.add(identity)
    # Names for the two hash theories change with every build. Verify them separately.
    if len(root.findall('.//{*}UnitTestResult')) != len(results) or entries or represented != methods.keys():
        raise ValueError(f'{path}: Duplicate test or incomplete TRX inventory')
    summary = root.findall('./{*}ResultSummary')
    outcomes = Counter(r.get('outcome') for r in results)
    if len(summary) != 1 or summary[0].get('outcome') != ('Failed' if outcomes['Failed'] else 'Completed'):
        raise ValueError(f'{path}: missing or incomplete run summary')
    if len(summary[0].findall('{*}Counters')) != 1:
        raise ValueError(f'{path}: expected one set of TRX counters')
    counters = summary[0].find('{*}Counters')
    if counters.get('total') != str(len(results)):
        raise ValueError(f'{path}: incomplete TRX counters, expected total {len(results)}')
    for field, outcome in [('passed', 'Passed'), ('failed', 'Failed'), ('notExecuted', 'NotExecuted')]:
        expect(f'{path}: counters.{field}', counters.get(field), str(outcomes[outcome]))
    expect(f'{path}: counters.executed', counters.get('executed'), str(outcomes['Passed'] + outcomes['Failed']))
    for field in ('error', 'timeout', 'aborted', 'inconclusive', 'passedButRunAborted', 'notRunnable',
                  'disconnected', 'warning', 'completed', 'inProgress', 'pending'):
        expect(f'{path}: counters.{field}', counters.get(field), '0')
    check_tests(names, mode)
