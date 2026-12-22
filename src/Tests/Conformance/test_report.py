"""Negative receipt tests. Run python -B Tests/Conformance/test_report.py CORPUS CORPUS.trx."""
from argparse import Namespace
from pathlib import Path
import sys
import hashlib
import tempfile
from collections import Counter
from receipts import decode, native_file, OWNERS, SHAPES
import unittest
import xml.etree.ElementTree as ET

import json
from acceptance import HERE, check_partition
from accounting import foundation_report, integrated_gaps
from evidence import fingerprint_for, receipts, source_digest
from inventory import inventory, validate_row
from native import REVISION, verify_agent
from policy import MOUNTED_CHECKS, VIEW_EXPECTATIONS


class ReportTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.suites, cls.schema = inventory(corpus)
        cls.smoke = json.loads((HERE / 'smoke.json').read_bytes())

    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.args = Namespace(corpus=corpus, trx=Path(temp.name) / 'test.trx', native=None)
        self.trx = ET.parse(source)
        self.results = self.trx.findall('.//{*}UnitTestResult')
        self.case = next(t for t in self.results if t.attrib['testName'].startswith('CorpusTests.RegexDialect('))

    def save(self):
        summary = self.trx.find('./{*}ResultSummary')
        counts = Counter(t.get('outcome') for t in self.results)
        summary.set('outcome', 'Failed' if counts['Failed'] else 'Completed')
        summary.find('{*}Counters').attrib.update(passed=str(counts['Passed']), failed=str(counts['Failed']),
            notExecuted=str(counts['NotExecuted']), executed=str(counts['Passed'] + counts['Failed']))
        self.trx.write(self.args.trx, encoding='utf-8')

    def read(self):
        self.save()
        return receipts(self.args, self.suites)

    def test_agent_replay_requires_all_formats_turns_and_matching_bytes(self):
        path = 'e2e/missing_surface_error.yaml'
        root = self.args.trx.parent
        fixture = root / 'conformance' / path
        fixture.parent.mkdir(parents=True)
        fixture.write_bytes((corpus / 'conformance' / path).read_bytes())
        case, = self.suites[path]
        turns = [t['expectWire'] for t in case['turns']]
        data = {'revision': REVISION, 'fixture': hashlib.sha256(fixture.read_bytes()).hexdigest(),
                'parsed': {key: turns for key in ('direct_json/single', 'direct_json/stream',
                                                  'express/single', 'express/stream')}}

        def store():
            raw = json.dumps(data).encode()
            (root / 'agent-wire.json').write_bytes(raw)
            return dict(type='agentWire', version=1, sha256=hashlib.sha256(raw).hexdigest())

        line = store()
        with self.assertRaises(ValueError):
            verify_agent(root, self.suites, [])
        verify_agent(root, self.suites, [line])
        for lines in ([line, line], [dict(line, sha256='0' * 64)]):
            with self.assertRaises(ValueError):
                verify_agent(root, self.suites, lines)
        data['parsed']['express/stream'] = turns[:1]
        with self.assertRaises(ValueError):
            verify_agent(root, self.suites, [store()])
        del data['parsed']['express/stream']
        with self.assertRaises(ValueError):
            verify_agent(root, self.suites, [store()])

    def test_node_protocol_comes_from_locked_fixture(self):
        from coverage_plan import classify
        suite = 'core/node_resolution.yaml'
        rows = [classify(suite, case) for case in self.suites[suite]]
        self.assertEqual(34, len(rows))
        for row in rows:
            legacy = row['catalog'] == '../catalogs/basic/v0_9_1/catalog.json'
            self.assertEqual('not applicable' if legacy else '1B', row['phase'])
        self.assertEqual(8, sum(row['protocol'] == '1.0' for row in rows))

    def test_mixed_cases_retain_foundation_and_name_later_functions(self):
        from coverage_plan import classify
        for suite, name, dependency in [
            ('expressions', 'test_expression_parser_nested_function_call', 'formatCurrency'),
            ('multi_catalog', 'test_multi_catalog_function_call_catalog_id_override', 'formatDate'),
            ('multi_catalog', 'test_multi_catalog_format_string_index_and_catalog_call_without_default', 'pluralize'),
            ('validation_result', 'test_validation_result_multiple_rules_preserve_order', 'length'),
        ]:
            path = f'core/{suite}.yaml'
            row = classify(path, next(case for case in self.suites[path] if case['name'] == name))
            self.assertEqual(('1.0', '1B'), (row['protocol'], row['phase']))
            self.assertIn(dependency, row['requires'])

    def test_card_requires_real_text_but_never_earns_a_whole_case(self):
        from coverage_plan import classify
        path = 'core/adapter_conformance.yaml'
        case, = self.smoke[path]
        row = classify(path, case)
        self.assertEqual('3', row['fullPhase'])
        self.assertEqual(['inline-text'], row['shared'])
        key = (path, case['name'], 'inline-text')
        proof = {key: ('mounted', 'passed')}
        inputs = {path: [case]}
        records, gaps = foundation_report([dict(row, result='unsupported')], proof, inputs)
        self.assertFalse(gaps)
        self.assertEqual('passed', records[0]['actual'])
        self.assertEqual(['Card'], records[0]['substitutes'])
        with self.assertRaisesRegex(ValueError, 'Wrong shared runner'):
            foundation_report([dict(row, result='unsupported')], {key: ('contract', 'passed')}, inputs)
        for evidence in [{}, {key: ('mounted', 'skipped')}, {key: ('mounted', 'failed')}]:
            self.assertEqual({path: 1}, foundation_report([dict(row, result='unsupported')], evidence, inputs)[1])
        for invalid in [dict(row, shared=[]), dict(row, result='passed'),
                        dict(row, difference='fifth')]:
            with self.assertRaises(ValueError):
                foundation_report([dict(row, result='unsupported') | invalid], proof, inputs)

    def test_view_evidence_is_independent_per_case_and_observation(self):
        from coverage_plan import classify
        from import_fixtures import shared_views
        plan, inputs, proof = [], {}, {}
        for view in shared_views(self.suites):
            path, name = view['suite'], view['case']['name']
            case, = (c for c in self.suites[path] if c['name'] == name)
            inputs.setdefault(path, []).append(case)
            row = classify(path, case)
            plan.append(dict(row, result='unsupported'))
            for check in row['shared']:
                proof[path, name, check] = ('mounted', 'passed')
        keys = [key for key in proof if key[2] != 'media-policy']
        self.assertEqual(46, len(keys))
        self.assertEqual(set(VIEW_EXPECTATIONS), {key[2] for key in keys})
        self.assertFalse(foundation_report(plan, proof, inputs)[1])
        for key in keys:
            partial = proof.copy()
            del partial[key]
            records, gaps = foundation_report(plan, partial, inputs)
            self.assertEqual({key[0]: 1}, gaps)
            self.assertEqual([key], [(r['suite'], r['case'], r['assertion']) for r in records if r['actual'] == 'missing'])

    def test_exact_safety_set_and_each_required_observation(self):
        from coverage_plan import classify
        expected = {
            ('message_processor_scaling', 'test_scaling_process_single_component_messages_composition_v10'),
            ('message_processor_v1_0', 'test_v10_get_renderer_data_model_filters_by_surface_protocol_version'),
            ('rpc_functions', 'test_rpc_call_renderer_function_requires_user_activation'),
            ('rpc_functions', 'test_rpc_call_renderer_function_nested_template_user_activation_allowed'),
        }
        inputs, plan, proof = {}, [], {}
        for path, cases in self.suites.items():
            for case in cases:
                row = classify(path, case)
                if row['difference']:
                    inputs.setdefault(path, []).append(case)
                    plan.append(dict(row, result='unsupported'))
                    for check in row['shared']:
                        proof[path, case['name'], check] = ('mounted', 'passed')
        self.assertEqual(expected, {(Path(row['suite']).stem, row['case']) for row in plan})
        self.assertEqual(5, len(proof))
        self.assertFalse(foundation_report(plan, proof, inputs)[1])
        for key in proof:
            partial = proof.copy()
            del partial[key]
            self.assertEqual({key[0]: 1}, foundation_report(plan, partial, inputs)[1])
        with self.assertRaisesRegex(ValueError, 'Incomplete'):
            foundation_report(plan[:-1], proof, inputs)
        nested = next(row for row in plan if row['difference'] == 'deny-nested')
        nested['shared'].remove('local-activation')
        with self.assertRaisesRegex(ValueError, 'Unexpected shared evidence'):
            foundation_report(plan, proof, inputs)
        # Removing both the observation and its evidence must still fail.
        del proof[nested['suite'], nested['case'], 'local-activation']
        with self.assertRaisesRegex(ValueError, 'Changed shared'):
            foundation_report(plan, proof, inputs)

    def test_swapped_bindings_with_same_display_prefix_are_rejected(self):
        rows = [next(t for t in self.results if t.attrib['testName'].startswith(
            f'CorpusTests.SharedBinding(ordinal: {i},')) for i in (34, 35)]
        first, second = [t.attrib['testName'] for t in rows]
        self.assertEqual(first.split('"')[1], second.split('"')[1])
        for i, test, swapped in zip((34, 35), rows, (second, first)):
            test.attrib['testName'] = f'CorpusTests.SharedBinding(ordinal: {i},' + swapped.split(',', 1)[1]
        with self.assertRaisesRegex(ValueError, 'mismatched binding'):
            self.read()

    def test_missing_dispatcher_safety_check_is_rejected(self):
        name = 'SessionTests.RejectedDispatcherDoesNotFallBackToWrongThreadOrRetry'
        test = next(t for t in self.results if t.attrib['testName'] == name)
        self.trx.find('.//{*}Results').remove(test)
        with self.assertRaisesRegex(ValueError, 'incomplete TRX inventory'):
            self.read()

    def test_partial_run_missing_whole_cases_is_rejected(self):
        for test in self.results:
            if test.attrib['testName'].startswith('IntegratedTests.Whole('):
                self.trx.find('.//{*}Results').remove(test)
        with self.assertRaisesRegex(ValueError, 'incomplete TRX inventory'):
            self.read()

    def test_partial_binding_skip_never_passes_a_case(self):
        test = next(t for t in self.results if t.attrib['testName'].startswith('CorpusTests.SharedBinding('))
        test.attrib['outcome'] = 'NotExecuted'
        self.save()
        proof, whole = {}, {}
        actual, failed = receipts(self.args, self.suites, proof=proof, whole=whole)
        self.assertTrue(failed)
        key, = [key for key, (_, status) in proof.items() if status == 'skipped']
        self.assertNotIn(key[:2], actual.keys() - whole.keys())

    def test_shared_call_proves_only_the_named_observations(self):
        test = next(t for t in self.results if t.attrib['testName'].startswith('SharedCallTests.Arguments(')
                    and 'catalogless-index' in t.attrib['testName'])
        name = test.attrib['testName']
        case = ('core/multi_catalog.yaml', 'test_multi_catalog_format_string_index_and_catalog_call_without_default')
        for outcome, status in [('Passed', 'passed'), ('NotExecuted', 'skipped'), ('Failed', 'failed')]:
            test.attrib['outcome'] = outcome
            self.save()
            proof, whole = {}, {}
            actual, failed = receipts(self.args, self.suites, proof=proof, whole=whole)
            self.assertEqual(status != 'passed', failed)
            self.assertNotIn(case, actual.keys() - whole.keys())
            self.assertEqual({k[2]: v for k, v in proof.items() if k[:2] == case},
                             {check: ('contract', status) for check in ('catalogless-index', 'template-inheritance')})
        test.attrib['testName'] = name.replace(' template-inheritance', '')
        with self.assertRaisesRegex(ValueError, 'Mismatched shared call assertions'):
            self.read()
        test.attrib['testName'] = name.replace('suffix: "', 'suffix: "wrong')
        with self.assertRaisesRegex(ValueError, 'Unknown or duplicate shared call'):
            self.read()

    def test_gallery_schema_skip_is_not_a_parse_or_render_receipt(self):
        test = next(t for t in self.results if t.attrib['testName'].startswith('CorpusTests.BasicExampleComponentSchemas('))
        test.attrib['outcome'] = 'NotExecuted'
        self.save()
        gallery = {}
        _, failed = receipts(self.args, self.suites, gallery=gallery)
        self.assertTrue(failed)
        row = gallery[test.attrib['testName'].split('"')[1]]
        self.assertEqual(('passed', 'skipped', None, 'unverified'),
                         (row['parse'], row['schema'], row['state'], row['rendering']))

    def test_whole_receipts_are_bound_to_input_runner_and_execution(self):
        from import_fixtures import integrated_cases
        rows = integrated_cases(self.suites)
        test = next(t for t in self.results if t.attrib['testName'].startswith('IntegratedTests.Whole('))
        original = test.attrib['testName']
        mounted = next(i for i, row in enumerate(rows) if row['runner'] == 'mounted')
        for name in (original.replace('digest: "', 'digest: "x'),
                     f'IntegratedTests.Whole(ordinal: {mounted}, digest: "fake")',
                     'IntegratedTests.Whole(ordinal: 9999, digest: "fake")',
                     'IntegratedTests.Substitute'):
            test.attrib['testName'] = name
            with self.assertRaises(ValueError):
                self.read()
        test.attrib['testName'] = original
        test.attrib['outcome'] = 'NotExecuted'
        actual, failed = self.read()
        self.assertTrue(failed)
        self.assertEqual(1, list(actual.values()).count('skipped'))

    def test_same_count_card_input_replay_is_rejected(self):
        for prefix in ('emailTests.FixtureBoundaries', 'numericTests.PinnedCasesResolve'):
            first, second = [t.find('./{*}Output/{*}StdOut') for t in self.results
                             if t.attrib['testName'].startswith(prefix)][:2]
            original = second.text
            second.text = first.text
            with self.assertRaisesRegex(ValueError, 'card inputs'):
                self.read()
            second.text = original

    def test_card_indexes_cannot_swap_distinct_numeric_theories(self):
        rows = [r for r in self.results if r.get('testName').startswith('numericTests.PinnedCasesResolve')]
        first = rows[0]
        other = next(r for r in rows if r.get('testName').split('"')[1] != first.get('testName').split('"')[1])
        left, right = (r.find('./{*}Output/{*}StdOut') for r in (first, other))
        left.text, right.text = right.text, left.text
        with self.assertRaisesRegex(ValueError, 'card inputs expected ID'):
            self.read()

    def test_no_surface_credit_from_contract_only(self):
        actual, failed = self.read()
        self.assertFalse(failed)
        self.assertNotIn(('core/functions.yaml', 'test_function_pluralize_categories'), actual)
        self.assertNotIn(('core/multi_catalog.yaml', 'test_multi_catalog_format_string_index_and_catalog_call_without_default'), actual)

    def test_only_accepted_card_multiplicities_are_valid(self):
        test = next(t for t in self.results if t.attrib['testName'].startswith('emailTests.FixtureBoundaries'))
        self.trx.find('.//{*}Results').remove(test)
        with self.assertRaisesRegex(ValueError, 'incomplete TRX inventory'):
            self.read()

    def test_integrated_inventory_is_the_accepted_partition(self):
        from coverage_plan import classify
        rows = [classify(k, c) for k, cases in self.suites.items() for c in cases]
        check_partition(rows)
        for change in [dict(case='unknown'), dict(difference='fifth'), dict(runner='other'),
                       dict(fullPhase=None), dict(shared=[])]:
            index = next(i for i, row in enumerate(rows) if row['shared'])
            with self.assertRaises(ValueError):
                check_partition(rows[:index] + [rows[index] | change] + rows[index+1:])
        with self.assertRaises(ValueError):
            check_partition(rows[:-1] + rows[:1])

    def test_integration_needs_production_source_and_whole_results(self):
        digest = source_digest()
        row = dict(suite='core/adapter_conformance.yaml', case='single_message_v10_surface_render',
                   fullPhase='3', runner='mounted', difference=None, result='passed', executedBy='mounted')
        gallery = {'example': dict(rendering='passed', mounted=True, errors=[], state='created',
                                   parse='passed', schema='passed')}
        evidence = {'contract': digest, 'mounted': digest}
        def gaps(rows, sources=evidence, examples=gallery):
            return integrated_gaps(rows, sources, examples, digest)
        self.assertFalse(gaps([row]))
        for status in ('unsupported', 'skipped', 'failed'):
            self.assertTrue(gaps([dict(row, result=status)]))
        self.assertTrue(gaps([dict(row, executedBy='contract')]))
        for sources in [{}, {'contract': digest}, dict(evidence, mounted='stub'), dict.fromkeys(evidence, '0'*64)]:
            self.assertTrue(gaps([row], sources))
        for change in [dict(rendering='unverified'), dict(mounted=False), dict(errors=['CATALOG_NOT_FOUND'])]:
            self.assertTrue(gaps([row], examples={'example': gallery['example'] | change}))

    def test_schema(self):
        row = dict(harness='winui-local', suite='core/a.yaml', case='a', status='skipped', reason='unsupported')
        validate_row(row, self.schema)
        for invalid in [dict(row, status='unsupported'), dict(row, reason='  '), dict(row, extra=True),
                        dict(row, case=''), dict(row, suite=1), {k: v for k, v in row.items() if k != 'reason'}]:
            with self.assertRaises(ValueError):
                validate_row(invalid, self.schema)

    def test_mismatched_case(self):
        self.case.attrib['testName'] = self.case.attrib['testName'].replace('name: "', 'name: "wrong')
        with self.assertRaisesRegex(ValueError, 'ordinal mismatch'):
            self.read()

    def test_missing_case(self):
        self.case.attrib['testName'] = 'UnrelatedTest'
        with self.assertRaisesRegex(ValueError, 'owner'):
            self.read()

    def test_duplicate_test(self):
        self.trx.getroot().append(self.case)
        with self.assertRaisesRegex(ValueError, 'Duplicate test'):
            self.read()

    def test_runner_skip_is_not_unsupported(self):
        self.case.attrib['outcome'] = 'NotExecuted'
        actual, failed = self.read()
        self.assertTrue(failed)
        self.assertEqual(1, list(actual.values()).count('skipped'))

    def test_schema_and_csharp_goldens(self):
        lines = (HERE / 'golden.jsonl').read_text(encoding='utf-8').splitlines()
        seen = []
        for number, line in enumerate(lines, 1):
            kind = json.loads(line)['type']
            owner = next((key for key, value in OWNERS.items() if value == kind), None)
            row = decode(line, f'golden:{number}', owner)
            seen.append(kind)
            for key in row:
                for bad in [dict(row, **{key: None}), {k: v for k, v in row.items() if k != key}]:
                    with self.assertRaisesRegex(ValueError, 'golden:'):
                        decode(json.dumps(bad), f'golden:{number}', owner)
            with self.assertRaisesRegex(ValueError, 'unexpected fields'):
                decode(json.dumps(dict(row, extra=True)), 'golden', owner)
            with self.assertRaises(ValueError):
                decode(line, 'wrong transport', None if owner else 'CorpusTests.SharedBinding')
        self.assertCountEqual(SHAPES.keys(), seen)

    def test_invalid_json_lines(self):
        path = self.args.trx.with_suffix('.jsonl')
        line = '{"version":1,"type":"check","id":"a"}'
        for bad in [line[:-1], line + line, 'PASS: old', '', 'null', '[]', line.replace('1', 'true'),
                    line.replace('1', '2'), line.replace('1', '1.0'), line.replace('check', 'unknown'),
                    line.replace('"a"', '"a","id":"b"'), line.replace('"a"', 'NaN')]:
            path.write_bytes((line + '\n' + bad + '\n').encode())
            with self.assertRaisesRegex(ValueError, 'jsonl:2'):
                native_file(path)
        for bad in [b'\xff\n', line.encode(), b'{"type":"completed"']:
            path.write_bytes(bad)
            with self.assertRaisesRegex(ValueError, 'jsonl:1'):
                native_file(path)

    def test_trx_binding_to_result_and_runner(self):
        result = next(r for r in self.results if r.get('testName').startswith('IntegratedTests.Whole('))
        output = result.find('./{*}Output/{*}StdOut')
        other = next(r for r in self.results if r.get('testName').startswith('CorpusTests.SharedBinding('))
        original = output.text
        for bad in ['', original[:-1], original + '\n' + original, other.findtext('./{*}Output/{*}StdOut'),
                    json.dumps(dict(json.loads(original), ordinal=True)),
                    json.dumps(dict(json.loads(original), ordinal=-1)),
                    json.dumps(dict(json.loads(original), ordinal=7000))]:
            output.text = bad
            with self.assertRaisesRegex(ValueError, 'IntegratedTests.Whole'):
                self.read()
        output.text = original
        result.set('executionId', other.get('executionId'))
        with self.assertRaises(ValueError):
            self.read()

    def test_execution_must_match_definition_even_with_matching_entry(self):
        entry = next(e for e in self.trx.findall('.//{*}TestEntry') if e.get('executionId') == self.case.get('executionId'))
        for node in (self.case, entry):
            node.set('executionId', '00000000-0000-0000-0000-000000000001')
        with self.assertRaisesRegex(ValueError, 'incomplete TRX inventory'):
            self.read()

    def test_trx_provenance_and_completion(self):
        summary = self.trx.find('./{*}ResultSummary')
        definition = self.trx.find('.//{*}TestMethod')
        counters = summary.find('{*}Counters')
        for node, field in [(summary, 'outcome'), (self.trx.find('.//{*}UnitTest'), 'name'),
                            (definition, 'adapterTypeName'), (definition, 'codeBase'), (definition, 'className'),
                            *((counters, field) for field in ('total', 'executed', 'error', 'aborted', 'timeout'))]:
            original = node.get(field)
            node.set(field, ('1' if original == '0' else '0') if node is counters else 'wrong')
            self.trx.write(self.args.trx, encoding='utf-8')
            with self.assertRaises(ValueError):
                receipts(self.args, self.suites)
            node.set(field, original)

    def native_rows(self):
        """Construct positive controls independently. These synthetic rows are never run evidence."""
        from import_fixtures import integrated_cases, foundation, REVISION
        from obligations import lookup, DIFFERENCES
        import shutil
        root = self.args.trx.parent / 'corpus'
        shutil.copytree(corpus, root)
        self.args.corpus = root
        self.args.native = self.args.trx.with_suffix('.jsonl')
        rows = []

        def emit(kind, **fields):
            rows.append(dict(version=1, type=kind, **fields))

        def sha(path):
            return hashlib.sha256(path.read_bytes()).hexdigest()

        def identity(kind):
            test = next(t for t in self.results if t.get('testName').startswith(kind + '('))
            return json.loads(test.findtext('./{*}Output/{*}StdOut'))['sha256']

        for check in MOUNTED_CHECKS:
            emit('check', id=check)
        for suite in ('adapter/markdown_subset.yaml', 'core/error_responses.yaml', 'core/rpc_functions.yaml'):
            for case in self.smoke[suite]:
                emit('passed', suite=suite, name=case['name'])
        for lane, cases in foundation(self.suites).items():
            if lane != 'contracts':
                for item in cases:
                    emit('passed', suite=item['suite'], name=item['case']['name'])
        emit('probe', id='inline-text', subject='Text', substitute='Card')
        emit('probe', id='media-policy', subject='media', substitute='none')
        emit('probe', id='local-activation', subject='Probe', substitute='none')
        for item in self.suites['core/accessibility.yaml']:
            emit('accessibility', name=item['name'])
        for _, name in DIFFERENCES:
            emit('boundary', name=name)
        for file in ('shared_calls.json', 'shared_views.json'):
            for item in json.loads((root / file).read_bytes()):
                if item['suite'] in ('core/functions.yaml', 'core/multi_catalog.yaml'):
                    continue
                for check in lookup(item['suite'], item['case']):
                    if file == 'shared_calls.json' or check in VIEW_EXPECTATIONS:
                        emit('shared', name=item['case']['name'], assertion=check, sha256=sha(root / file))
        for file in (root / 'catalogs/basic/v1/examples').glob('*.json'):
            emit('example', file=file.name, state='created', errors=[], mounted=True)
            emit('rendered', file=file.name, sha256=sha(file))

        def replay(path):
            case, = self.suites[path]
            turns = [turn['expectWire'] for turn in case['turns']]
            return dict(fixture=sha(root / 'conformance' / path),
                        parsed={f'{fmt}/{mode}': turns for fmt in case['formats'] for mode in ('stream', 'single')})

        missing = 'e2e/missing_surface_error.yaml'
        agent = root / 'agent-wire.json'
        agent.write_bytes(json.dumps(dict(revision=REVISION, **replay(missing))).encode())
        emit('agentWire', sha256=sha(agent))
        emit('passed', suite=missing, name='missing_surface_error')
        conversations = {}
        for ordinal, item in enumerate(integrated_cases(self.suites)):
            path = item['suite']
            if path.startswith('e2e/'):
                conversations[path] = replay(path)
                for mode, turns in conversations[path]['parsed'].items():
                    emit('transcript', name=item['case']['name'], mode=mode, turns=len(turns))
            if item['runner'] == 'mounted' or 'steps' in item['case']:
                emit('whole' if item['runner'] == 'mounted' else 'composed',
                     ordinal=ordinal, digest=fingerprint_for(item), status='passed')
        wire = root / 'conversations.json'
        wire.write_bytes(json.dumps(dict(revision=REVISION, conversations=conversations)).encode())
        emit('conversations', sha256=sha(wire))
        emit('lifetime')
        emit('production', sha256=identity('IntegratedTests.Production'))
        emit('fixtures', sha256=sha(HERE / 'smoke.json'))
        emit('completed', sha256=identity('CorpusTests.LoadedRenderer'))
        return rows

    def test_native_receipts_must_be_complete_unique_and_same_renderer(self):
        rows = self.native_rows()
        self.save()

        def submit(items, **kwargs):
            self.args.native.write_text(''.join(json.dumps(item) + '\n' for item in items), encoding='utf-8')
            return receipts(self.args, self.suites, **kwargs)

        proof = {}
        actual, failed = submit(rows, proof=proof)
        self.assertFalse(failed)
        self.assertEqual(726, len(actual))
        self.assertEqual(('mounted', 'passed'), proof['e2e/login_form_action.yaml', 'login_form_action', 'disclosure'])
        for kind in sorted({r['type'] for r in rows}):
            i = next(i for i, r in enumerate(rows) if r['type'] == kind)
            for change, items in [('remove', rows[:i] + rows[i+1:]), ('repeat', rows[:i+1] + rows[i:])]:
                with self.subTest(kind=kind, change=change), self.assertRaises(ValueError):
                    submit(items)
        with self.assertRaises(ValueError):
            submit([rows[1], rows[0], *rows[2:]])
        for kind, patch in [('passed', dict(suite='core/other.yaml')), ('probe', dict(id='unknown')),
                            ('probe', dict(subject='Card', substitute='Text')), ('boundary', dict(name='unknown')),
                            ('example', dict(mounted=False)), ('transcript', dict(turns=999)),
                            ('shared', dict(assertion='ordered-event')), ('whole', dict(ordinal=9999)),
                            ('composed', dict(digest='A'*43+'=')), ('whole', dict(digest='A'*43+'=')),
                            ('shared', dict(sha256='0'*64)), ('rendered', dict(sha256='0'*64)),
                            ('production', dict(sha256='0'*64)), ('fixtures', dict(sha256='0'*64)),
                            ('completed', dict(sha256='0'*64)), ('agentWire', dict(sha256='0'*64)),
                            ('conversations', dict(sha256='0'*64))]:
            i = next(i for i, r in enumerate(rows) if r['type'] == kind)
            with self.subTest(kind=kind, patch=patch), self.assertRaises(ValueError):
                submit(rows[:i] + [dict(rows[i], **patch)] + rows[i+1:])
        for kind in ('whole', 'composed'):
            i = next(i for i, r in enumerate(rows) if r['type'] == kind)
            for status in ('skipped', 'failed'):
                actual, _ = submit(rows[:i] + [dict(rows[i], status=status)] + rows[i+1:])
                self.assertEqual(1, list(actual.values()).count(status))
        # Even a real contract identity is not admissible on the mounted runner.
        case = json.loads(self.case.findtext('./{*}Output/{*}StdOut'))
        injected = dict(version=1, type='passed', suite='core/functions.yaml', name=case['name'])
        with self.assertRaisesRegex(ValueError, 'Unexpected or duplicate receipt'):
            submit([injected, *rows])


if __name__ == '__main__':
    corpus, source = map(Path, sys.argv[1:])
    unittest.main(argv=sys.argv[:1])
