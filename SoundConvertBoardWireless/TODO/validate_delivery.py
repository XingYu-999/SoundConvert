"""Validate documentation/source archive only. Does not build, flash or open USB."""
from pathlib import Path
import datetime, hashlib, json, re, zipfile
from urllib.parse import unquote
from pypdf import PdfReader

TODO = Path(__file__).resolve().parent
ROOT = TODO.parents[1]
DATA = ROOT / 'datasheet' / 'RP2350B-Plus-W'
checks = []
def check(name, action):
    try:
        detail = action()
        checks.append({'name': name, 'status': 'PASS', 'detail': detail})
    except Exception as exc:
        checks.append({'name': name, 'status': 'FAIL', 'detail': str(exc)})
def require(condition, message):
    if not condition:
        raise ValueError(message)
def archive(row):
    require(row['status'] == 'ok', 'Download incomplete')
    path = DATA / row['file']
    raw = path.read_bytes()
    require(len(raw) == row['bytes'], 'Size mismatch')
    require(hashlib.sha256(raw).hexdigest() == row['sha256'], 'SHA256 mismatch')
    if path.suffix == '.pdf':
        require(raw.startswith(b'%PDF-'), 'Not PDF')
        pages = len(PdfReader(path).pages)
        require(pages > 0, 'No PDF pages')
        return {'bytes': len(raw), 'pages': pages}
    if path.suffix == '.zip':
        with zipfile.ZipFile(path) as z:
            require(z.testzip() is None, 'ZIP CRC failed')
            return {'bytes': len(raw), 'entries': len(z.namelist())}
    return {'bytes': len(raw)}
def derived(row):
    require(hashlib.sha256((DATA / row['file']).read_bytes()).hexdigest() == row['sha256'], 'Derived SHA256 mismatch')
    return 'SHA256 verified'
def links(path):
    text = path.read_text(encoding='utf-8-sig')
    targets = re.findall(r'\[[^\]]*\]\(([^)]+)\)', text)
    count = 0
    for target in targets:
        if target.startswith(('https://', 'http://', '#')):
            continue
        target = unquote(target.split('#', 1)[0].strip('<>'))
        require((path.parent / target).exists(), f'Broken local link: {target}')
        count += 1
    require(text.count('```') % 2 == 0, 'Unbalanced code fence')
    return {'local_links': count}
for row in json.loads((DATA / 'download-manifest.json').read_text(encoding='utf-8')):
    check('source:' + row['file'], lambda row=row: archive(row))
for row in json.loads((DATA / 'derived-manifest.json').read_text(encoding='utf-8')):
    check('derived:' + row['file'], lambda row=row: derived(row))
for path in sorted(TODO.glob('*.md')) + [DATA / 'README.md']:
    check('markdown:' + path.name, lambda path=path: links(path))
report = {
    'checked_at_utc': datetime.datetime.now(datetime.timezone.utc).isoformat(),
    'scope': 'Document links and archived files only; no firmware build or hardware validation.',
    'passed': sum(c['status'] == 'PASS' for c in checks),
    'failed': sum(c['status'] == 'FAIL' for c in checks),
    'checks': checks,
}
(TODO / 'delivery-validation.json').write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding='utf-8')
print(json.dumps({'passed': report['passed'], 'failed': report['failed']}, ensure_ascii=False))
for c in checks:
    if c['status'] == 'FAIL':
        print(json.dumps(c, ensure_ascii=True))
raise SystemExit(1 if report['failed'] else 0)
