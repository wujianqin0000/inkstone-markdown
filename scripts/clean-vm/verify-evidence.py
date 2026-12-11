"""Independently inspect exports copied from the powered-off offline guest."""
import hashlib
import json
import re
import sys
from html.parser import HTMLParser
import xml.etree.ElementTree as ET
import zipfile
from pathlib import Path

from pypdf import PdfReader

ROOT = Path(__file__).resolve().parents[2]
evidence = ROOT / 'artifacts/clean-vm/evidence-test'
result = json.loads((evidence / 'result.json').read_text(encoding='utf-8-sig'))
assert result['status'] == 'passed'
assert result['standardUser'] and result['networkInterfaceCount'] == 0
assert result['sessionId'] > 0 and result['userInteractive']
assert not result['before']['nativeAvailable']
assert result['after']['nativeAvailable'] and result['runtimeInstallerProcessObserved']
exports = evidence / 'export'
marker = 'END_OF_DOCUMENT_墨阅_2026'
report = {'status': 'passed', 'guestChecks': len(result['checks']),
          'actualWindowChecks': result['modeChecks'], 'os': result['os'],
          'runtimeVersion': result['after']['nativeVersion'], 'files': {}}
html = (exports / 'document.html').read_text(encoding='utf-8-sig')
assert marker in html and 'data:image/' in html and 'katex' in html
assert '<script' not in html.lower()
class ResourceScanner(HTMLParser):
    def __init__(self):
        super().__init__()
        self.resources = []
        self.diagrams = 0

    def handle_starttag(self, tag, attrs):
        attrs = dict(attrs)
        if tag in ('img', 'source', 'video', 'audio', 'iframe', 'script'):
            self.resources.extend(attrs[key] for key in ('src', 'poster', 'srcset') if attrs.get(key))
        if tag == 'object' and attrs.get('data'):
            self.resources.append(attrs['data'])
        if tag == 'link' and attrs.get('href'):
            self.resources.append(attrs['href'])
        if tag == 'svg' and attrs.get('aria-roledescription') in ('flowchart-v2', 'sequence'):
            self.diagrams += 1

scanner = ResourceScanner()
scanner.feed(html)
css_urls = re.findall(r'url\(\s*[\"\x27]?([^\)\"\x27]+)', html, re.I)
assert all(url.startswith(('data:', '#')) for url in scanner.resources + css_urls)
assert scanner.diagrams == 2
report['html'] = {'offlineResourcesEmbedded': True, 'finalMarker': True,
                  'externalResources': 0, 'embeddedCssResources': len(css_urls),
                  'inlineDiagrams': scanner.diagrams}
for name, pages, landscape in [('document.pdf', 4, False), ('document-landscape.pdf', 5, True)]:
    reader = PdfReader(exports / name)
    assert len(reader.pages) == pages, (name, len(reader.pages))
    text = ''.join(page.extract_text() for page in reader.pages)
    assert marker in ''.join(text.split()), (name, 'final marker missing')
    for page in reader.pages:
        width, height = float(page.mediabox.width), float(page.mediabox.height)
        expected = (841.92, 594.96) if landscape else (594.96, 841.92)
        assert abs(width - expected[0]) < 2 and abs(height - expected[1]) < 2
    report[name] = {'pages': pages, 'paper': 'A4 landscape' if landscape else 'A4 portrait', 'finalMarker': True}
ns = {'w': 'http://schemas.openxmlformats.org/wordprocessingml/2006/main',
      'm': 'http://schemas.openxmlformats.org/officeDocument/2006/math'}
with zipfile.ZipFile(exports / 'document.docx') as archive:
    assert archive.testzip() is None
    document = ET.fromstring(archive.read('word/document.xml'))
    formulas = len(document.findall('.//m:oMath', ns))
    tables = len(document.findall('.//w:tbl', ns))
    media = len([name for name in archive.namelist() if name.startswith('word/media/')])
    assert (formulas, tables, media) == (5, 1, 3)
    assert marker in ''.join(item.text or '' for item in document.findall('.//w:t', ns))
report['word'] = {'nativeEditableEquations': formulas, 'editableTables': tables, 'embeddedMedia': media, 'finalMarker': True}
for name in ['document.html', 'document.pdf', 'document-landscape.pdf', 'document.docx']:
    data = (exports / name).read_bytes()
    report['files'][name] = {'bytes': len(data), 'sha256': hashlib.sha256(data).hexdigest()}
(evidence / 'independent-verification.json').write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding='utf8')
print(json.dumps(report, ensure_ascii=True, indent=2))
