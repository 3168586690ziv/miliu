# ui-geom-extract.py — 从 uigeomtest 输出里提取 GEOM 行，转成 JSONL + 可调控件清单（UTF-8）
# 用法：python -I ui-geom-extract.py <uigeomtest输出.txt> <out.jsonl> <summary.txt>
import collections
import json
import sys

src, out, summary = sys.argv[1], sys.argv[2], sys.argv[3]
raw = open(src, 'rb').read().decode('latin-1')

items = []
for line in raw.splitlines():
    if line.startswith('GEOM '):
        items.append(json.loads(line[5:]))

with open(out, 'w', encoding='utf-8') as f:
    for it in items:
        f.write(json.dumps(it, ensure_ascii=False) + '\n')

by_page = collections.OrderedDict()
for it in items:
    by_page.setdefault(it['page'], []).append(it)

pages = list(by_page)
chrome_ids = set()
if len(pages) > 1:
    common = set(e['id'] for e in by_page[pages[0]])
    for p in pages[1:]:
        common &= set(e['id'] for e in by_page[p])
    chrome_ids = common

L = []
L.append('总计 %d 条（三页合计，未去重）' % len(items))
L.append('外框元素（每页都出现）: %s' % ', '.join(sorted(chrome_ids)))

for page, els in by_page.items():
    L.append('')
    L.append('===== %s =====' % page)
    named = [e for e in els if e['name'] or e['text']]
    L.append('-- 有名字或文字的元素 (%d) --' % len(named))
    for e in sorted(named, key=lambda e: (e['y'], e['x'])):
        tag = 'CHROME' if e['id'] in chrome_ids else '      '
        L.append('%s %-26s %-18s x=%-7.1f y=%-7.1f w=%-7.1f h=%-6.1f d=%-2d parent=%-20s %s'
                 % (tag, e['id'], e['type'], e['x'], e['y'], e['w'], e['h'], e['depth'], e['parent'], e['text'][:26]))
    cont = [e for e in els if e['type'] in ('Border', 'Grid', 'StackPanel', 'DockPanel')]
    L.append('-- 容器 (%d，仅列 depth<=4) --' % len(cont))
    for e in sorted(cont, key=lambda e: (e['depth'], e['y'], e['x'])):
        if e['depth'] > 4:
            continue
        tag = 'CHROME' if e['id'] in chrome_ids else '      '
        L.append('%s %-26s %-18s x=%-7.1f y=%-7.1f w=%-7.1f h=%-6.1f d=%-2d parent=%-20s'
                 % (tag, e['id'], e['type'], e['x'], e['y'], e['w'], e['h'], e['depth'], e['parent']))

with open(summary, 'w', encoding='utf-8') as f:
    f.write('\n'.join(L) + '\n')

print('wrote %s (%d items) and %s' % (out, len(items), summary))
