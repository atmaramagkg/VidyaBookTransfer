#!/usr/bin/env python3
"""Regenerate the test fixtures from the Python reference tool.

Run once on a machine that has the reference implementation and the real
libraries:

    python tools/make_fixtures.py

It writes into tests/VidyaTransfer.Tests/TestData/:
  VK_only.vidya                single-book export of Vilapa-kusumanjali
  vk_export_expected.jsonl.gz  canonical rows of the Python export
  vk_merge_expected.jsonl.gz   canonical rows of the Python placeholder merge
  prevk_meta.json              row counts / checksum of the synthesized pre-VK library
  python_hashes.json           SHA-256 manifests of every table in both Python outputs

The manifests are compared against the C# port so the tests catch any difference in
any column, BLOB, search_index/FTS row or the schema - not just the visible text.
"""
from __future__ import annotations

import gzip
import hashlib
import json
import shutil
import sqlite3
import sys
import tempfile
from pathlib import Path

REFERENCE_DIR = Path(r'C:\Books\_Vidya-tools\_reference\vidya-transfer')
sys.path.insert(0, str(REFERENCE_DIR))
import vidya_transfer as vt  # noqa: E402

FULL_LIB = Path(r'C:\Books\_db_good\Lila_Smarana.vidya')
VK_ONLY = Path(r'C:\Books\_Vidya-tools\VK_only.vidya')
BOOK = 41425
OUT = Path(__file__).resolve().parent.parent / 'tests' / 'VidyaTransfer.Tests' / 'TestData'
TIMESTAMP_KEYS = ('created_at', 'modified_at')

# The reference validate() scans 44k nodes with a correlated NOT EXISTS and takes
# ~30 minutes on this library. The C# tests validate their own output.
vt.validate = lambda db: []


def conn(path, ro=True):
    c = sqlite3.connect(f'file:{path}?mode=ro', uri=True) if ro else sqlite3.connect(path)
    c.row_factory = sqlite3.Row
    return c


def subtree_ids(c, root):
    return [r[0] for r in c.execute('''
        with recursive t(i) as (
            select item_id from content_tree where parent_id=?
            union all select ct.item_id from content_tree ct join t on ct.parent_id=t.i)
        select i from t''', (root,))]


def strip_book(path, book):
    """Empty a book in place, leaving its books row / root content_tree / url_path."""
    c = conn(path, ro=False)
    ids = subtree_ids(c, book)
    with c:
        for table in ('records', 'chapters', 'verses', 'sections', 'footnote_containers',
                      'transcripts', 'letters'):
            if c.execute("select 1 from sqlite_master where name=?", (table,)).fetchone():
                for chunk in range(0, len(ids), 400):
                    part = ids[chunk:chunk + 400]
                    c.execute(f'delete from {table} where id in ({",".join("?" * len(part))})', part)
        for table in ('content_tree', 'url_paths', 'search_index'):
            if c.execute("select 1 from sqlite_master where name=?", (table,)).fetchone():
                for chunk in range(0, len(ids), 400):
                    part = ids[chunk:chunk + 400]
                    c.execute(f'delete from {table} where item_id in ({",".join("?" * len(part))})', part)
        # a real empty placeholder has no search-index row for the book itself
        if c.execute("select 1 from sqlite_master where name='search_index'").fetchone():
            c.execute('delete from search_index where item_id=?', (book,))
    c.commit()
    c.execute('pragma wal_checkpoint(truncate)')
    c.close()
    return len(ids)


def rows_for_book(path, book):
    """Canonical content view: containers and records in book order."""
    c = conn(path)
    rows = []

    def walk(parent):
        for ct in c.execute('select * from content_tree where parent_id=? order by sort_order,id', (parent,)):
            url = c.execute('select url_path from url_paths where item_id=?', (ct['item_id'],)).fetchone()
            if ct['type'] in ('book', 'canto', 'chapter', 'verse', 'section',
                              'footnote-container', 'transcript', 'letter'):
                table = {'book': 'books', 'canto': 'books', 'chapter': 'chapters', 'verse': 'verses',
                         'section': 'sections', 'footnote-container': 'footnote_containers',
                         'transcript': 'transcripts', 'letter': 'letters'}[ct['type']]
                r = c.execute(f'select title from {table} where id=?', (ct['item_id'],)).fetchone()
                rows.append(['container', url[0] if url else '', ct['type'], ct['slug'] or '',
                             (r[0] if r else None) or ''])
            else:
                r = c.execute('select content_type, content from records where id=?',
                              (ct['item_id'],)).fetchone()
                parent_url = c.execute('select url_path from url_paths where item_id=?',
                                       (ct['parent_id'],)).fetchone()
                rows.append(['record', parent_url[0] if parent_url else '', r[0] if r else '',
                             r[1] if r else '', ct['type']])
            walk(ct['item_id'])

    walk(book)
    c.close()
    return rows


def write_jsonl_gz(path, rows):
    with gzip.open(path, 'wt', encoding='utf-8', newline='\n') as f:
        for r in rows:
            f.write(json.dumps(r, ensure_ascii=False, sort_keys=True) + '\n')


def checksum_tree(path):
    c = conn(path)
    h = hashlib.sha256()
    for r in c.execute('select id,parent_id,type,item_id,slug,is_page,sort_order from content_tree order by id'):
        h.update(('|'.join('' if v is None else str(v) for v in tuple(r)) + '\n').encode())
    c.close()
    return h.hexdigest()


def counts(path):
    c = conn(path)
    out = {}
    for t in ('books', 'chapters', 'verses', 'sections', 'records', 'content_tree',
              'url_paths', 'search_index'):
        if c.execute("select 1 from sqlite_master where name=?", (t,)).fetchone():
            out[t] = c.execute(f'select count(*) from {t}').fetchone()[0]
    c.close()
    return out


def user_tables(c):
    return [r[0] for r in c.execute(
        "select name from sqlite_master where type='table' "
        "and name not like 'sqlite_%' and name not like 'search_index_%' order by name")]


def table_hash(c, table):
    cols = [r[1] for r in c.execute(f'pragma table_info("{table}")')]
    if table == 'db_meta':
        key = 'key'
        where = " where key not in ('created_at','modified_at')"
    else:
        key = 'id' if 'id' in cols else 'item_id'
        where = ''
    quoted = ','.join(f'quote("{col}")' for col in cols)
    h = hashlib.sha256()
    n = 0
    for row in c.execute(f'select {quoted} from "{table}"{where} order by "{key}"'):
        h.update(('\x1f'.join(row) + '\x1e').encode('utf-8'))
        n += 1
    return n, h.hexdigest()


def schema_hash(c):
    h = hashlib.sha256()
    for r in c.execute(
            "select type,name,tbl_name,coalesce(sql,'') from sqlite_master "
            "where name not like 'sqlite_%' and name not like 'search_index_%' "
            "order by type,name"):
        h.update(('\x1f'.join(r) + '\x1e').encode('utf-8'))
    return h.hexdigest()


def manifest(path):
    c = conn(path)
    tables = {t: dict(zip(('count', 'sha256'), table_hash(c, t))) for t in user_tables(c)}
    result = {'tables': tables, 'schema_sha256': schema_hash(c)}
    c.close()
    return result


def single_book_id(path):
    c = conn(path)
    r = c.execute("select item_id from content_tree where parent_id is null and type='book'").fetchone()
    c.close()
    return r[0]


def main():
    OUT.mkdir(parents=True, exist_ok=True)
    if not (REFERENCE_DIR / 'vidya_transfer.py').exists():
        raise SystemExit(f'missing reference tool in {REFERENCE_DIR}')

    shutil.copyfile(VK_ONLY, OUT / 'VK_only.vidya')

    with tempfile.TemporaryDirectory() as td:
        td = Path(td)

        # --- export oracle from the full library
        exported = td / 'vk_export.vidya'
        vt.export_book(str(FULL_LIB), BOOK, str(exported))
        write_jsonl_gz(OUT / 'vk_export_expected.jsonl.gz',
                       rows_for_book(exported, single_book_id(exported)))

        # --- synthesize the pre-VK state and import
        prevk = td / 'prevk.vidya'
        shutil.copyfile(FULL_LIB, prevk)
        removed = strip_book(prevk, BOOK)
        (OUT / 'prevk_meta.json').write_text(json.dumps({
            'removed_entries': removed,
            'counts': counts(prevk),
            'content_tree_sha256': checksum_tree(prevk),
        }, indent=2), encoding='utf-8')

        merged = td / 'merged.vidya'
        vt.import_book(str(VK_ONLY), str(prevk), str(merged), into='manjari-seva/vk')
        write_jsonl_gz(OUT / 'vk_merge_expected.jsonl.gz',
                       rows_for_book(merged, BOOK))

        (OUT / 'python_hashes.json').write_text(json.dumps({
            'export': manifest(exported),
            'merge': manifest(merged),
        }, indent=2, sort_keys=True), encoding='utf-8')

        print('merged rows:', counts(merged), flush=True)

    print('fixtures written to', OUT)


if __name__ == '__main__':
    main()
