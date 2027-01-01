// node --test tests/communication-graph.test.cjs
// 在独立上下文执行两端共用的离线模块，不安装浏览器依赖，也不向生产脚本增加测试接口。
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const test = require('node:test');
const assert = require('node:assert/strict');
const source = fs.readFileSync(path.join(__dirname, '../Snet.Iot.Daq.Core/graph/communication.js'), 'utf8');
const { createGraphFrames, translateGraphHistory, bindGraphDialog, sample, record, recordTimeline, traceSample, traceSelection, timelinePanel, trendData, trendCard, trendPlot, closestSample, metricCards, buildMap, refreshCoverage, topologyLayout, connections } = vm.runInNewContext(source.replace(/^export /gm, '') + '\n({ createGraphFrames, translateGraphHistory, bindGraphDialog, sample, record, recordTimeline, traceSample, traceSelection, timelinePanel, trendData, trendCard, trendPlot, closestSample, metricCards, buildMap, refreshCoverage, topologyLayout, connections })');
const t = { plugin: '插件', quality: '采集质量', forwarding: '数据转发', warning: '告警', failed: '转发失败', slow: '转发延迟升高', swing: '吞吐波动', bad: '采集质量异常' };

// 为每次调用创建独立快照，模拟宿主传入 JSON 后的对象生命周期。
function device(id, sent, success = true, delay = 1) {
    return {
        id, name: '同名设备', running: true, valid: 1000, sampled: 1000, points: 1000,
        targets: [{ id: 'mq', name: 'MQTT', sent, success, updated: 1000, since: 1000, delay }]
    };
}

// 使用可控时钟模拟每秒刷新。设备顺序、启停或集合变化均以本帧为准。
function session() {
    const history = { series: [], windows: new Map(), active: new Map(), alerts: [], t };
    let previous = new Map();
    let now = 0;
    function tick(...devices) {
        const frame = sample(devices, previous, 1, now += 1000, t);
        record(history, frame);
        previous = new Map(devices.map(d => [d.id, d]));
        return frame;
    }
    return { tick, history };
}

test('共用目标只显示一次，按来源分别算速率，重排、计数回退或移除时不串数据', () => {
    const { tick, history } = session();
    assert.equal(tick(device('a', 10), device('b', 50)).targets[0].rate, null);
    const frame = tick(device('b', 60), device('a', 15));
    assert.equal(frame.targets.length, 1);
    assert.equal(frame.targets[0].rate, 15);
    assert.equal(frame.devices[0].targets[0].rate, 10);
    assert.equal(frame.devices[1].targets[0].rate, 5);
    assert.equal(frame.average, 100);
    assert.equal(tick(device('b', 1)).targets[0].rate, null);
    assert.equal(tick().targets.length, 0);
    assert.equal(history.windows.size, 0);
    assert.equal(history.alerts.length, 0);
});

test('任一发送失败可见，持续异常不重复，恢复后可再次告警，最多保留十条', () => {
    const { tick, history } = session();
    for (let i = 0; i < 5; i++) {
        const frame = tick(device('a', 0, false), device('b', i));
        assert.equal(frame.targets[0].status, t.failed);
        assert.equal(frame.devices[0].targets[0].live, false);
        assert.equal(frame.devices[1].targets[0].live, true);
    }
    assert.equal(history.alerts.length, 1);
    assert.equal(history.active.size, 1);
    assert.equal([...history.active.values()][0].now, history.alerts[0].now);
    tick(device('a', 1));
    assert.equal(history.active.size, 0);
    assert.equal(history.alerts.length, 2);
    assert.equal(history.alerts[0].message, t.forwarding);
    assert.equal(history.alerts[0].elapsed, 5);
    assert.equal(history.alerts[0].severity, 0);
    for (let i = 1; i <= 15; i++) {
        tick(device('a', i));
        tick(device('a', i, true, 1000));
    }
    assert.equal(history.alerts.length, 10);
    assert.equal(history.alerts[0].message, t.slow);
    assert.equal(history.alerts[0].severity, 3);
});

test('打开图谱后第二帧显示实测速率，第三帧即可绘制连续趋势，零增量显示零', () => {
    const { tick, history } = session();
    tick(device('a', 10));
    tick(device('a', 30));
    tick(device('a', 55));
    assert.deepEqual(history.series.map(row => row.total), [null, 20, 25]);
    assert.equal(history.series[0].average, 100);
    tick(device('a', 55));
    assert.equal(history.series.at(-1).total, 0);
    assert.equal(history.series.length, 4);
    for (let i = 0; i < 12; i++) tick(device('a', 55 + i));
    assert.equal(history.series.length, 16);
    assert.equal(history.series.at(-1).total, 1);
});

test('吞吐波动使用两个观测窗口，趋势滚动保留三分钟，未采集点不触发异常', () => {
    const { tick, history } = session();
    for (let i = 0; i < 1850; i++) tick(device('a', i * 20));
    assert.equal(history.series.length, 181);
    assert.equal(history.alerts.length, 0);
    for (let i = 0; i < 5; i++) tick(device('a', 37000));
    assert.equal(history.alerts[0].message, t.swing);
    assert.equal(history.alerts[0].severity, 2);
    const pending = { ...device('b', 0), sampled: 0, valid: null };
    assert.equal(tick(pending).average, null);
    assert.equal(tick({ ...pending, sampled: 1, valid: 1 }).average, 100);
    assert.equal(tick({ ...pending, sampled: 1, valid: 0 }).average, 0);
    assert.equal(history.alerts[0].message, t.bad);
});

test('立体链路以画布中心对齐，单目标使用大机架，多目标可滚动', () => {
    for (const count of [0, 1, 2, 4, 12]) {
        const d = device('a', 1);
        d.targets = Array.from({ length: count }, (_, i) => ({ ...d.targets[0], id: String(i) }));
        const box = { scrollWidth: 1050, clientWidth: 1050, clientHeight: 338, scrollHeight: Math.max(338, count * 84) };
        const layout = topologyLayout(1, count);
        buildMap(box, [d], d.targets, true, t);

        assert.equal(layout.sourceX, layout.width - layout.targetX);
        assert.equal(layout.sourceY(0), layout.height / 2);
        if (count) assert.equal(layout.targetY(0), layout.height - layout.targetY(count - 1));
        assert.equal(layout.pair, count === 1);
        assert.equal(box.scrollTop, (box.scrollHeight - box.clientHeight) / 2);
        assert.equal(box.innerHTML.match(/href="#plc"/g)?.length, 1);
        assert.equal(box.innerHTML.match(/href="#rack"/g)?.length ?? 0, count);
        assert.equal(box.innerHTML.match(/class="pulse"/g)?.length ?? 0, count);
        // 每台设备保留独立状态，只有一对一拓扑在中央展示速率和有效点位。
        assert.equal(box.innerHTML.includes('class="spark"'), count === 1);
        assert.equal(box.innerHTML.match(/class="rate-bars"/g)?.length ?? 0, count);
        assert.equal(box.innerHTML.match(/class="node-status"/g)?.length ?? 0, count + 1);
        assert.equal(box.innerHTML.includes('class="transfer-info"'), count === 1);
        assert.equal(box.innerHTML.match(/class="machine-role"/g).length, count === 1 ? 2 : 1);
        // 主机始终保留扫描层，每个机架复用一套投影，单目标时速率柱移到中央。
        assert.equal(box.innerHTML.match(/class="scan"/g)?.length, 1);
        assert.equal(box.innerHTML.match(/class="orbit"/g)?.length ?? 0, count);
    }
});

test('多台采集设备共用一台转发机架，名称作为文本显示', () => {
    const sources = [device('a', 2), device('b', 3)];
    sources[0].name = '<b>opc</b>';
    const box = { scrollWidth: 1050, clientWidth: 1050 };
    buildMap(box, sources, sources[0].targets, false, t);
    assert.equal(box.innerHTML.match(/href="#plc"/g).length, 2);
    assert.equal(box.innerHTML.match(/href="#rack"/g).length, 1);
    assert.equal(box.innerHTML.match(/role="button"/g).length, 2);
    // 两台采集端各有独立扫光及频率波形，状态图标统一放入标签。
    for (const part of ['collection-reading', 'scan', 'wave-trace', 'point-number', 'frequency-number'])
        assert.equal(box.innerHTML.split('class="' + part + '"').length - 1, 2);
    assert.equal(box.innerHTML.match(/class="status-symbol"/g).length, 3);
    assert.equal(box.innerHTML.match(/class="node-status"/g).length, 3);
    assert.equal(box.innerHTML.match(/class="orbit"/g).length, 1);
    assert.equal(box.innerHTML.match(/class="rate-bars"/g).length, 1);
    // 两台设备可以共用同一个目标，光脉冲只能沿各自的路径流动。
    assert.match(box.innerHTML, /id="route-0-0"/);
    assert.match(box.innerHTML, /id="route-1-0"/);
    assert.equal(box.innerHTML.match(/class="pulse"/g).length, 2);
    assert.doesNotMatch(box.innerHTML, /<b>opc/);
    assert.match(box.innerHTML, /&lt;b&gt;opc/);
});

// 模拟滚动回调，不依赖实际像素、动画时序或浏览器。节点外壳供 Tab 导航，离屏时只释放内层机架。
test('大拓扑按视口实例化机架，跨屏路径独立更新，销毁后忽略排队中的回调', () => {
    let deliver, disconnected = 0;
    const observed = new Set();
    class Observer {
        constructor(callback, options) {
            assert.equal(options.root, box);
            deliver = callback;
        }
        observe(node) { observed.add(node); }
        disconnect() { disconnected++; observed.clear(); }
    }
    const body = { innerHTML: '', replaceChildren() { this.innerHTML = ''; } };
    const node = {
        dataset: { index: '17' }, classList: { contains: name => name === 'source' },
        querySelector: () => body
    };
    const edge = { classList: new Set(['edge', 'live']) };
    edge.classList.contains = name => edge.classList.has(name);
    edge.classList.remove = name => edge.classList.delete(name);
    const box = { querySelectorAll: () => [node, edge], clientWidth: 1050, scrollWidth: 1050 };
    const views = [];
    // 捕获交给绘制函数的集合，不用模拟 SVG 文本测量与路径长度。
    const create = vm.runInNewContext(source.replace(/^export /gm, '') +
        '\nrefreshMap = render; createMapViewport', {
        IntersectionObserver: Observer,
        render: (_, devices, targets, labels, visible) => views.push([
            devices[17].name, visible.sources.size, visible.edges.size
        ])
    });
    const viewport = create(box, t);
    const devices = Array.from({ length: 100 }, (_, i) => device(String(i), 1));
    const targets = devices[0].targets;
    buildMap(box, devices, targets, false, t, viewport);
    assert.equal(observed.size, 2);
    assert.equal(box.innerHTML.match(/role="button"/g).length, 100);
    assert.doesNotMatch(box.innerHTML, /class="hardware"/);
    viewport.update(devices, targets);
    deliver([{ target: edge, isIntersecting: true }]);
    assert.deepEqual(views.at(-1), ['同名设备', 0, 1]);
    deliver([{ target: node, isIntersecting: true }]);
    assert.match(body.innerHTML, /href="#plc"/);
    node.dataset.state = '0';
    deliver([{ target: node, isIntersecting: false }]);
    assert.equal(body.innerHTML, '');
    assert.equal(node.dataset.state, undefined);
    const next = devices.slice();
    next[17] = { ...next[17], name: '最新设备' };
    viewport.update(next, targets);
    deliver([{ target: node, isIntersecting: true }, { target: edge, isIntersecting: false }]);
    assert.deepEqual(views.at(-1), ['最新设备', 1, 0]);
    assert.equal(edge.classList.has('live'), false);
    const calls = views.length;
    box.inert = true;
    deliver([{ target: node, isIntersecting: false }]);
    assert.equal(body.innerHTML, '');
    assert.equal(views.length, calls);
    box.inert = false;
    viewport.dispose();
    deliver([{ target: node, isIntersecting: true }]);
    assert.equal(body.innerHTML, '');
    assert.equal(views.length, calls);
    assert.equal(disconnected, 1);
    assert.equal(observed.size, 0);
});

test('重连仅停用对应分支，独立统计插件异常和单个坏点，恢复后再按点位判定', () => {
    const { tick, history } = session();
    Object.assign(t, { reconnecting: '重连中', pluginError: '插件异常', running: '运行中' });
    const pair = (n, failed) => tick({ ...device('a', n * 28), name: 'opc' },
        { ...device('b', n * 26), name: 'opc2', valid: 999, pluginFailed: failed, reconnecting: failed });
    pair(1, false);
    const normal = pair(2, false);
    assert.equal(normal.targets[0].rate, 54);
    assert.equal(connections(normal.targets[0].edges, false).title, 'opc · 28 msg/s\nopc2 · 26 msg/s');
    assert.equal(connections(normal.devices[1].targets, true).text, 'MQTT');
    const failed = pair(3, true);
    assert.equal(failed.devices[1].status, t.reconnecting);
    assert.equal(failed.devices[1].quality, 99.9);
    assert.equal(failed.devices[1].targets[0].live, false);
    assert.equal(failed.targets[0].rate, 28);
    assert.equal(failed.targets[0].state, 0);
    pair(4, true);
    assert.equal(history.active.size, 2);
    assert.equal(history.alerts.length, 2);
    assert.equal(pair(5, false).devices[1].status, t.warning);
    assert.equal(history.active.size, 1);
    assert.equal(tick(device('b', 156)).devices[0].status, t.running);
    assert.equal(history.active.size, 0);
});

test('重连与质量分别恢复，告警降级不重置持续时间，重复正常帧不追加日志', () => {
    const { tick, history } = session();
    const point = (valid, pluginFailed) => ({ ...device('opc', 0), valid, pluginFailed, reconnecting: pluginFailed });
    tick(point(0, true));
    tick(point(0, true));
    tick(point(1, false));
    assert.equal(history.active.size, 1);
    assert.equal(history.alerts.find(e => e.severity === 0).elapsed, 2);
    tick(point(1000, false));
    tick(point(1000, false));
    assert.deepEqual(history.alerts.filter(e => e.severity === 0).map(e => e.elapsed), [3, 2]);
    assert.equal(history.active.size, 0);
});

test('吞吐降至零后基准窗口归零仍持续告警，恢复时只记录一次完整时长', () => {
    const { tick, history } = session();
    for (let i = 0; i <= 10; i++) tick(device('a', i * 20));
    for (let i = 0; i < 25; i++) tick(device('a', 200));
    assert.equal(history.alerts.length, 1);
    assert.equal(history.alerts[0].message, t.swing);
    assert.equal(history.active.size, 1);
    const frame = tick(device('a', 220));
    tick(device('a', 240));
    assert.equal(history.active.size, 0);
    assert.equal(history.alerts.length, 2);
    assert.equal(history.alerts[0].severity, 0);
    assert.equal(history.alerts[0].elapsed, (frame.now - history.alerts[1].now) / 1000);
});

test('停机、删除或更换同名来源不会产生恢复记录', () => {
    for (const next of [[], [device('b', 1)], [{ ...device('a', 0), running: false }]]) {
        const { tick, history } = session();
        tick({ ...device('a', 0, false), valid: 0 });
        tick(...next);
        assert.equal(history.alerts.some(e => e.severity === 0), false);
    }
});

test('两张趋势图按时间等距标注，首尾密集采样时标签不重叠且保留实际点位', () => {
    const start = new Date(2026, 11, 21, 10, 39, 57).getTime();
    for (const offsets of [[0], [0, 0], [0, 1000], [0, 1000, 11000, 21000, 31000, 32000], [0, 1000, 1800000]]) {
        const series = offsets.map(ms => ({ now: start + ms, average: 100, total: 30 }));
        for (const quality of [true, false]) {
            const svg = trendPlot(trendData(series, quality), quality ? 'quality' : 'rate', '');
            const ticks = [...svg.matchAll(/<text x="([^"]+)" [^>]*text-anchor="middle">([^<]+)<\/text>/g)];
            assert.equal(ticks.length, Math.min(3, new Set(offsets).size));
            for (let i = 1; i < ticks.length; i++) {
                assert.ok(Number(ticks[i][1]) - Number(ticks[i - 1][1]) >= 90);
                assert.notEqual(ticks[i][2], ticks[i - 1][2]);
            }
            if (offsets.length === 6) {
                assert.deepEqual(ticks.map(tick => tick[2]), ['39:57', '40:13', '40:29']);
                assert.match(svg, /L70[.]41 /);
            }
        }
    }
});

test('微趋势按采集来源隔离共享目标，保留真实零值，重连和计数器回退不跨段连线', () => {
    const { tick } = session();
    tick(device('a', 0), device('b', 0));
    const frame = tick(device('b', 20), device('a', 31));
    assert.equal(frame.targets[0].rate, 51);
    assert.equal(frame.devices[1].targets[0].recent[0][1], 31);
    const branch = (sent, success = true) => tick(device('a', sent, success)).devices[0].targets[0];
    assert.equal(branch(31).recent.at(-1)[1], 0);
    assert.equal(branch(32, false).recent, undefined);
    assert.equal(branch(33).recent.length, 1);
    assert.equal(branch(0).recent, undefined);
    for (let i = 1; i <= 20; i++) branch(i);
    assert.equal(branch(21).recent.length, 16);
    assert.equal(frame.devices[1].targets[0].recent.length, 1);
});

test('标题栏和单目标仪表使用同一比例，覆盖未采样、部分有效、全部异常和恢复', () => {
    const props = new Map();
    const count = { textContent: '' };
    const meter = {
        style: { setProperty: (key, value) => props.set(key, value) },
        querySelector: (selector) => selector === '.valid' ? count : {
            setAttribute: (key, value) => props.set(key, value)
        }
    };
    for (const [valid, points, percent, color] of [
        [null, 16, 0, 'dim'], [0, 0, 0, 'dim'], [10, 16, 62.5, 'yellow'], [0, 16, 0, 'red'], [16, 16, 100, 'green']
    ]) {
        refreshCoverage(meter, { valid, points });
        assert.equal(props.get('--portion'), percent + '%');
        assert.equal(props.get('stroke-dasharray'), percent + ' 100');
        assert.equal(props.get('--coverage'), 'var(--' + color + ')');
        assert.equal(count.textContent, (valid ?? '—') + ' / ' + points);
    }
});

test('顶部六张独立指标卡按业务顺序排列，采集频率紧随点位总数，两张比例卡在末尾', () => {
    const keys = ['collector', 'target', 'total', 'frequency', 'average', 'onlineRate'];
    const html = metricCards(Object.fromEntries(keys.map(key => [key, key])));
    assert.deepEqual([...html.matchAll(/<b id="(\w+)"/g)].map(match => match[1]), keys);
    assert.equal(html.match(/<span><svg class="icon"/g).length, keys.length);
    assert.equal(html.match(/class="tile-art"/g).length, 4);
    assert.equal(html.match(/class="metric-ring"/g).length, 2);
});

test('趋势固定合计并区分缺测和真实零值，短时峰谷可按时间定位', () => {
    const { tick, history } = session();
    for (const [a, b, valid] of [[0, 0, 1000], [20, 10, 998], [20, 20, 1000], [40, 30, 998]]) {
        const d = device('a', a);
        d.valid = valid;
        d.targets.push({ ...d.targets[0], id: 'second', sent: b });
        tick(d);
    }
    const rows = history.series;
    const total = trendData(rows, false);
    assert.deepEqual([...total.values], [null, 30, 10, 30]);
    assert.equal(total.mean, 70 / 3);
    assert.equal(total.extreme, 1);
    assert.equal(trendData(rows, true).extreme, 1);
    assert.equal(trendData([{ now: 1, total: 0 }], false).mean, 0);
    assert.equal(trendData([{ now: 1, total: null }], false).mean, null);
    assert.equal(closestSample(rows, 2600), 2);
    assert.equal(closestSample(rows, 5000), 3);
    assert.equal(closestSample(rows, 0), 0);
});

test('缺测和长时间中断不跨段连线，密集样本在相同像素内仍保留峰值', () => {
    const rows = [0, 1, 2, 3, 4, 5, 20, 21].map((s, i) =>
        ({ now: 1000 + s * 1000, total: [10, 11, null, 0, 12, 1, 10, 12][i] }));
    const svg = trendPlot(trendData(rows, false), 'rate', '峰值');
    assert.equal(svg.match(/stroke-linejoin="round"/g).length, 3);
    const dense = Array.from({ length: 1801 }, (_, i) => ({ now: 1000 + i * 1000, total: i === 2 ? 100 : 1 }));
    const data = trendData(dense, false);
    assert.ok(trendPlot(data, 'rate', '峰值').includes('L' + data.x(2) + ' ' + data.y(100).toFixed(2)));
});

test('时间线按设备角色和标识隔离，同名目标告警及恢复定位同一转发端', () => {
    const { tick, history } = session();
    const rows = new Map();
    const a = device('mq', 0, false);
    a.name = 'MQTT';
    recordTimeline(rows, tick(a, device('b', 3)));
    assert.equal(rows.size, 3);
    assert.equal(rows.get('s:mq').code, 2);
    assert.equal(rows.get('t:mq').code, 8);
    assert.equal(history.alerts[0].trace, 't:mq');
    recordTimeline(rows, tick(device('b', 3), device('mq', 0)));
    assert.equal(history.alerts[0].trace, 't:mq');
    assert.equal(history.alerts[0].severity, 0);
    const row = rows.get('t:mq');
    assert.equal(row.code, 3);
    assert.equal(traceSample(row, 1, 2).code, 8);
    assert.equal(traceSample(row, 2, 1).value, 0);
    recordTimeline(rows, tick());
    assert.equal(rows.size, 0);
});

test('时间线保留格内短暂重连和真实零值，缺测、跨半小时覆盖、回拨不会复用过期状态', () => {
    const rows = new Map();
    const push = (second, failed = false) => {
        const d = { ...device('a', 0), pluginFailed: failed, reconnecting: failed, valid: failed ? 0 : 1000 };
        recordTimeline(rows, sample([d], new Map(), 1, second * 1000, t));
        return rows.get('s:a');
    };
    let row = push(1799, true);
    push(1799.5);
    assert.equal(row.code, 2);
    assert.equal(traceSample(row, 1799, 1).code, 10);
    push(1802);
    assert.equal(traceSample(row, 1799, 4).value, 0);
    assert.ok(Number.isNaN(traceSample(row, 1800, 2).value));
    push(3599);
    assert.equal(traceSample(row, 3599, 1).code, 2);
    assert.equal(traceSample(row, 1802, 1).value, 1000);
    push(5400);
    assert.equal(traceSample(row, 3601, 1799).code, 0);
    row = push(4000);
    assert.equal(traceSample(row, 2201, 1799).code, 0);
});

test('千台采集设备共享转发端，历史容量固定，删除与重建不继承旧观测', () => {
    const rows = new Map();
    const batch = Array.from({ length: 1000 }, (_, i) => device('d' + i, i));
    const frame = sample(batch, new Map(), 1, 60000, t);
    recordTimeline(rows, frame);
    assert.equal(rows.size, 1001);
    assert.equal(rows.get('s:d0').states.length, 1800);
    recordTimeline(rows, sample([], new Map(), 1, 60000, t));
    assert.equal(rows.size, 0);
    recordTimeline(rows, sample([device('d0', 0)], new Map(), 1, 61000, t));
    assert.equal(traceSample(rows.get('s:d0'), 60, 1).code, 0);
});

test('宽屏、窄屏趋势坐标跟随实际视口，禁止非等比字体拉伸', () => {
    const series = [{ now: 1000, average: 98 }, { now: 11000, average: 100 }];
    for (const [width, height] of [[300, 150], [720, 92], [460, 122]]) {
        const data = trendData(series, true, width, height);
        assert.equal(data.x(1), width - 26);
        assert.equal(data.y(98), height - 26);
        assert.equal(data.y(100), 10);
        assert.ok(trendPlot(data, 'quality', '最低').includes('H' + (width - 26)));
    }
    assert.doesNotMatch(source, /preserveAspectRatio="none"|spacingAndGlyphs/);
});

test('概览分栏按角色独立统计，异常、搜索与同名告警定位互不串线', () => {
    const traces = new Map();
    const { tick } = session();
    const source = device('mq', 0, false);
    source.name = 'MQTT';
    recordTimeline(traces, tick(source, device('other', 1)));
    assert.equal(traceSelection(traces, true).count, 2);
    assert.equal(traceSelection(traces, false).count, 1);
    assert.equal(traceSelection(traces, true, 'mqtt').rows[0].key, 's:mq');
    assert.equal(traceSelection(traces, true, '', true).rows.length, 0);
    const targets = traceSelection(traces, false, '', true);
    assert.equal(targets.issues, 1);
    assert.equal(targets.rows[0].key, 't:mq');
    assert.equal(traceSelection(traces, true, '', false, 't:mq').rows.length, 0);
    assert.equal(traceSelection(traces, false, '', false, 't:mq').rows.length, 1);
    assert.equal(traceSelection(traces, false, 'missing').rows.length, 0);
});

test('两侧入口独立且只展示对应指标，展开后只保留全部与异常两项筛选', () => {
    const labels = { sourceTimeline: '采集时间线', targetTimeline: '转发时间线', valid: '有效点位', rate: '转发速率' };
    const left = timelinePanel(labels, true);
    const right = timelinePanel(labels, false);
    assert.match(left, /采集时间线.*有效点位/s);
    assert.match(right, /转发时间线.*转发速率/s);
    assert.doesNotMatch(left, /转发速率/);
    assert.doesNotMatch(right, /有效点位/);
    assert.equal((timelinePanel(labels).match(/data-filter=/g) || []).length, 2);
});

test('两张趋势卡固定三分钟，不提供时间或设备选择，时间线仍支持四档切换', () => {
    for (const key of ['quality', 'rate']) {
        const card = trendCard(key, key, { recent: '最近', minutes: '分钟' });
        assert.match(card, /最近 3 分钟/);
        assert.doesNotMatch(card, /data-period|trend-filter|<select/);
    }
    assert.equal((timelinePanel(t).match(/data-period=/g) || []).length, 4);
});

// 两个同名来源共享第一条转发通道，第二个来源另有独立通道，重排后仍按原标识累计。
test('详情趋势立即提供单设备历史，分支合计不混入共享目标的其他来源', () => {
    const { tick, history } = session();
    function multi(shared, other, valid) {
        const d = device('b', shared);
        d.valid = valid;
        d.targets.push({ ...d.targets[0], id: 'other', sent: other });
        return d;
    }
    tick(device('a', 0), multi(0, 0, 1000));
    tick(device('a', 24), multi(30, 23, 750));
    const [b, a] = tick(multi(40, 43, 500), device('a', 48)).devices;
    assert.deepEqual([...trendData(b.trend, false).values], [null, 53, 30]);
    assert.deepEqual([...trendData(b.trend, true).values], [100, 75, 50]);
    assert.equal(trendData(b.trend, false).mean, 41.5);
    assert.equal(trendData(b.trend, true).extreme, 2);
    assert.deepEqual([...trendData(a.trend, false).values], [null, 24, 24]);
    assert.deepEqual(history.series.map(item => item.total), [null, 77, 54]);
    assert.deepEqual(history.series.map(item => item.average), [100, 87.5, 75]);
});

test('详情趋势区分缺测、零值、重置和停机，设备删除重建后不沿用旧曲线', () => {
    const { tick } = session();
    const first = device('a', 0);
    first.targets = [];
    first.sampled = 0;
    const rows = tick(first).devices[0].trend;
    tick(device('a', 8));
    tick(device('a', 8));
    tick(device('a', 1));
    tick({ ...device('a', 2), running: false });
    tick(device('a', 5));
    assert.deepEqual([...trendData(rows, false).values], [null, null, 0, null, 0, null]);
    assert.equal(rows[0].average, null);
    tick();
    const fresh = tick(device('a', 50)).devices[0].trend;
    assert.equal(fresh.length, 1);
    assert.equal(fresh[0].total, null);
});

test('千台设备独立滚动三分钟，重复时间戳只保留最后一帧', () => {
    let previous = new Map();
    for (let i = 0; i <= 185; i++) {
        const devices = Array.from({ length: 1000 }, (_, j) => device(String(j), i * j));
        const frame = sample(devices, previous, 1, i * 1000, t);
        previous = new Map(frame.devices.map(d => [d.id, d]));
    }
    const rows = previous.get('999').trend;
    assert.equal(rows.length, 181);
    assert.equal(rows[0].now, 5000);
    assert.equal(rows.at(-1).total, 999);
    sample([device('999', 185 * 999 + 10)], previous, 1, 185000, t);
    assert.equal(rows.length, 181);
    assert.equal(rows.at(-1).total, 10);
});

test('两端按已采样点数汇总质量，空点表运行时与控制台一致', () => {
    const { tick } = session();
    const empty = { ...device('empty', 0), points: 0, sampled: 0, valid: null, targets: [] };
    const pending = { ...device('waiting', 0), sampled: 0, valid: null, targets: [] };
    const frame = tick({ ...device('a', 0), valid: 0, sampled: 1 }, { ...device('b', 0), valid: 3, sampled: 3 }, empty, pending);
    assert.equal(frame.average, 75);
    assert.equal(empty.state, 0);
    assert.equal(pending.state, 1);
    assert.equal(tick({ ...empty }).average, null);
});

test('快速更换转发实例或采集重连后重新观察基线，不沿用旧速率和微趋势', () => {
    const { tick } = session();
    function source(sent, session, pluginFailed = false) {
        const d = device('a', sent);
        d.pluginFailed = pluginFailed;
        d.targets[0].session = session;
        return tick(d).devices[0].targets[0];
    }
    assert.equal(source(2, 1).rate, null);
    assert.equal(source(5, 1).rate, 3);
    assert.equal(source(42, 2).rate, null);
    assert.equal(source(55, 2).recent.length, 1);
    assert.equal(source(60, 2, true).state, 1);
    assert.equal(source(68, 2).rate, null);
    assert.equal(source(71, 2).rate, 3);
});

test('路径冲突仅暂停对应来源，共用转发端仍按其余可用连接显示', () => {
    const { tick } = session();
    const blocked = { ...device('a', 30), blocked: true };
    const frame = tick(blocked, device('b', 20));
    assert.equal(blocked.targets[0].state, 2);
    assert.equal(frame.targets[0].state, 0);
    assert.equal(frame.alarms.has('blocked:a'), true);
    assert.equal(tick({ ...blocked }, device('b', 25, false)).targets[0].state, 3);
});

// 全量帧和增量帧必须生成彼此独立的动态对象，避免 sample 覆盖上一帧发送计数和故障基线。
test('增量帧复用拓扑，保留上一帧发送计数及故障基线', () => {
    const receive = createGraphFrames();
    const full = { version: 8, devices: [device('s', 10, false)] };
    const original = receive(full);
    const previous = sample(original.devices, new Map(), 1, 1000, t);
    const delta = receive({ version: 8, updates: [{
        running: true, valid: 1000, sampled: 1000, targets: [{ sent: 15, success: true, delay: 2 }]
    }] });
    assert.equal(delta.devices[0].name, '同名设备');
    assert.equal(delta.devices[0].targets[0].name, 'MQTT');
    const current = sample(delta.devices, new Map([['s', previous.devices[0]]]), 1, 2000, t);
    assert.equal(current.targets[0].rate, 5);
    assert.equal(previous.devices[0].targets[0].sent, 10);
    assert.equal(current.recovered.has('failed:' + JSON.stringify(['s', 'mq'])), true);
});

test('拒绝缺少匹配结构的增量帧，收到完整结构后恢复', () => {
    const receive = createGraphFrames();
    const delta = { version: 1, updates: [{ targets: [{}] }] };
    assert.equal(receive(delta), null);
    assert.equal(receive({ devices: [device('s', 1)] }).devices.length, 1);
    assert.equal(receive(delta), null);
    receive({ version: 1, devices: [device('s', 2)] });
    assert.equal(receive({ ...delta, version: 2 }), null);
    assert.equal(receive({ version: 1, updates: [] }), null);
    assert.equal(receive({ version: 1, updates: [{ targets: [] }] }), null);
    receive({ version: 2, devices: [device('replacement', 3)] });
    assert.equal(receive({ ...delta, version: 2 }).devices[0].id, 'replacement');
});

test('语言切换保持原有告警、不重复触发，恢复按首次发生时间计算', () => {
    const { tick, history } = session();
    const first = tick(device('s', 0, false));
    const english = { ...t, failed: 'Failed', forwarding: 'Forwarding' };
    translateGraphHistory(history, english);
    assert.equal(history.alerts[0].message, 'Failed');
    const next = sample([device('s', 0, false)], new Map([['s', first.devices[0]]]), 1, 2000, english);
    record(history, next);
    assert.equal(history.alerts.length, 1);
    const recovered = sample([device('s', 1, true)], new Map([['s', next.devices[0]]]), 1, 3000, english);
    record(history, recovered);
    assert.equal(history.alerts[0].message, 'Forwarding');
    assert.equal(history.alerts[0].elapsed, 2);
});

test('后台窗口持续采样，重连请求全量，原生关闭与组件卸载只清理一次', () => {
    const dialog = Object.assign(new EventTarget(), { open: true });
    const reconnect = new EventTarget(), calls = [];
    const page = { hidden: false, getElementById: () => reconnect };
    const callback = { invokeMethodAsync: async name => { calls.push(name); } };
    let disposed = 0, updates = 0;
    const view = bindGraphDialog(dialog, {
        update() { updates++; return true; },
        dispose() { disposed++; }
    }, callback, page);
    const connected = () => reconnect.dispatchEvent(Object.assign(
        new Event('components-reconnect-state-changed'), { detail: { state: 'hide' } }));
    assert.equal(view.update({}), true);
    page.hidden = true;
    assert.equal(view.update({}), true);
    page.hidden = false;
    assert.equal(view.isOpen(), true);
    connected();
    dialog.dispatchEvent(new Event('close'));
    view.dispose();
    connected();
    assert.equal(view.update({}), false);
    assert.equal(updates, 2);
    assert.equal(disposed, 1);
    assert.deepEqual(calls, ['ResyncAsync', 'CloseAsync']);
});

// 直接运行两端共用模块的 WebView2 入口。只模拟初始化所需的 DOM，不依赖 WebView2 或浏览器安装目录。
test('桌面宿主重复发送词条只挂载一次 ShadowRoot，缺少基线时请求重同步', () => {
    let send, attached = 0;
    const messages = [], handlers = new Set();
    const host = {
        addEventListener(name, listener) { send = data => listener({ data }); },
        postMessage(message) { messages.push(message); }
    };
    const node = () => ({
        dataset: {}, classList: { toggle() {} }, append() {}, setAttribute() {},
        querySelector: node, querySelectorAll: () => [], getElementById: node
    });
    const surface = {
        dataset: {},
        attachShadow() {
            attached++;
            return this.shadowRoot = { ...node(),
                addEventListener: (_, handler) => handlers.add(handler),
                removeEventListener: (_, handler) => handlers.delete(handler) };
        }
    };
    class Observer { observe() {} disconnect() {} }
    const openWindow = vm.runInNewContext(source.replace(/^export /gm, '') + '\nopenWindow', {
        window: { chrome: { webview: host } },
        document: { documentElement: node(), createElement: node, addEventListener() {} },
        ResizeObserver: Observer, MutationObserver: Observer, cancelAnimationFrame() {}
    });
    openWindow(surface);
    send({ labels: { ...t, title: '图谱' } });
    const originalListeners = handlers.size;
    send({ labels: { ...t, title: 'Dashboard' } });
    send({ data: { version: 1, updates: [] } });
    assert.equal(attached, 1);
    assert.equal(handlers.size, originalListeners);
    assert.deepEqual(messages, ['ready', 'resync']);
});
