"""Exercise incremental Release builds: python -B test_modes.py CORPUS NEW_RESULTS."""
import argparse
from pathlib import Path
import shutil
import subprocess
import sys
import xml.etree.ElementTree as ET

from acceptance import HERE
from baseline import offline


def run(corpus, output):
    output.mkdir(exist_ok=False)
    project = HERE.parent / 'Contract.Tests'

    def test(label, root=None, *, stale=False, rejection=None):
        command = ['dotnet', 'test', str(project), '-c', 'Release',
                   '--results-directory', str(output), '--logger', f'trx;LogFileName={label}.trx']
        if root:
            command.append(f'-p:A2UICorpus={root}')
        if stale:
            command.append('--no-build')
        print(label, command, flush=True)
        log = output / (label + '.log')
        with log.open('xb') as stream:
            result = subprocess.run(command, stdout=stream, stderr=subprocess.STDOUT)
        trx = output / (label + '.trx')
        if rejection:
            if not result.returncode or rejection not in log.read_text(errors='replace') or trx.exists():
                raise AssertionError(f'Expected {rejection} before tests: {log}')
            return
        result.check_returncode()
        if root:
            subprocess.run([sys.executable, '-B', '-X', 'utf8', str(HERE / 'report.py'),
                            str(root), str(trx), str(output / (label + '.jsonl'))], check=True)
        else:
            offline(trx)

    test('offline')
    # A repeated passing theory with the correct ID and total must still fail.
    tree = ET.parse(output / 'offline.trx')
    rows = [t.find('./{*}Output/{*}StdOut') for t in tree.findall('./{*}Results/{*}UnitTestResult')
            if t.get('testName').startswith('emailTests.FixtureBoundaries')]
    rows[1].text = rows[0].text
    replay = output / 'negative-replay.trx'
    tree.write(replay, encoding='utf-8')
    try:
        offline(replay)
    except ValueError as error:
        if 'duplicate card inputs' not in str(error):
            raise
    else:
        raise AssertionError('Repeated offline card input accepted')

    test('missing', output / 'missing', rejection='corpus missing or incomplete')
    invalid = output / 'invalid'
    shutil.copytree(corpus, invalid)
    (invalid / 'integrated.json').write_text('[]')
    test('invalid', invalid, rejection='Stale or malformed projection')
    test('stale-offline', corpus, stale=True, rejection='validation mode changed')
    test('expanded', corpus)
    test('stale-expanded', stale=True, rejection='validation mode changed')
    test('offline-again')
    print('Both mode transitions and rejection controls passed.')


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('corpus', type=Path)
    parser.add_argument('output', type=Path)
    args = parser.parse_args()
    run(args.corpus.resolve(), args.output.resolve())
