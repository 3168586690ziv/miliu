# thumb-test.py — 用探测结果里的签名链逐条测 ffmpeg 抽帧，定位到底哪条链能出图
import json
import os
import subprocess
import sys

report, ffmpeg = sys.argv[1], sys.argv[2]
tmp = os.environ.get('TEMP', 'C:/Users/31685/AppData/Local/Temp')

d = json.load(open(report, encoding='utf-8'))
if isinstance(d, list):
    d = d[0]
cands = d.get('candidates') or d.get('Candidates') or []
vids = [c for c in cands if (c.get('kind') or c.get('Kind')) == 'Video']
if not vids:
    print('没有视频候选')
    sys.exit(1)

v = vids[0]
urls = v.get('familyUrls') or v.get('FamilyUrls') or [v.get('url') or v.get('Url')]
referer = d.get('finalUrl') or d.get('FinalUrl') or d.get('inputUrl') or d.get('InputUrl') or ''

UA = ('Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 '
      '(KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36')

ok = 0
for i, u in enumerate(urls, 1):
    out = os.path.join(tmp, 'thumb_test_%d.jpg' % i)
    if os.path.exists(out):
        os.remove(out)
    args = [ffmpeg, '-y', '-ss', '3', '-protocol_whitelist',
            'file,http,https,tcp,tls,crypto',
            '-user_agent', UA]
    if referer:
        args += ['-headers', 'Referer: %s' % referer]
    args += ['-i', u, '-frames:v', '1', '-vf', 'scale=320:-2', '-update', '1', out]

    r = subprocess.run(args, capture_output=True, text=True, errors='replace', timeout=60)
    err = r.stderr or ''
    if '403' in err or 'Forbidden' in err:
        why = '403 Forbidden'
    elif '404' in err:
        why = '404 Not Found'
    elif r.returncode != 0:
        why = 'exit=%d' % r.returncode
    else:
        why = ''

    size = os.path.getsize(out) if os.path.exists(out) else 0
    signed = '签名' if 'secure=' in u else '无签'
    tier = '?'
    for part in u.split('/'):
        if 'p.mp4' in part:
            tier = part.split('-')[-1].replace('.mp4', '')
            break
    if size > 500:
        print('%d. [%s] %-6s  OK  %d 字节' % (i, signed, tier, size))
        ok += 1
        os.remove(out)
    else:
        print('%d. [%s] %-6s  FAIL  %s' % (i, signed, tier, why or '输出为空'))
        if os.path.exists(out):
            os.remove(out)

print()
print('可用链 %d / %d' % (ok, len(urls)))
sys.exit(0 if ok > 0 else 1)
