# ui-layout-gen.py — 由 uigeomtest 几何导出生成「觅流 UI 布局调整台」HTML
# 用法：python -I ui-layout-gen.py <ui-geom.jsonl> <out.html>
# 数据来源：Miliu.exe uigeomtest 的 GEOM 行（客户区原点、逻辑像素、1080×660 基准）
import json
import sys
from collections import defaultdict

src, out = sys.argv[1], sys.argv[2]
raw = [json.loads(l) for l in open(src, encoding='utf-8') if l.strip()]

by_page = defaultdict(dict)
for it in raw:
    by_page[it['page']][it['id']] = it
pages = list(by_page)


def same(a, b):
    return all(abs(a[k] - b[k]) < 0.05 for k in ('x', 'y', 'w', 'h'))


# 外框 = 三页都出现且几何完全一致
chrome_ids = set(by_page[pages[0]])
for p in pages[1:]:
    chrome_ids &= set(by_page[p])
chrome_ids = {i for i in chrome_ids if all(same(by_page[p][i], by_page[pages[0]][i]) for p in pages)}

# 无名元素的可读命名（按 页面+类型+文字 或 页面+类型+左上角坐标）
NAME_BY_TEXT = {
    ('probe', 'GridViewColumnHeader', '类型'): 'ColKind',
    ('probe', 'GridViewColumnHeader', '画质'): 'ColTier',
    ('probe', 'GridViewColumnHeader', '摘要'): 'ColSummary',
    ('downloads', 'GridViewColumnHeader', '地址'): 'ColUrl',
    ('downloads', 'GridViewColumnHeader', '状态'): 'ColState',
    ('downloads', 'GridViewColumnHeader', '大小'): 'ColSize',
    ('downloads', 'GridViewColumnHeader', '后端'): 'ColBackend',
    ('downloads', 'GridViewColumnHeader', '保存路径'): 'ColPath',
    ('probe', 'TextBlock', '画质档位'): 'LabelTier',
    ('probe', 'TextBlock', '来源'): 'LabelSource',
    ('probe', 'TextBlock', '直链'): 'LabelUrl',
    ('settings', 'TextBlock', '下载位置'): 'LabelDownloadDir',
    ('settings', 'TextBlock', '下载性能（省电 = 2 连接，标准 = 20 连接）'): 'LabelPerf',
    ('settings', 'Button', '浏览…'): 'BtnBrowse',
    ('settings', 'Button', '打开日志文件夹'): 'BtnOpenLogs',
}
NAME_BY_GEOM = {
    ('probe', 'Border', 319, 54): 'RightPanel',
    ('probe', 'DockPanel', 334, 69): 'RightInner',
    ('probe', 'StackPanel', 334, 540): 'ButtonRow',
    ('probe', 'Border', 10, 567): 'StatusBarInner',
    ('settings', 'StackPanel', 16, 60): 'SettingsStack',
    ('settings', 'Grid', 16, 80): 'DirRow',
}


def robust_name(tag, it):
    """顶栏/底栏/页签行/左栏/字段区这几个容器会随布局移动，写死坐标必然失配，改用「类型+宽度」判据。"""
    w = it['w']
    if tag == 'chrome':
        if it['type'] == 'Border' and abs(w - 1064) < 1:
            return 'TopBar' if it['y'] < 100 else 'BottomBar'
        if it['type'] == 'StackPanel':
            return 'TabRow'
        if it['type'] == 'Grid':
            return 'HeaderRow'   # 顶栏里放网址输入行与版本号的那一行
    elif tag == 'probe':
        if it['type'] == 'DockPanel' and abs(w - 299.2) < 1:
            return 'LeftPane'
        if it['type'] == 'Grid' and abs(w - 704.8) < 1:
            return 'FieldStack'
    return None
CONTAINERS = ('Border', 'Grid', 'StackPanel', 'DockPanel', 'Canvas', 'StatusBar')


def friendly(tag, it):
    if it['name']:
        return it['name']
    k = (tag, it['type'], it['text'])
    if k in NAME_BY_TEXT:
        return NAME_BY_TEXT[k]
    rn = robust_name(tag, it)
    if rn:
        return rn
    # 几何命名用容差匹配：导出值是两位小数（如 79.48），四舍五入取整会错位
    for (t, ty, gx, gy), name in NAME_BY_GEOM.items():
        if t == tag and ty == it['type'] and abs(it['x'] - gx) < 1.0 and abs(it['y'] - gy) < 1.0:
            return name
    return '%s.%s@%d,%d' % (tag, it['type'], int(it['x'] + 0.5), int(it['y'] + 0.5))


def keep_set(items):
    kids = defaultdict(list)
    for it in items.values():
        if it['parent']:
            kids[it['parent']].append(it['id'])

    # 候选：有名字/有文字，或 depth<=4 的容器（更深的无名容器是模板内部包裹层）
    cand = {iid for iid, it in items.items()
            if it['name'] or it['text'] or (it['type'] in CONTAINERS and it['depth'] <= 4)}

    # 只有「同样会被保留的后代」与自己完全同尺寸时，才认定自己是纯包裹层。
    # 若那个后代本身会被丢弃（例如深层模板零件），就不能拿它当理由，否则两个一起消失。
    def has_same_rect_kept_descendant(iid):
        stack = list(kids.get(iid, []))
        me = items[iid]
        while stack:
            c = stack.pop()
            if c in items:
                if c in cand and same(items[c], me):
                    return True
                stack.extend(kids.get(c, []))
        return False

    return {i for i in cand if not has_same_rect_kept_descendant(i)}


def resolve_parent(iid, items, kept):
    p = items[iid]['parent']
    while p and p not in kept:
        p = items[p]['parent'] if p in items else None
    return p


elements = []
used = set()


def uniq(fid):
    if fid not in used:
        used.add(fid)
        return fid
    n = 2
    while '%s#%d' % (fid, n) in used:
        n += 1
    used.add('%s#%d' % (fid, n))
    return '%s#%d' % (fid, n)


for page in pages:
    items = by_page[page]
    kept = keep_set(items)
    for iid in sorted(kept):
        if iid in chrome_ids:
            continue
        it = items[iid]
        fid = uniq(friendly(page, it))
        pid = resolve_parent(iid, items, kept)
        elements.append({
            'id': fid, 'page': page, 'type': it['type'], 'name': it['name'], 'text': it['text'],
            'x': round(it['x'], 1), 'y': round(it['y'], 1), 'w': round(it['w'], 1), 'h': round(it['h'], 1),
            'depth': it['depth'],
            'parent': friendly(page, items[pid]) if pid else None,
            'est': False, 'note': '',
        })

# 外框（取探测页那一份）
items = by_page[pages[0]]
kept = keep_set(items)
for iid in sorted(kept):
    if iid not in chrome_ids:
        continue
    it = items[iid]
    fid = uniq(friendly('chrome', it))
    pid = resolve_parent(iid, items, kept)
    elements.append({
        'id': fid, 'page': 'chrome', 'type': it['type'], 'name': it['name'], 'text': it['text'],
        'x': round(it['x'], 1), 'y': round(it['y'], 1), 'w': round(it['w'], 1), 'h': round(it['h'], 1),
        'depth': it['depth'],
        'parent': friendly('chrome', items[pid]) if pid else None,
        'est': False, 'note': '',
    })

# 导出里量不到的真实控件：空文本时宽度为 0，按结构推算并明确标注
elements.append({
    'id': 'DownloadHint', 'page': 'probe', 'type': 'TextBlock', 'name': 'DownloadHint',
    'text': '（运行时才显示文字）', 'x': 488.2, 'y': 548.8, 'w': 120.0, 'h': 15.2, 'depth': 6,
    'parent': 'ButtonRow', 'est': True,
    'note': '空文本时宽度为 0，导出量不到；此处按「预览按钮右侧 +12」推算。真实宽度随文字变化。',
})
# 封面图本身（DetailThumb）未选资源时尺寸为 0、导不出；它的占位由实测到的 DetailThumbBox 决定，
# 所以不再塞一个写死的估算框（那会和你实际拖的位置打架）。
for e in elements:
    if e['id'] == 'DetailThumbBox':
        e['note'] = '封面图的固定框（无背景，未选资源时不可见）。选中资源后封面按比例缩在这个框内。'

# 视觉提示
LABEL_GREY = {'LabelTier', 'LabelSource', 'LabelUrl', 'LabelDownloadDir', 'LabelPerf', 'PrefDirHint', 'DownloadHint'}
for e in elements:
    if e['id'] == 'DetailTitle':
        e['hint'] = {'fontSize': '16px', 'fontWeight': '600', 'color': '#111'}
    elif e['id'] == 'VersionText':
        e['hint'] = {'fontSize': '11px', 'color': '#9AA3AC', 'justifyContent': 'flex-end'}
    elif e['id'] in LABEL_GREY:
        e['hint'] = {'color': '#6B7680'}
    else:
        e['hint'] = {}

DATA = {
    'canvas': {'w': 1064, 'h': 621},
    'window': {'w': 1080, 'h': 660},
    'pages': [{'key': 'probe', 'label': '探测'}, {'key': 'downloads', 'label': '下载'}, {'key': 'settings', 'label': '设置'}],
    'elements': elements,
}

# 基线指纹：几何一变就作废本地保存的拖动记录，避免上一轮的拖动盖住新基线
import hashlib
DATA['baseline'] = hashlib.md5(json.dumps(elements, ensure_ascii=False, sort_keys=True).encode('utf-8')).hexdigest()[:12]

HTML = r"""<!DOCTYPE html>
<html lang="zh-CN">
<head>
<meta charset="utf-8">
<title>Rip UI 布局调整台</title>
<style>
:root { --bg:#F5F6F8; --line:#E3E6EA; --blue:#1A66D6; --grey:#6B7680; --warn:#E8833A; }
* { box-sizing:border-box; }
html, body { margin:0; height:100%; }
body { font-family:"Segoe UI","Microsoft YaHei UI","Microsoft YaHei",sans-serif; font-size:12px; color:#1F2328;
       background:#E9EBEE; display:flex; flex-direction:column; user-select:none; }
header { display:flex; align-items:center; gap:10px; padding:8px 12px; background:#fff; border-bottom:1px solid var(--line); flex:none; flex-wrap:wrap; }
header h1 { font-size:13px; margin:0 6px 0 0; }
header .sep { width:1px; height:18px; background:var(--line); }
.tabbtn { padding:4px 12px; border:1px solid var(--line); background:#fff; border-radius:4px; cursor:pointer; font:inherit; }
.tabbtn.on { background:#E8F0FE; color:var(--blue); border-color:#BBD3F7; }
.opt { display:flex; align-items:center; gap:4px; }
select, input[type=number], input[type=text], textarea { font:inherit; padding:2px 4px; border:1px solid #C9CDD2; border-radius:3px; background:#fff; }
button.act { padding:4px 10px; border:1px solid #C9CDD2; background:#fff; border-radius:4px; cursor:pointer; font:inherit; }
button.act:hover { background:#F3F5F7; }
button.act.primary { background:var(--blue); color:#fff; border-color:var(--blue); }
main { flex:1; display:flex; min-height:0; }
#side { width:230px; background:#fff; border-right:1px solid var(--line); overflow:auto; flex:none; }
#side .grp { padding:6px 10px; font-size:11px; color:var(--grey); background:#F7F8FA; border-bottom:1px solid var(--line); position:sticky; top:0; }
#side .it { padding:3px 10px; cursor:pointer; white-space:nowrap; overflow:hidden; text-overflow:ellipsis; border-bottom:1px solid #F2F3F5; }
#side .it:hover { background:#F3F6FB; }
#side .it.sel { background:#E8F0FE; color:var(--blue); }
#side .it .ty { color:#9AA3AC; font-size:11px; }
#side .it.chg .nm::after { content:' ●'; color:var(--warn); }
#side .it.est .nm::after { content:' 估'; color:var(--warn); font-size:10px; }
#stage { flex:1; overflow:auto; padding:18px; }
#frameWrap { position:relative; }
#frame { width:1080px; height:660px; transform-origin:0 0; background:#DDE1E6; box-shadow:0 2px 12px rgba(0,0,0,.18); }
#titlebar { height:31px; display:flex; align-items:center; padding:0 10px; background:#F3F4F6; font-size:12px; color:#333; }
#titlebar .sys { margin-left:10px; color:#9AA3AC; font-size:11px; }
#titlebar .winbtns { margin-left:auto; color:#666; letter-spacing:8px; }
#bodyrow { display:flex; height:621px; }
#bodyrow .edge { width:8px; background:#DDE1E6; flex:none; }
#canvas { position:relative; width:1064px; height:621px; background:var(--bg); overflow:hidden; flex:none; }
#frame .bottom { height:8px; background:#DDE1E6; }
.el { position:absolute; overflow:hidden; cursor:move; display:flex; align-items:center; }
.el.cont { background:transparent; }
body.showcont .el.cont { outline:1px dashed rgba(0,0,0,.16); }
.el.sel { outline:2px solid var(--blue) !important; }
.el.hid { opacity:.28; }
.el.chg::after { content:''; position:absolute; right:2px; top:2px; width:6px; height:6px; border-radius:50%; background:var(--warn); }
.el.est { outline:1px dashed var(--warn) !important; background:transparent !important; }
.t-Border, .t-Grid, .t-StackPanel, .t-DockPanel, .t-StatusBar { background:transparent; }
#TopBar { background:#fff; border-bottom:1px solid var(--line); }
#BottomBar { background:#fff; border-top:1px solid var(--line); }
#RightPanel { background:#fff; border:1px solid var(--line); border-radius:6px; }
#StatusBarInner { background:#F0F0F0; }
.t-RadioButton { border-radius:6px; justify-content:center; color:#55606B; }
.t-RadioButton.on { background:#E8F0FE; color:var(--blue); }
.t-TextBox { background:#fff; border:1px solid #ABADB3; padding:0 8px; }
.t-ComboBox { background:#fff; border:1px solid #ABADB3; padding:0 0 0 6px; }
.t-ComboBox::after { content:'▾'; margin-left:auto; width:17px; text-align:center; color:#666; border-left:1px solid #D5D8DC; align-self:stretch; display:flex; align-items:center; justify-content:center; }
.t-Button { background:#F0F0F0; border:1px solid #C8CCD1; border-radius:2px; justify-content:center; }
.t-ListView { background:#fff; border:1px solid #ABADB3; align-items:stretch; }
.t-GridViewColumnHeader { background:#F0F0F0; border:1px solid #D5D8DC; padding:0 6px; }
.t-TextBlock { background:transparent; }
.t-Image { background:transparent; border:1px dashed var(--warn); justify-content:center; color:var(--warn); font-size:11px; }
.row { position:absolute; left:0; right:0; height:22px; display:flex; align-items:center; pointer-events:none; }
.row .cell { position:absolute; top:0; height:22px; display:flex; align-items:center; overflow:hidden; white-space:nowrap; padding:0 6px; }
.pbar { flex:1; height:10px; background:#E3E6EA; border-radius:2px; overflow:hidden; }
.pfill { height:100%; background:#1A1A1A; position:relative; overflow:hidden; }
/* 只有一条波纹：从左边扫到右边推完一波，空一小段，下一条才从左边推进来（与实机周期一致） */
.pfill.wave::after { content:''; position:absolute; top:0; bottom:0; left:0; width:24%;
  background:linear-gradient(90deg, transparent 0%, #6B7680 50%, transparent 100%);
  animation:wave 1.5s linear infinite; }
@keyframes wave { 0% { transform:translateX(-100%); } 80% { transform:translateX(417%); } 100% { transform:translateX(417%); } }
.pct { margin-left:8px; min-width:34px; text-align:right; }
.coord { position:absolute; left:0; top:0; background:rgba(26,102,214,.88); color:#fff; font-size:10px; padding:0 3px; pointer-events:none; white-space:nowrap; z-index:5; }
.selbox { position:absolute; outline:2px solid var(--blue); z-index:9998; pointer-events:none; }
.hd { position:absolute; width:9px; height:9px; background:#fff; border:1px solid var(--blue); pointer-events:auto; }
.hd-nw { left:-5px; top:-5px; cursor:nwse-resize; }
.hd-n { left:calc(50% - 5px); top:-5px; cursor:ns-resize; }
.hd-ne { right:-5px; top:-5px; cursor:nesw-resize; }
.hd-e { right:-5px; top:calc(50% - 5px); cursor:ew-resize; }
.hd-se { right:-5px; bottom:-5px; cursor:nwse-resize; }
.hd-s { left:calc(50% - 5px); bottom:-5px; cursor:ns-resize; }
.hd-sw { left:-5px; bottom:-5px; cursor:nesw-resize; }
.hd-w { left:-5px; top:calc(50% - 5px); cursor:ew-resize; }
.tip { position:absolute; left:0; top:-20px; background:var(--blue); color:#fff; padding:1px 6px; border-radius:3px; font-size:11px; white-space:nowrap; }
.tip.below { top:auto; bottom:-20px; }
#insp { width:290px; background:#fff; border-left:1px solid var(--line); padding:12px; overflow:auto; flex:none; }
#insp h2 { font-size:12px; margin:0 0 8px; }
#insp .kv { display:flex; align-items:center; gap:6px; margin-bottom:6px; }
#insp .kv label { width:42px; color:var(--grey); }
#insp .kv input[type=number] { width:72px; }
#insp .orig { color:#9AA3AC; font-size:11px; }
#insp .delta { color:var(--warn); font-size:11px; }
#insp .note { background:#FFF6EC; border:1px solid #F3D9B8; padding:6px 8px; border-radius:4px; color:#8A5A1B; margin:8px 0; line-height:1.5; }
#insp .empty { color:#9AA3AC; line-height:1.7; }
footer { padding:5px 12px; background:#fff; border-top:1px solid var(--line); color:var(--grey); flex:none; display:flex; gap:16px; }
#dlg { position:fixed; inset:0; background:rgba(0,0,0,.35); display:none; align-items:center; justify-content:center; z-index:99999; }
#dlg .box { background:#fff; width:760px; max-height:80vh; display:flex; flex-direction:column; border-radius:6px; overflow:hidden; }
#dlg .box .hd2 { padding:10px 14px; border-bottom:1px solid var(--line); display:flex; align-items:center; gap:10px; }
#dlg textarea { flex:1; margin:12px 14px; height:380px; resize:none; font-family:Consolas,"Courier New",monospace; font-size:12px; user-select:text; }
#dlg .ft { padding:10px 14px; border-top:1px solid var(--line); display:flex; gap:8px; justify-content:flex-end; }
</style>
</head>
<body class="showcont">
<header>
  <h1>Rip UI 布局调整台</h1>
  <span class="opt" id="tabs"></span>
  <span class="sep"></span>
  <label class="opt">吸附
    <select id="snap"><option value="0">关</option><option value="2" selected>2 px</option><option value="4">4 px</option><option value="8">8 px</option></select>
  </label>
  <label class="opt">缩放
    <select id="zoom"><option value="1" selected>100%</option><option value="0.8">80%</option><option value="0.65">65%</option><option value="0.5">50%</option></select>
  </label>
  <label class="opt"><input type="checkbox" id="showcont" checked> 容器虚线框</label>
  <label class="opt"><input type="checkbox" id="showcoord"> 全部显示坐标</label>
  <span class="sep"></span>
  <button class="act primary" id="btnExport">导出改动清单</button>
  <button class="act" id="btnExportAll">导出完整 JSON</button>
  <button class="act" id="btnResetAll">全部复位</button>
</header>
<main>
  <div id="side"></div>
  <div id="stage">
    <div id="frameWrap">
      <div id="frame">
        <div id="titlebar">Rip<span class="sys">标题栏与边框由系统绘制，不可调</span><span class="winbtns">─ □ ✕</span></div>
        <div id="bodyrow"><div class="edge"></div><div id="canvas"></div><div class="edge"></div></div>
        <div class="bottom"></div>
      </div>
    </div>
  </div>
  <div id="insp"></div>
</main>
<footer>
  <span id="status">点一个控件开始调</span>
  <span>方向键微调 1px，Shift+方向键 10px</span>
  <span>坐标原点 = 窗口内容区左上角（不含标题栏），单位 = 逻辑像素</span>
</footer>
<div id="dlg"><div class="box">
  <div class="hd2"><b id="dlgTitle">导出</b><span style="color:#6B7680">全选后 Ctrl+C 复制</span></div>
  <textarea id="dlgText" spellcheck="false"></textarea>
  <div class="ft"><button class="act" id="dlgCopy">复制到剪贴板</button><button class="act" id="dlgClose">关闭</button></div>
</div></div>
<script>
const DATA = /*__DATA__*/;
const LS_KEY = 'miliu-ui-layout-v1';
const els = DATA.elements;
const byId = new Map(els.map(e => [e.id, e]));
const kids = new Map();
els.forEach(e => { if (e.parent) { if (!kids.has(e.parent)) kids.set(e.parent, []); kids.get(e.parent).push(e); } });

let state = {};
let page = 'probe', selId = null, zoom = 1, snap = 2, showCoord = false;
let nodes = {};

const SAMPLE = {
  CandidateList: [
    ['Video', '720p', '小女ラムネ 第8話 リトルラバー'],
    ['Video', '1080p', '小女ラムネ 第7話'],
    ['Video', '480p', '小女ラムネ 第6話'],
    ['Image', '-', '封面 1280×720'],
    ['Image', '-', '封面 1280×720'],
    ['Image', '-', '封面 640×360'],
  ],
  DownloadList: [
    ['https://cdn.example.com/v/1080p.mp4', '下载中', '12.4 MB', 42],
    ['https://cdn.example.com/v/720p.mp4', '排队中', '-', 0],
    ['https://cdn.example.com/v/480p.mp4', '已成功', '8.1 MB', 100],
  ],
};

const r1 = v => Math.round(v * 10) / 10;
const fmt = v => (Math.round(v * 10) / 10).toString();
const snapv = v => snap ? Math.round(v / snap) * snap : r1(v);
const isCont = e => ['Border', 'Grid', 'StackPanel', 'DockPanel', 'Canvas', 'StatusBar'].includes(e.type);

let staleDropped = false;
function initState() {
  els.forEach(e => { state[e.id] = { x: e.x, y: e.y, w: e.w, h: e.h, text: e.text, hidden: false }; });
  try {
    const raw = localStorage.getItem(LS_KEY);
    if (raw) {
      const saved = JSON.parse(raw);
      if (saved && saved.baseline === DATA.baseline && saved.state) {
        Object.keys(saved.state).forEach(id => { if (state[id]) Object.assign(state[id], saved.state[id]); });
      } else {
        staleDropped = true;   // 基线几何已变：旧拖动记录作废，否则会盖住新布局
      }
    }
  } catch (err) { /* 本地存储不可用就当没存过 */ }
}
function save() { try { localStorage.setItem(LS_KEY, JSON.stringify({ baseline: DATA.baseline, state: state })); } catch (err) { /* 同上 */ } }
function changed(id) {
  const e = byId.get(id), s = state[id];
  return s.x !== e.x || s.y !== e.y || s.w !== e.w || s.h !== e.h || s.text !== e.text || s.hidden !== false;
}
function desc(id, acc) {
  acc = acc || [];
  (kids.get(id) || []).forEach(c => { acc.push(c.id); desc(c.id, acc); });
  return acc;
}
function visible() { return els.filter(e => e.page === 'chrome' || e.page === page); }

function buildNode(e) {
  const s = state[e.id];
  const d = document.createElement('div');
  d.className = 'el t-' + e.type + (isCont(e) ? ' cont' : '') + (e.est ? ' est' : '') +
                (e.id === selId ? ' sel' : '') + (changed(e.id) ? ' chg' : '') + (s.hidden ? ' hid' : '');
  d.dataset.id = e.id;
  d.style.left = s.x + 'px'; d.style.top = s.y + 'px';
  d.style.width = s.w + 'px'; d.style.height = s.h + 'px';
  d.style.zIndex = String(10 + e.depth);
  Object.keys(e.hint || {}).forEach(k => { d.style[k] = e.hint[k]; });
  if (e.type === 'RadioButton') {
    if (e.id === 'Tab' + page.charAt(0).toUpperCase() + page.slice(1) ||
        e.id.toLowerCase() === 'tab' + page) d.classList.add('on');
  }
  if (!isCont(e) && e.type !== 'ListView' && e.type !== 'Image') d.textContent = s.text;
  if (e.type === 'Image') d.textContent = s.text;
  if (e.type === 'ListView') {
    const heads = (kids.get(e.id) || []).filter(c => c.type === 'GridViewColumnHeader')
                  .sort((a, b) => state[a.id].x - state[b.id].x);
    const rows = SAMPLE[e.id] || [];
    const top = heads.length ? (state[heads[0].id].y - s.y + state[heads[0].id].h) : 22;
    rows.forEach((cells, i) => {
      const row = document.createElement('div');
      row.className = 'row';
      row.style.top = (top + i * 22) + 'px';
      if (top + i * 22 > s.h - 22) return;
      cells.forEach((txt, ci) => {
        if (!heads[ci]) return;
        const cell = document.createElement('div');
        cell.className = 'cell';
        cell.style.left = (state[heads[ci].id].x - s.x) + 'px';
        cell.style.width = state[heads[ci].id].w + 'px';
        if (heads[ci].text === '进度' && typeof txt === 'number') {
          const bar = document.createElement('div');
          bar.className = 'pbar';
          const fill = document.createElement('div');
          // 只有「下载中」那条带波纹（与实机 DataTrigger 一致），其余状态静止纯色
          fill.className = 'pfill' + (cells[1] === '下载中' ? ' wave' : '');
          fill.style.width = Math.max(0, Math.min(100, txt)) + '%';
          bar.appendChild(fill);
          cell.appendChild(bar);
          // 百分比一律显示（含 0%），并靠 min-width 固定占位，保证每行条子等长
          const pct = document.createElement('span');
          pct.className = 'pct';
          pct.textContent = txt + '%';
          cell.appendChild(pct);
        } else {
          cell.textContent = txt;
        }
        row.appendChild(cell);
      });
      d.appendChild(row);
    });
  }
  if (showCoord) {
    const c = document.createElement('span');
    c.className = 'coord';
    c.textContent = fmt(s.x) + ',' + fmt(s.y) + ' ' + fmt(s.w) + '×' + fmt(s.h);
    d.appendChild(c);
  }
  return d;
}

function render() {
  const cv = document.getElementById('canvas');
  cv.innerHTML = '';
  nodes = {};
  visible().sort((a, b) => a.depth - b.depth || a.y - b.y || a.x - b.x).forEach(e => {
    const d = buildNode(e);
    nodes[e.id] = d;
    cv.appendChild(d);
  });
  drawSel();
  renderSide();
  renderInsp();
  const wrap = document.getElementById('frameWrap');
  wrap.style.width = (DATA.window.w * zoom) + 'px';
  wrap.style.height = (DATA.window.h * zoom) + 'px';
  document.getElementById('frame').style.transform = 'scale(' + zoom + ')';
}

function applyBox(id) {
  const n = nodes[id]; if (!n) return;
  const s = state[id];
  n.style.left = s.x + 'px'; n.style.top = s.y + 'px';
  n.style.width = s.w + 'px'; n.style.height = s.h + 'px';
  n.classList.toggle('chg', changed(id));
}

function drawSel() {
  const cv = document.getElementById('canvas');
  const old = cv.querySelector('.selbox'); if (old) old.remove();
  if (!selId || !nodes[selId]) return;
  const s = state[selId];
  const box = document.createElement('div');
  box.className = 'selbox';
  box.style.left = s.x + 'px'; box.style.top = s.y + 'px';
  box.style.width = s.w + 'px'; box.style.height = s.h + 'px';
  ['nw', 'n', 'ne', 'e', 'se', 's', 'sw', 'w'].forEach(dir => {
    const h = document.createElement('div');
    h.className = 'hd hd-' + dir; h.dataset.dir = dir;
    box.appendChild(h);
  });
  const tip = document.createElement('div');
  tip.className = 'tip' + (s.y < 24 ? ' below' : '');
  tip.textContent = 'X ' + fmt(s.x) + '  Y ' + fmt(s.y) + '  W ' + fmt(s.w) + '  H ' + fmt(s.h);
  box.appendChild(tip);
  cv.appendChild(box);
  document.getElementById('status').textContent =
    selId + '  ·  X ' + fmt(s.x) + '  Y ' + fmt(s.y) + '  W ' + fmt(s.w) + '  H ' + fmt(s.h);
}

function renderSide() {
  const side = document.getElementById('side');
  side.innerHTML = '';
  const groups = [['外框（三页共用）', els.filter(e => e.page === 'chrome')],
                  ['本页：' + DATA.pages.find(p => p.key === page).label, els.filter(e => e.page === page)]];
  groups.forEach(([title, list]) => {
    const g = document.createElement('div'); g.className = 'grp'; g.textContent = title; side.appendChild(g);
    list.slice().sort((a, b) => a.depth - b.depth || a.y - b.y || a.x - b.x).forEach(e => {
      const d = document.createElement('div');
      d.className = 'it' + (e.id === selId ? ' sel' : '') + (changed(e.id) ? ' chg' : '') + (e.est ? ' est' : '');
      d.style.paddingLeft = (10 + Math.min(Math.max(0, e.depth - 1), 8) * 6) + 'px';
      d.innerHTML = '<span class="nm"></span> <span class="ty"></span>';
      d.querySelector('.nm').textContent = e.id;
      d.querySelector('.ty').textContent = e.type + (e.text && e.type !== 'Image' ? '「' + e.text + '」' : '');
      d.onclick = () => { selId = e.id; render(); };
      side.appendChild(d);
    });
  });
}

function renderInsp() {
  const box = document.getElementById('insp');
  if (!selId) {
    box.innerHTML = '<h2>未选中</h2><div class="empty">在画布或左侧列表里点一个控件。<br><br>' +
      '拖动 = 改位置；拖四周 8 个小方块 = 改大小（任意一角/边）；方向键微调。<br><br>' +
      '画布 = 窗口内容区 1064×621，坐标原点是它的左上角。带「估」的是导出量不到的控件。</div>';
    return;
  }
  const e = byId.get(selId), s = state[selId];
  const fields = [['X', 'x'], ['Y', 'y'], ['W', 'w'], ['H', 'h']];
  let h = '<h2>' + e.id + ' <span style="color:#9AA3AC;font-weight:400">' + e.type +
          (e.name ? ' · x:Name=' + e.name : '') + '</span></h2>';
  if (e.note) h += '<div class="note">' + e.note + '</div>';
  fields.forEach(([label, key]) => {
    const o = e[key];
    const d = r1(s[key] - o);
    h += '<div class="kv"><label>' + label + '</label><input type="number" step="1" data-k="' + key + '" value="' + fmt(s[key]) + '">' +
         '<span class="orig">原 ' + fmt(o) + '</span>' + (d !== 0 ? '<span class="delta">' + (d > 0 ? '+' : '') + fmt(d) + '</span>' : '') + '</div>';
  });
  h += '<div class="kv"><label>文字</label><input type="text" data-k="text" style="flex:1" value=""></div>';
  h += '<div class="kv"><label>隐藏</label><input type="checkbox" data-k="hidden"' + (s.hidden ? ' checked' : '') + '>' +
       '<span class="orig">隐藏后我会在代码里改成不可见</span></div>';
  h += '<div class="kv" style="margin-top:10px"><button class="act" id="btnResetOne">复位这个控件</button></div>';
  box.innerHTML = h;
  const ti = box.querySelector('input[data-k="text"]');
  ti.value = s.text;
  box.querySelectorAll('input[data-k]').forEach(inp => {
    inp.onchange = () => {
      const k = inp.dataset.k;
      if (k === 'hidden') { s.hidden = inp.checked; }
      else if (k === 'text') { s.text = inp.value; }
      else {
        const v = parseFloat(inp.value);
        if (isNaN(v)) { inp.value = fmt(s[k]); return; }
        if (k === 'x' || k === 'y') {
          const d = v - s[k];
          [selId].concat(desc(selId)).forEach(i => { state[i][k] = r1(state[i][k] + d); });
        } else { s[k] = Math.max(8, r1(v)); }
      }
      save(); render();
    };
  });
  document.getElementById('btnResetOne').onclick = () => {
    Object.assign(s, { x: e.x, y: e.y, w: e.w, h: e.h, text: e.text, hidden: false });
    save(); render();
  };
}

function startMove(ev) {
  const ids = [selId].concat(desc(selId));
  const start = { mx: ev.clientX, my: ev.clientY };
  const st = {}; ids.forEach(i => { st[i] = { x: state[i].x, y: state[i].y }; });
  function onMove(e2) {
    const dx = (e2.clientX - start.mx) / zoom, dy = (e2.clientY - start.my) / zoom;
    ids.forEach(i => { state[i].x = snapv(st[i].x + dx); state[i].y = snapv(st[i].y + dy); applyBox(i); });
    drawSel(); renderInsp();
  }
  function onUp() {
    window.removeEventListener('mousemove', onMove); window.removeEventListener('mouseup', onUp);
    save(); render();
  }
  window.addEventListener('mousemove', onMove); window.addEventListener('mouseup', onUp);
}

function startResize(ev, dir) {
  const s = state[selId];
  const st = { mx: ev.clientX, my: ev.clientY, x: s.x, y: s.y, w: s.w, h: s.h };
  function onMove(e2) {
    const dx = (e2.clientX - st.mx) / zoom, dy = (e2.clientY - st.my) / zoom;
    let L = st.x, T = st.y, R = st.x + st.w, B = st.y + st.h;
    if (dir.indexOf('w') >= 0) L = snapv(st.x + dx);
    if (dir.indexOf('e') >= 0) R = snapv(st.x + st.w + dx);
    if (dir.indexOf('n') >= 0) T = snapv(st.y + dy);
    if (dir.indexOf('s') >= 0) B = snapv(st.y + st.h + dy);
    if (R - L < 8) { if (dir.indexOf('w') >= 0) L = R - 8; else R = L + 8; }
    if (B - T < 8) { if (dir.indexOf('n') >= 0) T = B - 8; else B = T + 8; }
    s.x = r1(L); s.y = r1(T); s.w = r1(R - L); s.h = r1(B - T);
    applyBox(selId); drawSel(); renderInsp();
  }
  function onUp() {
    window.removeEventListener('mousemove', onMove); window.removeEventListener('mouseup', onUp);
    save(); render();
  }
  window.addEventListener('mousemove', onMove); window.addEventListener('mouseup', onUp);
}

document.getElementById('canvas').addEventListener('mousedown', ev => {
  const h = ev.target.closest('.hd');
  if (h) { startResize(ev, h.dataset.dir); ev.preventDefault(); return; }
  const el = ev.target.closest('.el');
  if (!el) { selId = null; render(); return; }
  selId = el.dataset.id;
  render();
  startMove(ev);
  ev.preventDefault();
});

window.addEventListener('keydown', ev => {
  if (!selId || ['INPUT', 'TEXTAREA', 'SELECT'].includes(ev.target.tagName)) return;
  const step = ev.shiftKey ? 10 : 1;
  let dx = 0, dy = 0;
  if (ev.key === 'ArrowLeft') dx = -step;
  else if (ev.key === 'ArrowRight') dx = step;
  else if (ev.key === 'ArrowUp') dy = -step;
  else if (ev.key === 'ArrowDown') dy = step;
  else return;
  ev.preventDefault();
  [selId].concat(desc(selId)).forEach(i => { state[i].x = r1(state[i].x + dx); state[i].y = r1(state[i].y + dy); applyBox(i); });
  drawSel(); renderInsp(); save();
});

function buildExport(onlyChanged) {
  const rows = [];
  els.forEach(e => {
    const s = state[e.id];
    const ch = changed(e.id);
    if (onlyChanged && !ch) return;
    rows.push({
      page: e.page, id: e.id, type: e.type, name: e.name, est: e.est,
      x: s.x, y: s.y, w: s.w, h: s.h, text: s.text, hidden: s.hidden,
      orig: { x: e.x, y: e.y, w: e.w, h: e.h, text: e.text }, changed: ch,
    });
  });
  return rows;
}

function exportText(onlyChanged) {
  const rows = buildExport(onlyChanged);
  if (!rows.length) return '（没有任何改动）';
  const label = { chrome: '外框', probe: '探测页', downloads: '下载页', settings: '设置页' };
  const lines = ['Rip UI 布局调整清单',
                '基准：窗口 1080×660 / 内容区 1064×621 / 系统缩放 100%',
                '坐标原点：内容区左上角（不含标题栏）；单位：逻辑像素', ''];
  rows.forEach(r => {
    const o = r.orig;
    lines.push('[' + label[r.page] + '] ' + r.id + '  ' + r.type + (r.name ? '  x:Name=' + r.name : '') +
               (r.est ? '  （导出量不到，值为推算）' : ''));
    lines.push('  位置 X ' + fmt(o.x) + ' → ' + fmt(r.x) + '    Y ' + fmt(o.y) + ' → ' + fmt(r.y));
    lines.push('  尺寸 W ' + fmt(o.w) + ' → ' + fmt(r.w) + '    H ' + fmt(o.h) + ' → ' + fmt(r.h));
    if (r.text !== o.text) lines.push('  文字 「' + o.text + '」 → 「' + r.text + '」');
    if (r.hidden) lines.push('  隐藏 否 → 是');
    lines.push('');
  });
  return lines.join('\n');
}

function openDlg(title, text) {
  document.getElementById('dlgTitle').textContent = title;
  document.getElementById('dlgText').value = text;
  document.getElementById('dlg').style.display = 'flex';
  const ta = document.getElementById('dlgText');
  ta.focus(); ta.select();
}

document.getElementById('btnExport').onclick = () => openDlg('导出改动清单', exportText(true));
document.getElementById('btnExportAll').onclick = () => openDlg('导出完整 JSON',
  JSON.stringify({ canvas: DATA.canvas, window: DATA.window, elements: buildExport(false) }, null, 2));
document.getElementById('btnResetAll').onclick = () => {
  if (!confirm('全部控件恢复到真机原始值？本地保存的调整也会清掉。')) return;
  els.forEach(e => { state[e.id] = { x: e.x, y: e.y, w: e.w, h: e.h, text: e.text, hidden: false }; });
  try { localStorage.removeItem(LS_KEY); } catch (err) { /* 同上 */ }
  render();
};
document.getElementById('dlgClose').onclick = () => { document.getElementById('dlg').style.display = 'none'; };
document.getElementById('dlgCopy').onclick = () => {
  const ta = document.getElementById('dlgText');
  ta.select();
  if (navigator.clipboard && navigator.clipboard.writeText) {
    navigator.clipboard.writeText(ta.value).catch(() => { document.execCommand('copy'); });
  } else { document.execCommand('copy'); }
};
document.getElementById('snap').onchange = ev => { snap = parseInt(ev.target.value, 10); };
document.getElementById('zoom').onchange = ev => { zoom = parseFloat(ev.target.value); render(); };
document.getElementById('showcont').onchange = ev => { document.body.classList.toggle('showcont', ev.target.checked); };
document.getElementById('showcoord').onchange = ev => { showCoord = ev.target.checked; render(); };

(function initTabs() {
  const box = document.getElementById('tabs');
  DATA.pages.forEach(p => {
    const b = document.createElement('button');
    b.className = 'tabbtn' + (p.key === page ? ' on' : '');
    b.textContent = p.label;
    b.onclick = () => {
      page = p.key;
      if (selId && byId.get(selId).page !== 'chrome' && byId.get(selId).page !== page) selId = null;
      box.querySelectorAll('.tabbtn').forEach(x => x.classList.remove('on'));
      b.classList.add('on');
      render();
    };
    box.appendChild(b);
  });
})();

initState();
render();
if (staleDropped) document.getElementById('status').textContent = '检测到旧基线的保存记录，已自动丢弃 —— 现在显示的是最新实机布局';
</script>
</body>
</html>
"""

html = HTML.replace('/*__DATA__*/', json.dumps(DATA, ensure_ascii=False))
with open(out, 'w', encoding='utf-8') as f:
    f.write(html)

print('elements=%d chrome=%d pages=%s' % (
    len(elements),
    sum(1 for e in elements if e['page'] == 'chrome'),
    ','.join('%s:%d' % (p, sum(1 for e in elements if e['page'] == p)) for p in pages)))
print('wrote', out)
