# pack-ico.py — 把若干张 PNG 打包成一个多尺寸 .ico（Vista+ 的 PNG-in-ICO 格式）
# 用法：python -I pack-ico.py <png目录> <文件名前缀> <输出.ico>
# 例：python -I pack-ico.py build/icons concept-g2 Miliu/Assets/rip.ico
import os
import struct
import sys

src_dir, prefix, out = sys.argv[1], sys.argv[2], sys.argv[3]
sizes = [256, 128, 64, 48, 32, 16]

entries = []
blobs = []
offset = 6 + 16 * len(sizes)

for s in sizes:
    path = os.path.join(src_dir, '%s-%d.png' % (prefix, s))
    blob = open(path, 'rb').read()
    if blob[:8] != b'\x89PNG\r\n\x1a\n':
        raise SystemExit('不是 PNG：' + path)
    # ICO 的宽高各占 1 字节，256 写 0 表示「由图像数据决定」
    dim = 0 if s >= 256 else s
    entries.append(struct.pack('<BBBBHHII', dim, dim, 0, 0, 1, 32, len(blob), offset))
    blobs.append(blob)
    offset += len(blob)

header = struct.pack('<HHH', 0, 1, len(sizes))
with open(out, 'wb') as f:
    f.write(header)
    for e in entries:
        f.write(e)
    for b in blobs:
        f.write(b)

print('wrote %s  (%d 个尺寸：%s，共 %d 字节)' % (out, len(sizes), '/'.join(str(s) for s in sizes), offset))
