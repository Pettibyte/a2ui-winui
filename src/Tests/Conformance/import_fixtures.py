"""Verify pinned Git blobs and export the offline WinUI test oracle.

Usage: python import_fixtures.py <upstream-checkout> <new-output-directory>
Requires Python 3.10+ and PyYAML 6.0.3. Never runs code in the source tree.
Use --refresh only when reviewing a new pin; check in the lock, license and smoke set.
"""
import argparse
import hashlib
import io
import math
import json
from pathlib import Path
import subprocess
import tarfile

import yaml

HERE = Path(__file__).resolve().parent
REVISION = json.loads((HERE / 'upstream.lock.json').read_bytes())['revision']
ROOTS = ['LICENSE', 'conformance/core', 'conformance/adapter', 'conformance/e2e',
         'conformance/test_data', 'conformance/allowed_skips.yaml',
         'conformance/manifest_corpora.json', 'conformance/executed_case_manifest.schema.json',
         'specification/v0_8/json', 'specification/v1_0/json', 'specification/v1_0/test',
         'catalogs/basic/v1/catalog.json', 'catalogs/basic/v1/examples',
         'catalogs/basic/v0_9/catalog.json', 'catalogs/basic/v0_9_1/catalog.json',
         'catalogs/mcp/v1/catalog.json', 'catalogs/foundation/v1/catalog.json', 'catalogs/vegachart/v1/catalog.json']
ACTIONS = set('''validate evaluate_function process_messages parse_expression_template from_json
    data_model route_agent_function handle_rpc render_surface resolve_nodes validate_common_type
    dispatch_action resolve_path round_trip derive e2e_scenario accessibility_check
    get_renderer_capabilities render_markdown select_catalog validation_schema
    get_renderer_data_model agent_to_renderer_schema to_json common_types_schema measure_growth
    url_policy_check url_policy_resolution url_policy_entries url_policy_catalog url_redact'''.split())
OPERATIONS = set('''get set process_messages set_data update_components user_input user_gesture delete
    write invoke dispose unmount_surface remove_component programmatic_invoke mutate_input'''.split())
SMOKE = {
    'core/error_responses.yaml': [
        'test_error_response_create_surface_duplicate_surface_id',
        'test_error_response_update_components_unknown_surface',
        'test_error_response_update_data_model_unknown_surface',
        'test_error_response_update_data_model_invalid_json_pointer',
        'test_error_response_delete_surface_missing_surface_id',
        'test_error_response_call_renderer_function_missing_call_function',
        'test_error_response_call_renderer_function_non_object_args',
        'test_error_response_call_renderer_function_missing_catalog_id'],
    'core/rpc_functions.yaml': [
        'test_rpc_call_renderer_function_success',
        'test_rpc_call_renderer_function_invalid_payload_missing_call_function',
        'test_rpc_call_renderer_function_invalid_payload_non_object_args',
        'test_rpc_call_renderer_function_invalid_payload_missing_catalog_id',
        'test_rpc_call_renderer_function_nested_agent_only_allowed',
        'test_rpc_call_renderer_function_execution_exception',
        'test_rpc_call_renderer_function_agent_only_boundary',
        'test_rpc_agent_function_response_unknown_call_id_ignored',
        'test_rpc_call_renderer_function_with_surface_id_and_dynamic_args',
        'test_rpc_call_renderer_function_without_surface_id_isolated_data_model'],
    'e2e/missing_surface_error.yaml': None,
    'core/data_model_pointers.yaml': None,
    'core/data_deletion.yaml': None,
    'core/message_processor_v0_8.yaml': ['test_v08_multiple_conflicting_update_types_error',
                                       'test_v08_data_model_update_path_and_value_map'],
    'core/message_processor_v1_0.yaml': ['test_unsupported_protocol_version_error',
                                       'test_v10_create_surface_inline_initialization'],
    'core/validator_v1_0.yaml': ['test_v10_multiple_action_envelope_error',
                               'test_v10_invalid_json_pointer_path_error'],
    'core/adapter_conformance.yaml': ['single_message_v10_surface_render'],
    'adapter/markdown_subset.yaml': ['emphasis_and_strong', 'headings', 'lists', 'inline_code',
                                     'raw_html_shown_as_text', 'image_syntax_not_rendered_as_image',
                                     'link_rendered_as_text_without_target'],
}


def encode(value):
    return json.dumps(value, ensure_ascii=False, allow_nan=False, indent=2) + '\n'


def read_blobs(repo, revision=REVISION):
    # Read the committed bytes, not CRLF-converted or locally edited files.
    archive = subprocess.check_output(['git', '-C', repo, '-c', 'core.autocrlf=false',
                                       'archive', '--format=tar', revision, *ROOTS])
    with tarfile.open(fileobj=io.BytesIO(archive)) as tar:
        return {entry.name: tar.extractfile(entry).read() for entry in tar if entry.isfile()}


def discover(files, *, issues=None):
    manifest = json.loads(files['conformance/manifest_corpora.json'])
    patterns = [pattern for policy in ('core', 'adapter', 'e2e') for pattern in manifest[policy]['include']]
    suites = {}
    seen = set()
    for path, data in files.items():
        if not path.startswith(('conformance/core/', 'conformance/adapter/', 'conformance/e2e/')) or not path.endswith('.yaml'):
            continue
        suite = path.removeprefix('conformance/')
        if not any(Path(suite).match(pattern) for pattern in patterns):
            if issues is None:
                raise ValueError(f'Unmapped suite: {suite}')
            issues.append(f'Unmapped suite: {suite}')
        cases = yaml.safe_load(data)
        if not isinstance(cases, list) or not cases:
            raise ValueError(f'Empty or unrecognized suite: {suite}')
        for case in cases:
            if suite == 'core/node_resolution.yaml':
                # These cases have no protocolVersion. Resolve the pinned fixture,
                # not the bare spelling of a binding or the case's English name.
                fixture = yaml.safe_load(files['conformance/' + case['fixture']])
                catalog = fixture['catalog']
                if catalog == '../catalogs/basic/v0_9_1/catalog.json':
                    legacy = json.loads(files['catalogs/basic/v0_9_1/catalog.json'])
                    if legacy['catalogId'] != 'https://a2ui.org/specification/v0_9/catalogs/basic/catalog.json':
                        raise ValueError('Unexpected legacy node catalog')
                    version = 'v0.9.1'
                elif catalog == '../catalogs/basic/v1/catalog.json':
                    version = json.loads(files['catalogs/basic/v1/catalog.json'])['protocolVersion']
                else:
                    version = json.loads(files['conformance/' + catalog])['protocolVersion']
                if 'protocolVersion' in case and case['protocolVersion'] != version:
                    raise ValueError(f'Conflicting node protocol: {case["name"]}')
                case['_nodeFixture'] = fixture
                case['_nodeVersion'] = version
            key = (suite, case['name'])
            if not case['name'] or key in seen:
                raise ValueError(f'Empty or duplicate case: {key}')
            seen.add(key)
            if case['action'] not in ACTIONS:
                if issues is None:
                    raise ValueError(f'Unknown action in {key}: {case["action"]}')
                issues.append(f'Unknown action: {case["action"]} in {key}')
            for step in case.get('steps', []):
                if 'op' in step and step['op'] not in OPERATIONS:
                    if issues is None:
                        raise ValueError(f'Unknown operation in {key}: {step["op"]}')
                    issues.append(f'Unknown operation: {step["op"]} in {key}')
        suites[suite] = cases
    if not suites:
        raise ValueError('No cases discovered')
    return suites


def tagged(value):
    # JSON has no nonfinite numeric literals. Keep type and sign through import,
    # then restore the actual numeric value in the host before evaluation.
    if isinstance(value, float) and not math.isfinite(value):
        return {'$yamlFloat': str(value)}
    if isinstance(value, list):
        return [tagged(v) for v in value]
    if isinstance(value, dict):
        if '$yamlFloat' in value:
            raise ValueError('Reserved fixture marker collision')
        return {key: tagged(v) for key, v in value.items()}
    return value


def foundation(suites):
    """Select whole cases, not individual assertions. Keep adapter proof separate."""
    from coverage_plan import classify
    topology = {r['case']['name'] for r in topology_cases(suites)}
    result = {'contracts': [], 'processor': [], 'routing': [], 'actions': [], 'outbound': [], 'text': [], 'nodes': [], 'timing': [], 'inbound': [], 'rpc_ui': [], 'urlSecurity': []}
    for path, cases in suites.items():
        for case in cases:
            if classify(path, case)['phase'] == 'not applicable':
                continue
            group = Path(path).stem
            lane = None
            if group == 'functions' and case.get('function') == 'openUrl' and not case.get('protocolVersion'):
                lane = 'actions'
            elif group == 'functions' and (
                    case.get('function') == 'formatString' and case.get('protocolVersion') == '1.0' and 'expectError' in case
                    or case.get('function') == 'readSessionToken'
                    or case.get('function') == 'regex' and not case.get('protocolVersion')
                    or case['name'] == 'test_function_invalid_argument_schema_error'):
                lane = 'contracts'
            elif group == 'message_processor_scaling' and max(case['sizes']) + 1 <= 2000:
                lane = 'timing'
            elif group == 'node_resolution':
                lane = 'nodes'
            elif group == 'reserved_keys' or group == 'error_responses' and case['name'] not in SMOKE[path]:
                lane = 'processor'
            elif group == 'validation_result' and case['name'] in (
                    'test_validation_result_non_boolean_valid_fails',
                    'test_validation_result_warning_and_info_non_blocking'):
                lane = 'text'
            elif group == 'index_function' or (group == 'expressions' and case['action'] == 'validate'
                                              and case['name'] != 'test_expression_parser_nested_function_call'):
                lane = 'text'
            elif group in ('validator_v1_0', 'validator_v0_8') and case['name'] not in topology and case['name'] not in (
                    'test_v10_multiple_action_envelope_error',
                    'test_v10_invalid_json_pointer_path_error'):
                lane = 'contracts'
            elif group == 'rpc_functions' and any(key.startswith('ui') for key in case['args']):
                lane = 'rpc_ui'
            elif (group == 'rpc_functions' and case['name'] not in SMOKE[path]
                  and case['args'].get('message', {}).get('callRendererFunction')
                  and (not case['args'].get('userActivationPresent') or
                       case.get('expect', {}).get('response', {}).get('rendererFunctionResponse', {}).get('error', {}).get('code') == 'INVALID_FUNCTION_CALL')):
                lane = 'inbound'
            elif group == 'rpc_functions' and 'outboundCall' in case['args']:
                lane = 'outbound'
            elif group == 'actions':
                lane = 'actions'
            elif group == 'agent_function_routing':
                lane = 'routing'
            elif group in ('common_types', 'agent_to_renderer'):
                lane = 'contracts'
            elif group == 'multi_catalog' and case['action'] == 'select_catalog':
                lane = 'contracts'
            elif group == 'catalog' and case['action'] in ('from_json', 'derive', 'round_trip', 'to_json', 'validation_schema'):
                lane = 'contracts'
            elif group == 'url_security_policy':
                lane = 'urlSecurity'
            elif group in ('message_processor_v1_0', 'message_processor_v0_8', 'add_catalog', 'composition_constraints'):
                if case['name'] not in ('test_v08_data_model_update_path_and_value_map',
                                         'test_v10_get_renderer_data_model_filters_by_surface_protocol_version'):
                    lane = 'processor'
            if lane:
                result[lane].append({'suite': path, 'case': tagged(case)})
    return result


def boundary_cases(suites):
    """Keep contrary expectations intact. These safety probes never earn case receipts."""
    from obligations import DIFFERENCES
    cases = [case for suite, name in DIFFERENCES for case in suites[suite] if case['name'] == name]
    if len(cases) != len(DIFFERENCES):
        raise ValueError('Recheck scope conflicts against the upstream pin')
    return cases


def shared_views(suites):
    """Pinned mounted inputs only. Conversation wire is decoded independently of the expected turns."""
    adapter = 'core/adapter_conformance.yaml'
    rows = [{'suite': adapter, 'case': case} for case in suites[adapter]
            if case['name'] != 'single_message_v10_surface_render']
    for name in ('login_form_action', 'newsletter_signup', 'restaurant_list_booking'):
        suite = f'e2e/{name}.yaml'
        case, = suites[suite]
        turns = []
        for turn in case['turns']:
            chunks = ''.join(turn['modelChunks']['direct_json'])
            payload = chunks.split('<a2ui-json>')[1].split('</a2ui-json>')[0]
            messages = json.loads(payload)
            if messages != [m for part in turn['expectWire'] for m in part.get('a2ui', [])]:
                raise ValueError(f'Mismatched decoded inputs: {suite}')
            turns.append(dict(messages=messages, **{k: turn[k] for k in
                         ('uiOps', 'expectViewTree', 'expectDataModel', 'expectOutbound') if k in turn}))
        rows.append({'suite': suite, 'case': {'name': case['name'], 'turns': turns}})
    return rows


def shared_calls(suites):
    """Pinned inputs only. Never send these rows to a whole-case lane."""
    from obligations import lookup
    paths = ('core/functions.yaml', 'core/multi_catalog.yaml', 'core/expressions.yaml', 'core/validation_result.yaml')
    return [{'suite': path, 'case': case} for path in paths for case in suites[path]
            if lookup(path, case) not in ([], ['bound-arguments'])]


def binding_cases(suites):
    return [case for case in suites['core/functions.yaml']
            if case.get('protocolVersion') == '1.0'
            and isinstance(case.get('args', {}).get('value'), dict)
            and '@path' in case['args']['value']]


def format_cases(suites):
    # Catalog lookup, including no default, must run through the production evaluator.
    return [case for case in suites['core/functions.yaml']
            if case.get('function') == 'formatString' and case.get('protocolVersion') in (None, '1.0')
            and 'expect' in case and '${pluralize(' not in case['args']['value']]


def topology_cases(suites):
    # Closed-document standard catalogs only. Detailed renderer error envelopes
    # and custom schemas require separate drivers, not partial comparisons.
    result = []
    for suite in ('core/validator_v0_8.yaml', 'core/validator_v1_0.yaml'):
        for case in suites[suite]:
            if 'catalog' in case or not case.get('strictMode'):
                continue
            if not case['name'].split('_', 2)[-1].startswith((
                'topology_', 'incremental_', 'multi_surface_', 'component_nesting_depth_',
                'data_model_nesting_depth_', 'nested_function_calls_', 'child_list_template_',
                'update_data_model_invalid_path_', 'invalid_data_model_path_', 'invalid_child_type_')):
                continue
            result.append({'suite': suite, 'case': case})
    return result


def integrated_cases(suites):
    """Whole scenarios only. Never reuse a shared probe as the complete oracle."""
    from coverage_plan import classify
    return [dict(suite=path, case=case, runner=entry['runner'])
            for path, cases in suites.items() for case in cases
            if (entry := classify(path, case))['fullPhase'] == '3']


def projections(suites):
    """All derived corpus bytes are checked before compiling an expanded runner."""
    functions = suites['core/functions.yaml']
    return {
        **foundation(suites), 'topology': topology_cases(suites),
        'accessibility': suites['core/accessibility.yaml'], 'boundaries': boundary_cases(suites),
        'shared_views': shared_views(suites), 'shared_calls': shared_calls(suites),
        'bindings': binding_cases(suites), 'format': format_cases(suites),
        'regex': [c for c in functions if c.get('function') == 'regex' and c.get('protocolVersion') == '1.0'],
        'expressions': [c for c in suites['core/expressions.yaml'] if c['action'] == 'parse_expression_template'],
        'integrated': integrated_cases(suites),
        'case-index': {suite: [case['name'] for case in cases] for suite, cases in suites.items()},
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('repo', type=Path)
    parser.add_argument('output', type=Path)
    parser.add_argument('--refresh', action='store_true')
    args = parser.parse_args()
    if yaml.__version__ != '6.0.3':
        parser.error('Expected PyYAML 6.0.3')
    if args.output.resolve().is_relative_to(args.repo.resolve()):
        parser.error('Output must be outside the read-only reference')
    files = read_blobs(args.repo)
    suites = discover(files)
    examples = [path for path in files if path.startswith('catalogs/basic/v1/examples/') and path.endswith('.json')]
    counts = {suite: len(cases) for suite, cases in suites.items()}
    lock = {'source': 'https://github.com/a2ui-project/a2ui', 'revision': REVISION,
            'examples': len(examples), 'suites': counts,
            'sha256': {path: hashlib.sha256(data).hexdigest() for path, data in sorted(files.items())}}
    smoke = {suite: [case for case in suites[suite] if names is None or case['name'] in names]
             for suite, names in SMOKE.items()}
    if any(len(smoke[suite]) != len(names) for suite, names in SMOKE.items() if names is not None):
        raise ValueError('Missing smoke cases')
    catalog = json.loads(files['catalogs/basic/v1/catalog.json'])
    common = json.loads(files['specification/v1_0/json/common_types.json'])['$defs']
    # Project just the local schema vocabulary. No remote references are fetched at runtime.
    def compact(node):
        if isinstance(node, list):
            return [compact(item) for item in node]
        if not isinstance(node, dict):
            return node
        return {key: compact(value) for key, value in node.items()
                if not (key in ('description', 'title', 'instructions') and isinstance(value, str))}
    schema = compact({key: catalog[key] for key in ('catalogId', 'protocolVersion', 'components', 'functions')})
    schema['types'] = compact({key: common[key] for key in (
        'ComponentCommon', 'Checkable', 'ChildList', 'Child', 'ComponentId', 'CheckRule', 'Action',
        'DynamicString', 'DynamicStringList', 'DynamicBoolean', 'DynamicNumber', 'DynamicValue',
        'DataBinding', 'IndexSystemFunction', 'AccessibilityAttributes')})
    schema['types']['Weight'] = compact(catalog['$defs']['Weight'])
    # Preserve the unbundled authoring documents for catalog export. Never import
    # validation-schema goldens as runtime resources.
    sources = {'1.0': catalog, 'v0.8': json.loads(files['specification/v0_8/json/standard_catalog_definition.json'])}
    for name, content in [('../../Protocol/Basic.schema.json', encode(schema)),
                          ('../../Protocol/CatalogSources.json', encode(sources)),
                          ('upstream.lock.json', encode(lock)), ('smoke.json', encode(smoke)),
                          ('LICENSE.upstream', files['LICENSE'].decode().replace('\r\n', '\n'))]:
        path = HERE / name
        if args.refresh:
            path.write_text(content, encoding='utf-8', newline='\n')
        elif path.read_text(encoding='utf-8') != content:
            raise ValueError(f'{name} differs from the pinned source')
    # Keep case bodies in YAML: agent_function_routing uses real .nan and .inf negatives.
    args.output.mkdir(parents=True, exist_ok=False)
    for name, data in files.items():
        target = args.output / name
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_bytes(data)
    for name, value in projections(suites).items():
        (args.output / (name + '.json')).write_bytes(encode(value).encode())
    print(f'Imported {len(files)} files, {len(examples)} Basic examples, {sum(counts.values())} cases in {len(suites)} suites. No cases executed.')


if __name__ == '__main__':
    main()
