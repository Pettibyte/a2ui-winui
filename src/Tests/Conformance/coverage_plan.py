"""Local phase and runner policy for the locked corpus. Use classify(suite, case)."""
import re

from obligations import DIFFERENCES, lookup

PURE = set('required length numeric email and or not formatNumber formatCurrency formatDate pluralize'.split())
CONTROLS = set('Icon Divider Image Video AudioPlayer Row Column List Card Tabs Modal Button TextField CheckBox ChoicePicker Slider DateTimeInput'.split())
MOUNTED = {'adapter_conformance', 'accessibility', 'markdown_subset', 'node_resolution', 'error_responses',
           'message_processor_v0_8', 'message_processor_v1_0', 'message_processor_scaling', 'rpc_functions',
           'agent_function_routing', 'actions', 'validation_result', 'index_function', 'add_catalog',
           'composition_constraints', 'reserved_keys', 'url_security_policy'}
CONTRACT = {'agent_to_renderer', 'catalog', 'common_types', 'data_deletion', 'data_model_pointers',
            'expressions', 'functions', 'multi_catalog', 'validator_v0_8', 'validator_v1_0'}


def fields(node, key):
    if isinstance(node, list):
        for item in node:
            yield from fields(item, key)
    elif isinstance(node, dict):
        for name, item in node.items():
            if name == key and isinstance(item, str):
                yield item
            yield from fields(item, key)


def protocol(suite, case):
    version = case.get('protocolVersion') or (case.get('catalog') or {}).get('protocolVersion')
    if version:
        return version
    if suite.endswith('_v0_8.yaml'):
        return 'v0.8'
    if suite.endswith('_v0_9.yaml'):
        return 'v0.9'
    if suite.endswith('_v1_0.yaml') or case['name'].startswith('test_v10_'):
        return '1.0'
    if suite in ('core/multi_catalog.yaml', 'core/expressions.yaml'):
        versions = {msg.get('version') for step in case.get('steps', []) for msg in step.get('payload', [])
                    if isinstance(msg, dict)}
        if versions == {'1.0'}:
            return '1.0'
    if suite == 'core/url_security_policy.yaml' and not version:
        return 'shared'
    if suite == 'core/node_resolution.yaml':
        return case['_nodeVersion']
    if suite == 'core/actions.yaml' and case['name'] in {
            'test_action_event_with_data_binding', 'test_action_event_with_relative_scope',
            'test_action_direct_name_shorthand'}:
        return 'v0.9'  # Bare path bindings or direct name, not 1.0 @path/event.
    if case['name'] == 'test_catalog_from_json_override_catalog_id':
        return case['expect']['protocolVersion']
    if suite in {'core/expressions.yaml', 'core/functions.yaml', 'core/actions.yaml', 'core/catalog.yaml',
                 'core/node_resolution.yaml', 'core/multi_catalog.yaml', 'adapter/markdown_subset.yaml'}:
        return 'shared'
    raise ValueError(f'Unclassified protocol: {suite} {case["name"]}')


def classify(suite, case):
    version = protocol(suite, case)
    group = suite.split('/')[-1].removesuffix('.yaml')
    result = {'suite': suite, 'case': case['name'], 'protocol': version, 'behavior': case['action'],
              'phase': '1B', 'runner': 'mounted', 'requires': [],
              'fullPhase': '1B', 'difference': None, 'shared': []}
    if group == 'node_resolution':
        result['catalog'] = case['_nodeFixture']['catalog']
        result['fixture'] = case['fixture']
    if version in ('v0.9', 'v0.9.1'):
        result.update(phase='not applicable', fullPhase=None, runner=None)
        return result
    if version not in ('shared', '1.0', 'v0.8'):
        raise ValueError(f'Unknown version: {version}')
    if group == 'message_processor_v0_8' and case['name'] == 'test_v08_data_model_update_path_and_value_map':
        result['runner'] = 'contract'
    elif group == 'expressions' and case['action'] == 'validate':
        result['runner'] = 'mounted'
    elif group == 'functions' and case.get('function') == 'openUrl':
        result['runner'] = 'mounted'
    elif group in CONTRACT:
        result['runner'] = 'contract'
    elif not suite.startswith('e2e/') and group not in MOUNTED:
        raise ValueError(f'Unclassified suite: {suite}')
    # Only defer direct pure-function behavior. A shared evaluator, wire, slot or
    # permission check stays required even when its complete UI needs later cards.
    if group == 'functions' and case.get('function') in PURE:
        nested = set(fields(case['args'], '@call'))
        result['requires'] = sorted({case['function']} | (nested & PURE))
        if not nested and not any(fields(case['args'], '@path')):
            result['phase'] = '2'
    elif group in ('functions', 'validation_result', 'adapter_conformance', 'accessibility') or suite.startswith('e2e/') or (
            group in ('expressions', 'multi_catalog') and case['action'] == 'validate'):
        calls = set(fields(case, '@call'))
        for value in fields(case, 'value'):
            if '${' in value:
                calls.update(re.findall(r'\b(\w+)\(', value))
        dependencies = calls & PURE
        if group in ('multi_catalog', 'adapter_conformance', 'accessibility') or suite.startswith('e2e/'):
            dependencies.update(set(fields(case, 'component')) & CONTROLS)
        result['requires'] = sorted(dependencies)
    key = suite, case['name']
    result['shared'] = list(lookup(suite, case))
    if key in DIFFERENCES:
        result.update(fullPhase=None, difference=DIFFERENCES[key])
    elif result['shared'] or result['phase'] == '2':
        result['fullPhase'] = '3'
        result['requires'] = sorted(set(result['requires']) | (set(fields(case, 'component')) & CONTROLS))
        if not result['requires']:
            raise ValueError(f'Missing later implementation: {key}')
    elif key == ('core/functions.yaml', 'test_function_invalid_argument_schema_error'):
        result['requires'] = []  # Schema rejection precedes dispatch.
    elif result['requires']:
        raise ValueError(f'Unmapped shared assertion: {key}')
    return result
