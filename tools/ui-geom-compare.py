# ui-geom-compare.py — 实测几何 vs 目标几何逐个比对
# 用法：python -I ui-geom-compare.py <ui-geom.jsonl>
# 目标值 = 主人导出清单 + 已确认的 5 处修正；容差 0.6px（1px 边框/取整误差）。
import json
import sys

act = [json.loads(l) for l in open(sys.argv[1], encoding='utf-8') if l.strip()]
# 三页各出一份 dump（外框在每份里都重复出现），匹配时取第一条即可

# (匹配方式, 键, 目标 x, y, w, h)
TARGETS = [
    ('name', 'UrlInput', 8, 6, 660, 31.8),
    ('name', 'ProbeBtn', 674, 6, 58, 31.8),
    ('name', 'ModeCombo', 737.98, 6, 90, 31.8),
    ('name', 'VersionText', 998, 18, 47.1, 14),
    ('name', 'CandidateList', 10, 52, 299.2, 514.8),
    ('name', 'ProbeStatus', 13, 569.8, 61, 15.2),
    ('name', 'DetailTitle', 334.2, 84, 704.8, 20.3),
    ('name', 'TierCombo', 334.2, 140, 180, 21.2),
    ('name', 'SourceBox', 334.2, 194, 252, 136),
    ('name', 'LabelSource', 334.2, 194, 252, 15.2),
    ('name', 'DetailSource', 334.2, 213.2, 252, 15.2),
    ('name', 'DetailUrl', 334.2, 424, 704.8, 17.2),
    ('name', 'DetailThumbBox', 594, 122, 436, 256),
    ('name', 'TabProbe', 6, 592, 52, 27.2),
    ('name', 'TabDownloads', 62, 592, 52, 27.2),
    ('name', 'TabSettings', 118, 592, 52, 27.2),
    ('name', 'DownloadBtn', 334.2, 539.8, 66, 33.2),
    ('name', 'PreviewBtn', 410.2, 539.8, 66, 33.2),
    ('text', ('GridViewColumnHeader', '类型'), 14, 70, 60, 20),
    ('text', ('GridViewColumnHeader', '画质'), 74, 70, 100, 20),
    ('text', ('GridViewColumnHeader', '摘要'), 174, 70, 116, 20),
    ('text', ('TextBlock', '画质档位'), 334.2, 118, 704.8, 15.2),
    ('text', ('TextBlock', '直链'), 334.2, 404, 704.8, 15.2),
    # 下载页
    ('name', 'PageDownloads', 0, 44.2, 1064, 546.8),
    ('name', 'DownloadList', 10, 54.2, 1044, 526.8),
    ('text', ('GridViewColumnHeader', '地址'), 14, 56.2, 380, 20),
    ('text', ('GridViewColumnHeader', '状态'), 394, 56.2, 110, 20),
    ('text', ('GridViewColumnHeader', '大小'), 504, 56.2, 110, 20),
    ('text', ('GridViewColumnHeader', '进度'), 614, 56.2, 370, 20),
    # 设置页
    ('name', 'SettingsStack', 12, 44, 502, 514.8),
    ('name', 'LabelDownloadDir', 12, 44, 240.2, 15.2),
    ('name', 'DirRow', 12, 62, 446, 29.2),
    ('name', 'PrefDownloadDir', 12, 62, 344, 29.2),
    ('name', 'BtnBrowse', 362, 62, 90, 29.2),
    ('name', 'LabelPerf', 12, 124, 240.2, 15.2),
    ('name', 'PrefPerf', 12, 144, 276, 40),
    ('name', 'BtnOpenLogs', 12, 224, 110, 29.2),
]

TOL = 0.6
ok = 0
bad = 0
missing = 0
used = set()

print('%-16s %-34s %-28s %s' % ('结果', '元素', '实测 x,y,w,h', '目标 x,y,w,h'))
print('-' * 110)
for kind, key, ex, ey, ew, eh in TARGETS:
    hit = None
    for i, a in enumerate(act):
        if i in used:
            continue
        if kind == 'name' and a['name'] == key:
            hit = i
            break
        if kind == 'text' and (a['type'], a['text']) == key:
            hit = i
            break
    label = key if kind == 'name' else '%s「%s」' % key
    if hit is None:
        print('%-16s %-34s %-28s %s' % ('缺失', label, '-', '%g,%g,%g,%g' % (ex, ey, ew, eh)))
        missing += 1
        continue
    used.add(hit)
    a = act[hit]
    got = (a['x'], a['y'], a['w'], a['h'])
    exp = (ex, ey, ew, eh)
    diffs = [abs(g - e) for g, e in zip(got, exp)]
    good = max(diffs) <= TOL
    if good:
        ok += 1
    else:
        bad += 1
    print('%-16s %-34s %-28s %s' % (
        'OK' if good else '偏差 %s' % ','.join('%+.1f' % (g - e) for g, e in zip(got, exp)),
        label,
        '%g,%g,%g,%g' % got,
        '%g,%g,%g,%g' % exp))

print('-' * 110)
print('OK %d   偏差 %d   缺失 %d' % (ok, bad, missing))

print()
print('=== 其余元素（人工核对容器）===')
seen = set()
for i, a in enumerate(act):
    if i in used:
        continue
    key = a['name'] or a['id']
    if key in seen:
        continue
    seen.add(key)
    print('%-30s %-22s x=%-8g y=%-8g w=%-8g h=%-6g  %s' % (
        key, a['type'], a['x'], a['y'], a['w'], a['h'], a['text'][:16]))
