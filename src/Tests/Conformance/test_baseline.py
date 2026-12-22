"""Baseline regression tests: python -B test_baseline.py CORPUS."""
from copy import deepcopy
from pathlib import Path
import shutil
import sys
import tempfile
import unittest
from unittest.mock import patch

from acceptance import (HERE, canonical, check_partition, check_tests, digest, inventory_digest,
                        load, read)
from baseline import approved, changes, propose, review_files
from import_fixtures import discover, REVISION
from inventory import inventory


class BaselineTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.base = approved()
        cls.files = {name: (corpus / name).read_bytes() for name in cls.base['sources']}

    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name) / 'Conformance'
        self.root.mkdir()
        for name in ('acceptance.lock.json', 'upstream.lock.json', 'catalog.json',
                     'cases.jsonl', 'offline.jsonl', 'expanded.jsonl', 'windows-fixtures.json'):
            shutil.copy(HERE / name, self.root)
        for name in read(self.root / 'windows-fixtures.json'):
            target = self.root.parent / name
            target.parent.mkdir(parents=True, exist_ok=True)
            shutil.copy(HERE.parent / name, target)
        self.lock = self.root / 'acceptance.lock.json'

    def test_missing_version_incomplete_corrupt_duplicate_stale(self):
        lock = read(self.lock)
        self.lock.unlink()
        with self.assertRaisesRegex(ValueError, 'acceptance.lock'):
            load(self.root)
        for value in ('{', '{}', '{"version":1,"version":1}', canonical(dict(lock, version=2)),
                      canonical(dict(lock, version=True)), canonical(dict(lock, unknown=1)),
                      canonical(dict(lock, cases='0' * 64))):
            self.lock.write_text(value)
            with self.subTest(value=value), self.assertRaises(ValueError):
                load(self.root)
        self.lock.write_text(canonical(lock))
        upstream = self.root / 'upstream.lock.json'
        upstream.write_text(canonical(dict(read(upstream), revision='0' * 40)))
        with self.assertRaisesRegex(ValueError, 'upstream.lock'):
            load(self.root)

    def test_private_fixture_bytes_are_reviewed(self):
        load(self.root)
        (self.root.parent / 'Contract.Tests/Fixtures/email/addresses.json').write_text('[]')
        with self.assertRaisesRegex(ValueError, 'addresses.json'):
            load(self.root)

    def test_registration_and_factory_drift(self):
        path = self.root / 'catalog.json'
        for key, change in [('components', None), ('components', 'Stub'), ('functions', 'Other')]:
            doc = deepcopy(self.base['catalog'])
            name = next(iter(doc[key]))
            if change:
                doc[key][name] = change
            else:
                del doc[key][name]
            path.write_text(canonical(doc))
            with self.assertRaisesRegex(ValueError, 'catalog.json'):
                load(self.root)

    def test_canonical_inventory_and_duplicates(self):
        rows = self.base['cases']
        keys = ('suite', 'case')
        self.assertEqual(inventory_digest(rows, keys), inventory_digest(reversed(rows), keys))
        self.assertEqual(digest(dict(a=1, b=2)), digest(dict(b=2, a=1)))
        with self.assertRaisesRegex(ValueError, 'duplicate'):
            inventory_digest(rows + rows[:1], keys)
        self.assertNotEqual(digest([1, 2]), digest([2, 1]))

    def test_changed_classification_safety_and_payload(self):
        rows = self.base['cases']
        for row, delta in [(next(r for r in rows if r['difference']), dict(shared=[])),
                           (next(r for r in rows if r['runner'] == 'mounted'), dict(runner='contract')),
                           (rows[0], dict(phase='unknown')), (rows[0], dict(case='renamed')),
                           (rows[0], dict(difference='unauthorized'))]:
            plan = [{k: v for k, v in r.items() if k != 'payload'} for r in rows]
            plan[rows.index(row)].update(delta)
            with self.subTest(delta=delta), self.assertRaises(ValueError):
                check_partition(plan, rows)
        candidate = deepcopy(self.base)
        candidate['cases'][0]['payload'] = '0' * 64
        self.assertEqual(['payload'], changes(self.base, candidate)['changes'][0]['fields'])

    def test_missing_guard_or_changed_multiplicity(self):
        names = [(r['id'], r['name']) for r in self.base['offline'] for _ in range(r['count'])]
        check_tests(names, 'offline')
        guard = next(p for p in names if p[1] == 'ProductionTests.DefaultCatalog')
        names.remove(guard)
        with self.assertRaisesRegex(ValueError, 'ProductionTests.DefaultCatalog'):
            check_tests(names, 'offline')
        names.append(names[0])
        with self.assertRaisesRegex(ValueError, 'unexpected'):
            check_tests(names, 'offline')
        candidate = deepcopy(self.base)
        candidate['offline'][0]['count'] += 1
        self.assertEqual(['count'], changes(self.base, candidate)['changes'][0]['fields'])

    def test_immutable_repeatable_proposal_and_drift(self):
        before = approved()
        outputs = [self.root / name for name in ('first', 'second')]
        with patch('baseline.read_blobs', return_value=self.files):
            for output in outputs:
                propose(HERE, REVISION, output)
            with self.assertRaises(FileExistsError):
                propose(HERE, REVISION, outputs[0])
            with self.assertRaisesRegex(ValueError, 'outside'):
                propose(HERE, REVISION, HERE / 'acceptance.lock.json')
        self.assertEqual(outputs[0].read_bytes(), outputs[1].read_bytes())
        self.assertEqual(before, approved())
        review = self.root / 'review'
        review_files(read(outputs[0]), review)
        for name in ('cases', 'expanded'):
            self.assertEqual((HERE / (name + '.jsonl')).read_text(encoding='utf8'),
                             (review / (name + '.proposed.jsonl')).read_text(encoding='utf8'))
        self.assertFalse((review / 'acceptance.lock.json').exists())
        self.assertFalse(any(changes(before, read(outputs[0])).values()))
        path = 'conformance/core/new.yaml'
        files = self.files | {path: b'- name: unreviewed\n  action: future\n  steps: [{op: unknown}]\n'}
        with self.assertRaisesRegex(ValueError, 'Unknown action'):
            discover(files)
        with patch('baseline.read_blobs', return_value=files):
            draft = propose(HERE, '0' * 40, self.root / 'draft')
        with self.assertRaisesRegex(ValueError, 'Resolve validation issues'):
            review_files(draft, self.root / 'blocked')
        diff = changes(before, draft)
        self.assertEqual({'revision', 'sources', 'suites', 'cases'}, {r['section'] for r in diff['changes']})
        for issue in ('Unknown action', 'Unknown operation', 'Unclassified'):
            self.assertTrue(any(issue in item for item in diff['issues']))

    def test_stale_source_and_projection(self):
        root = self.root / 'copy'
        shutil.copytree(corpus, root)
        target = root / 'integrated.json'
        target.write_text('[]')
        with self.assertRaisesRegex(ValueError, 'integrated.json'):
            inventory(root)
        (root / 'catalogs/basic/v1/catalog.json').write_text('{}')
        with self.assertRaisesRegex(ValueError, 'Changed input'):
            inventory(root)


if __name__ == '__main__':
    corpus = Path(sys.argv.pop())
    unittest.main()
