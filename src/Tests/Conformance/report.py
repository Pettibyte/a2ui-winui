"""Build a local WinUI executed-case manifest from an imported corpus and real receipts.

Usage: python report.py CORPUS CORPUS.trx REPORT.jsonl [--native WINUI.log]
Unsupported cases are gaps, not allowed skips. --require-complete is the strict upstream diagnostic.
"""
import argparse
import base64
from collections import Counter
import hashlib
import json
import re
import xml.etree.ElementTree as ET

from coverage_plan import classify
from obligations import DIFFERENCES, lookup
from import_fixtures import HERE, REVISION, Path, binding_cases, boundary_cases, discover, encode, format_cases, foundation, shared_calls, shared_views, topology_cases, yaml


def inventory(root):
    lock = json.loads((HERE / 'upstream.lock.json').read_bytes())
    files = {}
    for name, digest in lock['sha256'].items():
        data = (root / name).read_bytes()
        if hashlib.sha256(data).hexdigest() != digest:
            raise ValueError(f'Changed input: {name}')
        files[name] = data
    suites = discover(files)
    index = json.loads((root / 'case-index.json').read_bytes())
    if index != {path: [case['name'] for case in cases] for path, cases in suites.items()}:
        raise ValueError('Case index mismatch')
    # No WinUI harness is registered. Never borrow another SDK’s exceptions.
    if 'winui-local' in yaml.safe_load(files['conformance/allowed_skips.yaml']):
        raise ValueError('Review upstream skip policy before adopting it')
    schema = json.loads(files['conformance/executed_case_manifest.schema.json'])
    if set(schema['properties']['status']['enum']) != {'passed', 'failed', 'skipped', 'xfailed'}:
        raise ValueError('Unknown manifest status contract')
    return suites, schema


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


# Keep these separate from case receipts: no stub or decoded-wire scenario
# earns credit for an integrated case.
# These safety and extension checks have no whole-case ID. A filtered TRX
# cannot establish the foundation just by passing all the tests it contains.
CONTRACT_CHECKS = {
    'CorpusTests.PinnedInputsMatchCommittedChecksumsAndCaseCounts',
    'ContractTests.SchedulerRejection_DoesNotInvokeOnWrongThread',
    'ContractTests.Parse_RecoversWithoutLoggingInput',
    'ContractTests.Redaction_CoversRegisteredArrayElementsAndDenylistWithoutMutatingModel',
    'ContractTests.Envelope_PreservesLegacyActionFields',
    'ContractTests.TypedArray_UpdatesNotifyOnlyUntilUnsubscribe',
    'SessionTests.CorrelationIsSingleUseAndBoundedAcrossResetAndSurfaceReuse',
    'SessionTests.TimeoutAndShutdownNeverReplayAnAcceptedRequest',
    'SessionTests.PeerCancellationCodeIsAnErrorNotLocalCancellation',
    'SessionTests.TimedOutHandlerKeepsCapacityUntilItActuallyStops',
    'SessionTests.SyncAndDisclosureAreAtomicAndFailClosed',
    'SessionTests.StaticNestedAuthorizationPrecedesEveryArgumentAndHandler',
    'SessionTests.RejectedDispatcherDoesNotFallBackToWrongThreadOrRetry',
    'SessionTests.QueuedCompletionsRespectSurfaceAndSessionGenerations',
    'SurfaceDataTests.SharedBudgetIncludesDataOnlyAndReservedSurfaceIds',
    'SurfaceDataTests.ReplacementsNotifyOnlyChangedInstancesAndNeverRetainCallerObjects',
    'EvaluationTests.TemplateSizeAndNodeLimitsRecoverOnTheNextParse',
    'EvaluationTests.ScopedTemplateReadsInnermostIndexAndOnlyItsOwnDependencies',
    'EvaluationTests.NestedTemplateUsesEnclosingCallCatalogAndNeverReinterpretsModelData',
    'EvaluationTests.RegexLimitsCountScalarsAndBoundWorkPerMatch',
    'EvaluationTests.LimitsApplyPerEvaluationAndDoNotPoisonTheNextRead',
    'EvaluationTests.BooleanDeclarationsAreCatalogScopedAndDoNotRewriteModelOrUntypedArguments',
    'VersionBoundaryTests.PermissiveThemeRemovalIsConfinedToVersionOneCreation',
    'VersionBoundaryTests.VersionedDeleteNeverBecomesLegacyDelete',
    'ProbeFunctionTests.RecordingFunctionReceivesTypedChangesAndInjectedEnvironment',
}

MOUNTED_CHECKS = (
    'mounted form, edit, scoped action, redaction, teardown, defaults',
    'legacy native layout, display, guarded inputs and selection shapes',
    'image replacement, clear, cancellation and detached late result',
    'mounted Ada', 'mounted Lin', 'mounted Hello Inline v1.0', 'mounted Hello Ada', 'mounted Lin!',
    '1.0 Text, reactive data, ownership, teardown and adapter fixture with stub Card',
    'cancellation cleanup, surface reuse and disposal despite host callback failure',
    'missing surface decoded wire, no view, one INTEGRITY_ERROR, no replay',
    'recording peer, reactive RPC correlation, stream order, void response, reset fence',
    'nested remote event context, declared order and escaped literal',
    'mounted test source, validation, writeback, scoped action, disclosure, simulated activation gate',
    'native depth 64, overflow rollback and recovery',
    'weighted and natural slots, late fill and resize',
    'guarded scoped edit and owned cleanup',
    'late template, scoped occurrences, selection and focus, limits, topology rollback, type replacement',
    'template growth and repeated slot, property and metadata rollback with retry',
    'shared accessibility properties and label sources with probe siblings',
    'safety only: capacity recovery, version isolation and two activation denials',
)


# Receipt labels are emitted only after the corresponding assertions run.
CARD = ('core/adapter_conformance.yaml', 'single_message_v10_surface_render', 'inline-text')
NATIVE_PROBES = {
    'SHARED: inline-text real=Text substitutes=Card': CARD,
    'SHARED: media-policy': ('core/adapter_conformance.yaml', 'media_components_bind_url_and_name', 'media-policy'),
    'SHARED: local-activation source=Probe': ('core/rpc_functions.yaml',
        'test_rpc_call_renderer_function_nested_template_user_activation_allowed', 'local-activation'),
    **{'BOUNDARY ONLY: ' + name: (suite, name, check) for (suite, name), check in DIFFERENCES.items()},
}
PROBES = {
    'media-policy': ('TextTests.MediaPolicyAsync', 'Deny remote by default, honor allowlist and address policy, refuse after delete', []),
    'inline-text': ('TextTests.ReferenceAsync', 'Immediate production TextBlock greeting and matching model', ['Card']),
    'local-activation': ('SessionTests.RunAsync', 'Reject programmatic invocation, allow authorized local gesture', ['Probe']),
    'capacity': ('ProcessorTests.Boundaries', 'Reject 4000 without mutation, cap definitions, delete and recover 1000', ['Border']),
    'version-isolation': ('ProcessorTests.Boundaries', 'Reject 0.9, return no legacy model, preserve 1.0', []),
    'deny-direct': ('ProcessorTests.Boundaries', 'Reject declaration and direct RPC without execution', ['counting handler']),
    'deny-nested': ('ProcessorTests.Boundaries', 'Reject declaration and nested RPC without execution', ['counting handler']),
    'automation-properties': ('AccessibilityProbes.Run', 'Explicit native properties or label source per step, stable root and teardown', None),
    'bound-arguments': ('CorpusTests.SharedBinding', 'Resolved value, argument order and exact dependency', []),
}


CALL_EXPECTATIONS = {
    'typed-arguments': 'Exact typed date or currency arguments in declaration order',
    'ordered-arguments': 'Both pluralize calls retain numeric values, keys and branch strings in order',
    'nested-arguments': 'Typed and/or arrays and scalar not argument in fixture order',
    'template-inheritance': 'Defaultless template dispatches pluralize in the enclosing catalog with scoped values',
    'template-override': 'Named catalog wins over the surface default for the nested call',
    'nested-inheritance': 'Both levels use the enclosing catalog and forward the recorded inner results',
    'false-grouping': 'Invalid nested result reaches grouping as false',
    'true-grouping': 'Valid nested result reaches grouping as true',
    'boolean-operand': 'Nested invalid result reaches the scalar operand as false',
    'boolean-operands': 'Bound email and phone resolve in order and deliver [true, false]',
    'function-override': 'Explicit basic call reaches its recorder instead of the app-cat default',
    'catalogless-index': 'Each scoped template displays its zero-based runtime index alongside the recorder output',
}
CHECK_EXPECTATIONS = {
    'nested-arguments': 'Bound numeric price and USD reach the recorder; real Text displays Total: recorded',
    'typed-result': 'Injected failure retains code and message and defaults to blocking error',
    'message-fallback': 'Primitive false uses the rule message and blocks',
    'rule-order': 'Results preserve error, warning, error order and the fixture details',
    'severity-blocking': 'Only the two errors enter the blocking list; the warning remains visible in results',
    'pending-blocks': 'Both pending email checks block before the recording peer replies',
    'recovery': 'Same mounted owner changes from invalid to valid with no stale failures after update',
    'boolean-operands': 'Logical recorders receive [false, true], [false, true] and false, not result objects',
}


VIEW_EXPECTATIONS = {
    'ordered-child-slots': 'Mounted child IDs and values follow fixture order (both tab slots, not selection)',
    'late-fill-retains-parent': 'Empty slot receives real Text in the original parent and placeholder',
    'repeat-identity': 'Distinct occurrences preserve root and first slot through insertion and shrink',
    'relative-index': 'Each Text shows the expected zero-based index and relative name after each update',
    'scoped-write': 'One mounted property write changes the expected model path once',
    'dependent-refresh': 'Same dependent TextBlock displays the edit',
    'ordered-event': 'One matching timestamped action with resolved context before the local call',
    'local-only': 'Counter changes from 10 to 15 without another outbound message',
    'gesture-policy': 'Only activation reaches the navigation recorder; denial emits an error, not an action',
    'component-catalog-override': 'Default Text and custom badge property resolve together under distinct catalogs',
    'error-blocks': 'Injected false blocks with the fallback email message',
    'warning-allows': 'Warning and info details survive without blocking',
    'explicit-name': 'Automation name and help override the X label',
    'label-source': 'Implicit button child supplies Save Changes, not proof of inference',
    'ignore-legacy-theme': 'Explicit permissive mode renders the same Text and native styling as no theme',
    'unknown-diagnostic': 'Unknown type rejected at its component path without mounting',
    'cycle-rollback': 'Isolated cyclic update preserves the previous Text and definitions',
    'detach-subscriptions': 'Previously active binding released on removal or reset',
    'delete-clears-view': 'Wire deletion clears the host child, surface and active subscriptions',
    'replace-occurrence': 'Same ID gets a new Text view and the detached editor cannot write',
    'typed-write-no-feedback': 'One revision per boolean, array, number and date-time edit with matching model and Text',
    'reactive-source': 'Mounted URL and name values match before and after the image source update',
    'retain-inactive-state': 'First occurrence remains live while its view is detached from the panel',
    'trigger-content-slots': 'Ordered trigger and content occurrences with real body Text',
    'bound-values': 'Slider and date property sinks receive typed fixture values',
    'error-payload': 'Nested failure reports a sanitized EXPRESSION_ERROR with the request ID',
    'no-event-on-failure': 'Only request and error sent; no event, counter change or root replacement',
    'decoded-state': 'Decoded Direct JSON mounts expected slots, Text and bound values through confirmation',
    'scoped-edit': 'Scoped edits update once and feed the expected model or booking context',
    'disclosure': 'Deny complete metadata first, then approve the synthetic snapshot for the recording peer',
    'event': 'Each gesture sends exactly the expected timestamped action and ordered context when approved',
    'cleanup': 'Prior sources cannot write; final confirmation and reset leave no subscriptions or pending calls',
}


def probe_details(row, check):
    suite = row['suite']
    if suite in ('core/functions.yaml', 'core/multi_catalog.yaml') and check in CALL_EXPECTATIONS:
        # List scopes and Column children are evaluated directly. No container is mounted.
        return ('SharedCallTests.Arguments', CALL_EXPECTATIONS[check],
                [name for name in row['requires'] if name not in ('Column', 'List')])
    if suite in ('core/expressions.yaml', 'core/validation_result.yaml') and check in CHECK_EXPECTATIONS:
        substitutes = ['TextField', 'email (recording peer)'] if check in ('pending-blocks', 'recovery') else row['requires']
        return 'SharedCheckProbes.ReplayAsync', CHECK_EXPECTATIONS[check], substitutes
    if check in VIEW_EXPECTATIONS:
        conversation = suite.startswith('e2e/')
        substitutes = list(row['requires'])
        if check == 'component-catalog-override':
            substitutes.append('StatusBadge')
        if conversation or check in ('ordered-event', 'local-only', 'gesture-policy', 'error-payload',
                                     'no-event-on-failure', 'unknown-diagnostic', 'cycle-rollback', 'error-blocks', 'warning-allows'):
            substitutes.append('recording peer')
        if check in ('ordered-event', 'local-only', 'error-payload', 'no-event-on-failure'):
            substitutes.append('incrementCounter')
        if check == 'gesture-policy':
            substitutes.append('navigation recorder')
        method = 'ConversationAsync' if conversation else 'AdapterAsync'
        return 'SharedViewProbes.' + method, VIEW_EXPECTATIONS[check], substitutes
    return PROBES.get(check, (None, check, []))


def foundation_report(plan, proof, suites):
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
        if not row['shared'] or row['result'] != 'unsupported':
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


def native_receipts(lines, digest, add, examples, probes, proof, gallery):
    completed = []
    fixtures = []
    checks = []
    for line in lines:
        fields = line.split()
        if line.startswith('COMPLETED:'):
            completed.append(line)
        elif line.startswith('FIXTURES:'):
            fixtures.append(line)
        elif line.startswith(('SHARED:', 'SHARED ONLY:', 'BOUNDARY ONLY:')):
            if line not in probes or probes[line] in proof:
                raise ValueError(f'Unknown or duplicate shared receipt: {line}')
            proof[probes[line]] = ('mounted', 'passed')
        elif line.startswith('EXAMPLE:'):
            if len(fields) != 5 or fields[1] not in examples or fields[2] != 'state=created':
                raise ValueError(f'Unknown or duplicate example: {line}')
            if not re.fullmatch(r'errors=(CATALOG_NOT_FOUND(,CATALOG_NOT_FOUND)*)?', fields[3]):
                raise ValueError(f'Invalid example errors: {line}')
            if fields[4] not in ('mounted=True', 'mounted=False'):
                raise ValueError(f'Invalid example mount: {line}')
            if fields[1] == 'scaffold-simple-text.json' and fields[3:] != ['errors=', 'mounted=True']:
                raise ValueError('Text reference did not mount')
            errors = fields[3].removeprefix('errors=')
            gallery[fields[1]].update(state='created', errors=errors.split(',') if errors else [],
                                      mounted=fields[4] == 'mounted=True')
            # Only the scaffold checks the production type and visible content.
            if errors:
                gallery[fields[1]]['rendering'] = 'unsupported'
            elif fields[1] == 'scaffold-simple-text.json':
                gallery[fields[1]]['rendering'] = 'passed'
            examples.remove(fields[1])
        elif '.yaml' in line:
            if len(fields) != 3 or fields[0] != 'PASS:':
                raise ValueError(f'Invalid native receipt: {line}')
            add((fields[1], fields[2]), 'passed')
        elif line.startswith('PASS: '):
            checks.append(line.removeprefix('PASS: '))
    if tuple(checks) != MOUNTED_CHECKS:
        raise ValueError('Missing, duplicate or out-of-order mounted checks')
    if examples:
        raise ValueError(f'Missing example replay: {sorted(examples)}')
    if fixtures != ['FIXTURES: ' + hashlib.sha256((HERE / 'smoke.json').read_bytes()).hexdigest()]:
        raise ValueError('Missing, duplicate or mismatched native fixture digest')
    if completed != ['COMPLETED: ' + digest]:
        raise ValueError('Missing, duplicate or mismatched native renderer completion')


def verify_agent(corpus, suites, lines):
    hashes = [line for line in lines if line.startswith('AGENT-WIRE:')]
    if not hashes:
        return set()
    path = 'e2e/missing_surface_error.yaml'
    case, = suites[path]
    raw = (corpus / 'agent-wire.json').read_bytes()
    fixture = (corpus / 'conformance' / path).read_bytes()
    expected = [turn['expectWire'] for turn in case['turns']]
    if hashes != ['AGENT-WIRE: ' + hashlib.sha256(raw).hexdigest()] or json.loads(raw) != {
            'revision': REVISION, 'fixture': hashlib.sha256(fixture).hexdigest(),
            'parsed': {f'{name}/{mode}': expected for name in case['formats'] for mode in ('stream', 'single')}}:
        raise ValueError('Incomplete or mismatched agent replay')
    return {(path, case['name'])}


def receipts(args, suites, *, proof=None, gallery=None):
    proof = {} if proof is None else proof
    gallery = {} if gallery is None else gallery
    required = set()
    mounted = set()
    actual = {}
    expressions = 'core/expressions.yaml'
    syntax = [t for t in suites[expressions] if t['action'] == 'parse_expression_template']
    if syntax != json.loads((args.corpus / 'expressions.json').read_bytes()):
        raise ValueError('Expression test inputs differ from upstream')
    required.update((expressions, t['name']) for t in syntax)
    topology = topology_cases(suites)
    if topology != json.loads((args.corpus / 'topology.json').read_bytes()):
        raise ValueError('Topology inputs differ from upstream')
    required.update((row['suite'], row['case']['name']) for row in topology)
    if suites['core/accessibility.yaml'] != json.loads((args.corpus / 'accessibility.json').read_bytes()):
        raise ValueError('Changed accessibility cases')
    if boundary_cases(suites) != json.loads((args.corpus / 'boundaries.json').read_bytes()):
        raise ValueError('Changed boundary cases')
    lanes = foundation(suites)
    for lane, rows in lanes.items():
        if not rows or rows != json.loads((args.corpus / (lane + '.json')).read_bytes()):
            raise ValueError(f'Changed foundation input: {lane}')
        if lane == 'contracts' or args.native:
            target = required if lane == 'contracts' else mounted
            target.update((r['suite'], r['case']['name']) for r in rows)
    functions = 'core/functions.yaml'
    regex = [t for t in suites[functions] if t.get('function') == 'regex' and t.get('protocolVersion') == '1.0']
    if regex != json.loads((args.corpus / 'regex.json').read_bytes()):
        raise ValueError('Regex test inputs differ from upstream')
    required.update((functions, t['name']) for t in regex)
    bindings = binding_cases(suites)
    if bindings != json.loads((args.corpus / 'bindings.json').read_bytes()):
        raise ValueError('Binding inputs differ from upstream')
    calls = shared_calls(suites)
    raw_calls = (args.corpus / 'shared_calls.json').read_bytes()
    call_hash = hashlib.sha256(raw_calls).hexdigest()
    if calls != json.loads(raw_calls):
        raise ValueError('Shared call inputs differ from upstream')
    contract_calls = {}
    probes = dict(NATIVE_PROBES)
    views = shared_views(suites)
    raw_views = (args.corpus / 'shared_views.json').read_bytes()
    if views != json.loads(raw_views):
        raise ValueError('Shared view inputs differ from upstream')
    view_hash = hashlib.sha256(raw_views).hexdigest()
    for row in views:
        suite, case = row['suite'], row['case']
        for check in lookup(suite, case):
            if check in VIEW_EXPECTATIONS:
                probes[f"SHARED: {case['name']} {check} {view_hash}"] = (suite, case['name'], check)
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
                probes[f"SHARED: {case['name']} {check} {call_hash}"] = (suite, case['name'], check)
    partial = set()
    formats = format_cases(suites)
    if formats != json.loads((args.corpus / 'format.json').read_bytes()):
        raise ValueError('Format inputs differ from upstream')
    required.update((functions, t['name']) for t in formats)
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

    def add(key, status, *, native=False):
        if key not in (mounted if native else required) or key in actual:
            raise ValueError(f'Unexpected or duplicate receipt: {key}')
        actual[key] = status

    digest = None
    results = list(ET.parse(args.trx).iterfind('.//{*}UnitTestResult'))
    ids = set()
    pending = CONTRACT_CHECKS.copy()
    for test in results:
        name = test.attrib['testName']
        outcome = {'Passed': 'passed', 'Failed': 'failed', 'NotExecuted': 'skipped'}[test.attrib['outcome']]
        if test.attrib['testId'] in ids:
            raise ValueError(f'Duplicate test: {name}')
        ids.add(test.attrib['testId'])
        if name in CONTRACT_CHECKS:
            if name not in pending:
                raise ValueError(f'Duplicate contract check: {name}')
            pending.remove(name)
        identity = re.fullmatch(r'CorpusTests\.LoadedRenderer\(first: "([0-9a-f]{32})", last: "([0-9a-f]{32})"\)', name)
        if identity:
            if digest or outcome != 'passed':
                raise ValueError('Invalid renderer identity')
            digest = ''.join(identity.groups())
        match = re.match(r'CatalogTests\.Schema\(ordinal: (\d+), name: "([^"]+)"', name)
        if match:
            row = lanes['contracts'][int(match[1])]
            if row['case']['name'][:50] != match[2]:
                raise ValueError('Schema receipt mismatch')
            add((row['suite'], row['case']['name']), outcome)
        match = re.match(r'CorpusTests.Topology\(ordinal: (\d+), name: "([^"]+)"', name)
        if match:
            row = topology[int(match[1])]
            if row['case']['name'][:50] != match[2]:
                raise ValueError('Topology receipt mismatch')
            add((row['suite'], row['case']['name']), outcome)
        if name.startswith('CorpusTests.SharedBinding('):
            match = re.match(r'CorpusTests\.SharedBinding\(ordinal: (\d+), name: "([^"]+)"(?:···)?, digest: "([^"]+)", json: ', name)
            if not match or int(match[1]) >= len(bindings):
                raise ValueError('Invalid binding receipt')
            ordinal = int(match[1])
            # Match JsonElement.GetRawText() within the importer's indented array.
            raw = encode([bindings[ordinal]]).strip()[1:-1].strip().encode('utf-8')
            expected = base64.b64encode(hashlib.sha256(raw).digest()).decode('ascii')
            if ordinal in partial or bindings[ordinal]['name'][:50] != match[2] or expected != match[3]:
                raise ValueError('Duplicate or mismatched binding receipt')
            partial.add(ordinal)
            proof[functions, bindings[ordinal]['name'], 'bound-arguments'] = ('contract', outcome)
        if name.startswith('SharedCallTests.Arguments('):
            match = re.match(r'SharedCallTests\.Arguments\(suffix: "([^"]+)", checks: "([^"]+)", json: ', name)
            keys = contract_calls.pop(match[1], None) if match else None
            if not keys:
                raise ValueError('Unknown or duplicate shared call receipt')
            if match[2].split() != [key[2] for key in keys]:
                raise ValueError('Mismatched shared call assertions')
            for key in keys:
                proof[key] = ('contract', outcome)
        if name == 'VersionBoundaryTests.PinnedLegacyMapKeepsRelativePathAndNestedValues':
            add(legacy_map, outcome)
        match = re.match(r'VersionBoundaryTests\.PinnedValidationNegativesAreRejectedAtWireBoundary\(suite: "([^"]+)", name: "([^"]+)"', name)
        if match and match[1] == wire:
            add((wire, match[2]), outcome)
        match = re.match(r'CorpusTests\.(ExpressionSyntax|RegexDialect|FormatString)\(ordinal: (\d+), name: "([^"]+)"', name)
        if match:
            suite, cases = {'ExpressionSyntax': (expressions, syntax), 'RegexDialect': (functions, regex),
                            'FormatString': (functions, formats)}[match[1]]
            case = cases[int(match[2])]['name']
            if case[:50] != match[3]:
                raise ValueError(f'Case ordinal mismatch: {case}')
            add((suite, case), outcome)
        match = re.match(r'SurfaceDataTests.PinnedModelSteps\(suite: "([^"]+)", name: "([^"]+)"', name)
        if match:
            # xUnit truncates long test arguments. Require a unique match, never guess.
            case, = [t for t in suites[match[1]] if t['name'][:50] == match[2]]
            add((match[1], case['name']), outcome)
    if pending:
        raise ValueError(f'Missing contract checks: {sorted(pending)}')
    if not digest:
        raise ValueError('Missing renderer identity')
    if len(partial) != len(bindings):
        raise ValueError('Missing partial binding receipts')
    example_dir = args.corpus / 'catalogs/basic/v1/examples'
    examples = {path.name for path in example_dir.rglob('*.json')}
    for file in sorted(examples):
        gallery[file] = dict(parse=None, schema=None, state=None, errors=None, mounted=None, rendering='unverified')
    for test in results:
        match = re.fullmatch(r'CorpusTests\.BasicExample(Envelopes|ComponentSchemas)\(file: "([^"]+)"\)', test.attrib['testName'])
        if match:
            stage = 'parse' if match[1] == 'Envelopes' else 'schema'
            file = match[2]
            if file not in gallery or gallery[file][stage] is not None:
                raise ValueError('Unknown or duplicate gallery receipt')
            gallery[file][stage] = {'Passed': 'passed', 'Failed': 'failed', 'NotExecuted': 'skipped'}[test.attrib['outcome']]
    if len(examples) != 43 or any(not row['parse'] or not row['schema'] for row in gallery.values()):
        raise ValueError('Missing or mismatched Basic example contracts')
    if args.native:
        native = ('adapter/markdown_subset.yaml', 'core/error_responses.yaml', 'core/rpc_functions.yaml')
        for suite in native:
            for case in smoke[suite]:
                mounted.add((suite, case['name']))
        lines = args.native.read_text(encoding='utf-8-sig').splitlines()
        mounted.update(verify_agent(args.corpus, suites, lines))
        if required & mounted:
            raise ValueError('Conflicting runner ownership')
        for case in suites['core/accessibility.yaml']:
            probes['SHARED ONLY: ' + case['name']] = ('core/accessibility.yaml', case['name'], 'automation-properties')
        native_receipts(lines, digest, lambda key, status: add(key, status, native=True),
                        examples, probes, proof, gallery)
    required.update(mounted)
    for path, cases in suites.items():
        for case in cases:
            key = (path, case['name'])
            if key in required and classify(path, case)['runner'] != ('mounted' if key in mounted else 'contract'):
                raise ValueError(f'Wrong runner for {key}')
    if required != actual.keys():
        raise ValueError(f'Missing receipts: {sorted(required - actual.keys())}')
    return actual, any(test.attrib['outcome'] != 'Passed' for test in results)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for arg in ('corpus', 'trx', 'report'):
        parser.add_argument(arg, type=Path)
    parser.add_argument('--native', type=Path)
    parser.add_argument('--require-complete', action='store_true')
    parser.add_argument('--require-phase-1b', action='store_true')
    args = parser.parse_args()
    suites, schema = inventory(args.corpus)
    proof, gallery = {}, {}
    actual, runner_failure = receipts(args, suites, proof=proof, gallery=gallery)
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
    records, missing = foundation_report(plan, proof, suites)
    whole = [dict(suite=r['suite'], case=r['case'], runner=r['runner'], actual=r['result'])
             for r in plan if r['fullPhase'] == '1B']
    args.report.with_suffix('.foundation.json').write_text(
        json.dumps(dict(wholeCases=whole, assertions=records, gallery=gallery, gaps=missing), indent=2) + '\n', encoding='utf-8')
    args.report.with_suffix('.coverage.json').write_text(json.dumps(plan, indent=2) + '\n', encoding='utf-8')
    args.report.write_text('\n'.join(rows) + '\n', encoding='utf-8', newline='\n')
    print(json.dumps(categories))
    if args.require_phase_1b or args.require_complete:
        print('Missing Phase 1B receipts:', json.dumps(missing, sort_keys=True))
    if (runner_failure or categories['failed'] or categories['skipped']
            or (args.require_phase_1b and missing) or (args.require_complete and categories['unsupported'])):
        raise SystemExit(1)


if __name__ == '__main__':
    main()
