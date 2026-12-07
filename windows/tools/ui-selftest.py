# ui-selftest.py — 给「UI 布局调整台」HTML 注入自检脚本，生成 selftest.html
# 用法：python -I ui-selftest.py <miliu-ui-layout.html> <selftest.html>
# 目的：在无头浏览器里用合成鼠标事件验证 拖动 / 8 向缩放 / 容器带动子元素 / 坐标显示 / 导出，
#       全程不需要真实窗口，也不占用用户桌面。
import sys

src, out = sys.argv[1], sys.argv[2]
html = open(src, encoding='utf-8').read()

harness = r"""<style>
#selftest { position:fixed; left:0; bottom:0; z-index:999999; background:#fff; color:#000;
            font:15px/1.5 Consolas,"Courier New",monospace; padding:12px 16px; margin:0;
            white-space:pre; border:3px solid #000; }
</style>
<pre id="selftest"></pre>
<script>
window.addEventListener('load', function () {
  var out = [];
  function log(name, ok, detail) { out.push((ok ? 'PASS' : 'FAIL') + ' | ' + name + ' | ' + detail); }
  function fire(el, type, x, y) {
    el.dispatchEvent(new MouseEvent(type, { bubbles: true, cancelable: true, clientX: x, clientY: y, view: window }));
  }
  function node(id) { return document.querySelector('.el[data-id="' + id + '"]'); }
  function center(el) { var r = el.getBoundingClientRect(); return { x: r.left + r.width / 2, y: r.top + r.height / 2 }; }
  function resetAll() {
    els.forEach(function (e) { state[e.id] = { x: e.x, y: e.y, w: e.w, h: e.h, text: e.text, hidden: false }; });
    selId = null; render();
  }
  function select(id) {
    var n = node(id), c = center(n);
    fire(n, 'mousedown', c.x, c.y);
    fire(window, 'mouseup', c.x, c.y);
  }
  function drag(id, dx, dy) {
    var n = node(id), c = center(n);
    fire(n, 'mousedown', c.x, c.y);
    fire(window, 'mousemove', c.x + dx, c.y + dy);
    fire(window, 'mouseup', c.x + dx, c.y + dy);
  }
  function resizeBy(dir, dx, dy) {
    var h = document.querySelector('.hd-' + dir), c = center(h);
    fire(h, 'mousedown', c.x, c.y);
    fire(window, 'mousemove', c.x + dx, c.y + dy);
    fire(window, 'mouseup', c.x + dx, c.y + dy);
  }
  try {
    // T1 拖动改位置
    resetAll();
    var o = byId.get('ProbeBtn');
    drag('ProbeBtn', 40, 20);
    var s = state['ProbeBtn'];
    var ex = snapv(o.x + 40), ey = snapv(o.y + 20);
    log('T1 拖动改位置', s.x === ex && s.y === ey,
        'X ' + o.x + '→' + s.x + '（期望 ' + ex + '）  Y ' + o.y + '→' + s.y + '（期望 ' + ey + '）');

    // T2 右下角缩放：左上角必须不动
    resetAll();
    select('CandidateList');
    var c0 = byId.get('CandidateList');
    resizeBy('se', 30, 10);
    var c1 = state['CandidateList'];
    var ew = snapv(c0.x + c0.w + 30) - c0.x, eh = snapv(c0.y + c0.h + 10) - c0.y;
    log('T2 右下角缩放', c1.w === ew && c1.h === eh && c1.x === c0.x && c1.y === c0.y,
        'W ' + c0.w + '→' + c1.w + '（期望 ' + ew + '）  H ' + c0.h + '→' + c1.h + '（期望 ' + eh + '）  左上角不动=' + (c1.x === c0.x && c1.y === c0.y));

    // T3 左上角缩放：右下角必须不动
    resetAll();
    select('CandidateList');
    var d0 = byId.get('CandidateList');
    resizeBy('nw', -20, -10);
    var d1 = state['CandidateList'];
    var nx = snapv(d0.x - 20), ny = snapv(d0.y - 10);
    var right = d0.x + d0.w, bottom = d0.y + d0.h;
    log('T3 左上角缩放锚点', d1.x === nx && d1.y === ny && Math.abs(d1.x + d1.w - right) < 0.05 && Math.abs(d1.y + d1.h - bottom) < 0.05,
        'X ' + d0.x + '→' + d1.x + '  W ' + d0.w + '→' + d1.w + '  右下角保持=' + (Math.abs(d1.x + d1.w - right) < 0.05));

    // T4 容器移动带动子元素
    resetAll();
    var l0 = byId.get('LabelTier'), rp = byId.get('RightPanel');
    drag('RightPanel', 10, 0);
    var l1 = state['LabelTier'];
    log('T4 容器移动带动子元素', l1.x === snapv(l0.x + 10) && state['RightPanel'].x === snapv(rp.x + 10),
        'RightPanel X ' + rp.x + '→' + state['RightPanel'].x + '  子元素 LabelTier X ' + l0.x + '→' + l1.x);

    // T5 选中后显示坐标
    resetAll();
    drag('ProbeBtn', 40, 20);
    var tip = document.querySelector('.selbox .tip');
    log('T5 选中显示坐标', !!tip && /X\s/.test(tip.textContent) && /H\s/.test(tip.textContent),
        tip ? tip.textContent : '（没有坐标标签）');

    // T6 导出改动清单
    var txt = exportText(true);
    log('T6 导出改动清单', txt.indexOf('ProbeBtn') >= 0 && txt.indexOf('→') >= 0,
        '长度 ' + txt.length + '  含 ProbeBtn=' + (txt.indexOf('ProbeBtn') >= 0));

    // T7 无改动时导出为空
    resetAll();
    var txt2 = exportText(true);
    log('T7 无改动时导出为空', txt2.indexOf('没有任何改动') >= 0, txt2.slice(0, 24));

    // T8 八个手柄都存在
    resetAll();
    select('ProbeBtn');
    var dirs = ['nw', 'n', 'ne', 'e', 'se', 's', 'sw', 'w'];
    var miss = dirs.filter(function (d) { return !document.querySelector('.hd-' + d); });
    log('T8 八个缩放手柄', miss.length === 0, miss.length ? '缺少 ' + miss.join(',') : 'nw n ne e se s sw w 全部存在');

    // T9 切到下载页：应渲染下载页元素，外框仍在，探测页元素消失
    resetAll();
    document.querySelectorAll('.tabbtn')[1].click();
    var dlCount = els.filter(function (e) { return e.page === 'downloads'; }).length;
    log('T9 切到下载页', page === 'downloads' && !!node('DownloadList') && !!node('ColUrl') && !!node('TopBar') && !node('CandidateList'),
        'page=' + page + ' 画布元素=' + document.querySelectorAll('#canvas .el').length + '（下载页 ' + dlCount + ' + 外框）');

    // T10 切到设置页
    document.querySelectorAll('.tabbtn')[2].click();
    log('T10 切到设置页', page === 'settings' && !!node('SettingsStack') && !node('DownloadList') && !!node('VersionText'),
        'page=' + page);

    // T11 切回探测页：外框与探测页元素都回来
    document.querySelectorAll('.tabbtn')[0].click();
    log('T11 切回探测页', page === 'probe' && !!node('CandidateList') && !!node('TopBar') && !!node('TabProbe') && !!node('UrlInput'),
        'page=' + page);

    // T12 停在下载页，便于截图核对示例行（进度条 + 百分比、状态列不带百分比）
    document.querySelectorAll('.tabbtn')[1].click();
    var bars = document.querySelectorAll('#canvas .pbar').length;
    var pcts = document.querySelectorAll('#canvas .pct').length;
    var widths = Array.prototype.map.call(document.querySelectorAll('#canvas .pbar'), function (b) { return Math.round(b.getBoundingClientRect().width); });
    var same = widths.every(function (w) { return w === widths[0]; });
    var waves = document.querySelectorAll('#canvas .pfill.wave').length;
    var rowH = document.querySelector('#canvas .row') ? Math.round(document.querySelector('#canvas .row').getBoundingClientRect().height) : 0;
    log('T12 下载页示例行进度条', page === 'downloads' && bars === 3 && pcts === 3 && same && waves === 1 && rowH === 22,
        '进度条 ' + bars + ' 个，百分比 ' + pcts + ' 个，条子宽度 ' + widths.join('/') + (same ? '（等长）' : '（不等长！）') +
        '，波纹条 ' + waves + ' 个（只有「下载中」该有），行高 ' + rowH);

    // T13 波纹伪元素确实挂着动画；无头截图不推进 CSS 动画，所以随后把它定格在可见位置便于核对渲染
    var waveFill = document.querySelector('#canvas .pfill.wave');
    var cs = waveFill ? getComputedStyle(waveFill, '::after') : null;
    log('T13 波纹动画已挂载', !!cs && cs.animationName === 'wave' && cs.width !== 'auto',
        'animation-name=' + (cs ? cs.animationName : '(无)') + '  带宽=' + (cs ? cs.width : '(无)') + '  时长=' + (cs ? cs.animationDuration : '(无)'));
    var freeze = document.createElement('style');
    freeze.textContent = '.pfill.wave::after { animation: none !important; transform: translateX(150%) !important; }';
    document.head.appendChild(freeze);
  } catch (err) {
    log('EXCEPTION', false, err && err.stack ? err.stack : String(err));
  }
  document.getElementById('selftest').textContent = out.join('\n');
});
</script>
"""

html = html.replace('</body>', harness + '\n</body>')
with open(out, 'w', encoding='utf-8') as f:
    f.write(html)
print('wrote', out)
