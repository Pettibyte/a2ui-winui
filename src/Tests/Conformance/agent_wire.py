"""Run the pinned Python parser in a disposable archive. Usage: python -B agent_wire.py UPSTREAM CORPUS

Requires Python 3.12+, pytest and the pinned Python core and agent dependencies.
Only for a trusted source checkout. Unlike import_fixtures.py this executes SDK code.
"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
import tarfile
import tempfile

from import_fixtures import REVISION, encode
from inventory import inventory

SUITE = 'e2e/missing_surface_error.yaml'
CONVERSATIONS = ('e2e/login_form_action.yaml', 'e2e/newsletter_signup.yaml', 'e2e/restaurant_list_booking.yaml')


def parse(root, case):
    # Import only from the archived revision. The upstream conformance helpers
    # select the right parser and normalize adjacent text parts for comparison.
    for package in ('a2ui_core/src', 'a2ui_agent/src', 'a2ui_agent'):
        sys.path.insert(0, str(root / 'python' / package))
    from tests.conformance import test_e2e_conformance as sdk
    catalogs = sdk._load_scenario_catalogs(case)
    result = {}
    for name in case['formats']:
        parser = sdk._make_parser(name, catalogs)
        for mode in ('stream', 'single'):
            state = sdk.RendererState(catalogs)
            # The upstream parser needs a known catalog for a standalone update.
            # This seeds the agent only. Never send this create to the renderer.
            if case['name'] == 'missing_surface_error':
                state.apply([{'version': '1.0', 'createSurface': {
                    'surfaceId': 'missing', 'catalogId': catalogs[0].catalog_id}}])
            turns = []
            for turn in case['turns']:
                chunks = turn['modelChunks'][name]
                if mode == 'stream':
                    stream = parser.open_stream(state=state)
                    parts = [part for chunk in chunks for part in stream.feed(chunk)]
                    parts.extend(stream.close())
                else:
                    parts = parser.parse_response(''.join(chunks), state=state)
                wire = sdk._merge_text_parts([sdk._part_to_dict(part) for part in parts])
                if wire != turn['expectWire']:
                    raise ValueError(f'{name}/{mode}: unexpected parsed messages')
                turns.append(wire)
            result[f'{name}/{mode}'] = turns
    return result


def main():
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument('upstream', type=Path)
    cli.add_argument('corpus', type=Path)
    args = cli.parse_args()
    corpus = args.corpus.resolve()
    suites, _ = inventory(corpus)
    case, = suites[SUITE]
    fixture = corpus / 'conformance' / SUITE
    with tempfile.TemporaryDirectory() as temp:
        root = Path(temp)
        archive = root / 'sdk.tar'
        subprocess.run(['git', '-C', args.upstream, '-c', 'core.autocrlf=false', 'archive', '-o', archive,
                        REVISION, 'python/a2ui_core', 'python/a2ui_agent', 'catalogs', 'specification',
                        'conformance'], check=True)
        with tarfile.open(archive) as source:
            source.extractall(root, filter='data')
        if (root / 'conformance' / SUITE).read_bytes() != fixture.read_bytes():
            raise ValueError('Agent and renderer fixture mismatch')
        original = Path.cwd()
        try:
            os.chdir(root)
            parsed = parse(root, case)
            conversations = {}
            for path in CONVERSATIONS:
                scenario, = suites[path]
                data = (corpus / 'conformance' / path).read_bytes()
                if (root / 'conformance' / path).read_bytes() != data:
                    raise ValueError(f'Agent and renderer fixture mismatch: {path}')
                conversations[path] = dict(fixture=hashlib.sha256(data).hexdigest(), parsed=parse(root, scenario))
                print('Verified', path, len(scenario['turns']), 'turns per mode')
        finally:
            os.chdir(original)
    receipt = {'revision': REVISION, 'fixture': hashlib.sha256(fixture.read_bytes()).hexdigest(), 'parsed': parsed}
    with (corpus / 'agent-wire.json').open('x', encoding='utf-8', newline='\n') as output:
        output.write(encode(receipt))
    with (corpus / 'conversations.json').open('x', encoding='utf-8', newline='\n') as output:
        output.write(encode(dict(revision=REVISION, conversations=conversations)))
    print('Verified agent transcripts:', ', '.join(parsed))


if __name__ == '__main__':
    main()
