"""Negative receipt tests. Run python -B Tests/Conformance/test_report.py CORPUS CORPUS.trx."""
from argparse import Namespace
from pathlib import Path
import sys
import hashlib
import tempfile
import unittest
import xml.etree.ElementTree as ET

import json
from report import HERE, MOUNTED_CHECKS, inventory, receipts, validate_row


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

    def read(self):
        self.trx.write(self.args.trx, encoding='utf-8')
        return receipts(self.args, self.suites)

    def test_agent_replay_requires_all_formats_turns_and_matching_bytes(self):
        from report import REVISION, verify_agent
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
            return 'AGENT-WIRE: ' + hashlib.sha256(raw).hexdigest()

        line = store()
        self.assertEqual(set(), verify_agent(root, self.suites, []))
        self.assertEqual({(path, 'missing_surface_error')}, verify_agent(root, self.suites, [line]))
        for lines in ([line, line], [line + '0']):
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
        from report import foundation_report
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
        from report import foundation_report, VIEW_EXPECTATIONS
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
        from report import foundation_report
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
        with self.assertRaisesRegex(ValueError, 'Missing contract checks.*RejectedDispatcher'):
            self.read()

    def test_partial_binding_skip_never_passes_a_case(self):
        test = next(t for t in self.results if t.attrib['testName'].startswith('CorpusTests.SharedBinding('))
        test.attrib['outcome'] = 'NotExecuted'
        self.trx.write(self.args.trx, encoding='utf-8')
        proof = {}
        actual, failed = receipts(self.args, self.suites, proof=proof)
        self.assertTrue(failed)
        key, = [key for key, (_, status) in proof.items() if status == 'skipped']
        self.assertNotIn(key[:2], actual)

    def test_shared_call_proves_only_the_named_observations(self):
        test = next(t for t in self.results if t.attrib['testName'].startswith('SharedCallTests.Arguments(')
                    and 'catalogless-index' in t.attrib['testName'])
        name = test.attrib['testName']
        case = ('core/multi_catalog.yaml', 'test_multi_catalog_format_string_index_and_catalog_call_without_default')
        for outcome, status in [('Passed', 'passed'), ('NotExecuted', 'skipped'), ('Failed', 'failed')]:
            test.attrib['outcome'] = outcome
            self.trx.write(self.args.trx, encoding='utf-8')
            proof = {}
            actual, failed = receipts(self.args, self.suites, proof=proof)
            self.assertEqual(status != 'passed', failed)
            self.assertNotIn(case, actual)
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
        self.trx.write(self.args.trx, encoding='utf-8')
        gallery = {}
        _, failed = receipts(self.args, self.suites, gallery=gallery)
        self.assertTrue(failed)
        row = gallery[test.attrib['testName'].split('"')[1]]
        self.assertEqual(('passed', 'skipped', None, 'unverified'),
                         (row['parse'], row['schema'], row['state'], row['rendering']))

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
        with self.assertRaisesRegex(ValueError, 'Missing receipts'):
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

    def test_native_receipts_must_be_complete_unique_and_same_renderer(self):
        identity = next(t.attrib['testName'] for t in self.results if t.attrib['testName'].startswith('CorpusTests.LoadedRenderer('))
        digest = ''.join(identity.split('"')[1::2])
        lines = [f'PASS: {s} {c["name"]}' for s in ('adapter/markdown_subset.yaml', 'core/error_responses.yaml',
                 'core/rpc_functions.yaml') for c in self.smoke[s]]
        lines += ['PASS: ' + row['suite'] + ' ' + row['case']['name']
                  for lane in ('processor', 'routing', 'actions', 'outbound', 'text', 'nodes', 'timing', 'inbound', 'rpc_ui')
                  for row in json.loads((corpus / (lane + '.json')).read_bytes())]
        lines += ['PASS: ' + name for name in MOUNTED_CHECKS]
        card = 'SHARED: inline-text real=Text substitutes=Card'
        lines.append(card)
        lines += [f'EXAMPLE: {p.name} state=created errors= mounted=True' for p in
                  (corpus / 'catalogs/basic/v1/examples').glob('*.json')]
        lines.append('FIXTURES: ' + hashlib.sha256((HERE / 'smoke.json').read_bytes()).hexdigest())
        lines.append('COMPLETED: ' + digest)
        self.args.native = self.args.trx.with_suffix('.log')
        self.args.native.write_text('\n'.join(lines), encoding='utf-8')
        self.assertFalse(self.read()[1])
        view = 'SHARED: login_form_action disclosure ' + hashlib.sha256((corpus / 'shared_views.json').read_bytes()).hexdigest()
        self.args.native.write_text('\n'.join(lines + [view]), encoding='utf-8')
        proof = {}
        actual, failed = receipts(self.args, self.suites, proof=proof)
        self.assertFalse(failed)
        key = ('e2e/login_form_action.yaml', 'login_form_action', 'disclosure')
        self.assertEqual(('mounted', 'passed'), proof[key])
        self.assertNotIn(key[:2], actual)
        recovery = 'SHARED: test_validation_result_reactive_recovery_on_data_update recovery'
        current = recovery + ' ' + hashlib.sha256((corpus / 'shared_calls.json').read_bytes()).hexdigest()
        self.args.native.write_text('\n'.join(lines + [current]), encoding='utf-8')
        self.assertFalse(self.read()[1])
        for invalid in ([recovery], [recovery + ' ' + '0' * 64], [view, view], [view + '0'],
                        [view.replace('disclosure', 'ordered-event')]):
            self.args.native.write_text('\n'.join(lines + invalid), encoding='utf-8')
            with self.assertRaisesRegex(ValueError, 'Unknown or duplicate shared receipt'):
                self.read()
        # A matching name on the wrong runner cannot replace a missing contract.
        regex = json.loads((corpus / 'regex.json').read_bytes())
        index = int(self.case.attrib['testName'].split('ordinal: ')[1].split(',')[0])
        injected = 'PASS: core/functions.yaml ' + regex[index]['name']
        parent = self.trx.find('.//{*}Results')
        parent.remove(self.case)
        self.args.native.write_text('\n'.join([injected, *lines]), encoding='utf-8')
        with self.assertRaisesRegex(ValueError, 'Unexpected or duplicate receipt'):
            self.read()
        parent.append(self.case)
        for bad in [[], lines[1:], lines[:-1], lines + lines[:1], lines + ['PASS: core/other.yaml unknown'],
                    lines + [card], lines + ['SHARED: unknown'],
                    [line.replace('real=Text substitutes=Card', 'real=Card substitutes=Text') for line in lines],
                    lines + ['PASS: core/adapter_conformance.yaml single_message_v10_surface_render'],
                    lines + ['BOUNDARY ONLY: test_unknown_exception'],
                    [line for line in lines if line != 'PASS: mounted Lin'],
                    [line for line in lines if not line.startswith('FIXTURES:')],
                    [line.replace('mounted=True', 'mounted=False') for line in lines],
                    lines[:-1] + ['COMPLETED: ' + '0' * 64]]:
            self.args.native.write_text('\n'.join(bad), encoding='utf-8')
            with self.assertRaises(ValueError):
                self.read()


if __name__ == '__main__':
    corpus, source = map(Path, sys.argv[1:])
    unittest.main(argv=sys.argv[:1])
