// node --test tests/communication-routes.test.cjs
// 复用两端实际下发的脚本，测试上下行贝塞尔裁切、动画相位和滚动生命周期。
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const test = require('node:test');
const assert = require('node:assert/strict');
const source = fs.readFileSync(path.join(__dirname, '../Snet.Iot.Daq.Core/graph/communication.js'), 'utf8')
    .replace(/^export /gm, '');
const load = context => vm.runInNewContext(source + '\n({ routeParameter, routeSection, buildMap, createRouteClip, createCompanionClock, paintRoute, refreshMap })', { performance, ...context });

test('四层光尾分别判定可见范围，保留半程边界处的圆头及下条轨道的实线端帽', () => {
    const { paintRoute } = load();
    const masks = [[0, 370, 130, 0], [0, 410, 90, 0], [0, 460, 40, 0], [0, 480, 20, 0]];
    const route = { color: 'blue', path: {}, length: 1000, span: 100, masks, rate: 1, start: 0, offset: 0, delay: 0 };
    const strokes = [];
    const ctx = {
        lineCap: 'butt', dash: [],
        setLineDash(mask) { this.dash = mask; },
        stroke() { strokes.push([this.dash[2] ?? 0, this.lineCap, this.strokeStyle]); }
    };
    for (const [now, count] of [[0,4], [123,4], [124,3], [143,3], [144,2], [193,2], [194,1],
        [233,1], [234,0], [496,0], [497,4], [500,4], [1194,1]]) {
        strokes.length = 0;
        paintRoute(ctx, route, now, 'white', 'navy');
        assert.deepEqual(strokes, [
            [0, 'butt', 'blue'], [0, 'butt', 'blue'], [130, 'butt', 'blue'], [90, 'butt', 'blue'],
            [40, 'round', 'blue'], [20, 'butt', 'white']
        ].slice(0, 2 + count));
        assert.equal(ctx.dash.length, 0);
        assert.equal(ctx.lineCap, 'butt');
    }
});

test('密集连线复用全长，速率计数变化不改样式，告警、变频和重新上线及时刷新', () => {
    const { refreshMap } = load();
    let measures = 0, writes = 0, redraws = 0;
    const classes = new Set();
    const g = {
        dataset: { from: '0', to: '0' },
        querySelector: () => ({ getTotalLength() { measures++; return 600; } }),
        classList: { toggle(name, on) { writes++; if (on) classes.add(name); else classes.delete(name); } },
        style: { setProperty() { writes++; } }
    };
    const visible = {
        geometry: new WeakMap(), edges: [g], sources: [], targets: [],
        routes: { update(changed) { if (changed) redraws++; } }
    };
    const edge = { state: 0, live: true, rate: 1 };
    const device = { frequency: 1, targets: [edge] };
    const draw = () => refreshMap({}, [device], [], {}, visible);
    draw();
    assert.deepEqual([measures, writes, redraws], [1, 5, 1]);
    edge.rate = 222;
    draw();
    assert.deepEqual([measures, writes, redraws], [1, 5, 1]);
    edge.state = 2;
    draw();
    assert.ok(classes.has('warning'));
    device.frequency = 12;
    draw();
    assert.deepEqual([measures, writes, redraws], [1, 10, 3]);
    edge.live = false;
    edge.state = 3;
    draw();
    assert.deepEqual([...classes], ['fail']);
    edge.live = true;
    edge.state = 0;
    draw();
    assert.deepEqual([...classes], ['live']);
    assert.deepEqual([measures, writes, redraws], [1, 16, 5]);
});

test('同一时钟保留灯光和趋势相位，屏外跳帧，取消或原本暂停的动效不能被重新启动', () => {
    const { createCompanionClock } = load({});
    function create(animationName, top = 10, playState = 'running') {
        return { animationName, playState, currentTime: 70,
            effect: { target: { getBoundingClientRect: () => ({ top, bottom: top + 10 }) } },
            pause() { this.playState = 'paused'; }, play() { this.playState = 'running'; } };
    }
    const halo = create('trendBeat'), lamp = create('led-breathe'), away = create('led-ring', 105);
    const stopped = create('led-ring', 10, 'paused'), menu = create('slide');
    const animations = [lamp, away, stopped, menu];
    const clock = createCompanionClock({querySelector: () => ({getAnimations: () => [halo]})},
        {getAnimations: () => animations, getBoundingClientRect: () => ({ top: 0, bottom: 100 })});
    clock.refresh(100);
    assert.ok(clock.tick(200));
    assert.equal(lamp.currentTime, 170);
    assert.equal(halo.currentTime, 170);
    assert.equal(away.currentTime, 70);
    assert.equal(menu.playState, 'running');
    lamp.playState = 'idle';
    animations.shift();
    clock.refresh(300);
    assert.equal(lamp.playState, 'idle');
    clock.restore(400);
    assert.equal(away.currentTime, 370);
    assert.equal(halo.playState, 'running');
    assert.equal(away.playState, 'running');
    assert.equal(stopped.playState, 'paused');
    assert.equal(clock.tick(500), false);
});

test('设备灯与外环共享一次位置测量，滚回来后按原始相位同时推进，移除的灯不再计时', () => {
    const { createCompanionClock } = load({});
    let reads = 0, top = 500;
    const effect = { target: { getBoundingClientRect() { reads++; return { top, bottom: top + 10 }; } } };
    const pair = ['led-breathe', 'led-ring'].map(animationName => ({
        animationName, effect, playState: 'running', currentTime: 100,
        pause() { this.playState = 'paused'; }, play() { this.playState = 'running'; }
    }));
    const clock = createCompanionClock(null, {
        getAnimations: () => pair, getBoundingClientRect: () => ({ top: 0, bottom: 100 })
    });
    clock.refresh(200);
    assert.equal(reads, 1);
    assert.equal(clock.tick(250), false);
    top = 20;
    clock.refresh(300);
    clock.tick(350);
    clock.tick(400);
    assert.equal(reads, 2);
    assert.deepEqual(pair.map(a => a.currentTime), [300, 300]);
    const removed = pair.pop();
    removed.playState = 'idle';
    clock.refresh(450);
    clock.tick(500);
    assert.equal(removed.currentTime, 300);
    assert.equal(removed.playState, 'idle');
    clock.restore(550);
    assert.equal(pair[0].currentTime, 450);
    assert.equal(pair[0].playState, 'running');
});

// 独立使用三次贝塞尔定义检查子段，避免仅验证裁切边界而漏掉控制点偏移。
function point(route, t) {
    const [x, y, ax, ay, bx, by, end, last] = route.slice(1).split(/[ C]/).map(Number);
    const u = 1 - t;
    const at = (p, a, b, q) => p*u**3 + 3*a*u*u*t + 3*b*u*t*t + q*t**3;
    return [at(x, ax, bx, end), at(y, ay, by, last)];
}

test('密集连线的上下行裁切均精确落在原曲线上，整段在视口内时保留两端', () => {
    const { routeSection, routeParameter } = load();
    assert.equal(routeParameter(-1), 0);
    assert.equal(routeParameter(2), 1);
    for (const [y, last] of [[42, 8358], [8358, 42]]) {
        const original = `M342 ${y}C525 ${y} 525 ${last} 708 ${last}`;
        for (const [start, end] of [[0, .1], [.2, .6], [.97, 1], [0, 1]]) {
            const a = routeParameter(start), b = routeParameter(end);
            const section = routeSection(342, y, 708, last, a, b);
            assert.ok(Math.abs(point(section, 0)[1] - (y + (last - y) * start)) < 1e-8);
            assert.ok(Math.abs(point(section, 1)[1] - (y + (last - y) * end)) < 1e-8);
            for (const t of [0, .1, .5, .9, 1]) {
                const [x1, y1] = point(section, t), [x2, y2] = point(original, a + t * (b - a));
                assert.ok(Math.hypot(x1 - x2, y1 - y2) < 1e-8);
            }
        }
    }
});

test('单设备、低密度和缺少尺寸观察器的宿主沿用完整路径，密集拓扑保留原路径计时', () => {
    function graph(count, fanout, context) {
        const { buildMap } = load(context);
        const targets = Array.from({ length: fanout }, (_, id) => ({ id, name: 'MQTT' }));
        const devices = Array.from({ length: count }, () => ({ name: 'PLC', targets }));
        const box = {};
        buildMap(box, devices, targets, count === 1, {}, { observe() {} });
        assert.equal((box.innerHTML.match(/class="edge"/g) || []).length, count * fanout);
        return (box.innerHTML.match(/class="pulse"/g) || []).length;
    }
    const context = { ResizeObserver() {}, Path2D() {}, document: { createElement: () => ({ getContext: () => ({}) }) } };
    assert.equal(graph(1, 40, context), 40);
    assert.equal(graph(15, 1, context), 15);
    assert.equal(graph(100, 2, {}), 200);
    assert.equal(graph(100, 2, context), 0);
    context.document.createElement = () => ({ getContext: () => null });
    assert.equal(graph(100, 2, context), 200);
});

test('跨屏连线按全长保留相位，滚动合帧、缩放、隐藏恢复和销毁均不残留工作', () => {
    let frame, resize, scroll, top = 3000, scale = 1, writes = 0, offset;
    const document = { createElementNS: () => ({
        setAttribute(_, d) { this.d = d; },
        // 采用竖直曲线，弧长恰好是纵向差值，便于独立验证归一化结果。
        getTotalLength() { return point(this.d, 1)[1] - point(this.d, 0)[1]; }
    }) };
    const { createRouteClip } = load({
        document, devicePixelRatio: 1,
        matchMedia: () => ({ matches: true, addEventListener() {}, removeEventListener() {} }),
        getComputedStyle: () => ({ getPropertyValue: () => '#fff' }),
        MutationObserver: class { observe() {} disconnect() {} },
        Path2D: class { constructor(section) { this.d = section; } arc() {} moveTo() {} },
        ResizeObserver: class {
            constructor(callback) { resize = callback; }
            observe() {}
            disconnect() { resize = null; }
        },
        requestAnimationFrame(callback) { assert.ok(!frame); frame = callback; return 1; },
        cancelAnimationFrame() { frame = null; }
    });
    function run(now = 0) { const callback = frame; frame = null; callback(now); }
    const box = {
        firstElementChild: {
            getScreenCTM: () => ({ d: scale, e: 0, f: -top }),
            getBoundingClientRect: () => ({ left: 0, top: -top, bottom: 10000 * scale - top }),
            getAnimations: () => []
        },
        append() {}, closest() {}, getRootNode: () => ({}), classList: { add() {}, remove() {} }, clientHeight: 400,
        getBoundingClientRect: () => ({ top: 0, height: 400 }),
        addEventListener(_, callback) { scroll = callback; },
        removeEventListener(_, callback) { assert.equal(scroll, callback); scroll = null; }
    };
    const context = {
        canvas: { style: {}, remove() {} },
        setTransform() {}, resetTransform() {}, save() {}, restore() {}, clearRect() {}, setLineDash() {},
        fill() {},
        stroke(path) {
            writes++;
            offset = this.lineDashOffset;
            if (path.d) this.path = path;
        }
    };
    const edge = {
        getAttribute: () => 'edge live',
        firstElementChild: {
            getPointAtLength: length => ({ x: 10, y: length }),
            getTotalLength: () => 10000,
        },
        classList: { contains: () => true },
        style: { getPropertyValue: k => k === '--duration' ? '10s' : '-3s' }
    };
    const edges = new Set([edge]);
    const clip = createRouteClip(box, edges, context);
    assert.equal(context.canvas.hidden, true);
    scroll(); resize(); run();
    assert.equal(context.canvas.hidden, false);
    assert.equal(writes, 6);
    assert.equal(context.canvas.height, 528);
    assert.ok(Math.abs(3000 + offset - point(context.path.d, 0)[1]) < 1e-8);
    run(10);
    assert.equal(writes, 6);
    run(40);
    assert.ok(Math.abs(3040 + offset - point(context.path.d, 0)[1]) < 1e-8);
    document.hidden = true;
    scale = 2;
    box.currentCSSZoom = 2;
    resize(); run(50);
    assert.equal(writes, 12);
    assert.equal(context.canvas.hidden, true);
    assert.ok(!frame);
    document.hidden = false;
    clip.resume(); run(70);
    assert.equal(context.canvas.hidden, false);
    assert.equal(context.canvas.style.height, '264px');
    assert.ok(point(context.path.d, 0)[1] < top / scale && point(context.path.d, 1)[1] > (top + 400) / scale);
    assert.equal(writes, 14);
    edges.clear();
    scroll(); run(110);
    assert.equal(writes, 14);
    assert.equal(context.canvas.hidden, true);
    assert.ok(!frame);

    // 滚到底部后缩窄：观察器尚未报告边集变化，原画布的绝对定位仍超出新版 SVG 底部。
    // 用未隐藏时的布局底边模拟浏览器滚动范围，确保自动收回后可以继续显示最后一行。
    box.currentCSSZoom = 1;
    scale = 1;
    top = 9600;
    edges.add(edge);
    const bottom = () => context.canvas.hidden ? 0 :
        parseFloat(context.canvas.style.top) + parseFloat(context.canvas.style.height);
    scroll(); run(150);
    assert.equal(bottom(), 10000);
    scale = .5;
    resize(); run(180);
    assert.equal(bottom(), 0);
    top = Math.max(10000 * scale, bottom()) - 400;
    scroll(); run(220);
    assert.equal(bottom(), 5000);
    assert.equal(point(context.path.d, 1)[1], 10000);
    // 机架仍在闪动、连线已全部停机时只更新灯光。静态轨道复用前一帧，告警或布局变化必须重绘。
    const lamp = { currentTime: 0, pause() {} };
    box.firstElementChild.getAnimations = () => [lamp];
    edge.classList.contains = () => false;
    clip.resume(); run(260);
    const stopped = writes;
    run(300);
    assert.equal(lamp.currentTime, 40);
    assert.equal(writes, stopped);
    clip.update(true, false); run(340);
    assert.ok(writes > stopped);
    scroll();
    clip.dispose();
    assert.ok(!scroll && !resize && !frame);
});
